using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SnipRelay
{
    // Modern flat theme: dark/light following Windows, teal accent.
    static class Theme
    {
        public static bool Dark;
        public static Color Bg, Card, CardBorder, Text, SubText, Accent, AccentText;
        public static Color BtnBg, BtnHover, InputBg, SelBg;

        public static void Init(Config cfg)
        {
            string mode = cfg.Get("theme", "auto").ToLowerInvariant();
            if (mode == "dark") Dark = true;
            else if (mode == "light") Dark = false;
            else
            {
                Dark = false;
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(
                        @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    {
                        object v = k != null ? k.GetValue("AppsUseLightTheme") : null;
                        if (v is int && (int)v == 0) Dark = true;
                    }
                }
                catch { }
            }
            if (Dark)
            {
                Bg = Color.FromArgb(24, 26, 32);
                Card = Color.FromArgb(33, 36, 45);
                CardBorder = Color.FromArgb(52, 57, 70);
                Text = Color.FromArgb(238, 240, 244);
                SubText = Color.FromArgb(158, 165, 178);
                BtnBg = Color.FromArgb(42, 46, 58);
                BtnHover = Color.FromArgb(56, 62, 78);
                InputBg = Color.FromArgb(28, 30, 38);
                SelBg = Color.FromArgb(45, 212, 191);
            }
            else
            {
                Bg = Color.FromArgb(243, 245, 248);
                Card = Color.White;
                CardBorder = Color.FromArgb(222, 227, 234);
                Text = Color.FromArgb(28, 32, 40);
                SubText = Color.FromArgb(104, 112, 126);
                BtnBg = Color.White;
                BtnHover = Color.FromArgb(232, 247, 244);
                InputBg = Color.White;
                SelBg = Color.FromArgb(13, 148, 136);
            }
            Accent = Color.FromArgb(13, 148, 136);
            AccentText = Color.White;
        }

        public static Font Ui(float size) { return new Font("Segoe UI", size); }
        public static Font Ui(float size, FontStyle st) { return new Font("Segoe UI", size, st); }
        // Chinese-capable UI font; Segoe UI falls back for CJK on Windows.
        public static Font UiCjk(float size) { return new Font("Microsoft YaHei UI", size); }
        public static Font UiCjk(float size, FontStyle st) { return new Font("Microsoft YaHei UI", size, st); }
        public static Font IconFont(float size)
        {
            try { return new Font("Segoe MDL2 Assets", size); }
            catch { return new Font("Segoe UI Symbol", size); }
        }

        public static void Apply(Form f)
        {
            f.BackColor = Bg;
            f.ForeColor = Text;
            f.Font = UiCjk(9);
        }

        public static GraphicsPath Rounded(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            int d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void StyleInput(Control c)
        {
            c.BackColor = InputBg;
            c.ForeColor = Text;
            TextBox tb = c as TextBox;
            if (tb != null) tb.BorderStyle = BorderStyle.FixedSingle;
            ComboBox cb = c as ComboBox;
            if (cb != null) cb.FlatStyle = FlatStyle.Flat;
        }

        public static void StyleMenu(ContextMenuStrip m)
        {
            m.BackColor = Card;
            m.ForeColor = Text;
            m.Font = UiCjk(9);
            m.Renderer = new ThemedMenuRenderer();
            m.ShowImageMargin = false;
        }
    }

    class ThemedMenuRenderer : ToolStripProfessionalRenderer
    {
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            Rectangle r = new Rectangle(2, 0, e.Item.Width - 4, e.Item.Height);
            using (GraphicsPath p = Theme.Rounded(r, 6))
            using (SolidBrush b = new SolidBrush(e.Item.Selected ? Theme.BtnHover : Theme.Card))
                e.Graphics.FillPath(b, p);
        }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using (Pen p = new Pen(Theme.CardBorder))
                e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using (Pen p = new Pen(Theme.CardBorder))
                e.Graphics.DrawLine(p, 8, e.Item.Height / 2, e.Item.Width - 8, e.Item.Height / 2);
        }
    }

    // Rounded flat button with optional MDL2 icon glyph + label.
    class UiButton : Control
    {
        public string Glyph = "";
        public bool Primary;
        public bool Toggled;
        bool hover, down;

        public UiButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            Font = Theme.UiCjk(9);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            Color fill = Primary || Toggled ? Theme.Accent
                       : down ? Theme.BtnHover
                       : hover ? Theme.BtnHover : Theme.BtnBg;
            using (GraphicsPath p = Theme.Rounded(r, 8))
            {
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
                if (!Primary && !Toggled)
                    using (Pen pen = new Pen(Theme.CardBorder)) g.DrawPath(pen, p);
            }
            Color fg = Primary || Toggled ? Theme.AccentText : Theme.Text;
            using (SolidBrush fb = new SolidBrush(fg))
            {
                float x = 0;
                SizeF labelSize = g.MeasureString(Text, Font);
                float glyphW = 0;
                if (Glyph.Length > 0)
                {
                    using (Font gf = Theme.IconFont(11))
                        glyphW = g.MeasureString(Glyph, gf).Width + 4;
                }
                x = (Width - labelSize.Width - glyphW) / 2;
                if (Glyph.Length > 0)
                {
                    using (Font gf = Theme.IconFont(11))
                    {
                        SizeF gs = g.MeasureString(Glyph, gf);
                        g.DrawString(Glyph, gf, fb, x, (Height - gs.Height) / 2);
                    }
                    x += glyphW;
                }
                g.DrawString(Text, Font, fb, x, (Height - labelSize.Height) / 2);
            }
        }
    }

    // Rounded card container for settings sections.
    class CardPanel : Panel
    {
        public string Title = "";
        public CardPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
        }
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath p = Theme.Rounded(r, 10))
            {
                using (SolidBrush b = new SolidBrush(Theme.Card)) g.FillPath(b, p);
                using (Pen pen = new Pen(Theme.CardBorder)) g.DrawPath(pen, p);
            }
            if (Title.Length > 0)
            {
                using (Font f = Theme.UiCjk(10, FontStyle.Bold))
                using (SolidBrush b = new SolidBrush(Theme.Text))
                    g.DrawString(Title, f, b, 16, 10);
                using (SolidBrush b = new SolidBrush(Theme.Accent))
                    g.FillRectangle(b, 16, 34, 28, 3);
            }
        }
    }
}
