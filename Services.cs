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

    class OcrResult { public string Text; public string Engine; }
    class TranslateResult { public string Text; public string Provider; }

    // ---------- OCR: Tesseract (bundled) -> Windows built-in -> ocr.space -> AI vision ----------
    static class OcrService
    {
        public static OcrResult Recognize(Bitmap img, Config cfg)
        {
            string orderText = cfg.Get("ocr_order", "tesseract,windows,ocrspace,ai");
            // Migrate the v0.2 default so existing ini files get the bundled
            // offline engine first (explicit custom orders are untouched).
            if (orderText.Trim().ToLowerInvariant() == "windows,ocrspace,ai")
                orderText = "tesseract,windows,ocrspace,ai";
            string[] order = orderText.Split(',');
            List<string> errors = new List<string>();
            foreach (string raw in order)
            {
                string engine = raw.Trim().ToLowerInvariant();
                if (engine.Length == 0) continue;
                try
                {
                    string text;
                    if (engine == "tesseract") text = TesseractOcr(img, cfg);
                    else if (engine == "windows") text = WindowsOcr(img, cfg);
                    else if (engine == "ocrspace") text = OcrSpace(img, cfg);
                    else if (engine == "ai") text = AiOcr(img, cfg);
                    else continue;
                    if (!string.IsNullOrWhiteSpace(text))
                        return new OcrResult { Text = text.Trim(), Engine = EngineName(engine) };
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

        static string TesseractOcr(Bitmap img, Config cfg)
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
                using (Bitmap big = ImgUtil.UpscaleForOcr(img))
                    big.Save(tmp, ImageFormat.Png);
                string args = "\"" + tmp + "\" stdout -l " + lang + " --psm 6";
                if (Directory.Exists(tessdata))
                    args += " --tessdata-dir \"" + tessdata + "\"";
                ProcessStartInfo psi = new ProcessStartInfo(exe, args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                psi.StandardErrorEncoding = Encoding.UTF8;
                using (Process proc = Process.Start(psi))
                {
                    string stdout = proc.StandardOutput.ReadToEnd();
                    string stderr = proc.StandardError.ReadToEnd();
                    if (!proc.WaitForExit(60000))
                    {
                        try { proc.Kill(); } catch { }
                        throw new Exception("Tesseract 超时 (60s)");
                    }
                    if (proc.ExitCode != 0)
                        throw new Exception("Tesseract 退出码 " + proc.ExitCode + ": " +
                            (stderr.Length > 300 ? stderr.Substring(0, 300) : stderr));
                    return stdout;
                }
            }
            finally
            {
                try { File.Delete(tmp); } catch { }
            }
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
