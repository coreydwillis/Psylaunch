// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Psylaunch.Shell
{
    enum Ink { Primary, Secondary, Tertiary, Disabled, Accent, Good, Warn, Bad, OnHero }

    static class Theme
    {
        public static readonly bool Win11 = Environment.OSVersion.Version.Major >= 10 && Environment.OSVersion.Version.Build >= 22000;
        public static string Forced = "";
        static Color? _accentOverride;
        public static bool Dark { get; private set; }
        public static bool HighContrast { get; private set; }

        public static Color Window, Card, CardLit, CardStroke, Divider;
        public static Color Control, ControlHover, ControlPressed, ControlDisabled, ControlStroke, ControlStrokeBottom;
        public static Color StrongStroke, SwitchOff, Thumb, InputActive;
        public static Color Text, TextSecondary, TextTertiary, TextDisabled;
        public static Color Accent, AccentHover, AccentPressed, AccentDisabled, OnAccent, OnAccentDisabled, AccentText, Selection;
        public static Color NavHover, NavSelected, NavPressed;
        public static Color Good, Warn, Bad, InfoBack;

        static readonly float SystemScale = GetScreenScale();
        public static float ScreenScale { get; private set; }
        public static float Scale = SystemScale;
        public static bool HasCliScaleOverride { get; private set; }

        public static Font Caption, Body, BodyStrong, Subtitle, Title, Mono, Icon16, Icon12;

        public const string GlyphDisplay = "\uE7F4", GlyphGamepad = "\uE7FC",
            GlyphSettings = "\uE713", GlyphInfo = "\uE946", GlyphPlay = "\uE768",
            GlyphFolder = "\uE838", GlyphChevronDown = "\uE70D", GlyphChevronRight = "\uE76C",
            GlyphGlobe = "\uE774", GlyphPeople = "\uE716", GlyphHome = "\uE80F",
            GlyphSearch = "\uE721", GlyphUp = "\uE70E", GlyphDown = "\uE70D",
            GlyphGraphics = "\uE790", GlyphAudio = "\uE767", GlyphKeyboard = "\uE765",
            GlyphAccessibility = "\uE776", GlyphFixes = "\uE90F", GlyphCheats = "\uE734",
            GlyphMods = "\uE74C", GlyphMuseum = "\uEB9F";

        public static string IconGlyph(string icon)
        {
            switch (icon)
            {
                case "home": return GlyphHome;
                case "display": return GlyphDisplay;
                case "graphics": return GlyphGraphics;
                case "audio": return GlyphAudio;
                case "controller": return GlyphGamepad;
                case "keyboard": return GlyphKeyboard;
                case "accessibility": return GlyphAccessibility;
                case "gameplay": return GlyphGamepad;
                case "fixes": return GlyphFixes;
                case "cheats": return GlyphCheats;
                case "mods": return GlyphMods;
                case "launch": return GlyphPlay;
                case "people": return GlyphPeople;
                case "globe": return GlyphGlobe;
                case "museum": return GlyphMuseum;
                case "info": return GlyphInfo;
                case "settings": return GlyphSettings;
                default: return GlyphInfo;
            }
        }

        static Theme()
        {
            ScreenScale = SystemScale;
            float? cli = GetCliScale();
            if (cli.HasValue) ApplyScale(cli.Value, true);
            else ApplyScale(SystemScale, false);
            Load();
        }

        public static Color? TryParseHex(string hex)
        {
            if (string.IsNullOrEmpty(hex) || hex.Length != 7 || hex[0] != '#') return null;
            int rgb;
            if (!int.TryParse(hex.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb)) return null;
            return Color.FromArgb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
        }

        public static void SetAccentOverride(string hex)
        {
            _accentOverride = TryParseHex(hex);
            ApplyAccentOverride();
        }

        static void ApplyAccentOverride()
        {
            if (HighContrast || !_accentOverride.HasValue) return;
            var a = _accentOverride.Value;
            Accent = a;
            AccentHover = Blend(a, Dark ? Color.White : Color.Black, 0.10);
            AccentPressed = Blend(a, Dark ? Color.Black : Color.White, 0.12);
            double lum = 0.2126 * a.R + 0.7152 * a.G + 0.0722 * a.B;
            OnAccent = lum > 140 ? Color.Black : Color.White;
            AccentText = a;
            Selection = Blend(a, Card, Dark ? 0.22 : 0.14);
        }

        public static void SetThemeOverride(string theme)
        {
            string t = (theme ?? "").ToLowerInvariant();
            Forced = (t == "light" || t == "dark") ? t : "";
            Load();
            ApplyAccentOverride();
        }

        public static void ApplyScale(float scale, bool lockOverride = true)
        {
            if (scale < 1f) scale = 1f;
            if (scale > 4f) scale = 4f;
            if (lockOverride) HasCliScaleOverride = true;
            Scale = scale;
            RebuildFonts();
        }

        public static bool UpdateMonitorDpi(int dpi)
        {
            float monitorScale = Math.Max(1f, Math.Min(4f, dpi / 96f));
            ScreenScale = monitorScale;
            if (HasCliScaleOverride || Math.Abs(Scale - monitorScale) < 0.01f)
                return false;
            ApplyScale(monitorScale, false);
            return true;
        }

        static float GetScreenScale()
        {
            try
            {
                using (var g = Graphics.FromHwnd(IntPtr.Zero))
                    return Math.Max(1f, g.DpiX / 96f);
            }
            catch (Exception) { return 1f; }
        }

        static float? GetCliScale()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a.StartsWith("/scale=", StringComparison.OrdinalIgnoreCase))
                {
                    float v;
                    if (float.TryParse(a.Substring(7), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= 1f && v <= 4f)
                        return v;
                }
                else if (string.Equals(a, "--scale", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    float v;
                    if (float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= 1f && v <= 4f)
                        return v;
                }
            }
            return null;
        }

        static void RebuildFonts()
        {
            var smallFaces = Win11 ? new[] { "Segoe UI Variable Small", "Segoe UI" } : new[] { "Segoe UI" };
            var textFaces = Win11 ? new[] { "Segoe UI Variable Text", "Segoe UI" } : new[] { "Segoe UI" };
            var strongFaces = Win11 ? new[] { "Segoe UI Variable Text Semibold", "Segoe UI Semibold", "Segoe UI" } : new[] { "Segoe UI Semibold", "Segoe UI" };
            var dispFaces = Win11 ? new[] { "Segoe UI Variable Display Semibold", "Segoe UI Semibold", "Segoe UI" } : new[] { "Segoe UI Semibold", "Segoe UI" };
            Caption = Pick(8.5f, FontStyle.Regular, smallFaces);
            Body = Pick(9.75f, FontStyle.Regular, textFaces);
            BodyStrong = Pick(9.75f, FontStyle.Bold, strongFaces);
            Subtitle = Pick(13.5f, FontStyle.Bold, dispFaces);
            Title = Pick(18f, FontStyle.Bold, dispFaces);
            Mono = Pick(8.5f, FontStyle.Regular, "Cascadia Mono", "Consolas");
            Icon16 = Icons(11.5f);
            Icon12 = Icons(9f);
        }

        public static Font Icons(float size)
        {
            return Pick(size, FontStyle.Regular, Win11 ? new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" } : new[] { "Segoe MDL2 Assets" });
        }

        static Font Pick(float size, FontStyle style, params string[] names)
        {
            float scaled = size * (Scale / SystemScale);
            foreach (var name in names)
            {
                try
                {
                    using (var probe = new Font(name, scaled, style))
                        if (string.Equals(probe.Name, name, StringComparison.OrdinalIgnoreCase))
                            return new Font(name, scaled, style);
                }
                catch (Exception) { }
            }
            return new Font(FontFamily.GenericSansSerif, scaled, style);
        }

        public static void Load()
        {
            HighContrast = SystemInformation.HighContrast;
            var accent = AccentPalette();
            if (HighContrast) LoadHighContrast();
            else
            {
                Dark = Forced == "dark" || (Forced != "light" && !AppsUseLightTheme());
                if (Dark) LoadDark(accent);
                else LoadLight(accent);
            }
        }

        static void LoadLight(Color[] a)
        {
            Window = Hex(0xF3F3F3);
            Card = Hex(0xFBFBFB);
            CardLit = Hex(0xF5F5F5);
            CardStroke = Hex(0xE2E2E2);
            Divider = Hex(0xE5E5E5);
            Control = Hex(0xFDFDFD);
            ControlHover = Hex(0xF4F4F4);
            ControlPressed = Hex(0xECECEC);
            ControlDisabled = Hex(0xF5F5F5);
            ControlStroke = Hex(0xDEDEDE);
            ControlStrokeBottom = Hex(0xC6C6C6);
            StrongStroke = Hex(0x8A8A8A);
            SwitchOff = Hex(0xF0F0F0);
            Thumb = Hex(0xFFFFFF);
            InputActive = Hex(0xFFFFFF);
            Text = Hex(0x1A1A1A);
            TextSecondary = Hex(0x555555);
            TextTertiary = Hex(0x767676);
            TextDisabled = Hex(0x9E9E9E);
            Accent = a[4];
            AccentHover = Blend(Accent, Window, 0.90);
            AccentPressed = Blend(Accent, Window, 0.80);
            AccentDisabled = Hex(0xBFBFBF);
            OnAccent = Color.White;
            OnAccentDisabled = Color.White;
            AccentText = a[5];
            Selection = Blend(a[3], Card, 0.16);
            NavHover = Hex(0xEAEAEA);
            NavSelected = Hex(0xE4E4E4);
            NavPressed = Hex(0xDDDDDD);
            Good = Hex(0x0F7B0F);
            Warn = Hex(0x9D5D00);
            Bad = Hex(0xC42B1C);
            InfoBack = Hex(0xEAEFF6);
        }

        static void LoadDark(Color[] a)
        {
            Window = Hex(0x202020);
            Card = Hex(0x2B2B2B);
            CardLit = Hex(0x333333);
            CardStroke = Hex(0x383838);
            Divider = Hex(0x363636);
            Control = Hex(0x323232);
            ControlHover = Hex(0x3B3B3B);
            ControlPressed = Hex(0x282828);
            ControlDisabled = Hex(0x2A2A2A);
            ControlStroke = Hex(0x424242);
            ControlStrokeBottom = Hex(0x333333);
            StrongStroke = Hex(0x9A9A9A);
            SwitchOff = Hex(0x262626);
            Thumb = Hex(0xB8B8B8);
            InputActive = Hex(0x1D1D1D);
            Text = Hex(0xFFFFFF);
            TextSecondary = Hex(0xCFCFCF);
            TextTertiary = Hex(0x9E9E9E);
            TextDisabled = Hex(0x717171);
            Accent = a[1];
            AccentHover = Blend(Accent, Window, 0.90);
            AccentPressed = Blend(Accent, Window, 0.80);
            AccentDisabled = Hex(0x434343);
            OnAccent = Color.Black;
            OnAccentDisabled = Hex(0x878787);
            AccentText = a[0];
            Selection = Blend(a[1], Card, 0.22);
            NavHover = Hex(0x2A2A2A);
            NavSelected = Hex(0x333333);
            NavPressed = Hex(0x262626);
            Good = Hex(0x6CCB5F);
            Warn = Hex(0xFCE100);
            Bad = Hex(0xFF99A4);
            InfoBack = Hex(0x283242);
        }

        static void LoadHighContrast()
        {
            var bg = SystemColors.Window;
            Dark = bg.GetBrightness() < 0.5f;
            Window = Card = CardLit = Control = ControlHover = ControlPressed = ControlDisabled = SwitchOff = Thumb = InputActive = bg;
            NavHover = NavSelected = NavPressed = InfoBack = bg;
            CardStroke = Divider = ControlStroke = ControlStrokeBottom = StrongStroke = SystemColors.WindowText;
            Text = TextSecondary = TextTertiary = SystemColors.WindowText;
            TextDisabled = SystemColors.GrayText;
            Accent = AccentHover = AccentPressed = SystemColors.Highlight;
            AccentDisabled = SystemColors.GrayText;
            OnAccent = SystemColors.HighlightText;
            OnAccentDisabled = bg;
            AccentText = SystemColors.HotTrack;
            Selection = SystemColors.Highlight;
            Good = Warn = Bad = SystemColors.WindowText;
        }

        static bool AppsUseLightTheme()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    var v = k == null ? null : k.GetValue("AppsUseLightTheme");
                    return !(v is int) || (int)v != 0;
                }
            }
            catch (Exception) { return true; }
        }

        static Color[] AccentPalette()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent"))
                {
                    var b = k == null ? null : k.GetValue("AccentPalette") as byte[];
                    if (b != null && b.Length >= 28)
                    {
                        var p = new Color[7];
                        for (int i = 0; i < 7; i++)
                            p[i] = Color.FromArgb(255, b[i * 4], b[i * 4 + 1], b[i * 4 + 2]);
                        return p;
                    }
                }
            }
            catch (Exception) { }
            return new[] { Hex(0x99EBFF), Hex(0x4CC2FF), Hex(0x0091F8), Hex(0x0078D4), Hex(0x0067C0), Hex(0x003E92), Hex(0x001A68) };
        }

        public static Color InkColor(Ink ink)
        {
            switch (ink)
            {
                case Ink.Secondary: return TextSecondary;
                case Ink.Tertiary: return TextTertiary;
                case Ink.Disabled: return TextDisabled;
                case Ink.Accent: return AccentText;
                case Ink.Good: return Good;
                case Ink.Warn: return Warn;
                case Ink.Bad: return Bad;
                case Ink.OnHero: return Color.White;
                default: return Text;
            }
        }

        public static Color Hex(int v) { return Color.FromArgb(255, (v >> 16) & 255, (v >> 8) & 255, v & 255); }

        public static Color Blend(Color a, Color b, double t)
        {
            return Color.FromArgb(255, (int)Math.Round(a.R * t + b.R * (1 - t)), (int)Math.Round(a.G * t + b.G * (1 - t)), (int)Math.Round(a.B * t + b.B * (1 - t)));
        }

        public static int S(float v) { return (int)Math.Round(v * Scale); }
        public static float ControlRadius { get { return Win11 && !HighContrast ? 4f * Scale : 2f * Scale; } }
        public static float OverlayRadius { get { return Win11 && !HighContrast ? 8f * Scale : 2f * Scale; } }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
            if (d < 1f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void DrawSurface(Graphics g, RectangleF r, float radius, Color fill, Color? stroke)
        {
            if (r.Width <= 1 || r.Height <= 1) return;
            var sm = g.SmoothingMode;
            g.SmoothingMode = radius > 0 ? SmoothingMode.AntiAlias : SmoothingMode.None;
            var inner = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f);
            using (var path = Round(inner, radius))
            {
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                if (stroke.HasValue)
                    using (var pen = new Pen(stroke.Value)) g.DrawPath(pen, path);
            }
            g.SmoothingMode = sm;
        }

        public static void DrawGlyph(Graphics g, string glyph, Font font, Rectangle r, Color color)
        {
            TextRenderer.DrawText(g, glyph, font, r, color,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public static void StyleFrame(Form form)
        {
            if (!form.IsHandleCreated) return;
            try
            {
                int dark = Dark ? 1 : 0;
                if (DwmSetWindowAttribute(form.Handle, 20, ref dark, 4) != 0)
                    DwmSetWindowAttribute(form.Handle, 19, ref dark, 4);
            }
            catch (Exception) { }
        }

        public static void StyleMenu(ContextMenuStrip menu)
        {
            if (menu == null) return;
            menu.BackColor = Card;
            menu.ForeColor = Text;
            menu.RenderMode = ToolStripRenderMode.Professional;
            menu.Renderer = new ThemeMenuRenderer();
            foreach (ToolStripItem item in menu.Items)
            {
                item.BackColor = Card;
                item.ForeColor = Text;
            }
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hWnd, string pszSubAppName, string pszSubIdList);

        public static void StyleScrollbars(Control c)
        {
            if (c == null) return;
            if (!c.IsHandleCreated) return;
            try { SetWindowTheme(c.Handle, Dark ? "DarkMode_Explorer" : "Explorer", null); }
            catch (Exception) { }
        }

        public static void RefreshControls(Control root)
        {
            if (root == null) return;
#if !PSYLAUNCH_SETUP
            var card = root as RowCard;
            if (card != null)
            {
                card.BackColor = Card;
                if (card.SubPanel != null) card.SubPanel.BackColor = Card;
            }
#endif
            var ftb = root as FluentTextBox;
            if (ftb != null)
            {
                ftb.RefreshTheme();
            }
            else if (root is ListBox)
            {
                root.BackColor = Card;
                root.ForeColor = Text;
                StyleScrollbars(root);
            }
            else if (root is TextBox || root is ComboBox || root is NumericUpDown)
            {
                root.BackColor = InputActive;
                root.ForeColor = Text;
            }
            else if (root is InfoBar)
            {
                root.BackColor = InfoBack;
            }
#if !PSYLAUNCH_SETUP
            else if (root is Panel && !(root is RowCard))
            {
                // Panels whose colors were set explicitly at creation (Window/Card/Divider)
                // are handled by the caller's role map; sub-panels inside RowCard stay Card,
                // and ordered-list rows nested inside a RowCard sub-panel stay CardLit.
                if (root.Parent is RowCard) root.BackColor = Card;
                else if (root.Parent != null && root.Parent.Parent is RowCard) root.BackColor = CardLit;
                var sp = root as ScrollableControl;
                if (sp != null && sp.AutoScroll) StyleScrollbars(root);
            }
#else
            else if (root is Panel)
            {
                var sp = root as ScrollableControl;
                if (sp != null && sp.AutoScroll) StyleScrollbars(root);
            }
#endif
            foreach (Control child in root.Controls)
                RefreshControls(child);
        }

        sealed class ThemeMenuColorTable : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return Card; } }
            public override Color MenuBorder { get { return Divider; } }
            public override Color MenuItemBorder { get { return Divider; } }
            public override Color MenuItemSelected { get { return CardLit; } }
            public override Color MenuItemSelectedGradientBegin { get { return CardLit; } }
            public override Color MenuItemSelectedGradientEnd { get { return CardLit; } }
            public override Color MenuItemPressedGradientBegin { get { return CardLit; } }
            public override Color MenuItemPressedGradientEnd { get { return CardLit; } }
            public override Color ImageMarginGradientBegin { get { return Card; } }
            public override Color ImageMarginGradientMiddle { get { return Card; } }
            public override Color ImageMarginGradientEnd { get { return Card; } }
            public override Color SeparatorDark { get { return Divider; } }
            public override Color SeparatorLight { get { return Divider; } }
        }

        sealed class ThemeMenuRenderer : ToolStripProfessionalRenderer
        {
            public ThemeMenuRenderer() : base(new ThemeMenuColorTable())
            {
                RoundedEdges = false;
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Enabled ? Text : TextDisabled;
                base.OnRenderItemText(e);
            }

            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                int y = e.Item.Height / 2;
                using (var pen = new Pen(Divider))
                    e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
            }
        }
    }

    class InkLabel : Label
    {
        public Ink Ink { get; set; }
        public InkLabel()
        {
            Ink = Ink.Primary;
            UseMnemonic = false;
            BackColor = Color.Transparent;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            ForeColor = Theme.InkColor(Ink);
            var flags = TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak;
            if (TextAlign == ContentAlignment.MiddleRight || TextAlign == ContentAlignment.TopRight)
                flags |= TextFormatFlags.Right;
            if (TextAlign == ContentAlignment.MiddleCenter || TextAlign == ContentAlignment.TopCenter)
                flags |= TextFormatFlags.HorizontalCenter;
            if (TextAlign == ContentAlignment.MiddleLeft || TextAlign == ContentAlignment.MiddleCenter || TextAlign == ContentAlignment.MiddleRight)
                flags |= TextFormatFlags.VerticalCenter;
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor, flags);
        }
    }

    class FluentButton : Control
    {
        bool _accent;
        public bool Accent
        {
            get { return _accent; }
            set { if (_accent != value) { _accent = value; Invalidate(); } }
        }
        bool hover, down;

        public FluentButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
            Font = Theme.Body;
            Cursor = Cursors.Hand;
            TabStop = true;
            Height = Theme.S(32);
        }

        public void PerformClick() { if (Enabled) OnClick(EventArgs.Empty); }

        public int IdealWidth(int minLogical = 72)
        {
            var sz = TextRenderer.MeasureText(Text ?? "", Font, new Size(int.MaxValue, Height), TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            return Math.Max(Theme.S(minLogical), sz.Width + Theme.S(24));
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { down = true; Focus(); Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { if (down) { down = false; Invalidate(); } base.OnMouseUp(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { OnClick(EventArgs.Empty); e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color fill, fg;
            Color? stroke = null;
            if (!Enabled)
            {
                fill = Accent ? Theme.AccentDisabled : Theme.ControlDisabled;
                fg = Accent ? Theme.OnAccentDisabled : Theme.TextDisabled;
                stroke = Accent ? (Color?)null : Theme.ControlStroke;
            }
            else if (Accent)
            {
                fill = down ? Theme.AccentPressed : hover ? Theme.AccentHover : Theme.Accent;
                fg = Theme.OnAccent;
            }
            else
            {
                fill = down ? Theme.ControlPressed : hover ? Theme.ControlHover : Theme.Control;
                fg = Theme.Text;
                stroke = Theme.ControlStroke;
            }
            Theme.DrawSurface(e.Graphics, ClientRectangle, Theme.ControlRadius, fill, stroke);
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    class NavItem : Control
    {
        public string PageId { get; set; }
        public string Glyph { get; set; }
        public bool Selected { get; set; }
        public bool DesiredVisible { get; set; }
        bool hover;

        public NavItem()
        {
            DesiredVisible = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
            Font = Theme.Body;
            Height = Theme.S(38);
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        public void PerformClick() { if (Enabled) OnClick(EventArgs.Empty); }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { OnClick(EventArgs.Empty); e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Window);
            if (Selected || hover)
                Theme.DrawSurface(e.Graphics, ClientRectangle, Theme.ControlRadius, Selected ? Theme.NavSelected : Theme.NavHover, null);
            if (Selected)
            {
                int barH = Theme.S(16);
                using (var b = new SolidBrush(Theme.Accent))
                    e.Graphics.FillRectangle(b, Theme.S(3), (Height - barH) / 2, Theme.S(3), barH);
            }
            Color fg = Selected ? Theme.Text : Theme.TextSecondary;
            Theme.DrawGlyph(e.Graphics, Glyph ?? Theme.GlyphSettings, Theme.Icon16, new Rectangle(Theme.S(10), 0, Theme.S(24), Height), fg);
            TextRenderer.DrawText(e.Graphics, Text, Selected ? Theme.BodyStrong : Theme.Body,
                new Rectangle(Theme.S(38), 0, Math.Max(10, Width - Theme.S(46)), Height), fg,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    class ToggleSwitch : CheckBox
    {
        public string OnText { get; set; }
        public string OffText { get; set; }
        bool hover;

        public ToggleSwitch()
        {
            OnText = "On";
            OffText = "Off";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Size = new Size(Theme.S(84), Theme.S(28));
            Cursor = Cursors.Hand;
            Font = Theme.Body;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            int swW = Theme.S(40), swH = Theme.S(20);
            int sy = (Height - swH) / 2;
            int sx = Width - swW;
            var track = new RectangleF(sx, sy, swW, swH);
            Color fill = Checked ? (Enabled ? (hover ? Theme.AccentHover : Theme.Accent) : Theme.AccentDisabled) : (hover && Enabled ? Theme.CardLit : Theme.SwitchOff);
            Color? stroke = Checked ? (Color?)null : (Enabled ? Theme.StrongStroke : Theme.TextDisabled);
            Theme.DrawSurface(e.Graphics, track, swH / 2f, fill, stroke);
            int d = Theme.S(12);
            int tx = Checked ? sx + swW - d - Theme.S(4) : sx + Theme.S(4);
            int ty = sy + (swH - d) / 2;
            using (var b = new SolidBrush(Checked ? Theme.OnAccent : Theme.Thumb))
            {
                var sm = e.Graphics.SmoothingMode;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.FillEllipse(b, tx, ty, d, d);
                e.Graphics.SmoothingMode = sm;
            }
            string lbl = Checked ? OnText : OffText;
            TextRenderer.DrawText(e.Graphics, lbl, Theme.Caption, new Rectangle(0, 0, sx - Theme.S(6), Height),
                Enabled ? Theme.TextSecondary : Theme.TextDisabled,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    sealed class FluentSlider : Control
    {
        int _min;
        int _max = 100;
        int _val;
        bool _hover;
        bool _dragging;

        public event EventHandler ValueChanging;
        public event EventHandler ValueCommitted;

        public FluentSlider()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
            Size = new Size(Theme.S(160), Theme.S(28));
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        public int Minimum
        {
            get { return _min; }
            set { _min = value; if (_max < _min) _max = _min; Value = _val; }
        }

        public int Maximum
        {
            get { return _max; }
            set { _max = Math.Max(_min, value); Value = _val; }
        }

        public int Value
        {
            get { return _val; }
            set
            {
                int clamped = Math.Max(_min, Math.Min(_max, value));
                if (clamped == _val) return;
                _val = clamped;
                Invalidate();
            }
        }

        public void CommitDelta(int delta)
        {
            int next = Math.Max(_min, Math.Min(_max, _val + delta));
            if (next == _val) return;
            _val = next;
            Invalidate();
            if (ValueChanging != null) ValueChanging(this, EventArgs.Empty);
            if (ValueCommitted != null) ValueCommitted(this, EventArgs.Empty);
        }

        int ValueFromX(int x)
        {
            int pad = Theme.S(9);
            int span = Math.Max(1, Width - pad * 2);
            double frac = (double)(x - pad) / span;
            if (frac < 0.0) frac = 0.0;
            if (frac > 1.0) frac = 1.0;
            return _min + (int)Math.Round(frac * (_max - _min));
        }

        void UpdateFromPointer(int x)
        {
            int next = ValueFromX(x);
            if (next != _val)
            {
                _val = next;
                Invalidate();
                Update();
                if (ValueChanging != null) ValueChanging(this, EventArgs.Empty);
            }
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (Enabled && e.Button == MouseButtons.Left)
            {
                Focus();
                _dragging = true;
                Capture = true;
                UpdateFromPointer(e.X);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging && Enabled) UpdateFromPointer(e.X);
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_dragging)
            {
                _dragging = false;
                Capture = false;
                Invalidate();
                if (ValueCommitted != null) ValueCommitted(this, EventArgs.Empty);
            }
            base.OnMouseUp(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (Enabled)
            {
                int delta = 0;
                if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Down) delta = -1;
                else if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Up) delta = 1;
                else if (e.KeyCode == Keys.PageDown) delta = -Math.Max(1, (_max - _min) / 10);
                else if (e.KeyCode == Keys.PageUp) delta = Math.Max(1, (_max - _min) / 10);
                else if (e.KeyCode == Keys.Home) delta = _min - _val;
                else if (e.KeyCode == Keys.End) delta = _max - _val;
                if (delta != 0)
                {
                    int next = Math.Max(_min, Math.Min(_max, _val + delta));
                    if (next != _val)
                    {
                        _val = next;
                        Invalidate();
                        if (ValueChanging != null) ValueChanging(this, EventArgs.Empty);
                        if (ValueCommitted != null) ValueCommitted(this, EventArgs.Empty);
                    }
                    e.Handled = true;
                    return;
                }
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            var sm = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

            int pad = Theme.S(9);
            int trackH = Math.Max(Theme.S(4), 4);
            int cy = Height / 2;
            int trackW = Math.Max(10, Width - pad * 2);
            double frac = _max > _min ? (double)(_val - _min) / (_max - _min) : 0.0;
            int thumbX = pad + (int)Math.Round(frac * trackW);

            var bgRect = new RectangleF(pad, cy - trackH / 2f, trackW, trackH);
            Theme.DrawSurface(e.Graphics, bgRect, trackH / 2f, Theme.SwitchOff, null);

            if (thumbX > pad)
            {
                Color accentCol = Enabled ? (_dragging || _hover ? Theme.AccentHover : Theme.Accent) : Theme.AccentDisabled;
                var fillRect = new RectangleF(pad, cy - trackH / 2f, thumbX - pad, trackH);
                Theme.DrawSurface(e.Graphics, fillRect, trackH / 2f, accentCol, null);
            }

            int outerD = _dragging ? Theme.S(18) : (_hover ? Theme.S(16) : Theme.S(14));
            var outerRect = new RectangleF(thumbX - outerD / 2f, cy - outerD / 2f, outerD, outerD);
            using (var ob = new SolidBrush(Theme.CardLit))
            using (var op = new Pen(Theme.StrongStroke, 1f))
            {
                e.Graphics.FillEllipse(ob, outerRect);
                e.Graphics.DrawEllipse(op, outerRect);
            }

            int innerD = _dragging ? Theme.S(10) : Theme.S(8);
            Color dotCol = Enabled ? (_hover || _dragging ? Theme.AccentHover : Theme.Accent) : Theme.AccentDisabled;
            using (var ib = new SolidBrush(dotCol))
            {
                e.Graphics.FillEllipse(ib, thumbX - innerD / 2f, cy - innerD / 2f, innerD, innerD);
            }

            if (Focused)
            {
                var fr = new RectangleF(1f, 1f, Width - 2f, Height - 2f);
                using (var fp = new Pen(Theme.Accent, 1f))
                    e.Graphics.DrawRectangle(fp, fr.X, fr.Y, fr.Width, fr.Height);
            }
            e.Graphics.SmoothingMode = sm;
        }
    }

    class SegmentedControl : Control
    {
        readonly List<string> _labels = new List<string>();
        int _selectedIndex;
        public event EventHandler SelectedIndexChanged;

        public SegmentedControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
            Font = Theme.Body;
            Height = Theme.S(32);
            Cursor = Cursors.Hand;
            TabStop = true;
            AccessibleRole = AccessibleRole.Grouping;
        }

        void SyncAccessibleText()
        {
            Text = (_selectedIndex >= 0 && _selectedIndex < _labels.Count) ? _labels[_selectedIndex] : "";
        }

        public void SetItems(IList<string> labels)
        {
            _labels.Clear();
            _labels.AddRange(labels);
            SyncAccessibleText();
            int w = IdealWidth();
            Size = new Size(w, Theme.S(32));
            Invalidate();
        }

        int[] MeasureSegmentWidths()
        {
            var widths = new int[_labels.Count];
            for (int i = 0; i < _labels.Count; i++)
            {
                var sz = TextRenderer.MeasureText(_labels[i], Theme.BodyStrong, new Size(int.MaxValue, Theme.S(32)), TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                widths[i] = Math.Max(Theme.S(56), sz.Width + Theme.S(20));
            }
            return widths;
        }

        public int IdealWidth()
        {
            int total = 0;
            foreach (int w in MeasureSegmentWidths()) total += w;
            return Math.Max(Theme.S(120), total + Theme.S(4));
        }

        Rectangle[] ComputeSegmentRects(int width, out int totalHeight)
        {
            int n = _labels.Count;
            var rects = new Rectangle[n];
            int rowH = Theme.S(28);
            int pad = Theme.S(2);
            if (n == 0)
            {
                totalHeight = Theme.S(32);
                return rects;
            }
            int innerW = Math.Max(Theme.S(56), width - pad * 2);
            var desired = MeasureSegmentWidths();
            int singleRowTotal = 0;
            foreach (int w in desired) singleRowTotal += w;

            if (singleRowTotal <= innerW)
            {
                int extra = innerW - singleRowTotal;
                int x = pad;
                for (int i = 0; i < n; i++)
                {
                    int add = (i == n - 1) ? extra : (extra / (n - i));
                    extra -= add;
                    int segW = desired[i] + add;
                    rects[i] = new Rectangle(x, pad, segW, rowH);
                    x += segW;
                }
                totalHeight = rowH + pad * 2;
                return rects;
            }

            // Wrap into multiple rows when the available width cannot hold all segments on one line.
            int rx = pad;
            int ry = pad;
            for (int i = 0; i < n; i++)
            {
                int segW = Math.Min(desired[i], innerW);
                if (rx > pad && rx + segW > pad + innerW)
                {
                    rx = pad;
                    ry += rowH;
                }
                rects[i] = new Rectangle(rx, ry, segW, rowH);
                rx += segW;
            }
            totalHeight = ry + rowH + pad;
            return rects;
        }

        public void LayoutForWidth(int maxWidth)
        {
            int targetW = Math.Min(IdealWidth(), Math.Max(Theme.S(80), maxWidth));
            int h;
            ComputeSegmentRects(targetW, out h);
            if (Width != targetW || Height != h)
            {
                Size = new Size(targetW, h);
                Invalidate();
            }
        }

        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set
            {
                if (value < 0) value = 0;
                if (_labels.Count > 0 && value >= _labels.Count) value = _labels.Count - 1;
                if (_selectedIndex != value)
                {
                    _selectedIndex = value;
                    SyncAccessibleText();
                    Invalidate();
                    var h = SelectedIndexChanged;
                    if (h != null) h(this, EventArgs.Empty);
                }
            }
        }

        public void SetSelectedSilent(int idx)
        {
            _selectedIndex = Math.Max(0, Math.Min(Math.Max(0, _labels.Count - 1), idx));
            SyncAccessibleText();
            Invalidate();
        }

        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys code = keyData & Keys.KeyCode;
            if (code == Keys.Left || code == Keys.Right || code == Keys.Up || code == Keys.Down || code == Keys.Home || code == Keys.End)
                return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (_labels.Count > 0)
            {
                if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Up) { SelectedIndex = Math.Max(0, _selectedIndex - 1); e.Handled = true; }
                else if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Down) { SelectedIndex = Math.Min(_labels.Count - 1, _selectedIndex + 1); e.Handled = true; }
                else if (e.KeyCode == Keys.Home) { SelectedIndex = 0; e.Handled = true; }
                else if (e.KeyCode == Keys.End) { SelectedIndex = _labels.Count - 1; e.Handled = true; }
                else if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { SelectedIndex = (_selectedIndex + 1) % _labels.Count; e.Handled = true; }
            }
            base.OnKeyDown(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (_labels.Count > 0)
            {
                int h;
                var rects = ComputeSegmentRects(Width, out h);
                for (int i = 0; i < rects.Length; i++)
                {
                    if (rects[i].Contains(e.Location))
                    {
                        SelectedIndex = i;
                        break;
                    }
                }
            }
            base.OnMouseDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Theme.DrawSurface(e.Graphics, ClientRectangle, Theme.ControlRadius, Theme.ControlDisabled, Focused ? Theme.Accent : Theme.ControlStroke);
            if (_labels.Count == 0) return;
            int h;
            var rects = ComputeSegmentRects(Width, out h);
            for (int i = 0; i < _labels.Count; i++)
            {
                var r = rects[i];
                if (i == _selectedIndex)
                    Theme.DrawSurface(e.Graphics, r, Theme.ControlRadius, Enabled ? Theme.Accent : Theme.AccentDisabled, null);
                Color fg = i == _selectedIndex ? Theme.OnAccent : (Enabled ? Theme.Text : Theme.TextDisabled);
                TextRenderer.DrawText(e.Graphics, _labels[i], i == _selectedIndex ? Theme.BodyStrong : Theme.Body, r, fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
        }
    }

    class InfoBar : Panel
    {
        public string Message { get; set; }
        public readonly FluentButton BtnNotes;
        public readonly FluentButton BtnAction;
        public readonly FluentButton BtnDismiss;
        public event Action NotesClicked;
        public event Action ActionClicked;
        public event Action DismissClicked;

        public InfoBar()
        {
            DoubleBuffered = true;
            Height = Theme.S(48);
            BackColor = Theme.InfoBack;
            BtnNotes = new FluentButton { Text = "", Visible = false };
            BtnAction = new FluentButton { Text = "", Visible = false, Accent = true };
            BtnDismiss = new FluentButton { Text = "", Visible = false };
            BtnNotes.Click += (s, e) => { if (NotesClicked != null) NotesClicked(); };
            BtnAction.Click += (s, e) => { if (ActionClicked != null) ActionClicked(); };
            BtnDismiss.Click += (s, e) => { if (DismissClicked != null) DismissClicked(); };
            Controls.Add(BtnNotes);
            Controls.Add(BtnAction);
            Controls.Add(BtnDismiss);
            Resize += (s, e) => LayoutButtons();
        }

        public void ConfigureButtons(bool showButtons, string notesText, string actionText, string dismissText = null)
        {
            BtnNotes.Visible = showButtons;
            BtnAction.Visible = showButtons;
            BtnDismiss.Visible = showButtons && !string.IsNullOrEmpty(dismissText);
            if (!string.IsNullOrEmpty(notesText)) BtnNotes.Text = notesText;
            if (!string.IsNullOrEmpty(actionText)) BtnAction.Text = actionText;
            if (!string.IsNullOrEmpty(dismissText)) BtnDismiss.Text = dismissText;
            LayoutButtons();
            Invalidate();
        }

        public int MeasureNeededHeight(int width)
        {
            if (!BtnNotes.Visible && !BtnAction.Visible && !BtnDismiss.Visible) return Theme.S(48);
            int wrapThreshold = BtnDismiss.Visible ? Theme.S(600) : Theme.S(520);
            return width < wrapThreshold ? Theme.S(84) : Theme.S(48);
        }

        void LayoutButtons()
        {
            if (!BtnNotes.Visible && !BtnAction.Visible && !BtnDismiss.Visible) return;
            int bh = Theme.S(28);
            int gap = Theme.S(6);
            int nw = Math.Min(BtnNotes.IdealWidth(90), Math.Max(Theme.S(70), Width / 3));
            int aw = Math.Min(BtnAction.IdealWidth(120), Math.Max(Theme.S(90), Width / 2));
            int dw = BtnDismiss.Visible ? Math.Min(BtnDismiss.IdealWidth(76), Math.Max(Theme.S(60), Width / 4)) : 0;
            int wrapThreshold = BtnDismiss.Visible ? Theme.S(600) : Theme.S(520);
            int by = Width < wrapThreshold ? Height - Theme.S(8) - bh : (Height - bh) / 2;
            int right = Width - Theme.S(10);
            if (BtnDismiss.Visible)
            {
                BtnDismiss.SetBounds(right - dw, by, dw, bh);
                right = BtnDismiss.Left - gap;
            }
            BtnAction.SetBounds(right - aw, by, aw, bh);
            BtnNotes.SetBounds(BtnAction.Left - gap - nw, by, nw, bh);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Theme.DrawSurface(e.Graphics, ClientRectangle, Theme.OverlayRadius, Theme.InfoBack, Theme.CardStroke);
            int wrapThreshold = BtnDismiss.Visible ? Theme.S(600) : Theme.S(520);
            bool stacked = (BtnNotes.Visible || BtnAction.Visible || BtnDismiss.Visible) && Width < wrapThreshold;
            int textH = stacked ? Height - Theme.S(40) : Height;
            int textRight = Width - Theme.S(12);
            if (!stacked)
            {
                if (BtnNotes.Visible) textRight = Math.Min(textRight, BtnNotes.Left - Theme.S(8));
                if (BtnAction.Visible) textRight = Math.Min(textRight, BtnAction.Left - Theme.S(8));
                if (BtnDismiss.Visible) textRight = Math.Min(textRight, BtnDismiss.Left - Theme.S(8));
            }
            Theme.DrawGlyph(e.Graphics, Theme.GlyphInfo, Theme.Icon16, new Rectangle(Theme.S(12), 0, Theme.S(22), textH), Theme.AccentText);
            TextRenderer.DrawText(e.Graphics, Message ?? "", Theme.Body,
                new Rectangle(Theme.S(40), 0, Math.Max(10, textRight - Theme.S(40)), textH),
                Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
    }

    sealed class FluentTextBox : Control
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        readonly TextBox _inner;
        string _placeholder = "";

        public FluentTextBox()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.InputActive;
            _inner = new TextBox
            {
                BorderStyle = BorderStyle.None,
                BackColor = Theme.InputActive,
                ForeColor = Theme.Text,
                Font = Theme.Body,
            };
            _inner.TextChanged += (s, e) => { if (TextChanged != null) TextChanged(this, e); };
            _inner.KeyDown += (s, e) => OnKeyDown(e);
            _inner.GotFocus += (s, e) => Invalidate();
            _inner.LostFocus += (s, e) => Invalidate();
            _inner.HandleCreated += (s, e) => ApplyCue();
            Controls.Add(_inner);
            GotFocus += (s, e) => _inner.Focus();
            Click += (s, e) => _inner.Focus();
            Height = Theme.S(28);
            LayoutInner();
        }

        public new event EventHandler TextChanged;

        public override string Text
        {
            get { return _inner.Text; }
            set { _inner.Text = value ?? ""; }
        }

        public string PlaceholderText
        {
            get { return _placeholder; }
            set { _placeholder = value ?? ""; ApplyCue(); }
        }

        public bool UseSystemPasswordChar
        {
            get { return _inner.UseSystemPasswordChar; }
            set { _inner.UseSystemPasswordChar = value; }
        }

        public new Font Font
        {
            get { return base.Font; }
            set { base.Font = value; if (_inner != null) { _inner.Font = value; LayoutInner(); } }
        }

        public new string AccessibleName
        {
            get { return base.AccessibleName; }
            set { base.AccessibleName = value; if (_inner != null) _inner.AccessibleName = value; }
        }

        void ApplyCue()
        {
            if (_inner != null && _inner.IsHandleCreated && !string.IsNullOrEmpty(_placeholder))
            {
                try { SendMessage(_inner.Handle, 0x1501, (IntPtr)1, _placeholder); }
                catch { }
            }
        }

        void LayoutInner()
        {
            if (_inner == null) return;
            int padX = Theme.S(8);
            int iy = Math.Max(2, (Height - _inner.Height) / 2);
            _inner.SetBounds(padX, iy, Math.Max(10, Width - padX * 2), _inner.Height);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutInner();
        }

        public void RefreshTheme()
        {
            BackColor = Theme.InputActive;
            if (_inner != null)
            {
                _inner.BackColor = Theme.InputActive;
                _inner.ForeColor = Theme.Text;
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            _inner.BackColor = Theme.InputActive;
            _inner.ForeColor = Theme.Text;
            Color stroke = _inner.Focused ? Theme.Accent : Theme.ControlStroke;
            Theme.DrawSurface(e.Graphics, ClientRectangle, Theme.ControlRadius, Theme.InputActive, stroke);
        }
    }

    sealed class FluentComboBox : Control
    {
        public sealed class ItemCollection : List<string>
        {
            readonly FluentComboBox _owner;
            internal ItemCollection(FluentComboBox owner) { _owner = owner; }
            public new void Add(string item) { base.Add(item ?? ""); _owner.Invalidate(); }
            public new void Clear() { base.Clear(); _owner._selectedIndex = -1; _owner.Invalidate(); }
        }

        readonly ItemCollection _items;
        readonly ListBox _listBox;
        readonly ToolStripControlHost _host;
        readonly ToolStripDropDown _dropDown;
        int _selectedIndex = -1;
        int _hoverIndex = -1;
        int _dropDownWidth;
        bool _hover;
        bool _down;
        bool _droppedDown;
        int _lastClosedTick;

        public event EventHandler SelectedIndexChanged;

        public FluentComboBox()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
            _items = new ItemCollection(this);
            Font = Theme.Body;
            Cursor = Cursors.Hand;
            TabStop = true;
            Height = Theme.S(30);
            AccessibleRole = AccessibleRole.ComboBox;

            _listBox = new ListBox
            {
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = Theme.S(28),
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Card,
                ForeColor = Theme.Text,
                Font = Theme.Body,
                IntegralHeight = false,
            };
            _listBox.DrawItem += OnListDrawItem;
            _listBox.SelectedIndexChanged += (s, e) => _listBox.Invalidate();
            _listBox.MouseMove += (s, e) =>
            {
                int idx = _listBox.IndexFromPoint(e.Location);
                if (idx != _hoverIndex) { _hoverIndex = idx; _listBox.Invalidate(); }
            };
            _listBox.MouseLeave += (s, e) => { _hoverIndex = -1; _listBox.Invalidate(); };
            _listBox.MouseClick += (s, e) =>
            {
                int idx = _listBox.IndexFromPoint(e.Location);
                if (idx >= 0 && idx < _items.Count)
                {
                    SelectedIndex = idx;
                    _dropDown.Close();
                }
            };
            _listBox.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    if (_listBox.SelectedIndex >= 0 && _listBox.SelectedIndex < _items.Count)
                        SelectedIndex = _listBox.SelectedIndex;
                    _dropDown.Close();
                    e.Handled = true;
                }
                else if (e.KeyCode == Keys.Escape)
                {
                    _dropDown.Close();
                    e.Handled = true;
                }
            };

            _host = new ToolStripControlHost(_listBox)
            {
                AutoSize = false,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
            };
            _dropDown = new ToolStripDropDown
            {
                AutoSize = false,
                Margin = Padding.Empty,
                Padding = new Padding(1),
                DropShadowEnabled = true,
                BackColor = Theme.ControlStroke,
            };
            _dropDown.Items.Add(_host);
            _dropDown.Closed += (s, e) =>
            {
                _droppedDown = false;
                _lastClosedTick = Environment.TickCount;
                Invalidate();
            };
        }

        public ItemCollection Items { get { return _items; } }

        public int DropDownWidth
        {
            get { return _dropDownWidth; }
            set { _dropDownWidth = value; }
        }

        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set
            {
                int next = _items.Count == 0 ? -1 : Math.Max(-1, Math.Min(_items.Count - 1, value));
                if (next == _selectedIndex) return;
                _selectedIndex = next;
                Invalidate();
                var handler = SelectedIndexChanged;
                if (handler != null) handler(this, EventArgs.Empty);
            }
        }

        public override string Text
        {
            get { return (_selectedIndex >= 0 && _selectedIndex < _items.Count) ? _items[_selectedIndex] : ""; }
            set
            {
                int idx = _items.IndexOf(value ?? "");
                if (idx >= 0) SelectedIndex = idx;
            }
        }

        public bool DroppedDown
        {
            get { return _droppedDown; }
            set
            {
                if (value == _droppedDown) return;
                if (value) OpenDropDown();
                else _dropDown.Close();
            }
        }

        void OpenDropDown()
        {
            if (!Enabled || _items.Count == 0 || IsDisposed) return;
            _listBox.Font = Font;
            _listBox.ItemHeight = Theme.S(28);
            _listBox.BackColor = Theme.Card;
            _listBox.ForeColor = Theme.Text;
            _dropDown.BackColor = Theme.ControlStroke;

            _listBox.BeginUpdate();
            _listBox.Items.Clear();
            foreach (var item in _items) _listBox.Items.Add(item);
            if (_selectedIndex >= 0 && _selectedIndex < _listBox.Items.Count)
                _listBox.SelectedIndex = _selectedIndex;
            _listBox.EndUpdate();

            _hoverIndex = _selectedIndex;
            int popW = Math.Max(Width, _dropDownWidth);
            int maxVis = Math.Min(10, _items.Count);
            int popH = maxVis * _listBox.ItemHeight;
            _listBox.Size = new Size(Math.Max(20, popW - 2), Math.Max(20, popH));
            _host.Size = _listBox.Size;
            _dropDown.Size = new Size(popW, popH + 2);
            _droppedDown = true;
            Invalidate();
            _dropDown.Show(this, new Point(0, Height + 2));
            _listBox.Focus();
        }

        void OnListDrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _listBox.Items.Count) return;
            bool selected = e.Index == _listBox.SelectedIndex;
            bool hovered = e.Index == _hoverIndex;
            Color bg = selected ? Theme.Accent : (hovered ? Theme.ControlHover : Theme.Card);
            Color fg = selected ? Theme.OnAccent : Theme.Text;
            using (var br = new SolidBrush(bg))
                e.Graphics.FillRectangle(br, e.Bounds);
            var textRect = new Rectangle(e.Bounds.X + Theme.S(10), e.Bounds.Y, Math.Max(10, e.Bounds.Width - Theme.S(20)), e.Bounds.Height);
            TextRenderer.DrawText(
                e.Graphics,
                Convert.ToString(_listBox.Items[e.Index], CultureInfo.InvariantCulture),
                Font,
                textRect,
                fg,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && Enabled)
            {
                Focus();
                _down = true;
                Invalidate();
            }
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_down)
            {
                _down = false;
                Invalidate();
                if (e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location) && Enabled)
                {
                    long sinceClose = unchecked((uint)Environment.TickCount - (uint)_lastClosedTick);
                    if (_droppedDown) _dropDown.Close();
                    else if (sinceClose > 150) OpenDropDown();
                }
            }
            base.OnMouseUp(e);
        }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter || e.KeyCode == Keys.F4 || (e.Alt && e.KeyCode == Keys.Down))
            {
                DroppedDown = !DroppedDown;
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Up && !_droppedDown && _items.Count > 0)
            {
                SelectedIndex = Math.Max(0, _selectedIndex - 1);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Down && !_droppedDown && _items.Count > 0)
            {
                SelectedIndex = Math.Min(_items.Count - 1, _selectedIndex + 1);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Escape && _droppedDown)
            {
                _dropDown.Close();
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color fill = !Enabled ? Theme.ControlDisabled : (_down ? Theme.ControlPressed : (_hover ? Theme.ControlHover : Theme.Control));
            Color fg = !Enabled ? Theme.TextDisabled : Theme.Text;
            Color stroke = (Focused || _droppedDown) ? Theme.Accent : Theme.ControlStroke;
            Theme.DrawSurface(e.Graphics, ClientRectangle, Theme.ControlRadius, fill, stroke);

            var textRect = new Rectangle(Theme.S(10), 0, Math.Max(10, Width - Theme.S(34)), Height);
            TextRenderer.DrawText(
                e.Graphics,
                Text,
                Font,
                textRect,
                fg,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            var g = e.Graphics;
            var oldSmooth = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float cx = Width - Theme.S(15);
            float cy = Height * 0.5f;
            float cw = 4.2f * Theme.Scale;
            float ch = 2.4f * Theme.Scale;
            using (var pen = new Pen(!Enabled ? Theme.TextDisabled : Theme.TextSecondary, Math.Max(1.2f, 1.4f * Theme.Scale)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                g.DrawLines(pen, new[] {
                    new PointF(cx - cw, cy - ch),
                    new PointF(cx, cy + ch),
                    new PointF(cx + cw, cy - ch),
                });
            }
            g.SmoothingMode = oldSmooth;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _dropDown.Dispose();
                _listBox.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
