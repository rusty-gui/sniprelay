using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace SnipRelay
{
    // Settings window: edits sniprelay.ini, applies immediately on save.
    class SettingsForm : Form
    {
        Config cfg;
        TextBox hotkeyRegion, hotkeyFull, saveDir, ocrspaceKey, mymemoryEmail;
        TextBox aiBase, aiModel, aiKey;
        ComboBox imageFormat, ocrOrder, ocrLanguage, translateProvider, targetLanguage;
        ComboBox themeMode, translateMode;
        CheckBox autostart, ocrPreload, ocrParallel;
        Label status;

        public SettingsForm(Config cfg)
        {
            this.cfg = cfg;
            Text = "SnipRelay 设置 Settings";
            Icon = Program.AppIcon;
            Theme.Apply(this);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(620, 640);
            AutoScroll = true;

            int y = 14;
            y = Section(y, "快捷键 Hotkeys（格式如 Ctrl+Shift+A，可用 Ctrl/Shift/Alt/Win + 字母/数字/F1-F12）");
            hotkeyRegion = Row(y, "区域截图", cfg.Get("hotkey_region", "Ctrl+Shift+A")); y += 34;
            hotkeyFull = Row(y, "全屏截图", cfg.Get("hotkey_full", "Ctrl+Shift+F")); y += 42;

            y = Section(y, "保存 Saving");
            saveDir = Row(y, "保存目录", cfg.Get("save_dir", ""), "留空 = 每次弹出另存为");
            UiButton browse = new UiButton();
            browse.Text = "浏览…";
            browse.Bounds = new Rectangle(512, y - 2, 84, 28);
            browse.Click += delegate
            {
                using (FolderBrowserDialog d = new FolderBrowserDialog())
                {
                    if (saveDir.Text.Length > 0 && Directory.Exists(saveDir.Text))
                        d.SelectedPath = saveDir.Text;
                    if (d.ShowDialog() == DialogResult.OK) saveDir.Text = d.SelectedPath;
                }
            };
            Controls.Add(browse);
            y += 34;
            imageFormat = ComboRow(y, "图片格式",
                new string[] { "png", "jpg" }, cfg.Get("image_format", "png")); y += 42;

            y = Section(y, "OCR 文字识别（按顺序自动尝试）");
            ocrOrder = ComboRow(y, "引擎顺序",
                new string[] { "tesseract,windows,ocrspace,ai", "windows,tesseract,ocrspace,ai",
                               "tesseract,ocrspace,ai", "tesseract", "windows,ocrspace,ai",
                               "ocrspace,ai", "ai" },
                cfg.Get("ocr_order", "tesseract,windows,ocrspace,ai"),
                "tesseract=内置离线(便携zip) windows=系统内置 ocrspace=免费API ai=AI视觉"); y += 34;
            ocrspaceKey = Row(y, "ocr.space key", cfg.Get("ocrspace_key", "helloworld"),
                "helloworld=演示key限流；免费申请 ocr.space/ocrapi/freekey"); y += 34;
            ocrLanguage = ComboRow(y, "OCR 语言",
                new string[] { "auto", "chs", "eng" }, cfg.Get("ocr_language", "auto"),
                "auto=中英优先"); y += 42;

            y = Section(y, "翻译 Translation（失败自动切换下一级）");
            translateProvider = ComboRow(y, "首选服务",
                new string[] { "google", "mymemory", "ai" },
                cfg.Get("translate_provider", "google"),
                "google=免费端点 mymemory=免费API ai=自己的key"); y += 34;
            targetLanguage = ComboRow(y, "目标语言",
                new string[] { "auto", "zh-CN", "en", "ja", "ko", "fr", "de", "es", "ru" },
                cfg.Get("target_language", "auto"),
                "auto=中文→英文，其他→中文"); y += 34;
            mymemoryEmail = Row(y, "MyMemory 邮箱", cfg.Get("mymemory_email", ""),
                "可选，填了可提高免费额度"); y += 34;
            translateMode = ComboRow(y, "翻译显示",
                new string[] { "inplace", "text" },
                cfg.Get("translate_mode", "inplace"),
                "inplace=译文原位替换在截图上 text=只显示译文窗口"); y += 42;

            y = Section(y, "AI 接口（OpenAI 兼容，用于 AI OCR / AI 翻译，自备 key）");
            aiBase = Row(y, "接口地址", cfg.Get("ai_base_url", "https://api.openai.com/v1"),
                "如 https://api.openai.com/v1 或 SCNet/DeepSeek/GLM 的地址"); y += 34;
            aiModel = Row(y, "模型", cfg.Get("ai_model", "gpt-4o-mini"),
                "需支持视觉才能做 OCR"); y += 34;
            aiKey = Row(y, "API key", cfg.Get("ai_api_key", ""), "只保存在本机 ini 文件里");
            aiKey.UseSystemPasswordChar = true;
            y += 42;

            y = Section(y, "外观与速度 Appearance & Speed");
            themeMode = ComboRow(y, "主题",
                new string[] { "auto", "dark", "light" }, cfg.Get("theme", "auto"),
                "auto=跟随 Windows 深色/浅色"); y += 34;
            ocrPreload = new CheckBox();
            ocrPreload.Text = "截图后后台预识别 OCR（点 OCR/翻译直接出结果）";
            ocrPreload.Bounds = new Rectangle(150, y, 440, 26);
            ocrPreload.Checked = cfg.GetBool("ocr_preload", true);
            ocrPreload.ForeColor = Theme.Text;
            Controls.Add(ocrPreload);
            y += 30;
            ocrParallel = new CheckBox();
            ocrParallel.Text = "Tesseract 与 Windows OCR 并行竞速（先完成者胜）";
            ocrParallel.Bounds = new Rectangle(150, y, 440, 26);
            ocrParallel.Checked = cfg.GetBool("ocr_parallel", true);
            ocrParallel.ForeColor = Theme.Text;
            Controls.Add(ocrParallel);
            y += 38;

            autostart = new CheckBox();
            autostart.Text = "开机自启 Start with Windows";
            autostart.Bounds = new Rectangle(150, y, 300, 26);
            autostart.Checked = TrayApp.IsAutoStart();
            autostart.ForeColor = Theme.Text;
            Controls.Add(autostart);
            y += 36;

            status = new Label();
            status.Bounds = new Rectangle(16, y, 588, 40);
            status.ForeColor = Theme.SubText;
            status.Text = "配置文件：" + Config.ActivePath;
            Controls.Add(status);
            y += 44;

            UiButton test = new UiButton();
            test.Text = "测试翻译";
            test.Bounds = new Rectangle(16, y, 110, 36);
            test.Click += delegate { TestTranslate(); };
            Controls.Add(test);

            UiButton help = new UiButton();
            help.Text = "使用说明";
            help.Bounds = new Rectangle(136, y, 110, 36);
            help.Click += delegate { AboutForm.ShowAbout(); };
            Controls.Add(help);

            UiButton save = new UiButton();
            save.Primary = true;
            save.Glyph = "\uE74E";
            save.Text = "保存并生效";
            save.Bounds = new Rectangle(372, y, 130, 36);
            save.Click += delegate { SaveSettings(); };
            Controls.Add(save);

            UiButton cancel = new UiButton();
            cancel.Text = "取消";
            cancel.Bounds = new Rectangle(512, y, 92, 36);
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(cancel);

            ClientSize = new Size(620, y + 56);
        }

        int Section(int y, string text)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = Theme.UiCjk(10.5f, FontStyle.Bold);
            l.ForeColor = Theme.Accent;
            l.Bounds = new Rectangle(16, y, 588, 24);
            Controls.Add(l);
            return y + 28;
        }

        TextBox Row(int y, string label, string value) { return Row(y, label, value, null); }

        TextBox Row(int y, string label, string value, string hint)
        {
            Label l = new Label();
            l.Text = label;
            l.Bounds = new Rectangle(16, y + 3, 128, 22);
            l.TextAlign = ContentAlignment.MiddleRight;
            l.ForeColor = Theme.SubText;
            Controls.Add(l);
            TextBox t = new TextBox();
            Theme.StyleInput(t);
            t.Text = value;
            t.Bounds = new Rectangle(150, y, 350, 26);
            Controls.Add(t);
            if (hint != null)
            {
                ToolTip tip = new ToolTip();
                tip.SetToolTip(t, hint);
                Label h = new Label();
                h.Text = hint;
                h.ForeColor = Color.Gray;
                h.Font = new Font("Microsoft YaHei UI", 8);
                h.Bounds = new Rectangle(150, y + 26, 454, 16);
                // Hint sits under the box only when caller leaves room; keep it as tooltip
                // to avoid overlapping the next row.
                h.Visible = false;
                Controls.Add(h);
            }
            return t;
        }

        ComboBox ComboRow(int y, string label, string[] items, string value)
        {
            return ComboRow(y, label, items, value, null);
        }

        ComboBox ComboRow(int y, string label, string[] items, string value, string hint)
        {
            Label l = new Label();
            l.Text = label;
            l.Bounds = new Rectangle(16, y + 3, 128, 22);
            l.TextAlign = ContentAlignment.MiddleRight;
            l.ForeColor = Theme.SubText;
            Controls.Add(l);
            ComboBox c = new ComboBox();
            Theme.StyleInput(c);
            c.DropDownStyle = ComboBoxStyle.DropDownList;
            c.Items.AddRange(items);
            int idx = Array.IndexOf(items, value);
            c.SelectedIndex = idx >= 0 ? idx : 0;
            c.Bounds = new Rectangle(150, y, 350, 26);
            Controls.Add(c);
            if (hint != null)
            {
                ToolTip tip = new ToolTip();
                tip.SetToolTip(c, hint);
            }
            return c;
        }

        Config Collect()
        {
            Config c = Config.Load();
            c.Set("hotkey_region", hotkeyRegion.Text);
            c.Set("hotkey_full", hotkeyFull.Text);
            c.Set("save_dir", saveDir.Text);
            c.Set("image_format", imageFormat.SelectedItem.ToString());
            c.Set("ocr_order", ocrOrder.SelectedItem.ToString());
            c.Set("ocrspace_key", ocrspaceKey.Text.Length > 0 ? ocrspaceKey.Text : "helloworld");
            c.Set("ocr_language", ocrLanguage.SelectedItem.ToString());
            c.Set("translate_provider", translateProvider.SelectedItem.ToString());
            c.Set("target_language", targetLanguage.SelectedItem.ToString());
            c.Set("mymemory_email", mymemoryEmail.Text);
            c.Set("ai_base_url", aiBase.Text);
            c.Set("ai_model", aiModel.Text);
            c.Set("ai_api_key", aiKey.Text);
            c.Set("theme", themeMode.SelectedItem.ToString());
            c.Set("translate_mode", translateMode.SelectedItem.ToString());
            c.Set("ocr_preload", ocrPreload.Checked ? "1" : "0");
            c.Set("ocr_parallel", ocrParallel.Checked ? "1" : "0");
            c.Set("autostart", autostart.Checked ? "1" : "0");
            c.Set("first_run_done", "1");
            return c;
        }

        void SaveSettings()
        {
            uint mod, vk;
            if (!HotkeyUtil.TryParse(hotkeyRegion.Text, out mod, out vk) ||
                !HotkeyUtil.TryParse(hotkeyFull.Text, out mod, out vk))
            {
                MessageBox.Show("热键格式不对，示例：Ctrl+Shift+A", "SnipRelay 设置",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            try
            {
                string path = Collect().Save();
                status.Text = "已保存到：" + path;
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show("保存失败：" + ex.Message, "SnipRelay 设置",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void TestTranslate()
        {
            Config c = Collect();
            status.Text = "正在测试翻译…";
            Thread t = new Thread(delegate()
            {
                string msg;
                try
                {
                    TranslateResult r = TranslateService.Translate(
                        "Hello, this is a SnipRelay translation test.", c);
                    msg = "测试成功（" + r.Provider + "）：" + r.Text;
                }
                catch (Exception ex) { msg = "测试失败：" + ex.Message; }
                try
                {
                    BeginInvoke((MethodInvoker)delegate { status.Text = msg; });
                }
                catch { }
            });
            t.IsBackground = true;
            t.Start();
        }
    }
}
