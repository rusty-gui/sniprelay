using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SnipRelay
{
    static class Program
    {
        public const string Version = "0.2.0";

        [STAThread]
        static void Main()
        {
            bool created;
            using (Mutex m = new Mutex(true, "SnipRelaySingleInstance", out created))
            {
                if (!created)
                {
                    MessageBox.Show("SnipRelay 已经在托盘里运行了。\nSnipRelay is already running in the tray.",
                        "SnipRelay", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                System.Net.ServicePointManager.SecurityProtocol =
                    System.Net.SecurityProtocolType.Tls12;
                Application.Run(new TrayApp());
            }
        }

        static Icon cachedIcon;
        public static Icon AppIcon
        {
            get
            {
                if (cachedIcon == null)
                {
                    try { cachedIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
                    catch { }
                    if (cachedIcon == null) cachedIcon = SystemIcons.Application;
                }
                return cachedIcon;
            }
        }
    }

    // ---------- hotkey parsing: "Ctrl+Shift+A" ----------
    static class HotkeyUtil
    {
        public const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_WIN = 0x8;

        public static bool TryParse(string text, out uint mod, out uint vk)
        {
            mod = 0; vk = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string[] parts = text.Split('+');
            for (int i = 0; i < parts.Length; i++)
            {
                string p = parts[i].Trim();
                if (p.Length == 0) return false;
                string low = p.ToLowerInvariant();
                if (low == "ctrl" || low == "control") mod |= MOD_CONTROL;
                else if (low == "shift") mod |= MOD_SHIFT;
                else if (low == "alt") mod |= MOD_ALT;
                else if (low == "win" || low == "windows") mod |= MOD_WIN;
                else
                {
                    if (vk != 0) return false; // two main keys
                    Keys k;
                    try { k = (Keys)Enum.Parse(typeof(Keys), p, true); }
                    catch { return false; }
                    vk = (uint)k;
                }
            }
            return vk != 0;
        }
    }

    // ---------- tray + hotkeys ----------
    class TrayApp : ApplicationContext
    {
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);

        NotifyIcon tray;
        HotkeyWindow win;
        ToolStripMenuItem autostartItem;
        public static Config Cfg = Config.Load();
        public static TrayApp Instance;

        class HotkeyWindow : NativeWindow
        {
            public event Action<int> Pressed;
            public HotkeyWindow() { CreateHandle(new CreateParams()); }
            protected override void WndProc(ref Message m)
            {
                if (m.Msg == 0x0312 && Pressed != null) Pressed(m.WParam.ToInt32());
                base.WndProc(ref m);
            }
        }

        public TrayApp()
        {
            Instance = this;
            win = new HotkeyWindow();
            win.Pressed += delegate(int id)
            {
                if (id == 1) CaptureRegion();
                else if (id == 2) CaptureFull();
            };
            string hotkeyError = RegisterHotkeys();

            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("区域截图 Region capture", null, delegate { CaptureRegion(); });
            menu.Items.Add("全屏截图 Full screen", null, delegate { CaptureFull(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("设置 Settings...", null, delegate { ShowSettings(); });
            menu.Items.Add("使用说明 / 关于 Help & About", null, delegate { AboutForm.ShowAbout(); });
            autostartItem = new ToolStripMenuItem("开机自启 Start with Windows");
            autostartItem.Checked = IsAutoStart();
            autostartItem.Click += delegate
            {
                SetAutoStart(!autostartItem.Checked);
                autostartItem.Checked = IsAutoStart();
                Cfg.Set("autostart", autostartItem.Checked ? "1" : "0");
                try { Cfg.Save(); } catch { }
            };
            menu.Items.Add(autostartItem);
            menu.Items.Add("打开配置文件夹 Open config folder", null, delegate
            {
                try
                {
                    string dir = Path.GetDirectoryName(Config.ActivePath);
                    System.Diagnostics.Process.Start(dir);
                }
                catch { }
            });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出 Exit", null, delegate { ExitApp(); });

            tray = new NotifyIcon();
            tray.Icon = Program.AppIcon;
            tray.Text = "SnipRelay — " + Cfg.Get("hotkey_region", "Ctrl+Shift+A") + " 区域截图";
            tray.ContextMenuStrip = menu;
            tray.Visible = true;
            tray.DoubleClick += delegate { CaptureRegion(); };

            if (!Cfg.GetBool("first_run_done", false))
            {
                Cfg.Set("first_run_done", "1");
                try { Cfg.Save(); } catch { }
                AboutForm.ShowAbout(true);
            }
            else
            {
                tray.ShowBalloonTip(2500, "SnipRelay",
                    Cfg.Get("hotkey_region", "Ctrl+Shift+A") + " 区域截图，" +
                    Cfg.Get("hotkey_full", "Ctrl+Shift+F") + " 全屏。右键托盘图标可打开设置。",
                    ToolTipIcon.Info);
            }
            if (hotkeyError != null)
                MessageBox.Show(hotkeyError, "SnipRelay 热键", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        public string RegisterHotkeys()
        {
            UnregisterHotKey(win.Handle, 1);
            UnregisterHotKey(win.Handle, 2);
            List<string> errors = new List<string>();
            uint mod, vk;
            string region = Cfg.Get("hotkey_region", "Ctrl+Shift+A");
            string full = Cfg.Get("hotkey_full", "Ctrl+Shift+F");
            if (!HotkeyUtil.TryParse(region, out mod, out vk))
                errors.Add("区域截图热键格式不对：" + region);
            else if (!RegisterHotKey(win.Handle, 1, mod, vk))
                errors.Add("区域截图热键 " + region + " 注册失败（可能被其他软件占用），请在设置里换一个。");
            if (!HotkeyUtil.TryParse(full, out mod, out vk))
                errors.Add("全屏截图热键格式不对：" + full);
            else if (!RegisterHotKey(win.Handle, 2, mod, vk))
                errors.Add("全屏截图热键 " + full + " 注册失败（可能被其他软件占用），请在设置里换一个。");
            if (tray != null)
                tray.Text = "SnipRelay — " + region + " 区域截图";
            return errors.Count > 0 ? string.Join("\n", errors.ToArray()) : null;
        }

        public void ShowSettings()
        {
            using (SettingsForm f = new SettingsForm(Cfg))
            {
                if (f.ShowDialog() == DialogResult.OK)
                {
                    Cfg = Config.Load();
                    string err = RegisterHotkeys();
                    SetAutoStart(Cfg.GetBool("autostart", false));
                    if (autostartItem != null) autostartItem.Checked = IsAutoStart();
                    if (err != null)
                        MessageBox.Show(err, "SnipRelay 热键", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        public static bool IsAutoStart()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run"))
                    return k != null && k.GetValue("SnipRelay") != null;
            }
            catch { return false; }
        }
        public static void SetAutoStart(bool on)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run"))
                {
                    if (on) k.SetValue("SnipRelay", "\"" + Application.ExecutablePath + "\"");
                    else k.DeleteValue("SnipRelay", false);
                }
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "SnipRelay"); }
        }

        void ExitApp()
        {
            UnregisterHotKey(win.Handle, 1);
            UnregisterHotKey(win.Handle, 2);
            tray.Visible = false;
            tray.Dispose();
            ExitThread();
        }

        static Bitmap GrabScreen()
        {
            Rectangle r = SystemInformation.VirtualScreen;
            Bitmap b = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b))
                g.CopyFromScreen(r.Left, r.Top, 0, 0, r.Size);
            return b;
        }

        void CaptureFull()
        {
            Cfg = Config.Load();
            ShowToolbar(GrabScreen());
        }

        void CaptureRegion()
        {
            Cfg = Config.Load();
            Bitmap frozen = GrabScreen();
            using (OverlayForm ov = new OverlayForm(frozen))
            {
                if (ov.ShowDialog() == DialogResult.OK &&
                    ov.Selection.Width > 2 && ov.Selection.Height > 2)
                {
                    Bitmap crop = frozen.Clone(ov.Selection, PixelFormat.Format32bppArgb);
                    frozen.Dispose();
                    ShowToolbar(crop);
                }
                else frozen.Dispose();
            }
        }

        void ShowToolbar(Bitmap img)
        {
            ToolbarForm tb = new ToolbarForm(img);
            tb.Show();
            tb.Activate();
        }
    }

    // ---------- frozen-screen selection overlay ----------
    class OverlayForm : Form
    {
        Bitmap frozen;
        Point start, cur;
        bool dragging;
        public Rectangle Selection;

        public OverlayForm(Bitmap frozen)
        {
            this.frozen = frozen;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = SystemInformation.VirtualScreen;
            TopMost = true;
            DoubleBuffered = true;
            Cursor = Cursors.Cross;
            KeyPreview = true;
            Icon = Program.AppIcon;
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) { DialogResult = DialogResult.Cancel; Close(); return; }
            dragging = true; start = e.Location; cur = e.Location;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging) { cur = e.Location; Invalidate(); }
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!dragging) return;
            dragging = false;
            Selection = RectOf(start, cur);
            DialogResult = DialogResult.OK;
            Close();
        }
        static Rectangle RectOf(Point a, Point b)
        {
            return new Rectangle(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y),
                Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.DrawImageUnscaled(frozen, 0, 0);
            using (SolidBrush dim = new SolidBrush(Color.FromArgb(110, 0, 0, 0)))
                g.FillRectangle(dim, ClientRectangle);
            if (dragging)
            {
                Rectangle r = RectOf(start, cur);
                if (r.Width > 0 && r.Height > 0)
                {
                    g.DrawImage(frozen, r, r, GraphicsUnit.Pixel);
                    using (Pen p = new Pen(Color.FromArgb(45, 212, 191), 2))
                        g.DrawRectangle(p, r);
                    string label = r.Width + " x " + r.Height;
                    using (Font f = new Font("Segoe UI", 10))
                    using (SolidBrush bg = new SolidBrush(Color.FromArgb(200, 20, 20, 28)))
                    using (SolidBrush fg = new SolidBrush(Color.White))
                    {
                        SizeF s = g.MeasureString(label, f);
                        float x = r.Left, y = r.Top - s.Height - 4;
                        if (y < 0) y = r.Bottom + 4;
                        g.FillRectangle(bg, x, y, s.Width + 8, s.Height + 4);
                        g.DrawString(label, f, fg, x + 4, y + 2);
                    }
                }
            }
            else
            {
                using (Font f = new Font("Microsoft YaHei UI", 12))
                using (SolidBrush fg = new SolidBrush(Color.White))
                    g.DrawString("拖拽选择截图区域 · Esc / 右键取消   Drag to select · Esc to cancel",
                        f, fg, 16, 14);
            }
        }
    }

    // ---------- shared async runner with busy state ----------
    static class BusyRunner
    {
        public static void Run(Form owner, string busyText, Func<string[]> work,
                               Action<string[]> onDone)
        {
            Form busy = new Form();
            busy.Text = "SnipRelay";
            busy.Icon = Program.AppIcon;
            busy.FormBorderStyle = FormBorderStyle.FixedDialog;
            busy.ControlBox = false;
            busy.TopMost = true;
            busy.StartPosition = FormStartPosition.CenterScreen;
            busy.ClientSize = new Size(340, 80);
            Label label = new Label();
            label.Text = busyText;
            label.Font = new Font("Microsoft YaHei UI", 10);
            label.Bounds = new Rectangle(16, 26, 308, 30);
            label.TextAlign = ContentAlignment.MiddleCenter;
            busy.Controls.Add(label);
            busy.Show(owner);

            Thread t = new Thread(delegate()
            {
                string[] result;
                try { result = work(); }
                catch (Exception ex) { result = new string[] { "ERROR", ex.Message }; }
                try
                {
                    owner.BeginInvoke((MethodInvoker)delegate
                    {
                        busy.Close();
                        busy.Dispose();
                        if (result.Length > 0 && result[0] == "ERROR")
                            MessageBox.Show(result.Length > 1 ? result[1] : "未知错误",
                                "SnipRelay", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        else onDone(result);
                    });
                }
                catch { }
            });
            t.IsBackground = true;
            t.Start();
        }
    }

    // ---------- post-capture toolbar ----------
    class ToolbarForm : Form
    {
        Bitmap img;
        PictureBox preview;
        ToolTip tips = new ToolTip();

        public ToolbarForm(Bitmap img)
        {
            this.img = img;
            Text = "SnipRelay 截图 " + img.Width + "x" + img.Height;
            Icon = Program.AppIcon;
            Font = new Font("Microsoft YaHei UI", 9);
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            int pw = Math.Min(img.Width, 760);
            int ph = (int)(img.Height * (pw / (double)img.Width));
            ph = Math.Max(60, Math.Min(ph, 480));
            preview = new PictureBox();
            preview.Bounds = new Rectangle(8, 8, pw, ph);
            preview.SizeMode = PictureBoxSizeMode.Zoom;
            preview.Image = img;
            preview.BackColor = Color.FromArgb(32, 32, 40);
            Controls.Add(preview);

            // label, action, tooltip
            string[][] buttons = new string[][]
            {
                new string[] { "💾 保存", "Save", "保存到设置里的目录（未设置则弹出另存为）" },
                new string[] { "📋 复制", "Copy", "复制图片到剪贴板" },
                new string[] { "📌 钉住", "Pin", "钉在屏幕最前面：拖动移动，滚轮缩放，双击关闭" },
                new string[] { "🔤 OCR", "OCR", "识别图片里的文字（Tesseract 离线 → Windows OCR → ocr.space → AI）" },
                new string[] { "🌐 翻译", "Translate", "先 OCR 再翻译（Google 免费端点 → MyMemory → AI）" },
                new string[] { "✕ 关闭", "Close", "关闭并丢弃这张截图" },
            };
            int x = 8;
            foreach (string[] b in buttons)
            {
                Button btn = new Button();
                btn.Text = b[0];
                btn.Bounds = new Rectangle(x, ph + 14, 104, 34);
                btn.FlatStyle = FlatStyle.System;
                string act = b[1];
                btn.Click += delegate { Do(act); };
                tips.SetToolTip(btn, b[2]);
                Controls.Add(btn);
                x += 110;
            }
            ClientSize = new Size(Math.Max(pw + 16, x + 4), ph + 56);
        }

        void Do(string act)
        {
            try
            {
                if (act == "Save") SaveImage(img);
                else if (act == "Copy")
                {
                    Clipboard.SetImage(img);
                    Text = "SnipRelay — 已复制到剪贴板 ✓";
                }
                else if (act == "Pin")
                {
                    PinForm pin = new PinForm((Bitmap)img.Clone());
                    pin.Show();
                    Close();
                }
                else if (act == "OCR")
                {
                    Bitmap copy = (Bitmap)img.Clone();
                    Config cfg = TrayApp.Cfg;
                    BusyRunner.Run(this, "正在识别文字 OCR…",
                        delegate
                        {
                            OcrResult r = OcrService.Recognize(copy, cfg);
                            return new string[] { r.Engine, r.Text };
                        },
                        delegate(string[] r)
                        {
                            copy.Dispose();
                            TextDialog.ShowText("OCR 结果（" + r[0] + "）", r[1]);
                        });
                }
                else if (act == "Translate")
                {
                    Bitmap copy = (Bitmap)img.Clone();
                    Config cfg = TrayApp.Cfg;
                    BusyRunner.Run(this, "正在 OCR + 翻译…",
                        delegate
                        {
                            OcrResult ocr = OcrService.Recognize(copy, cfg);
                            TranslateResult tr = TranslateService.Translate(ocr.Text, cfg);
                            return new string[] { ocr.Engine, tr.Provider, ocr.Text, tr.Text };
                        },
                        delegate(string[] r)
                        {
                            copy.Dispose();
                            TextDialog.ShowText("翻译（OCR: " + r[0] + " · 翻译: " + r[1] + "）",
                                "原文 Original:\n" + r[2] + "\n\n译文 Translated:\n" + r[3], r[3]);
                        });
                }
                else if (act == "Close") Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "SnipRelay", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        public static void SaveImage(Bitmap img)
        {
            Config cfg = TrayApp.Cfg;
            string fmt = cfg.Get("image_format", "png").ToLowerInvariant();
            bool jpeg = fmt == "jpg" || fmt == "jpeg";
            string ext = jpeg ? ".jpg" : ".png";
            string name = "snip-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ext;
            string dir = cfg.Get("save_dir", "");
            if (dir.Length > 0 && Directory.Exists(dir))
            {
                string path = Path.Combine(dir, name);
                img.Save(path, jpeg ? ImageFormat.Jpeg : ImageFormat.Png);
                MessageBox.Show("已保存：\n" + path, "SnipRelay",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (SaveFileDialog d = new SaveFileDialog())
            {
                d.Filter = "PNG 图片|*.png|JPEG 图片|*.jpg";
                d.FileName = name;
                if (dir.Length > 0 && Directory.Exists(dir)) d.InitialDirectory = dir;
                if (d.ShowDialog() == DialogResult.OK)
                    img.Save(d.FileName,
                        d.FileName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                        d.FileName.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
                            ? ImageFormat.Jpeg : ImageFormat.Png);
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            preview.Image = null;
            img.Dispose();
            tips.Dispose();
            base.OnFormClosed(e);
        }
    }

    // ---------- pinned floating image ----------
    class PinForm : Form
    {
        Bitmap img;
        double scale = 1.0;
        Point dragStart;
        bool dragging;

        public PinForm(Bitmap img)
        {
            this.img = img;
            Icon = Program.AppIcon;
            Font = new Font("Microsoft YaHei UI", 9);
            FormBorderStyle = FormBorderStyle.None;
            TopMost = true;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(img.Width, img.Height);
            DoubleBuffered = true;
            Cursor = Cursors.SizeAll;

            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("📋 复制图片", null, delegate { Clipboard.SetImage(img); });
            menu.Items.Add("💾 保存图片", null, delegate { ToolbarForm.SaveImage(img); });
            menu.Items.Add("🔤 OCR 识别文字", null, delegate { RunOcr(false); });
            menu.Items.Add("🌐 翻译", null, delegate { RunOcr(true); });
            menu.Items.Add(new ToolStripSeparator());
            foreach (int pct in new int[] { 100, 80, 60, 40 })
            {
                int p = pct;
                menu.Items.Add("透明度 " + p + "%", null, delegate { Opacity = p / 100.0; });
            }
            menu.Items.Add("重置大小", null, delegate { scale = 1.0; ApplyScale(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("关闭钉图（双击也可以）", null, delegate { Close(); });
            ContextMenuStrip = menu;
        }

        void RunOcr(bool translate)
        {
            Bitmap copy = (Bitmap)img.Clone();
            Config cfg = TrayApp.Cfg;
            BusyRunner.Run(this, translate ? "正在 OCR + 翻译…" : "正在识别文字 OCR…",
                delegate
                {
                    OcrResult ocr = OcrService.Recognize(copy, cfg);
                    if (!translate) return new string[] { ocr.Engine, "", ocr.Text, "" };
                    TranslateResult tr = TranslateService.Translate(ocr.Text, cfg);
                    return new string[] { ocr.Engine, tr.Provider, ocr.Text, tr.Text };
                },
                delegate(string[] r)
                {
                    copy.Dispose();
                    if (!translate) TextDialog.ShowText("OCR 结果（" + r[0] + "）", r[2]);
                    else TextDialog.ShowText("翻译（OCR: " + r[0] + " · 翻译: " + r[1] + "）",
                        "原文 Original:\n" + r[2] + "\n\n译文 Translated:\n" + r[3], r[3]);
                });
        }

        void ApplyScale()
        {
            ClientSize = new Size(Math.Max(40, (int)(img.Width * scale)),
                                  Math.Max(30, (int)(img.Height * scale)));
            Invalidate();
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { dragging = true; dragStart = e.Location; }
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging)
                Location = new Point(Location.X + e.X - dragStart.X,
                                     Location.Y + e.Y - dragStart.Y);
        }
        protected override void OnMouseUp(MouseEventArgs e) { dragging = false; }
        protected override void OnMouseDoubleClick(MouseEventArgs e) { Close(); }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if ((ModifierKeys & Keys.Control) == Keys.Control)
            {
                Opacity = Math.Max(0.2, Math.Min(1.0, Opacity + (e.Delta > 0 ? 0.05 : -0.05)));
                return;
            }
            scale *= e.Delta > 0 ? 1.1 : 0.9;
            if (scale < 0.1) scale = 0.1;
            if (scale > 4) scale = 4;
            ApplyScale();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.DrawImage(img, ClientRectangle);
            using (Pen p = new Pen(Color.FromArgb(45, 212, 191), 1))
                e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            img.Dispose();
            base.OnFormClosed(e);
        }
    }

    // ---------- text result dialog ----------
    class TextDialog : Form
    {
        public static void ShowText(string title, string text) { ShowText(title, text, text); }

        public static void ShowText(string title, string text, string copyText)
        {
            using (TextDialog d = new TextDialog(title, text, copyText)) d.ShowDialog();
        }

        TextDialog(string title, string text, string copyText)
        {
            Text = title;
            Icon = Program.AppIcon;
            Font = new Font("Microsoft YaHei UI", 10);
            TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(580, 440);
            TextBox box = new TextBox();
            box.Multiline = true;
            box.ReadOnly = true;
            box.ScrollBars = ScrollBars.Vertical;
            box.Bounds = new Rectangle(10, 10, 560, 368);
            box.Text = text.Replace("\n", "\r\n");
            Controls.Add(box);
            Button copy = new Button();
            copy.Text = "📋 复制" + (copyText != text ? "译文" : "全部");
            copy.Bounds = new Rectangle(10, 390, 130, 36);
            copy.Click += delegate
            {
                if (copyText.Length > 0) Clipboard.SetText(copyText);
                copy.Text = "✓ 已复制";
            };
            Controls.Add(copy);
            Button close = new Button();
            close.Text = "关闭";
            close.Bounds = new Rectangle(460, 390, 110, 36);
            close.Click += delegate { Close(); };
            Controls.Add(close);
            AcceptButton = close;
        }
    }

    // ---------- help / about ----------
    class AboutForm : Form
    {
        public static void ShowAbout() { ShowAbout(false); }

        public static void ShowAbout(bool welcome)
        {
            using (AboutForm f = new AboutForm(welcome)) f.ShowDialog();
        }

        AboutForm(bool welcome)
        {
            Text = welcome ? "欢迎使用 SnipRelay" : "SnipRelay 使用说明 / 关于";
            Icon = Program.AppIcon;
            Font = new Font("Microsoft YaHei UI", 10);
            TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(640, 560);

            PictureBox logo = new PictureBox();
            logo.Bounds = new Rectangle(16, 14, 64, 64);
            logo.SizeMode = PictureBoxSizeMode.Zoom;
            try { logo.Image = Program.AppIcon.ToBitmap(); } catch { }
            Controls.Add(logo);

            Label title = new Label();
            title.Text = "SnipRelay v" + Program.Version + " — 免费便携截图工具";
            title.Font = new Font("Microsoft YaHei UI", 15, FontStyle.Bold);
            title.Bounds = new Rectangle(92, 22, 530, 34);
            Controls.Add(title);
            Label sub = new Label();
            sub.Text = "截图 · 钉图 · OCR 识别文字 · 翻译，单文件 exe 免安装。";
            sub.Bounds = new Rectangle(94, 56, 530, 24);
            Controls.Add(sub);

            TextBox box = new TextBox();
            box.Multiline = true;
            box.ReadOnly = true;
            box.ScrollBars = ScrollBars.Vertical;
            box.Bounds = new Rectangle(16, 92, 608, 404);
            box.Text = HelpText.Replace("\n", "\r\n");
            Controls.Add(box);

            Button settings = new Button();
            settings.Text = "⚙ 打开设置";
            settings.Bounds = new Rectangle(16, 508, 140, 38);
            settings.Click += delegate
            {
                Close();
                if (TrayApp.Instance != null) TrayApp.Instance.ShowSettings();
            };
            Controls.Add(settings);

            Button close = new Button();
            close.Text = welcome ? "开始使用" : "关闭";
            close.Bounds = new Rectangle(484, 508, 140, 38);
            close.Click += delegate { Close(); };
            Controls.Add(close);
            AcceptButton = close;
        }

        public static string HelpText
        {
            get
            {
                Config cfg = TrayApp.Cfg;
                return
"【快捷键】（可在设置里修改）\n" +
"  " + cfg.Get("hotkey_region", "Ctrl+Shift+A") + "    区域截图（拖拽选区，Esc/右键取消）\n" +
"  " + cfg.Get("hotkey_full", "Ctrl+Shift+F") + "    全屏截图\n" +
"  双击托盘图标      区域截图\n" +
"  右键托盘图标      设置 / 说明 / 开机自启 / 退出\n" +
"\n【截图后工具条】\n" +
"  💾 保存   保存为 PNG/JPEG（设置里可定目录和格式）\n" +
"  📋 复制   复制图片到剪贴板，可直接粘贴到微信/Word 等\n" +
"  📌 钉住   截图悬浮置顶：拖动移动，滚轮缩放，Ctrl+滚轮调透明度，双击关闭，右键菜单有 OCR/翻译\n" +
"  🔤 OCR    识别图片中的文字，结果可一键复制\n" +
"  🌐 翻译   先 OCR 再翻译，中文→英文，其他→中文（目标语言可在设置改）\n" +
"\n【OCR 四级引擎】（自动按顺序尝试，任一成功即用，失败会显示原因）\n" +
"  1. Tesseract 离线 OCR：便携 zip 版自带中英引擎，离线免费，不依赖系统语言包。\n" +
"     单 exe 版没有此引擎，请下载 sniprelay-portable.zip 解压使用。\n" +
"  2. Windows 内置 OCR：离线免费，需要系统装有对应语言的 OCR 语言包。\n" +
"     安装方法：设置 → 时间和语言 → 语言和区域 → 添加语言（中文/English），\n" +
"     安装时勾选“光学字符识别”；已装语言可在其“语言选项”里补装。\n" +
"  3. ocr.space 免费 API：默认用共享演示 key（限流）。到\n" +
"     https://ocr.space/ocrapi/freekey 免费申请自己的 key 填入设置更稳定。\n" +
"  4. AI 视觉：填自己的 OpenAI 兼容接口 key（OpenAI/DeepSeek/GLM 等）。\n" +
"\n【翻译三级服务】（自动切换，结果窗口会标明用了哪个）\n" +
"  1. Google 免费端点（默认，无需 key）\n" +
"  2. MyMemory 免费 API（匿名额度按 IP 计算，共享网络下容易用完；填邮箱可提额）\n" +
"  3. AI 翻译（用你自己的 key）\n" +
"\n【隐私】\n" +
"  截图、钉图、保存、复制都在本机完成，不联网。\n" +
"  只有你主动点 OCR / 翻译时，图片或文字才会发送到所选服务：\n" +
"  Tesseract / Windows OCR 在本机识别不发送；ocr.space / Google / MyMemory / AI\n" +
"  会收到相应图片或文字。介意的话可在设置里把 OCR 顺序只留 tesseract。\n" +
"\n【设置文件】\n" +
"  " + Config.ActivePath + "\n" +
"  所有设置也可直接改这个 ini 文件，保存后下次截图即生效。\n" +
"\n【常见问题】\n" +
"  热键没反应？可能被其他软件占用，右键托盘 → 设置，换一个组合键。\n" +
"  OCR 识别不准？尽量框紧文字区域；小字程序会自动放大再识别。\n" +
"  翻译失败？免费端点可能被限流，程序会自动切换到下一级；\n" +
"  全部失败时窗口会列出每级原因，可填 AI key 兜底。\n" +
"\nSnipRelay 是免费开源软件（MIT）。OCR 引擎 Tesseract 为 Apache-2.0 开源项目；设计参考 ShareX、Flameshot、PinShot 的功能组合。";
            }
        }
    }
}
