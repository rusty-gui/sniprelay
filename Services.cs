using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
#if WINRT_OCR
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
#endif

namespace SnipRelay
{
    // ---------- config (sniprelay.ini next to exe, AppData fallback) ----------
    class Config
    {
        public Dictionary<string, string> V =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static string ExeIniPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sniprelay.ini"); }
        }
        public static string AppDataIniPath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SnipRelay");
                return Path.Combine(dir, "sniprelay.ini");
            }
        }
        public static string ActivePath
        {
            get { return File.Exists(ExeIniPath) ? ExeIniPath : AppDataIniPath; }
        }
        public static bool AnyIniExists { get { return File.Exists(ExeIniPath) || File.Exists(AppDataIniPath); } }

        public static Config Load()
        {
            Config c = new Config();
            string path = File.Exists(ExeIniPath) ? ExeIniPath :
                          (File.Exists(AppDataIniPath) ? AppDataIniPath : null);
            if (path == null) return c;
            try
            {
                foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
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

        public string Get(string k, string d)
        {
            string v;
            return V.TryGetValue(k, out v) && v != null && v.Length > 0 ? v : d;
        }
        public bool GetBool(string k, bool d)
        {
            string v = Get(k, d ? "1" : "0").ToLowerInvariant();
            return v == "1" || v == "true" || v == "yes" || v == "on";
        }
        public void Set(string k, string v) { V[k] = v == null ? "" : v.Trim(); }

        // Ordered keys with comments, so the ini stays human-readable.
        static readonly string[][] Layout = new string[][]
        {
            new string[] { "# SnipRelay settings. Edit here or via tray icon -> Settings.", null },
            new string[] { "hotkey_region", "Ctrl+Shift+A" },
            new string[] { "hotkey_full", "Ctrl+Shift+F" },
            new string[] { "# Empty save_dir = ask every time.", null },
            new string[] { "save_dir", "" },
            new string[] { "image_format", "png" },
            new string[] { "# OCR engines tried in order: tesseract (bundled, offline), windows, ocrspace, ai", null },
            new string[] { "ocr_order", "tesseract,windows,ocrspace,ai" },
            new string[] { "# Empty = auto-detect tesseract\\tesseract.exe next to this exe", null },
            new string[] { "tesseract_path", "" },
            new string[] { "# Free key from https://ocr.space/ocrapi/freekey (helloworld = shared demo, rate-limited)", null },
            new string[] { "ocrspace_key", "helloworld" },
            new string[] { "# OCR language: auto | chs | eng", null },
            new string[] { "ocr_language", "auto" },
            new string[] { "# Translation provider tried first, others are automatic fallbacks: google | mymemory | ai", null },
            new string[] { "translate_provider", "google" },
            new string[] { "# auto = Chinese->English, others->Chinese. Or zh-CN / en / ja / ko ...", null },
            new string[] { "target_language", "auto" },
            new string[] { "mymemory_email", "" },
            new string[] { "# OpenAI-compatible AI (vision OCR + translation). Bring your own key.", null },
            new string[] { "ai_base_url", "https://api.openai.com/v1" },
            new string[] { "ai_model", "gpt-4o-mini" },
            new string[] { "ai_api_key", "" },
            new string[] { "# Theme: auto (follow Windows) | dark | light", null },
            new string[] { "theme", "auto" },
            new string[] { "# Pre-run OCR in background right after capture (1=yes)", null },
            new string[] { "ocr_preload", "1" },
            new string[] { "# Race Tesseract vs Windows OCR, first result wins (1=yes)", null },
            new string[] { "ocr_parallel", "1" },
            new string[] { "# Translation display: text (only translation) | inplace (replace on image)", null },
            new string[] { "translate_mode", "inplace" },
            new string[] { "autostart", "0" },
            new string[] { "first_run_done", "0" },
        };

        public string Save()
        {
            StringBuilder sb = new StringBuilder();
            HashSet<string> written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string[] row in Layout)
            {
                if (row[1] == null) { sb.AppendLine(row[0]); continue; }
                sb.AppendLine(row[0] + "=" + Get(row[0], row[1]));
                written.Add(row[0]);
            }
            foreach (KeyValuePair<string, string> kv in V)
                if (!written.Contains(kv.Key)) sb.AppendLine(kv.Key + "=" + kv.Value);
            string text = sb.ToString();
            try
            {
                File.WriteAllText(ExeIniPath, text, Encoding.UTF8);
                return ExeIniPath;
            }
            catch
            {
                Directory.CreateDirectory(Path.GetDirectoryName(AppDataIniPath));
                File.WriteAllText(AppDataIniPath, text, Encoding.UTF8);
                return AppDataIniPath;
            }
        }
    }

    // ---------- HTTP ----------
    static class Http
    {
        public const string UA = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
                                 "(KHTML, like Gecko) Chrome/126.0 Safari/537.36 SnipRelay/0.2";

        public static string Get(string url) { return Send("GET", url, null, null, null, 30000); }

        public static string PostJson(string url, string json, string apiKey)
        {
            return Send("POST", url, Encoding.UTF8.GetBytes(json), "application/json", apiKey, 90000);
        }

        public static string PostForm(string url, Dictionary<string, string> fields)
        {
            StringBuilder sb = new StringBuilder();
            foreach (KeyValuePair<string, string> kv in fields)
            {
                if (sb.Length > 0) sb.Append('&');
                sb.Append(Uri.EscapeDataString(kv.Key)).Append('=').Append(Uri.EscapeDataString(kv.Value));
            }
            return Send("POST", url, Encoding.UTF8.GetBytes(sb.ToString()),
                        "application/x-www-form-urlencoded", null, 90000);
        }

        static string Send(string method, string url, byte[] body, string contentType,
                           string apiKey, int timeoutMs)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.UserAgent = UA;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            if (contentType != null) req.ContentType = contentType;
            if (!string.IsNullOrEmpty(apiKey))
                req.Headers[HttpRequestHeader.Authorization] = "Bearer " + apiKey;
            if (body != null)
            {
                req.ContentLength = body.Length;
                using (Stream s = req.GetRequestStream()) s.Write(body, 0, body.Length);
            }
            try
            {
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch (WebException ex)
            {
                if (ex.Response != null)
                {
                    using (HttpWebResponse resp = (HttpWebResponse)ex.Response)
                    using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        string detail = sr.ReadToEnd();
                        if (detail.Length > 400) detail = detail.Substring(0, 400) + "...";
                        throw new Exception("HTTP " + (int)resp.StatusCode + " " + resp.StatusDescription +
                                            (detail.Length > 0 ? ": " + detail : ""));
                    }
                }
                throw new Exception(ex.Message);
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
        public static Dictionary<string, object> Obj(object o) { return o as Dictionary<string, object>; }
        public static string Str(Dictionary<string, object> d, string k)
        {
            object v;
            return d != null && d.TryGetValue(k, out v) && v != null ? v.ToString() : "";
        }
    }

    // ---------- image helpers ----------
    static class ImgUtil
    {
        // Fast OCR preprocess: grayscale + slight contrast, upscale only
        // small captures (big ones are already readable and slow to scale).
        // Returns the prepared bitmap; scale = prepared/original ratio so
        // word boxes can be mapped back to original coordinates.
        public static Bitmap PrepareForOcr(Bitmap img, out double scale)
        {
            int longest = Math.Max(img.Width, img.Height);
            scale = longest < 700 ? 2.0 : longest < 1300 ? 1.5 : 1.0;
            int w = (int)(img.Width * scale), h = (int)(img.Height * scale);
            Bitmap prep = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(prep))
            {
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.Clear(Color.White);
                // grayscale + contrast 1.15 via color matrix (GPU-less but fast)
                ColorMatrix cm = new ColorMatrix(new float[][]
                {
                    new float[] { 0.35f, 0.35f, 0.35f, 0, 0 },
                    new float[] { 0.59f, 0.59f, 0.59f, 0, 0 },
                    new float[] { 0.13f, 0.13f, 0.13f, 0, 0 },
                    new float[] { 0, 0, 0, 1, 0 },
                    new float[] { -0.07f, -0.07f, -0.07f, 0, 1 },
                });
                using (ImageAttributes ia = new ImageAttributes())
                {
                    ia.SetColorMatrix(cm);
                    g.DrawImage(img, new Rectangle(0, 0, w, h), 0, 0,
                                img.Width, img.Height, GraphicsUnit.Pixel, ia);
                }
            }
            return prep;
        }

        // OCR engines read small text poorly; upscale so the long side is >= ~1400px (max 3x).
        public static Bitmap UpscaleForOcr(Bitmap img)
        {
            int longest = Math.Max(img.Width, img.Height);
            if (longest >= 1400) return (Bitmap)img.Clone();
            double f = Math.Min(3.0, 1400.0 / longest);
            int w = (int)(img.Width * f), h = (int)(img.Height * f);
            Bitmap big = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(big))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.White);
                g.DrawImage(img, 0, 0, w, h);
            }
            return big;
        }

        public static byte[] ToBytes(Bitmap img, ImageFormat fmt)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                if (fmt == ImageFormat.Jpeg)
                {
                    ImageCodecInfo codec = null;
                    foreach (ImageCodecInfo c in ImageCodecInfo.GetImageEncoders())
                        if (c.FormatID == ImageFormat.Jpeg.Guid) codec = c;
                    using (EncoderParameters p = new EncoderParameters(1))
                    {
                        p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 88L);
                        img.Save(ms, codec, p);
                    }
                }
                else img.Save(ms, fmt);
                return ms.ToArray();
            }
        }
    }

    class OcrWord
    {
        public string Text;
        public Rectangle Box;      // in original-image coordinates
        public double Conf;        // 0-100, -1 unknown
        public int LineId;
    }
    class OcrLine
    {
        public string Text;
        public Rectangle Box;
        public double Conf;
        public List<OcrWord> Words = new List<OcrWord>();
    }
    class OcrResult
    {
        public string Text;
        public string Engine;
        public long ElapsedMs;
        public List<OcrWord> Words = new List<OcrWord>();
        public List<OcrLine> Lines = new List<OcrLine>();
        public bool HasBoxes { get { return Words.Count > 0; } }
    }
    class TranslateResult { public string Text; public string Provider; }

    // ---------- OCR: Tesseract (bundled) -> Windows built-in -> ocr.space -> AI vision ----------
    static class OcrService
    {
        public static OcrResult Recognize(Bitmap img, Config cfg)
        {
            Stopwatch sw = Stopwatch.StartNew();
            string orderText = cfg.Get("ocr_order", "tesseract,windows,ocrspace,ai");
            if (orderText.Trim().ToLowerInvariant() == "windows,ocrspace,ai")
                orderText = "tesseract,windows,ocrspace,ai";
            List<string> order = new List<string>();
            foreach (string raw in orderText.Split(','))
            {
                string e = raw.Trim().ToLowerInvariant();
                if (e.Length > 0 && !order.Contains(e)) order.Add(e);
            }
            List<string> errors = new List<string>();

            // Race the two local engines: first non-empty result wins, the
            // loser keeps running briefly in background and is discarded.
            // This hides Tesseract's process-start + model-load latency
            // whenever Windows OCR answers first (and vice versa).
            bool parallel = cfg.GetBool("ocr_parallel", true);
            List<string> racers = new List<string>();
            if (parallel)
                foreach (string e in order)
                    if (e == "tesseract" || e == "windows") racers.Add(e);
            if (racers.Count >= 2)
            {
                OcrResult winner = RaceLocal(img, cfg, racers, errors);
                if (winner != null)
                {
                    winner.ElapsedMs = sw.ElapsedMilliseconds;
                    return winner;
                }
                foreach (string e in racers) order.Remove(e);
            }

            foreach (string engine in order)
            {
                try
                {
                    OcrResult r = RunEngine(engine, img, cfg);
                    if (r != null && !string.IsNullOrWhiteSpace(r.Text))
                    {
                        r.ElapsedMs = sw.ElapsedMilliseconds;
                        return r;
                    }
                    errors.Add(EngineName(engine) + ": 未识别到文字 (no text found)");
                }
                catch (Exception ex)
                {
                    errors.Add(EngineName(engine) + ": " + ex.Message);
                }
            }
            throw new Exception("所有 OCR 引擎都失败了 / All OCR engines failed:\n\n• " +
                                string.Join("\n• ", errors.ToArray()) +
                                "\n\n提示：Tesseract 离线引擎在便携 zip 版的 tesseract 文件夹里" +
                                "（单 exe 版没有，请下载 sniprelay-portable.zip 解压使用）；" +
                                "Windows OCR 需要系统装了对应语言的 OCR 语言包" +
                                "（设置→时间和语言→语言和区域→添加语言，勾选“光学字符识别”）；" +
                                "ocr.space 可在 https://ocr.space/ocrapi/freekey 免费申请自己的 key 填到设置里；" +
                                "也可以在设置里填 AI key 用视觉模型识别。");
        }

        static OcrResult RaceLocal(Bitmap img, Config cfg, List<string> racers,
                                   List<string> errors)
        {
            OcrResult[] results = new OcrResult[racers.Count];
            string[] errs = new string[racers.Count];
            using (ManualResetEvent done = new ManualResetEvent(false))
            {
                int finished = 0;
                for (int i = 0; i < racers.Count; i++)
                {
                    int idx = i;
                    Thread t = new Thread(delegate()
                    {
                        try
                        {
                            using (Bitmap copy = (Bitmap)img.Clone())
                                results[idx] = RunEngine(racers[idx], copy, cfg);
                        }
                        catch (Exception ex) { errs[idx] = ex.Message; }
                        if (results[idx] != null &&
                            !string.IsNullOrWhiteSpace(results[idx].Text))
                            done.Set();
                        if (Interlocked.Increment(ref finished) == racers.Count)
                            done.Set();
                    });
                    t.IsBackground = true;
                    t.Start();
                }
                done.WaitOne(45000);
            }
            // Prefer the result with word boxes (enables select-on-image)
            // when both finished; otherwise take whichever succeeded.
            OcrResult best = null;
            for (int i = 0; i < racers.Count; i++)
            {
                if (results[i] != null && !string.IsNullOrWhiteSpace(results[i].Text))
                {
                    if (best == null || (results[i].HasBoxes && !best.HasBoxes))
                        best = results[i];
                }
                else if (errs[i] != null)
                    errors.Add(EngineName(racers[i]) + ": " + errs[i]);
                else
                    errors.Add(EngineName(racers[i]) + ": 未识别到文字 (no text found)");
            }
            return best;
        }

        static OcrResult RunEngine(string engine, Bitmap img, Config cfg)
        {
            if (engine == "tesseract") return TesseractOcr(img, cfg);
            string text;
            if (engine == "windows") text = WindowsOcr(img, cfg);
            else if (engine == "ocrspace") text = OcrSpace(img, cfg);
            else if (engine == "ai") text = AiOcr(img, cfg);
            else return null;
            text = PostProcess(text);
            OcrResult r = new OcrResult { Text = text, Engine = EngineName(engine) };
            foreach (string line in text.Replace("\r\n", "\n").Split('\n'))
                if (line.Trim().Length > 0)
                    r.Lines.Add(new OcrLine { Text = line.Trim(), Conf = -1 });
            return r;
        }

        // Cleanup: merge spaces Tesseract inserts between CJK characters,
        // collapse runs of spaces, drop empty lines.
        public static string PostProcess(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            StringBuilder sb = new StringBuilder();
            foreach (string rawLine in text.Replace("\r\n", "\n").Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.Length == 0) continue;
                StringBuilder lb = new StringBuilder();
                for (int i = 0; i < line.Length; i++)
                {
                    char c = line[i];
                    if (c == ' ' && lb.Length > 0 && i + 1 < line.Length &&
                        IsCjk(lb[lb.Length - 1]) && IsCjk(line[i + 1]))
                        continue;
                    if (c == ' ' && lb.Length > 0 && lb[lb.Length - 1] == ' ')
                        continue;
                    lb.Append(c);
                }
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(lb.ToString().Trim());
            }
            return sb.ToString();
        }

        public static bool IsCjk(char c)
        {
            return (c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3400 && c <= 0x4DBF) ||
                   (c >= 0x3040 && c <= 0x30FF) || (c >= 0xAC00 && c <= 0xD7AF);
        }

        // A line is worth translating only if it carries real words:
        // pure digits/symbols (icons, page numbers, separators), one-char
        // noise and very-low-confidence OCR are skipped, never sent out.
        public static bool IsTranslatable(OcrLine line)
        {
            if (line == null || string.IsNullOrWhiteSpace(line.Text)) return false;
            if (line.Conf >= 0 && line.Conf < 30) return false;
            int letters = 0, cjk = 0;
            foreach (char c in line.Text)
            {
                if (IsCjk(c)) cjk++;
                else if (char.IsLetter(c)) letters++;
            }
            if (cjk >= 2) return true;
            if (letters >= 2) return true;
            if (cjk == 1 && letters >= 1) return true;
            return false;
        }

        static string EngineName(string e)
        {
            if (e == "tesseract") return "Tesseract 离线 OCR";
            if (e == "windows") return "Windows 内置 OCR";
            if (e == "ocrspace") return "ocr.space";
            if (e == "ai") return "AI 视觉";
            return e;
        }

        // ---- level 1: Tesseract OCR (Apache-2.0), bundled in the portable zip ----
        // Offline, no Windows language pack needed. Looks for tesseract.exe in
        // <exe dir>\tesseract\, <exe dir>\, the tesseract_path setting, then PATH.
        static string FindTesseract(Config cfg)
        {
            string custom = cfg.Get("tesseract_path", "");
            if (custom.Length > 0 && File.Exists(custom)) return custom;
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            string[] candidates = new string[]
            {
                Path.Combine(dir, "tesseract", "tesseract.exe"),
                Path.Combine(dir, "tesseract.exe"),
            };
            foreach (string c in candidates)
                if (File.Exists(c)) return c;
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string p in pathEnv.Split(';'))
            {
                try
                {
                    string c = Path.Combine(p.Trim(), "tesseract.exe");
                    if (p.Trim().Length > 0 && File.Exists(c)) return c;
                }
                catch { }
            }
            return null;
        }

        static OcrResult TesseractOcr(Bitmap img, Config cfg)
        {
            string exe = FindTesseract(cfg);
            if (exe == null)
                throw new Exception("未找到 Tesseract 引擎（请用便携 zip 版，解压后 tesseract 文件夹与 exe 同目录）");
            string tessdata = Path.Combine(Path.GetDirectoryName(exe), "tessdata");
            string langPref = cfg.Get("ocr_language", "auto").ToLowerInvariant();
            string lang = langPref == "eng" ? "eng" : "chi_sim+eng";
            if (lang.IndexOf("chi_sim") >= 0 &&
                !File.Exists(Path.Combine(tessdata, "chi_sim.traineddata")))
                lang = "eng";
            string tmp = Path.Combine(Path.GetTempPath(),
                "sniprelay-ocr-" + Guid.NewGuid().ToString("N") + ".png");
            try
            {
                double scale;
                using (Bitmap prep = ImgUtil.PrepareForOcr(img, out scale))
                    prep.Save(tmp, ImageFormat.Png);
                // TSV output (via -c, the bundled tessdata has no configs/tsv file)
                // carries word-level boxes + confidence for
                // select-on-image; --oem 1 = LSTM only (fastest accurate).
                string args = "\"" + tmp + "\" stdout -l " + lang +
                              " --oem 1 --psm 6 -c tessedit_create_tsv=1";
                if (Directory.Exists(tessdata))
                    args += " --tessdata-dir \"" + tessdata + "\"";
                ProcessStartInfo psi = new ProcessStartInfo(exe, args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                psi.StandardErrorEncoding = Encoding.UTF8;
                string stdout, stderr;
                using (Process proc = Process.Start(psi))
                {
                    // Read both streams concurrently to avoid pipe deadlock.
                    string errBuf = "";
                    Thread errThread = new Thread(delegate()
                    {
                        try { errBuf = proc.StandardError.ReadToEnd(); } catch { }
                    });
                    errThread.IsBackground = true;
                    errThread.Start();
                    stdout = proc.StandardOutput.ReadToEnd();
                    if (!proc.WaitForExit(60000))
                    {
                        try { proc.Kill(); } catch { }
                        throw new Exception("Tesseract 超时 (60s)");
                    }
                    errThread.Join(2000);
                    stderr = errBuf;
                    if (proc.ExitCode != 0)
                        throw new Exception("Tesseract 退出码 " + proc.ExitCode + ": " +
                            (stderr.Length > 300 ? stderr.Substring(0, 300) : stderr));
                }
                return ParseTsv(stdout, scale);
            }
            finally
            {
                try { File.Delete(tmp); } catch { }
            }
        }

        // Parse tesseract TSV: level 5 rows are words with box + confidence.
        // Boxes are mapped back to original-image coordinates via scale.
        public static OcrResult ParseTsv(string tsv, double scale)
        {
            OcrResult r = new OcrResult { Engine = EngineName("tesseract") };
            Dictionary<string, OcrLine> lineMap = new Dictionary<string, OcrLine>();
            List<OcrLine> ordered = new List<OcrLine>();
            string[] rows = tsv.Replace("\r\n", "\n").Split('\n');
            for (int i = 1; i < rows.Length; i++)
            {
                string[] c = rows[i].Split('\t');
                if (c.Length < 12) continue;
                int level;
                if (!int.TryParse(c[0], out level) || level != 5) continue;
                string text = c[11].Trim();
                if (text.Length == 0) continue;
                double conf;
                double.TryParse(c[10],
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out conf);
                if (conf >= 0 && conf < 25) continue; // drop junk words
                int left, top, width, height;
                if (!int.TryParse(c[6], out left) || !int.TryParse(c[7], out top) ||
                    !int.TryParse(c[8], out width) || !int.TryParse(c[9], out height))
                    continue;
                Rectangle box = new Rectangle(
                    (int)Math.Round(left / scale), (int)Math.Round(top / scale),
                    Math.Max(1, (int)Math.Round(width / scale)),
                    Math.Max(1, (int)Math.Round(height / scale)));
                string lineKey = c[2] + "/" + c[3] + "/" + c[4];
                OcrLine line;
                if (!lineMap.TryGetValue(lineKey, out line))
                {
                    line = new OcrLine { Conf = 0 };
                    lineMap[lineKey] = line;
                    ordered.Add(line);
                }
                OcrWord w = new OcrWord
                {
                    Text = text, Box = box, Conf = conf, LineId = ordered.IndexOf(line)
                };
                line.Words.Add(w);
                r.Words.Add(w);
            }
            StringBuilder sb = new StringBuilder();
            foreach (OcrLine line in ordered)
            {
                if (line.Words.Count == 0) continue;
                StringBuilder lt = new StringBuilder();
                Rectangle union = line.Words[0].Box;
                double confSum = 0;
                foreach (OcrWord w in line.Words)
                {
                    if (lt.Length > 0) lt.Append(' ');
                    lt.Append(w.Text);
                    union = Rectangle.Union(union, w.Box);
                    confSum += Math.Max(0, w.Conf);
                }
                line.Text = PostProcess(lt.ToString());
                line.Box = union;
                line.Conf = confSum / line.Words.Count;
                if (line.Text.Length == 0) continue;
                r.Lines.Add(line);
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(line.Text);
            }
            r.Text = sb.ToString();
            return r;
        }

        // ---- level 2: Windows.Media.Ocr (compiled WinRT when SDK present, reflection otherwise) ----
        static string WindowsOcr(Bitmap img, Config cfg)
        {
            using (Bitmap big = ImgUtil.UpscaleForOcr(img))
            {
                byte[] png = ImgUtil.ToBytes(big, ImageFormat.Png);
#if WINRT_OCR
                return WinRtOcrCompiled(png, cfg);
#else
                return WinRtOcrReflected(png, cfg);
#endif
            }
        }

#if WINRT_OCR
        static string WinRtOcrCompiled(byte[] png, Config cfg)
        {
            OcrEngine engine = null;
            string langPref = cfg.Get("ocr_language", "auto").ToLowerInvariant();
            List<string> tags = new List<string>();
            if (langPref == "eng") { tags.Add("en-US"); tags.Add("zh-Hans-CN"); }
            else { tags.Add("zh-Hans-CN"); tags.Add("zh-CN"); tags.Add("en-US"); }
            foreach (string tag in tags)
            {
                try
                {
                    Language lang = new Language(tag);
                    if (OcrEngine.IsLanguageSupported(lang))
                    {
                        engine = OcrEngine.TryCreateFromLanguage(lang);
                        if (engine != null) break;
                    }
                }
                catch { }
            }
            if (engine == null) engine = OcrEngine.TryCreateFromUserProfileLanguages();
            if (engine == null)
                throw new Exception("系统没有可用的 OCR 语言包 (no OCR language pack installed)");

            using (InMemoryRandomAccessStream stream = new InMemoryRandomAccessStream())
            {
                using (DataWriter writer = new DataWriter(stream))
                {
                    writer.WriteBytes(png);
                    writer.StoreAsync().AsTask().Wait(30000);
                    writer.DetachStream();
                }
                stream.Seek(0);
                BitmapDecoder decoder = BitmapDecoder.CreateAsync(stream).AsTask().Result;
                SoftwareBitmap sb = decoder.GetSoftwareBitmapAsync(
                    BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied).AsTask().Result;
                if (sb.PixelWidth > OcrEngine.MaxImageDimension ||
                    sb.PixelHeight > OcrEngine.MaxImageDimension)
                    throw new Exception("图片尺寸超过 Windows OCR 上限 " + OcrEngine.MaxImageDimension + "px");
                var result = engine.RecognizeAsync(sb).AsTask().Result;
                return result.Text;
            }
        }
#endif

        // Reflection path: same WinRT calls without a compile-time winmd reference.
        static string WinRtOcrReflected(byte[] png, Config cfg)
        {
            Type engineType = Type.GetType("Windows.Media.Ocr.OcrEngine, Windows, ContentType=WindowsRuntime");
            if (engineType == null)
                throw new Exception("找不到 Windows.Media.Ocr（需要 Windows 10 或更高版本）");

            object engine = null;
            Type langType = Type.GetType("Windows.Globalization.Language, Windows, ContentType=WindowsRuntime");
            string langPref = cfg.Get("ocr_language", "auto").ToLowerInvariant();
            string[] tags = langPref == "eng"
                ? new string[] { "en-US", "zh-Hans-CN" }
                : new string[] { "zh-Hans-CN", "zh-CN", "en-US" };
            MethodInfo isSupported = engineType.GetMethod("IsLanguageSupported",
                BindingFlags.Public | BindingFlags.Static);
            MethodInfo tryCreateLang = engineType.GetMethod("TryCreateFromLanguage",
                BindingFlags.Public | BindingFlags.Static);
            foreach (string tag in tags)
            {
                try
                {
                    object lang = Activator.CreateInstance(langType, tag);
                    if ((bool)isSupported.Invoke(null, new object[] { lang }))
                    {
                        engine = tryCreateLang.Invoke(null, new object[] { lang });
                        if (engine != null) break;
                    }
                }
                catch { }
            }
            if (engine == null)
            {
                MethodInfo tryProfile = engineType.GetMethod("TryCreateFromUserProfileLanguages",
                    BindingFlags.Public | BindingFlags.Static);
                if (tryProfile != null) engine = tryProfile.Invoke(null, null);
            }
            if (engine == null)
                throw new Exception("系统没有可用的 OCR 语言包 (no OCR language pack installed)");

            Type streamType = Type.GetType(
                "Windows.Storage.Streams.InMemoryRandomAccessStream, Windows, ContentType=WindowsRuntime");
            Type writerType = Type.GetType(
                "Windows.Storage.Streams.DataWriter, Windows, ContentType=WindowsRuntime");
            Type iStreamType = Type.GetType(
                "Windows.Storage.Streams.IRandomAccessStream, Windows, ContentType=WindowsRuntime");
            Type decoderType = Type.GetType(
                "Windows.Graphics.Imaging.BitmapDecoder, Windows, ContentType=WindowsRuntime");

            object stream = Activator.CreateInstance(streamType);
            object writer = Activator.CreateInstance(writerType, stream);
            writerType.GetMethod("WriteBytes", new Type[] { typeof(byte[]) })
                      .Invoke(writer, new object[] { png });
            Await(writerType.GetMethod("StoreAsync", Type.EmptyTypes).Invoke(writer, null));
            writerType.GetMethod("DetachStream", Type.EmptyTypes).Invoke(writer, null);
            streamType.GetMethod("Seek", new Type[] { typeof(ulong) })
                      .Invoke(stream, new object[] { (ulong)0 });

            object decoder = Await(decoderType.GetMethod("CreateAsync", new Type[] { iStreamType })
                                              .Invoke(null, new object[] { stream }));
            // GetSoftwareBitmapAsync() has overloads; pick the parameterless one explicitly.
            MethodInfo getSb = null;
            foreach (MethodInfo mi in decoderType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                if (mi.Name == "GetSoftwareBitmapAsync" && mi.GetParameters().Length == 0) getSb = mi;
            object softwareBitmap = Await(getSb.Invoke(decoder, null));

            MethodInfo recognize = null;
            foreach (MethodInfo mi in engineType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                if (mi.Name == "RecognizeAsync" && mi.GetParameters().Length == 1) recognize = mi;
            object result = Await(recognize.Invoke(engine, new object[] { softwareBitmap }));
            object text = result.GetType().GetProperty("Text").GetValue(result, null);
            return text == null ? "" : text.ToString();
        }

        // IAsyncOperation<T> -> Task<T>.Result with timeout + unwrapped errors.
        static object Await(object asyncOp)
        {
            Assembly asm = Assembly.Load(
                "System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089");
            Type ext = asm.GetType("System.WindowsRuntimeSystemExtensions");
            Type resultType = null;
            foreach (Type iface in asyncOp.GetType().GetInterfaces())
                if (iface.IsGenericType && iface.GetGenericArguments().Length == 1 &&
                    iface.FullName.StartsWith("Windows.Foundation.IAsyncOperation"))
                    resultType = iface.GetGenericArguments()[0];
            if (resultType == null)
                throw new Exception("无法等待 WinRT 异步操作: " + asyncOp.GetType().FullName);
            foreach (MethodInfo mi in ext.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (mi.Name == "AsTask" && mi.IsGenericMethodDefinition &&
                    mi.GetParameters().Length == 1)
                {
                    object task = mi.MakeGenericMethod(resultType).Invoke(null, new object[] { asyncOp });
                    Type taskType = task.GetType();
                    bool done = (bool)taskType.GetMethod("Wait", new Type[] { typeof(int) })
                                              .Invoke(task, new object[] { 30000 });
                    if (!done) throw new Exception("Windows OCR 超时 (30s)");
                    try
                    {
                        return taskType.GetProperty("Result").GetValue(task, null);
                    }
                    catch (TargetInvocationException tie)
                    {
                        throw tie.InnerException != null ? tie.InnerException : tie;
                    }
                }
            }
            throw new Exception("AsTask extension not found.");
        }

        // ---- level 2: ocr.space free API ----
        static string OcrSpace(Bitmap img, Config cfg)
        {
            string key = cfg.Get("ocrspace_key", "helloworld");
            using (Bitmap big = ImgUtil.UpscaleForOcr(img))
            {
                // JPEG keeps the base64 payload small; free tier limit is ~1MB.
                byte[] jpg = ImgUtil.ToBytes(big, ImageFormat.Jpeg);
                string lang = cfg.Get("ocr_language", "auto").ToLowerInvariant();
                if (lang != "chs" && lang != "eng") lang = "chs"; // chs engine also reads English
                Dictionary<string, string> fields = new Dictionary<string, string>
                {
                    { "apikey", key },
                    { "base64Image", "data:image/jpeg;base64," + Convert.ToBase64String(jpg) },
                    { "language", lang },
                    { "scale", "true" },
                    { "OCREngine", "1" },
                    { "isOverlayRequired", "false" },
                };
                string resp = Http.PostForm("https://api.ocr.space/parse/image", fields);
                Dictionary<string, object> root = Http.Obj(Http.Json(resp));
                if (root == null) throw new Exception("ocr.space 返回了无法解析的内容");
                object errFlag;
                if (root.TryGetValue("IsErroredOnProcessing", out errFlag) &&
                    errFlag is bool && (bool)errFlag)
                {
                    string msg = Http.Str(root, "ErrorMessage");
                    if (msg.Length == 0) msg = Http.Str(root, "ErrorDetails");
                    throw new Exception(msg.Length > 0 ? msg : "ocr.space 处理失败");
                }
                object[] results = root["ParsedResults"] as object[];
                if (results == null || results.Length == 0)
                    throw new Exception("ocr.space 没有返回识别结果" +
                        (key == "helloworld" ? "（演示 key 可能被限流，免费申请自己的 key 可解决）" : ""));
                string text = Http.Str(Http.Obj(results[0]), "ParsedText");
                return text.Replace("\r\n", "\n").Trim();
            }
        }

        // ---- level 3: AI vision (OpenAI-compatible) ----
        static string AiOcr(Bitmap img, Config cfg)
        {
            string key = cfg.Get("ai_api_key", "");
            if (key.Length == 0) throw new Exception("未配置 AI key（设置里填写后可用）");
            using (Bitmap big = ImgUtil.UpscaleForOcr(img))
            {
                string b64 = Convert.ToBase64String(ImgUtil.ToBytes(big, ImageFormat.Png));
                var payload = new Dictionary<string, object>
                {
                    { "model", cfg.Get("ai_model", "gpt-4o-mini") },
                    { "messages", new object[] {
                        new Dictionary<string, object> {
                            { "role", "user" },
                            { "content", new object[] {
                                new Dictionary<string, object> { { "type", "text" },
                                    { "text", "Extract all text from this image exactly as written, preserving line breaks. Output only the text." } },
                                new Dictionary<string, object> { { "type", "image_url" },
                                    { "image_url", new Dictionary<string, object> {
                                        { "url", "data:image/png;base64," + b64 } } } }
                            } }
                        }
                    } }
                };
                string resp = Http.PostJson(
                    cfg.Get("ai_base_url", "https://api.openai.com/v1").TrimEnd('/') + "/chat/completions",
                    Http.JsonString(payload), key);
                return ExtractChatText(resp);
            }
        }

        public static string ExtractChatText(string resp)
        {
            Dictionary<string, object> root = Http.Obj(Http.Json(resp));
            object[] choices = root != null ? root["choices"] as object[] : null;
            if (choices == null || choices.Length == 0)
                throw new Exception("AI 接口没有返回 choices: " +
                    (resp.Length > 300 ? resp.Substring(0, 300) : resp));
            Dictionary<string, object> msg = Http.Obj(Http.Obj(choices[0])["message"]);
            return Http.Str(msg, "content").Trim();
        }
    }

    // ---------- translation: Google free endpoint -> MyMemory -> AI ----------
    static class TranslateService
    {
        public static bool IsMostlyChinese(string s)
        {
            int zh = 0, total = 0;
            foreach (char ch in s)
            {
                if (char.IsLetter(ch)) total++;
                if (ch >= 0x4E00 && ch <= 0x9FFF) zh++;
            }
            return total > 0 && zh * 2 > total;
        }

        public static TranslateResult Translate(string text, Config cfg)
        {
            if (string.IsNullOrWhiteSpace(text))
                return new TranslateResult { Text = "", Provider = "-" };
            string target = cfg.Get("target_language", "auto");
            string dst = target.ToLowerInvariant() == "auto"
                ? (IsMostlyChinese(text) ? "en" : "zh-CN")
                : target;
            string src = IsMostlyChinese(text) ? "zh-CN" : "en";

            List<string> order = new List<string>();
            string first = cfg.Get("translate_provider", "google").ToLowerInvariant();
            order.Add(first);
            foreach (string p in new string[] { "google", "mymemory", "ai" })
                if (!order.Contains(p)) order.Add(p);

            List<string> errors = new List<string>();
            foreach (string provider in order)
            {
                try
                {
                    string result;
                    if (provider == "google") result = Google(text, dst);
                    else if (provider == "mymemory") result = MyMemory(text, src, dst, cfg);
                    else if (provider == "ai") result = AiTranslate(text, dst, cfg);
                    else continue;
                    if (!string.IsNullOrWhiteSpace(result))
                        return new TranslateResult { Text = result.Trim(), Provider = ProviderName(provider) };
                    errors.Add(ProviderName(provider) + ": 返回为空");
                }
                catch (Exception ex)
                {
                    errors.Add(ProviderName(provider) + ": " + ex.Message);
                }
            }
            throw new Exception("所有翻译服务都失败了 / All translation providers failed:\n\n• " +
                                string.Join("\n• ", errors.ToArray()) +
                                "\n\n提示：免费端点可能被限流，稍后再试；或在设置里填自己的 AI key。");
        }

        // Translate OCR lines, keeping 1:1 alignment for in-place rendering.
        // Non-text lines (icons/symbols/digits/low confidence) are skipped
        // and returned as null; translatable lines go in ONE batched request
        // separated by a marker, falling back to per-line if counts mismatch.
        public static string[] TranslateLines(List<OcrLine> lines, Config cfg,
                                              out string provider)
        {
            string[] result = new string[lines.Count];
            List<int> idx = new List<int>();
            List<string> texts = new List<string>();
            for (int i = 0; i < lines.Count; i++)
                if (OcrService.IsTranslatable(lines[i]))
                {
                    idx.Add(i);
                    texts.Add(lines[i].Text);
                }
            provider = "-";
            if (texts.Count == 0) return result;
            const string SEP = "\n@@@\n";
            try
            {
                TranslateResult batch = Translate(string.Join(SEP, texts.ToArray()), cfg);
                provider = batch.Provider;
                string[] parts = batch.Text.Replace("\r\n", "\n")
                    .Split(new string[] { "@@@" }, StringSplitOptions.None);
                if (parts.Length == texts.Count)
                {
                    for (int i = 0; i < idx.Count; i++)
                        result[idx[i]] = parts[i].Trim();
                    return result;
                }
            }
            catch { /* fall through to per-line */ }
            for (int i = 0; i < idx.Count; i++)
            {
                TranslateResult one = Translate(texts[i], cfg);
                provider = one.Provider;
                result[idx[i]] = one.Text;
            }
            return result;
        }

        // Render translations over the original image at each line's box:
        // sample the background around the box, paint over the source text,
        // draw the translation fitted to the box. Returns a NEW bitmap.
        public static Bitmap RenderInPlace(Bitmap img, List<OcrLine> lines,
                                           string[] translations)
        {
            Bitmap outImg = (Bitmap)img.Clone();
            using (Graphics g = Graphics.FromImage(outImg))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint =
                    System.Drawing.Text.TextRenderingHint.AntiAlias;
                for (int i = 0; i < lines.Count; i++)
                {
                    string t = i < translations.Length ? translations[i] : null;
                    if (string.IsNullOrWhiteSpace(t)) continue;
                    Rectangle box = lines[i].Box;
                    if (box.Width < 4 || box.Height < 4) continue;
                    box = Rectangle.Intersect(box,
                        new Rectangle(0, 0, outImg.Width, outImg.Height));
                    if (box.Width < 4 || box.Height < 4) continue;
                    Color bg = SampleBackground(img, box);
                    Rectangle pad = Rectangle.Inflate(box, 2, 1);
                    pad = Rectangle.Intersect(pad,
                        new Rectangle(0, 0, outImg.Width, outImg.Height));
                    using (SolidBrush b = new SolidBrush(bg))
                        g.FillRectangle(b, pad);
                    double lum = 0.299 * bg.R + 0.587 * bg.G + 0.114 * bg.B;
                    Color fg = lum > 140 ? Color.FromArgb(20, 22, 28) : Color.White;
                    // Fit font: start at line height, shrink until it fits.
                    float size = Math.Max(8f, box.Height * 0.92f);
                    Font font = null;
                    while (size > 7f)
                    {
                        if (font != null) font.Dispose();
                        font = new Font("Microsoft YaHei UI", size,
                                        FontStyle.Regular, GraphicsUnit.Pixel);
                        SizeF measured = g.MeasureString(t, font);
                        if (measured.Width <= box.Width + 6) break;
                        size *= 0.9f;
                    }
                    using (font)
                    using (SolidBrush fb = new SolidBrush(fg))
                    using (StringFormat sf = new StringFormat())
                    {
                        sf.LineAlignment = StringAlignment.Center;
                        sf.FormatFlags = StringFormatFlags.NoWrap;
                        sf.Trimming = StringTrimming.EllipsisCharacter;
                        g.DrawString(t, font, fb,
                            new RectangleF(box.X, box.Y, box.Width + 6, box.Height), sf);
                    }
                }
            }
            return outImg;
        }

        static Color SampleBackground(Bitmap img, Rectangle box)
        {
            // Average pixels just outside the four corners/edges of the box.
            long r = 0, g = 0, b = 0;
            int n = 0;
            int[][] pts = new int[][]
            {
                new int[] { box.Left - 3, box.Top - 3 },
                new int[] { box.Right + 3, box.Top - 3 },
                new int[] { box.Left - 3, box.Bottom + 3 },
                new int[] { box.Right + 3, box.Bottom + 3 },
                new int[] { box.Left + box.Width / 2, box.Top - 3 },
                new int[] { box.Left + box.Width / 2, box.Bottom + 3 },
                new int[] { box.Left - 3, box.Top + box.Height / 2 },
                new int[] { box.Right + 3, box.Top + box.Height / 2 },
            };
            foreach (int[] pt in pts)
            {
                int x = Math.Max(0, Math.Min(img.Width - 1, pt[0]));
                int y = Math.Max(0, Math.Min(img.Height - 1, pt[1]));
                Color c = img.GetPixel(x, y);
                r += c.R; g += c.G; b += c.B; n++;
            }
            return Color.FromArgb((int)(r / n), (int)(g / n), (int)(b / n));
        }

        static string ProviderName(string p)
        {
            if (p == "google") return "Google 免费端点";
            if (p == "mymemory") return "MyMemory";
            if (p == "ai") return "AI";
            return p;
        }

        // Split long text into <=1200-char chunks on line boundaries.
        static List<string> Chunk(string text, int max)
        {
            List<string> chunks = new List<string>();
            StringBuilder cur = new StringBuilder();
            foreach (string line in text.Replace("\r\n", "\n").Split('\n'))
            {
                string piece = line;
                while (piece.Length > max)
                {
                    if (cur.Length > 0) { chunks.Add(cur.ToString()); cur.Length = 0; }
                    chunks.Add(piece.Substring(0, max));
                    piece = piece.Substring(max);
                }
                if (cur.Length + piece.Length + 1 > max && cur.Length > 0)
                {
                    chunks.Add(cur.ToString());
                    cur.Length = 0;
                }
                if (cur.Length > 0) cur.Append('\n');
                cur.Append(piece);
            }
            if (cur.Length > 0) chunks.Add(cur.ToString());
            if (chunks.Count == 0) chunks.Add(text);
            return chunks;
        }

        // Free web endpoint (same one PinShot-style tools use; no key, best effort).
        static string Google(string text, string dst)
        {
            StringBuilder outSb = new StringBuilder();
            foreach (string chunk in Chunk(text, 1200))
            {
                if (chunk.Trim().Length == 0) { outSb.Append('\n'); continue; }
                string url = "https://translate.googleapis.com/translate_a/single?client=gtx" +
                             "&sl=auto&tl=" + Uri.EscapeDataString(dst) + "&dt=t&q=" +
                             Uri.EscapeDataString(chunk);
                string resp = Http.Get(url);
                if (resp.TrimStart().StartsWith("<"))
                    throw new Exception("Google 端点返回了拦截页面（当前网络被限流）");
                object[] root = Http.Json(resp) as object[];
                if (root == null || root.Length == 0) throw new Exception("Google 返回无法解析");
                object[] segments = root[0] as object[];
                if (segments == null) throw new Exception("Google 返回缺少译文段");
                foreach (object segObj in segments)
                {
                    object[] seg = segObj as object[];
                    if (seg != null && seg.Length > 0 && seg[0] != null)
                        outSb.Append(seg[0].ToString());
                }
                outSb.Append('\n');
            }
            return outSb.ToString();
        }

        // Free, no key; anonymous quota is per-IP and exhausts quickly on shared IPs.
        static string MyMemory(string text, string src, string dst, Config cfg)
        {
            string langpair = src + "|" + dst;
            StringBuilder outSb = new StringBuilder();
            foreach (string chunk in Chunk(text, 450)) // MyMemory caps q at 500 chars
            {
                if (chunk.Trim().Length == 0) { outSb.Append('\n'); continue; }
                string url = "https://api.mymemory.translated.net/get?q=" +
                             Uri.EscapeDataString(chunk) + "&langpair=" +
                             Uri.EscapeDataString(langpair);
                string email = cfg.Get("mymemory_email", "");
                if (email.Length > 0) url += "&de=" + Uri.EscapeDataString(email);
                Dictionary<string, object> root = Http.Obj(Http.Json(Http.Get(url)));
                Dictionary<string, object> data = Http.Obj(root["responseData"]);
                string translated = Http.Str(data, "translatedText");
                if (translated.IndexOf("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    translated.IndexOf("YOU USED ALL AVAILABLE FREE", StringComparison.OrdinalIgnoreCase) >= 0)
                    throw new Exception("MyMemory 免费额度已用完（共享 IP 下常见，填邮箱可提额）");
                outSb.Append(translated).Append('\n');
            }
            return outSb.ToString();
        }

        static string AiTranslate(string text, string dst, Config cfg)
        {
            string key = cfg.Get("ai_api_key", "");
            if (key.Length == 0) throw new Exception("未配置 AI key（设置里填写后可用）");
            string langName = dst == "zh-CN" || dst == "zh" ? "Simplified Chinese" :
                              dst == "en" ? "English" : dst;
            var payload = new Dictionary<string, object>
            {
                { "model", cfg.Get("ai_model", "gpt-4o-mini") },
                { "messages", new object[] {
                    new Dictionary<string, object> { { "role", "user" },
                        { "content", "Translate the following text into " + langName +
                                     ". Output only the translation, preserving line breaks.\n\n" + text } }
                } }
            };
            string resp = Http.PostJson(
                cfg.Get("ai_base_url", "https://api.openai.com/v1").TrimEnd('/') + "/chat/completions",
                Http.JsonString(payload), key);
            return OcrService.ExtractChatText(resp);
        }
    }
}
