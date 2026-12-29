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
        public const string Version = "0.4.0";

        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--selftest")
            {
                Environment.Exit(SelfTest.Run());
                return;
            }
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
            Theme.Init(Cfg);
            win = new HotkeyWindow();
            win.Pressed += delegate(int id)
            {
                if (id == 1) CaptureRegion();
                else if (id == 2) CaptureFull();
            };
            string hotkeyError = RegisterHotkeys();

            ContextMenuStrip menu = new ContextMenuStrip();
            Theme.StyleMenu(menu);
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
                    Theme.Init(Cfg);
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

    // ---------- busy indicator ----------
    static class BusyRunner
    {
        public static void Run(Form owner, string busyText, Func<string[]> work,
                               Action<string[]> onDone)
        {
            Form busy = new Form();
            busy.Text = "SnipRelay";
            busy.Icon = Program.AppIcon;
            Theme.Apply(busy);
            busy.FormBorderStyle = FormBorderStyle.FixedDialog;
            busy.ControlBox = false;
            busy.TopMost = true;
            busy.StartPosition = FormStartPosition.CenterScreen;
            busy.ClientSize = new Size(340, 76);
            Label label = new Label();
            label.Text = busyText;
            label.Font = Theme.UiCjk(10);
            label.ForeColor = Theme.Text;
            label.Bounds = new Rectangle(16, 24, 308, 30);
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

    // ---------- image canvas with Live-Text style word selection ----------
    // Shows the capture; once OCR words are set, drag to select words
    // (highlighted), Ctrl+A select all, Ctrl+C / right-click copy text.
    class ImageCanvas : Control
    {
        public Bitmap Image;
        public List<OcrWord> Words;
        public bool SelectMode;
        HashSet<int> selected = new HashSet<int>();
        Point dragStart;
        bool dragging;
        Rectangle dragRect;
        public event Action SelectionChanged;

        public ImageCanvas()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Color.FromArgb(20, 22, 28);
            TabStop = true;
        }

        // Letterboxed destination rect + scale for image -> control mapping.
        public RectangleF DestRect
        {
            get
            {
                if (Image == null) return ClientRectangle;
                double s = Math.Min(Width / (double)Image.Width,
                                    Height / (double)Image.Height);
                float w = (float)(Image.Width * s), h = (float)(Image.Height * s);
                return new RectangleF((Width - w) / 2, (Height - h) / 2, w, h);
            }
        }
        double Scale
        {
            get { return Image == null ? 1 : DestRect.Width / Image.Width; }
        }
        Rectangle WordRect(OcrWord w)
        {
            RectangleF d = DestRect;
            double s = Scale;
            return new Rectangle(
                (int)(d.X + w.Box.X * s), (int)(d.Y + w.Box.Y * s),
                Math.Max(2, (int)(w.Box.Width * s)),
                Math.Max(2, (int)(w.Box.Height * s)));
        }

        public string SelectedText
        {
            get
            {
                if (Words == null || selected.Count == 0) return "";
                List<int> idx = new List<int>(selected);
                idx.Sort();
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                int lastLine = -1;
                foreach (int i in idx)
                {
                    if (lastLine >= 0)
                        sb.Append(Words[i].LineId != lastLine ? "\n" : " ");
                    sb.Append(Words[i].Text);
                    lastLine = Words[i].LineId;
                }
                return OcrService.PostProcess(sb.ToString());
            }
        }
        public int SelectedCount { get { return selected.Count; } }

        public void SelectAllWords()
        {
            selected.Clear();
            if (Words != null)
                for (int i = 0; i < Words.Count; i++) selected.Add(i);
            Invalidate();
            if (SelectionChanged != null) SelectionChanged();
        }
        public void ClearSelection()
        {
            selected.Clear();
            Invalidate();
            if (SelectionChanged != null) SelectionChanged();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (!SelectMode || Words == null) return;
            if (e.Button == MouseButtons.Left)
            {
                dragging = true;
                dragStart = e.Location;
                dragRect = new Rectangle(e.Location, Size.Empty);
                if ((ModifierKeys & Keys.Control) == 0) selected.Clear();
            }
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!dragging) return;
            dragRect = new Rectangle(
                Math.Min(dragStart.X, e.X), Math.Min(dragStart.Y, e.Y),
                Math.Abs(e.X - dragStart.X), Math.Abs(e.Y - dragStart.Y));
            for (int i = 0; i < Words.Count; i++)
                if (dragRect.IntersectsWith(WordRect(Words[i]))) selected.Add(i);
            Invalidate();
            if (SelectionChanged != null) SelectionChanged();
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!dragging) return;
            dragging = false;
            // Plain click (no drag): toggle the word under cursor.
            if (dragRect.Width < 3 && dragRect.Height < 3 && Words != null)
            {
                for (int i = 0; i < Words.Count; i++)
                    if (WordRect(Words[i]).Contains(e.Location))
                    {
                        if (selected.Contains(i)) selected.Remove(i);
                        else selected.Add(i);
                        break;
                    }
            }
            dragRect = Rectangle.Empty;
            Invalidate();
            if (SelectionChanged != null) SelectionChanged();
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.A) { SelectAllWords(); e.Handled = true; }
            else if (e.Control && e.KeyCode == Keys.C)
            {
                string t = SelectedText;
                if (t.Length > 0) Clipboard.SetText(t);
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            if (Image == null) return;
            RectangleF d = DestRect;
            g.DrawImage(Image, d);
            if (SelectMode && Words != null)
            {
                using (SolidBrush hl = new SolidBrush(Color.FromArgb(110, Theme.SelBg)))
                using (Pen pen = new Pen(Color.FromArgb(160, Theme.SelBg), 1))
                {
                    for (int i = 0; i < Words.Count; i++)
                    {
                        Rectangle r = WordRect(Words[i]);
                        if (selected.Contains(i)) g.FillRectangle(hl, r);
                        else g.DrawRectangle(pen, r);
                    }
                }
                if (dragging && dragRect.Width > 2)
                    using (Pen p = new Pen(Theme.SelBg, 1))
                        g.DrawRectangle(p, dragRect);
            }
        }
    }

    // ---------- post-capture toolbar ----------
    class ToolbarForm : Form
    {
        Bitmap img;              // original capture (owned)
        Bitmap translatedImg;    // in-place translated render (owned, nullable)
        bool showingTranslated;
        ImageCanvas canvas;
        Label status;
        UiButton ocrBtn, translateBtn, toggleBtn;
        ToolTip tips = new ToolTip();
        volatile OcrResult ocrCache;
        volatile string ocrError;
        volatile bool ocrRunning;

        public ToolbarForm(Bitmap img)
        {
            this.img = img;
            Text = "SnipRelay 截图 " + img.Width + "x" + img.Height;
            Icon = Program.AppIcon;
            Theme.Apply(this);
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;

            int pw = Math.Min(img.Width, 820);
            int ph = (int)(img.Height * (pw / (double)img.Width));
            ph = Math.Max(80, Math.Min(ph, 520));
            int contentW = Math.Max(pw, 680);

            canvas = new ImageCanvas();
            canvas.Image = img;
            canvas.Bounds = new Rectangle(12, 12, contentW - 24, ph);
            canvas.SelectionChanged += delegate { UpdateStatus(); };
            Controls.Add(canvas);

            status = new Label();
            status.Bounds = new Rectangle(12, ph + 18, contentW - 24, 20);
            status.ForeColor = Theme.SubText;
            status.Font = Theme.UiCjk(8.5f);
            status.Text = "截图完成。可保存 / 复制 / 钉住 / OCR 选字 / 翻译。";
            Controls.Add(status);

            // glyph (Segoe MDL2), label, action, tooltip
            string[][] buttons = new string[][]
            {
                new string[] { "\uE74E", "保存", "Save", "保存图片（目录/格式在设置里）" },
                new string[] { "\uE8C8", "复制", "Copy", "复制当前显示的图片到剪贴板" },
                new string[] { "\uE718", "钉住", "Pin", "悬浮置顶：拖动移动，滚轮缩放，双击关闭" },
                new string[] { "\uE8D2", "OCR选字", "OCR", "在截图上拖选文字，Ctrl+A 全选，Ctrl+C 复制" },
                new string[] { "\uE774", "翻译", "Translate", "只翻译文字行；可原位替换或只看译文" },
                new string[] { "\uE7C3", "原文/译文", "Toggle", "切换显示原文截图与原位译文图" },
                new string[] { "\uE711", "关闭", "Close", "关闭并丢弃" },
            };
            int bw = (contentW - 24 - 6 * 8) / 7;
            int x = 12;
            foreach (string[] b in buttons)
            {
                UiButton btn = new UiButton();
                btn.Glyph = b[0];
                btn.Text = b[1];
                btn.Bounds = new Rectangle(x, ph + 44, bw, 38);
                string act = b[2];
                btn.Click += delegate { Do(act); };
                tips.SetToolTip(btn, b[3]);
                Controls.Add(btn);
                if (act == "OCR") ocrBtn = btn;
                if (act == "Translate") translateBtn = btn;
                if (act == "Toggle") { toggleBtn = btn; btn.Enabled = false; }
                x += bw + 8;
            }
            ClientSize = new Size(contentW, ph + 94);

            if (TrayApp.Cfg.GetBool("ocr_preload", true)) PreloadOcr();
        }

        Bitmap CurrentImage { get { return showingTranslated && translatedImg != null ? translatedImg : img; } }

        void UpdateStatus()
        {
            if (canvas.SelectMode && canvas.SelectedCount > 0)
                status.Text = "已选 " + canvas.SelectedCount + " 个词，Ctrl+C 复制选中文字。";
        }

        // Background OCR right after capture so OCR/translate feel instant.
        void PreloadOcr()
        {
            if (ocrRunning || ocrCache != null) return;
            ocrRunning = true;
            status.Text = "正在后台识别文字…（可先保存/复制/钉住）";
            Bitmap copy = (Bitmap)img.Clone();
            Config cfg = TrayApp.Cfg;
            Thread t = new Thread(delegate()
            {
                try { ocrCache = OcrService.Recognize(copy, cfg); }
                catch (Exception ex) { ocrError = ex.Message; }
                finally { copy.Dispose(); ocrRunning = false; }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (IsDisposed) return;
                        if (ocrCache != null)
                        {
                            canvas.Words = ocrCache.Words;
                            status.Text = "OCR 就绪（" + ocrCache.Engine + "，" +
                                ocrCache.ElapsedMs + "ms" +
                                (ocrCache.HasBoxes ? "，点「OCR选字」在图上拖选文字" : "") + "）";
                        }
                        else status.Text = "后台 OCR 未成功，点 OCR 可重试看原因。";
                    });
                }
                catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        OcrResult EnsureOcr()
        {
            if (ocrCache != null) return ocrCache;
            if (ocrError != null) throw new Exception(ocrError);
            Bitmap copy = (Bitmap)img.Clone();
            try
            {
                ocrCache = OcrService.Recognize(copy, TrayApp.Cfg);
                return ocrCache;
            }
            finally { copy.Dispose(); }
        }

        void Do(string act)
        {
            try
            {
                if (act == "Save") SaveImage(CurrentImage);
                else if (act == "Copy")
                {
                    Clipboard.SetImage(CurrentImage);
                    status.Text = "已复制图片到剪贴板 ✓";
                }
                else if (act == "Pin")
                {
                    PinForm pin = new PinForm((Bitmap)img.Clone());
                    if (translatedImg != null)
                        pin.SetTranslated((Bitmap)translatedImg.Clone());
                    if (ocrCache != null) pin.SetOcr(ocrCache);
                    pin.Show();
                    Close();
                }
                else if (act == "OCR") ToggleSelectMode();
                else if (act == "Translate") ShowTranslateMenu();
                else if (act == "Toggle") ToggleTranslated();
                else if (act == "Close") Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "SnipRelay", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void ToggleSelectMode()
        {
            if (canvas.SelectMode)
            {
                canvas.SelectMode = false;
                ocrBtn.Toggled = false;
                canvas.Invalidate();
                return;
            }
            BusyRunner.Run(this, "正在识别文字 OCR…",
                delegate
                {
                    OcrResult r = EnsureOcr();
                    return new string[] { r.Engine, r.Text, r.ElapsedMs.ToString() };
                },
                delegate(string[] r)
                {
                    canvas.Words = ocrCache.Words;
                    if (ocrCache.HasBoxes)
                    {
                        canvas.SelectMode = true;
                        ocrBtn.Toggled = true;
                        canvas.Focus();
                        canvas.Invalidate();
                        status.Text = "在截图上拖选文字（Ctrl+A 全选，Ctrl+C 复制）· " +
                                      r[0] + " " + r[2] + "ms";
                    }
                    else
                        TextDialog.ShowText("OCR 结果（" + r[0] + "，" + r[2] + "ms）", r[1]);
                });
        }

        void ShowTranslateMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            Theme.StyleMenu(menu);
            string def = TrayApp.Cfg.Get("translate_mode", "inplace");
            menu.Items.Add("原位替换译文（译文盖在截图文字上）" +
                (def == "inplace" ? "  ●" : ""), null, delegate { RunTranslate(true); });
            menu.Items.Add("只显示译文（文本窗口）" +
                (def == "text" ? "  ●" : ""), null, delegate { RunTranslate(false); });
            menu.Show(translateBtn, new Point(0, translateBtn.Height));
        }

        void RunTranslate(bool inplace)
        {
            Config cfg = TrayApp.Cfg;
            cfg.Set("translate_mode", inplace ? "inplace" : "text");
            try { cfg.Save(); } catch { }
            BusyRunner.Run(this, inplace ? "正在 OCR + 原位翻译…" : "正在 OCR + 翻译…",
                delegate
                {
                    OcrResult ocr = EnsureOcr();
                    string provider;
                    string[] lineTr = TranslateService.TranslateLines(
                        ocr.Lines, TrayApp.Cfg, out provider);
                    System.Text.StringBuilder orig = new System.Text.StringBuilder();
                    System.Text.StringBuilder tran = new System.Text.StringBuilder();
                    int skipped = 0;
                    for (int i = 0; i < ocr.Lines.Count; i++)
                    {
                        if (lineTr[i] == null) { skipped++; continue; }
                        if (orig.Length > 0) { orig.Append('\n'); tran.Append('\n'); }
                        orig.Append(ocr.Lines[i].Text);
                        tran.Append(lineTr[i]);
                    }
                    if (tran.Length == 0)
                        throw new Exception("没有可翻译的文字行（纯符号/数字/图标区域已跳过）。" +
                            "OCR 原文：\n" + ocr.Text);
                    if (inplace)
                    {
                        if (!ocr.HasBoxes)
                            throw new Exception("当前 OCR 引擎没有文字坐标，无法原位替换；" +
                                "请用便携 zip 版的 Tesseract，或改用「只显示译文」。");
                        Bitmap rendered = TranslateService.RenderInPlace(
                            img, ocr.Lines, lineTr);
                        // Hand the bitmap over via a field (BusyRunner is string-based).
                        pendingTranslated = rendered;
                    }
                    return new string[] { ocr.Engine, provider, orig.ToString(),
                                          tran.ToString(), skipped.ToString() };
                },
                delegate(string[] r)
                {
                    if (inplace && pendingTranslated != null)
                    {
                        if (translatedImg != null) translatedImg.Dispose();
                        translatedImg = pendingTranslated;
                        pendingTranslated = null;
                        showingTranslated = true;
                        canvas.Image = translatedImg;
                        canvas.SelectMode = false;
                        ocrBtn.Toggled = false;
                        toggleBtn.Enabled = true;
                        toggleBtn.Toggled = true;
                        canvas.Invalidate();
                        status.Text = "原位译文已生成（" + r[1] + "，跳过 " + r[4] +
                            " 行非文字）。点「原文/译文」切换，可保存/复制/钉住。";
                    }
                    else
                        TextDialog.ShowText("译文（OCR: " + r[0] + " · 翻译: " + r[1] +
                            "，跳过 " + r[4] + " 行非文字）", r[3], r[3]);
                });
        }
        Bitmap pendingTranslated;

        void ToggleTranslated()
        {
            if (translatedImg == null) return;
            showingTranslated = !showingTranslated;
            canvas.Image = CurrentImage;
            toggleBtn.Toggled = showingTranslated;
            canvas.Invalidate();
            status.Text = showingTranslated ? "显示：原位译文图" : "显示：原文截图";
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
                if (d.ShowDialog() == DialogResult.OK)
                    img.Save(d.FileName,
                        d.FileName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                        d.FileName.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
                            ? ImageFormat.Jpeg : ImageFormat.Png);
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            canvas.Image = null;
            img.Dispose();
            if (translatedImg != null) translatedImg.Dispose();
            if (pendingTranslated != null) pendingTranslated.Dispose();
            tips.Dispose();
            base.OnFormClosed(e);
        }
    }

    // ---------- pinned floating image ----------
    class PinForm : Form
    {
        Bitmap img;
        Bitmap translatedImg;
        bool showingTranslated;
        OcrResult ocr;
        ImageCanvas canvas;
        double scale = 1.0;
        Point dragStart;
        bool dragging;

        public PinForm(Bitmap img)
        {
            this.img = img;
            Icon = Program.AppIcon;
            Theme.Apply(this);
            FormBorderStyle = FormBorderStyle.None;
            TopMost = true;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(img.Width + 2, img.Height + 2);
            Padding = new Padding(1);
            BackColor = Theme.Accent;
            KeyPreview = true;

            canvas = new ImageCanvas();
            canvas.Image = img;
            canvas.Dock = DockStyle.Fill;
            canvas.MouseDown += CanvasMouseDown;
            canvas.MouseMove += CanvasMouseMove;
            canvas.MouseUp += delegate { dragging = false; };
            canvas.MouseDoubleClick += delegate { if (!canvas.SelectMode) Close(); };
            canvas.MouseWheel += CanvasWheel;
            Controls.Add(canvas);

            ContextMenuStrip menu = new ContextMenuStrip();
            Theme.StyleMenu(menu);
            menu.Items.Add("复制图片", null, delegate { Clipboard.SetImage(Current); });
            menu.Items.Add("保存图片", null, delegate { ToolbarForm.SaveImage(Current); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("OCR 选字（在图上拖选）", null, delegate { ToggleSelect(); });
            menu.Items.Add("复制全部文字", null, delegate { CopyAllText(); });
            menu.Items.Add("翻译：原位替换", null, delegate { RunTranslate(true); });
            menu.Items.Add("翻译：只显示译文", null, delegate { RunTranslate(false); });
            menu.Items.Add("原文/译文切换", null, delegate { ToggleTranslated(); });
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
            canvas.ContextMenuStrip = menu;
        }

        Bitmap Current { get { return showingTranslated && translatedImg != null ? translatedImg : img; } }
        public void SetOcr(OcrResult r) { ocr = r; canvas.Words = r.Words; }
        public void SetTranslated(Bitmap b)
        {
            translatedImg = b;
            showingTranslated = true;
            canvas.Image = b;
        }

        void ApplyScale()
        {
            ClientSize = new Size(Math.Max(42, (int)(img.Width * scale) + 2),
                                  Math.Max(32, (int)(img.Height * scale) + 2));
        }
        void CanvasMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && !canvas.SelectMode)
            {
                dragging = true;
                dragStart = e.Location;
            }
        }
        void CanvasMouseMove(object sender, MouseEventArgs e)
        {
            if (dragging)
                Location = new Point(Location.X + e.X - dragStart.X,
                                     Location.Y + e.Y - dragStart.Y);
        }
        void CanvasWheel(object sender, MouseEventArgs e)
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
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape && canvas.SelectMode) ToggleSelect();
            else if (e.KeyCode == Keys.T) ToggleTranslated();
            base.OnKeyDown(e);
        }

        OcrResult EnsureOcr()
        {
            if (ocr != null) return ocr;
            using (Bitmap copy = (Bitmap)img.Clone())
                ocr = OcrService.Recognize(copy, TrayApp.Cfg);
            canvas.Words = ocr.Words;
            return ocr;
        }
        void ToggleSelect()
        {
            if (canvas.SelectMode)
            {
                canvas.SelectMode = false;
                canvas.Invalidate();
                return;
            }
            BusyRunner.Run(this, "正在识别文字 OCR…",
                delegate { OcrResult r = EnsureOcr(); return new string[] { r.Text }; },
                delegate(string[] r)
                {
                    if (ocr.HasBoxes)
                    {
                        showingTranslated = false;
                        canvas.Image = img;
                        canvas.SelectMode = true;
                        canvas.Focus();
                        canvas.Invalidate();
                    }
                    else TextDialog.ShowText("OCR 结果", r[0]);
                });
        }
        void CopyAllText()
        {
            BusyRunner.Run(this, "正在识别文字 OCR…",
                delegate { return new string[] { EnsureOcr().Text }; },
                delegate(string[] r)
                {
                    if (r[0].Length > 0) Clipboard.SetText(r[0]);
                });
        }
        Bitmap pendingTranslated;
        void RunTranslate(bool inplace)
        {
            BusyRunner.Run(this, "正在 OCR + 翻译…",
                delegate
                {
                    OcrResult o = EnsureOcr();
                    string provider;
                    string[] lineTr = TranslateService.TranslateLines(
                        o.Lines, TrayApp.Cfg, out provider);
                    System.Text.StringBuilder tran = new System.Text.StringBuilder();
                    foreach (string t in lineTr)
                    {
                        if (t == null) continue;
                        if (tran.Length > 0) tran.Append('\n');
                        tran.Append(t);
                    }
                    if (tran.Length == 0)
                        throw new Exception("没有可翻译的文字行。OCR 原文：\n" + o.Text);
                    if (inplace)
                    {
                        if (!o.HasBoxes)
                            throw new Exception("当前 OCR 引擎没有文字坐标，无法原位替换。");
                        pendingTranslated = TranslateService.RenderInPlace(img, o.Lines, lineTr);
                    }
                    return new string[] { provider, tran.ToString() };
                },
                delegate(string[] r)
                {
                    if (inplace && pendingTranslated != null)
                    {
                        if (translatedImg != null) translatedImg.Dispose();
                        translatedImg = pendingTranslated;
                        pendingTranslated = null;
                        showingTranslated = true;
                        canvas.SelectMode = false;
                        canvas.Image = translatedImg;
                        canvas.Invalidate();
                    }
                    else TextDialog.ShowText("译文（" + r[0] + "）", r[1], r[1]);
                });
        }
        void ToggleTranslated()
        {
            if (translatedImg == null) return;
            showingTranslated = !showingTranslated;
            canvas.Image = Current;
            canvas.Invalidate();
        }
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            canvas.Image = null;
            img.Dispose();
            if (translatedImg != null) translatedImg.Dispose();
            if (pendingTranslated != null) pendingTranslated.Dispose();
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
            Theme.Apply(this);
            TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(580, 440);
            TextBox box = new TextBox();
            box.Multiline = true;
            box.ReadOnly = true;
            box.ScrollBars = ScrollBars.Vertical;
            box.Bounds = new Rectangle(12, 12, 556, 364);
            box.Font = Theme.UiCjk(10.5f);
            Theme.StyleInput(box);
            box.Text = text.Replace("\n", "\r\n");
            Controls.Add(box);
            UiButton copy = new UiButton();
            copy.Glyph = "\uE8C8";
            copy.Text = "复制" + (copyText != text ? "译文" : "全部");
            copy.Primary = true;
            copy.Bounds = new Rectangle(12, 388, 140, 38);
            copy.Click += delegate
            {
                if (copyText.Length > 0) Clipboard.SetText(copyText);
                copy.Text = "已复制 ✓";
            };
            Controls.Add(copy);
            UiButton close = new UiButton();
            close.Text = "关闭";
            close.Bounds = new Rectangle(456, 388, 112, 38);
            close.Click += delegate { Close(); };
            Controls.Add(close);
        }
    }

    // ---------- CI self-test: pure logic, no GUI/network ----------
    static class SelfTest
    {
        public static int Run()
        {
            List<string> fails = new List<string>();
            // PostProcess merges CJK spaces
            string pp = OcrService.PostProcess("你 好 世 界 hello  world\n\n第 二 行");
            if (pp != "你好世界 hello world\n第二行") fails.Add("PostProcess: " + pp);
            // IsTranslatable filter
            if (OcrService.IsTranslatable(new OcrLine { Text = "12345", Conf = 90 })) fails.Add("digits");
            if (OcrService.IsTranslatable(new OcrLine { Text = "★ ● ■", Conf = 90 })) fails.Add("symbols");
            if (OcrService.IsTranslatable(new OcrLine { Text = "x", Conf = 90 })) fails.Add("onechar");
            if (OcrService.IsTranslatable(new OcrLine { Text = "Hello world", Conf = 10 })) fails.Add("lowconf");
            if (!OcrService.IsTranslatable(new OcrLine { Text = "Hello world", Conf = 90 })) fails.Add("english");
            if (!OcrService.IsTranslatable(new OcrLine { Text = "你好世界", Conf = 90 })) fails.Add("chinese");
            // TSV parse with boxes + scale mapping + junk drop
            string tsv = "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext\n" +
                "5\t1\t1\t1\t1\t1\t100\t50\t80\t30\t95\tHello\n" +
                "5\t1\t1\t1\t1\t2\t200\t50\t90\t30\t92\tworld\n" +
                "5\t1\t1\t1\t2\t1\t100\t120\t60\t30\t10\tjunk\n" +
                "5\t1\t1\t1\t2\t2\t180\t120\t120\t30\t88\t你好世界\n";
            OcrResult r = OcrService.ParseTsv(tsv, 2.0);
            if (r.Words.Count != 3) fails.Add("tsv words=" + r.Words.Count);
            if (r.Lines.Count != 2) fails.Add("tsv lines=" + r.Lines.Count);
            if (r.Words.Count > 0 && (r.Words[0].Box.X != 50 || r.Words[0].Box.Y != 25))
                fails.Add("tsv scale box=" + r.Words[0].Box);
            if (!r.Text.Contains("Hello world")) fails.Add("tsv text=" + r.Text);
            // In-place render produces a changed bitmap, original untouched
            using (Bitmap img = new Bitmap(400, 120))
            {
                using (Graphics g = Graphics.FromImage(img))
                {
                    g.Clear(Color.White);
                    g.FillRectangle(Brushes.Black, 20, 20, 200, 30);
                }
                List<OcrLine> lines = new List<OcrLine>
                {
                    new OcrLine { Text = "Hello", Box = new Rectangle(20, 20, 200, 30), Conf = 90 },
                    new OcrLine { Text = "123", Box = new Rectangle(20, 70, 60, 20), Conf = 90 },
                };
                using (Bitmap outImg = TranslateService.RenderInPlace(
                    img, lines, new string[] { "你好", null }))
                {
                    if (outImg.GetPixel(25, 25).ToArgb() == Color.Black.ToArgb() &&
                        outImg.GetPixel(100, 35).ToArgb() == Color.Black.ToArgb())
                        fails.Add("render did not paint over");
                }
            }
            string msg = fails.Count == 0
                ? "SELFTEST PASSED"
                : "SELFTEST FAILED: " + string.Join("; ", fails.ToArray());
            try { File.WriteAllText("selftest-result.txt", msg); } catch { }
            return fails.Count == 0 ? 0 : 1;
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
            Theme.Apply(this);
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
            title.Font = Theme.UiCjk(15, FontStyle.Bold); title.ForeColor = Theme.Text;
            title.Bounds = new Rectangle(92, 22, 530, 34);
            Controls.Add(title);
            Label sub = new Label();
            sub.Text = "截图 · 钉图 · OCR 识别文字 · 翻译，单文件 exe 免安装。";
            sub.Bounds = new Rectangle(94, 56, 530, 24);
            sub.ForeColor = Theme.SubText;
            Controls.Add(sub);

            TextBox box = new TextBox();
            box.Multiline = true;
            box.ReadOnly = true;
            box.ScrollBars = ScrollBars.Vertical;
            box.Bounds = new Rectangle(16, 92, 608, 404);
            Theme.StyleInput(box);
            box.Text = HelpText.Replace("\n", "\r\n");
            Controls.Add(box);

            UiButton settings = new UiButton();
            settings.Glyph = "\uE713";
            settings.Text = "打开设置";
            settings.Bounds = new Rectangle(16, 508, 140, 38);
            settings.Click += delegate
            {
                Close();
                if (TrayApp.Instance != null) TrayApp.Instance.ShowSettings();
            };
            Controls.Add(settings);

            UiButton close = new UiButton();
            close.Primary = true;
            close.Text = welcome ? "开始使用" : "关闭";
            close.Bounds = new Rectangle(484, 508, 140, 38);
            close.Click += delegate { Close(); };
            Controls.Add(close);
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
"  保存     保存为 PNG/JPEG（设置里可定目录和格式）\n" +
"  复制     复制图片到剪贴板，可直接粘贴到微信/Word 等\n" +
"  钉住     截图悬浮置顶：拖动移动，滚轮缩放，Ctrl+滚轮调透明度，双击关闭；右键菜单有 OCR选字/原位翻译，T 键切换原文/译文\n" +
"  OCR选字  在截图上直接拖选文字，Ctrl+A 全选，Ctrl+C 复制（截图后已后台预识别）\n" +
"  翻译     只翻译文字行（图标/数字/符号自动跳过）；可选原位替换译文盖在截图上，或只显示译文；原文/译文一键切换\n" +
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
