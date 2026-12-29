using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SnipRelay
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            bool created;
            using (Mutex m = new Mutex(true, "SnipRelaySingleInstance", out created))
            {
                if (!created) { MessageBox.Show("SnipRelay is already running in the tray.", "SnipRelay"); return; }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                Application.Run(new TrayApp());
            }
        }
    }

    // ---------- config ----------
    class Config
    {
        public Dictionary<string, string> V = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public static string IniPath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sniprelay.ini"); } }
        public static Config Load()
        {
            Config c = new Config();
            try
            {
                if (File.Exists(IniPath))
                    foreach (string raw in File.ReadAllLines(IniPath, Encoding.UTF8))
                    {
                        string line = raw.Trim();
                        if (line.Length == 0 || line[0] == '#' || line[0] == ';' || line[0] == '[') continue;
                        int i = line.IndexOf('=');
                        if (i > 0) c.V[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                    }
            }
            catch { }
            return c;
        }
        public string Get(string k, string d) { string v; return V.TryGetValue(k, out v) && v.Length > 0 ? v : d; }
    }

    // ---------- tray + hotkeys ----------
    class TrayApp : ApplicationContext
    {
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
        const uint MOD_CONTROL = 0x2, MOD_SHIFT = 0x4;
        NotifyIcon tray;
        HotkeyWindow win;
        public static Config Cfg = Config.Load();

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
            win = new HotkeyWindow();
            win.Pressed += delegate(int id) { if (id == 1) CaptureRegion(); else if (id == 2) CaptureFull(); };
            RegisterHotKey(win.Handle, 1, MOD_CONTROL | MOD_SHIFT, (uint)Keys.A);
            RegisterHotKey(win.Handle, 2, MOD_CONTROL | MOD_SHIFT, (uint)Keys.F);

            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("Region capture  Ctrl+Shift+A", null, delegate { CaptureRegion(); });
            menu.Items.Add("Full screen  Ctrl+Shift+F", null, delegate { CaptureFull(); });
            menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem auto = new ToolStripMenuItem("Start with Windows");
            auto.Checked = IsAutoStart();
            auto.Click += delegate { SetAutoStart(!auto.Checked); auto.Checked = IsAutoStart(); };
            menu.Items.Add(auto);
            menu.Items.Add("Open config folder", null, delegate
            {
                try { System.Diagnostics.Process.Start(AppDomain.CurrentDomain.BaseDirectory); } catch { }
            });
            menu.Items.Add("Exit", null, delegate { ExitApp(); });

            tray = new NotifyIcon();
            tray.Icon = MakeIcon();
            tray.Text = "SnipRelay — Ctrl+Shift+A capture";
            tray.ContextMenuStrip = menu;
            tray.Visible = true;
            tray.DoubleClick += delegate { CaptureRegion(); };
            tray.ShowBalloonTip(2500, "SnipRelay", "Ctrl+Shift+A region capture, Ctrl+Shift+F full screen.", ToolTipIcon.Info);
        }

        static Icon MakeIcon()
        {
            using (Bitmap b = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(b))
            {
                g.Clear(Color.FromArgb(24, 24, 32));
                using (Pen p = new Pen(Color.FromArgb(80, 220, 160), 3))
                {
                    g.DrawRectangle(p, 5, 5, 22, 22);
                    g.DrawLine(p, 16, 2, 16, 10); g.DrawLine(p, 16, 22, 16, 30);
                    g.DrawLine(p, 2, 16, 10, 16); g.DrawLine(p, 22, 16, 30, 16);
                }
                return Icon.FromHandle(b.GetHicon());
            }
        }

        bool IsAutoStart()
        {
            try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                return k != null && k.GetValue("SnipRelay") != null; }
            catch { return false; }
        }
        void SetAutoStart(bool on)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                {
                    if (on) k.SetValue("SnipRelay", "\"" + Application.ExecutablePath + "\"");
                    else k.DeleteValue("SnipRelay", false);
                }
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "SnipRelay"); }
        }

        void ExitApp()
        {
            UnregisterHotKey(win.Handle, 1); UnregisterHotKey(win.Handle, 2);
            tray.Visible = false; tray.Dispose();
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
            Bitmap shot = GrabScreen();
            ShowToolbar(shot);
        }

        void CaptureRegion()
        {
            Cfg = Config.Load();
            Bitmap frozen = GrabScreen();
            using (OverlayForm ov = new OverlayForm(frozen))
            {
                if (ov.ShowDialog() == DialogResult.OK && ov.Selection.Width > 2 && ov.Selection.Height > 2)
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
            Rectangle vs = SystemInformation.VirtualScreen;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = vs;
            TopMost = true;
            DoubleBuffered = true;
            Cursor = Cursors.Cross;
            KeyPreview = true;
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
                    using (Pen p = new Pen(Color.FromArgb(80, 220, 160), 2))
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
                using (Font f = new Font("Segoe UI", 12))
                using (SolidBrush fg = new SolidBrush(Color.White))
                    g.DrawString("Drag to select region   ·   Esc / right-click to cancel", f, fg, 16, 14);
            }
        }
    }

    // ---------- post-capture toolbar ----------
    class ToolbarForm : Form
    {
        Bitmap img;
        PictureBox preview;
        public ToolbarForm(Bitmap img)
        {
            this.img = img;
            Text = "SnipRelay";
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            int pw = Math.Min(img.Width, 720);
            int ph = (int)(img.Height * (pw / (double)img.Width));
            ph = Math.Max(60, Math.Min(ph, 480));
            ClientSize = new Size(pw + 16, ph + 52);
            preview = new PictureBox();
            preview.Bounds = new Rectangle(8, 8, pw, ph);
            preview.SizeMode = PictureBoxSizeMode.Zoom;
            preview.Image = img;
            Controls.Add(preview);

            string[] labels = { "Save", "Copy", "Pin", "OCR", "Translate", "Close" };
            int x = 8;
            foreach (string label in labels)
            {
                Button b = new Button();
                b.Text = label;
                b.Bounds = new Rectangle(x, ph + 14, 92, 30);
                string act = label;
                b.Click += delegate { Do(act); };
                Controls.Add(b);
                x += 98;
            }
            ClientSize = new Size(Math.Max(pw + 16, x + 4), ph + 52);
        }
        void Do(string act)
        {
            try
            {
                if (act == "Save")
                {
                    using (SaveFileDialog d = new SaveFileDialog())
                    {
                        d.Filter = "PNG image|*.png|JPEG image|*.jpg";
                        d.FileName = "snip-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png";
                        if (d.ShowDialog() == DialogResult.OK)
                            img.Save(d.FileName, d.FileName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                                ? ImageFormat.Jpeg : ImageFormat.Png);
                    }
                }
                else if (act == "Copy") { Clipboard.SetImage(img); }
                else if (act == "Pin")
                {
                    PinForm pin = new PinForm((Bitmap)img.Clone());
                    pin.Show();
                    Close();
                }
                else if (act == "OCR")
                {
                    string text = OcrService.Recognize(img, TrayApp.Cfg);
                    TextDialog.ShowText("OCR result", text);
                }
                else if (act == "Translate")
                {
                    string text = OcrService.Recognize(img, TrayApp.Cfg);
                    string translated = TranslateService.Translate(text, TrayApp.Cfg);
                    TextDialog.ShowText("Translation", "Original:\n" + text + "\n\nTranslated:\n" + translated);
                }
                else if (act == "Close") Close();
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "SnipRelay"); }
        }
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            preview.Image = null;
            img.Dispose();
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
            FormBorderStyle = FormBorderStyle.None;
            TopMost = true;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(img.Width, img.Height);
            DoubleBuffered = true;
            Cursor = Cursors.SizeAll;
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("Copy image", null, delegate { Clipboard.SetImage(img); });
            menu.Items.Add("Save PNG...", null, delegate
            {
                using (SaveFileDialog d = new SaveFileDialog())
                {
                    d.Filter = "PNG image|*.png";
                    d.FileName = "pin-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png";
                    if (d.ShowDialog() == DialogResult.OK) img.Save(d.FileName, ImageFormat.Png);
                }
            });
            menu.Items.Add("OCR", null, delegate
            {
                try { TextDialog.ShowText("OCR result", OcrService.Recognize(img, TrayApp.Cfg)); }
                catch (Exception ex) { MessageBox.Show(ex.Message, "SnipRelay"); }
            });
            menu.Items.Add("Translate", null, delegate
            {
                try
                {
                    string t = OcrService.Recognize(img, TrayApp.Cfg);
                    TextDialog.ShowText("Translation", "Original:\n" + t + "\n\nTranslated:\n" +
                        TranslateService.Translate(t, TrayApp.Cfg));
                }
                catch (Exception ex) { MessageBox.Show(ex.Message, "SnipRelay"); }
            });
            menu.Items.Add(new ToolStripSeparator());
            foreach (int pct in new int[] { 100, 80, 60, 40 })
            {
                int p = pct;
                menu.Items.Add("Opacity " + p + "%", null, delegate { Opacity = p / 100.0; });
            }
            menu.Items.Add("Reset size", null, delegate { scale = 1.0; ApplyScale(); });
            menu.Items.Add("Close pin", null, delegate { Close(); });
            ContextMenuStrip = menu;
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
                Location = new Point(Location.X + e.X - dragStart.X, Location.Y + e.Y - dragStart.Y);
        }
        protected override void OnMouseUp(MouseEventArgs e) { dragging = false; }
        protected override void OnMouseDoubleClick(MouseEventArgs e) { Close(); }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            scale *= e.Delta > 0 ? 1.1 : 0.9;
            if (scale < 0.1) scale = 0.1;
            if (scale > 4) scale = 4;
            ApplyScale();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.DrawImage(img, ClientRectangle);
            using (Pen p = new Pen(Color.FromArgb(80, 220, 160), 1))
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
        public static void ShowText(string title, string text)
        {
            using (TextDialog d = new TextDialog(title, text)) d.ShowDialog();
        }
        TextDialog(string title, string text)
        {
            Text = title;
            TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(560, 420);
            TextBox box = new TextBox();
            box.Multiline = true;
            box.ReadOnly = true;
            box.ScrollBars = ScrollBars.Vertical;
            box.Bounds = new Rectangle(8, 8, 544, 360);
            box.Text = text;
            Controls.Add(box);
            Button copy = new Button();
            copy.Text = "Copy all";
            copy.Bounds = new Rectangle(8, 376, 100, 32);
            copy.Click += delegate { Clipboard.SetText(text); };
            Controls.Add(copy);
            Button close = new Button();
            close.Text = "Close";
            close.Bounds = new Rectangle(452, 376, 100, 32);
            close.Click += delegate { Close(); };
            Controls.Add(close);
        }
    }

    // ---------- HTTP helper ----------
    static class Http
    {
        public static string Get(string url)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "SnipRelay/0.1";
            req.Timeout = 30000;
            using (WebResponse resp = req.GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return sr.ReadToEnd();
        }
        public static string PostJson(string url, string json, string apiKey)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.ContentType = "application/json";
            req.UserAgent = "SnipRelay/0.1";
            req.Timeout = 60000;
            if (!string.IsNullOrEmpty(apiKey))
                req.Headers[HttpRequestHeader.Authorization] = "Bearer " + apiKey;
            byte[] body = Encoding.UTF8.GetBytes(json);
            req.ContentLength = body.Length;
            using (Stream s = req.GetRequestStream()) s.Write(body, 0, body.Length);
            try
            {
                using (WebResponse resp = req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch (WebException ex)
            {
                if (ex.Response != null)
                    using (StreamReader sr = new StreamReader(ex.Response.GetResponseStream(), Encoding.UTF8))
                        throw new Exception("HTTP error: " + sr.ReadToEnd());
                throw;
            }
        }
        public static object Json(string s)
        {
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(s);
        }
        public static string JsonString(object o)
        {
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(o);
        }
        public static Dictionary<string, object> Obj(object o)
        {
            return o as Dictionary<string, object>;
        }
    }

    // ---------- OCR: Windows built-in (WinRT, dynamic) or AI vision ----------
    static class OcrService
    {
        public static string Recognize(Bitmap img, Config cfg)
        {
            string mode = cfg.Get("ocr_mode", "auto").ToLowerInvariant();
            if (mode == "ai") return AiOcr(img, cfg);
            string err = null;
            try
            {
                string t = WinRtOcr(img);
                if (!string.IsNullOrWhiteSpace(t)) return t.Trim();
                err = "Windows OCR returned no text.";
            }
            catch (Exception ex) { err = ex.Message; }
            if (!string.IsNullOrEmpty(cfg.Get("ai_api_key", "")))
                return AiOcr(img, cfg);
            throw new Exception("OCR unavailable: " + err +
                "\n\nTip: Windows OCR needs the OCR language pack (Settings > Time & language > Language), " +
                "or set ai_api_key in sniprelay.ini for AI vision OCR.");
        }

        // Dynamic WinRT call so no Windows.winmd reference is needed at compile time.
        static string WinRtOcr(Bitmap img)
        {
            Type engineType = Type.GetType("Windows.Media.Ocr.OcrEngine, Windows, ContentType=WindowsRuntime");
            if (engineType == null) throw new Exception("Windows.Media.Ocr not found (Windows 10+ required).");
            MethodInfo tryCreate = engineType.GetMethod("TryCreateFromUserProfileLanguages",
                BindingFlags.Public | BindingFlags.Static);
            object engine = tryCreate.Invoke(null, null);
            if (engine == null) throw new Exception("No OCR language available for your profile languages.");

            // Bitmap -> PNG bytes -> InMemoryRandomAccessStream -> BitmapDecoder -> SoftwareBitmap
            byte[] png;
            using (MemoryStream ms = new MemoryStream())
            {
                img.Save(ms, ImageFormat.Png);
                png = ms.ToArray();
            }
            Type streamType = Type.GetType("Windows.Storage.Streams.InMemoryRandomAccessStream, Windows, ContentType=WindowsRuntime");
            object stream = Activator.CreateInstance(streamType);
            Type writerType = Type.GetType("Windows.Storage.Streams.DataWriter, Windows, ContentType=WindowsRuntime");
            object writer = Activator.CreateInstance(writerType, stream);
            writerType.GetMethod("WriteBytes").Invoke(writer, new object[] { png });
            Await(writerType.GetMethod("StoreAsync").Invoke(writer, null));
            writerType.GetMethod("DetachStream").Invoke(writer, null);
            streamType.GetProperty("Position").SetValue(stream, (ulong)0, null);

            Type decoderType = Type.GetType("Windows.Graphics.Imaging.BitmapDecoder, Windows, ContentType=WindowsRuntime");
            object decoder = Await(decoderType.GetMethod("CreateAsync", new Type[] {
                Type.GetType("Windows.Storage.Streams.IRandomAccessStream, Windows, ContentType=WindowsRuntime") })
                .Invoke(null, new object[] { stream }));
            object softwareBitmap = Await(decoderType.GetMethod("GetSoftwareBitmapAsync").Invoke(decoder, null));

            object result = Await(engineType.GetMethod("RecognizeAsync").Invoke(engine, new object[] { softwareBitmap }));
            object text = result.GetType().GetProperty("Text").GetValue(result, null);
            return text == null ? "" : text.ToString();
        }

        // IAsyncOperation<T> -> Task<T> via System.Runtime.WindowsRuntime, reflected.
        static object Await(object asyncOp)
        {
            Assembly asm = Assembly.Load("System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089");
            Type ext = asm.GetType("System.WindowsRuntimeSystemExtensions");
            foreach (MethodInfo mi in ext.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (mi.Name == "AsTask" && mi.IsGenericMethodDefinition)
                {
                    Type resultType = asyncOp.GetType().GetInterfaces()[0].GetGenericArguments()[0];
                    object task = mi.MakeGenericMethod(resultType).Invoke(null, new object[] { asyncOp });
                    Type taskType = task.GetType();
                    taskType.GetMethod("Wait", new Type[] { typeof(int) }).Invoke(task, new object[] { 30000 });
                    return taskType.GetProperty("Result").GetValue(task, null);
                }
            }
            throw new Exception("AsTask extension not found.");
        }

        static string AiOcr(Bitmap img, Config cfg)
        {
            string baseUrl = cfg.Get("ai_base_url", "https://api.openai.com/v1").TrimEnd('/');
            string model = cfg.Get("ai_model", "gpt-4o-mini");
            string key = cfg.Get("ai_api_key", "");
            if (key.Length == 0) throw new Exception("ai_api_key is empty in sniprelay.ini.");
            string b64;
            using (MemoryStream ms = new MemoryStream())
            {
                img.Save(ms, ImageFormat.Png);
                b64 = Convert.ToBase64String(ms.ToArray());
            }
            var payload = new Dictionary<string, object>
            {
                { "model", model },
                { "messages", new object[] {
                    new Dictionary<string, object> {
                        { "role", "user" },
                        { "content", new object[] {
                            new Dictionary<string, object> { { "type", "text" },
                                { "text", "Extract all text from this image exactly as written. Output only the text." } },
                            new Dictionary<string, object> { { "type", "image_url" },
                                { "image_url", new Dictionary<string, object> {
                                    { "url", "data:image/png;base64," + b64 } } } }
                        } }
                    }
                } }
            };
            string resp = Http.PostJson(baseUrl + "/chat/completions", Http.JsonString(payload), key);
            return ExtractChatText(resp);
        }

        public static string ExtractChatText(string resp)
        {
            Dictionary<string, object> root = Http.Obj(Http.Json(resp));
            object[] choices = (object[])root["choices"];
            Dictionary<string, object> msg = Http.Obj(Http.Obj(choices[0])["message"]);
            return msg["content"].ToString().Trim();
        }
    }

    // ---------- translation ----------
    static class TranslateService
    {
        static bool IsMostlyChinese(string s)
        {
            int zh = 0, total = 0;
            foreach (char ch in s)
            {
                if (char.IsLetter(ch)) total++;
                if (ch >= 0x4E00 && ch <= 0x9FFF) zh++;
            }
            return total > 0 && zh * 2 > total;
        }

        public static string Translate(string text, Config cfg)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            bool zh = IsMostlyChinese(text);
            string src = zh ? "zh" : "en";
            string dst = zh ? "en" : "zh";
            string provider = cfg.Get("translate_provider", "mymemory").ToLowerInvariant();
            if (provider == "ai") return AiTranslate(text, src, dst, cfg);
            if (provider == "libre") return Libre(text, src, dst, cfg);
            return MyMemory(text, src, dst, cfg);
        }

        // Free, no key. Anonymous limit ~5000 chars/day per IP (more with a valid email param).
        static string MyMemory(string text, string src, string dst, Config cfg)
        {
            string langpair = src + "|" + dst;
            if (src == "zh") langpair = "zh-CN|en";
            if (dst == "zh") langpair = "en|zh-CN";
            string url = "https://api.mymemory.translated.net/get?q=" + Uri.EscapeDataString(text) +
                         "&langpair=" + Uri.EscapeDataString(langpair);
            string email = cfg.Get("mymemory_email", "");
            if (email.Length > 0) url += "&de=" + Uri.EscapeDataString(email);
            Dictionary<string, object> root = Http.Obj(Http.Json(Http.Get(url)));
            Dictionary<string, object> data = Http.Obj(root["responseData"]);
            return data["translatedText"].ToString();
        }

        static string Libre(string text, string src, string dst, Config cfg)
        {
            string baseUrl = cfg.Get("libre_base_url", "https://libretranslate.com").TrimEnd('/');
            var payload = new Dictionary<string, object>
            {
                { "q", text }, { "source", src }, { "target", dst }, { "format", "text" }
            };
            string key = cfg.Get("libre_api_key", "");
            if (key.Length > 0) payload["api_key"] = key;
            Dictionary<string, object> root = Http.Obj(Http.Json(
                Http.PostJson(baseUrl + "/translate", Http.JsonString(payload), "")));
            return root["translatedText"].ToString();
        }

        static string AiTranslate(string text, string src, string dst, Config cfg)
        {
            string baseUrl = cfg.Get("ai_base_url", "https://api.openai.com/v1").TrimEnd('/');
            string model = cfg.Get("ai_model", "gpt-4o-mini");
            string key = cfg.Get("ai_api_key", "");
            if (key.Length == 0) throw new Exception("ai_api_key is empty in sniprelay.ini.");
            string prompt = "Translate the following text from " + src + " to " + dst +
                            ". Output only the translation.\n\n" + text;
            var payload = new Dictionary<string, object>
            {
                { "model", model },
                { "messages", new object[] {
                    new Dictionary<string, object> { { "role", "user" }, { "content", prompt } }
                } }
            };
            string resp = Http.PostJson(baseUrl + "/chat/completions", Http.JsonString(payload), key);
            return OcrService.ExtractChatText(resp);
        }
    }
}
