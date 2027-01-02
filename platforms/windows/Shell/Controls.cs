// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Psylaunch.Shell
{
    sealed class ShellControlBinding
    {
        public string Id { get; set; }
        public string Type { get; set; }
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public List<ChoiceOption> Choices { get; set; }
        public string Unit { get; set; }
        public string ButtonLabel { get; set; }
        public string Placeholder { get; set; }
        public string PickerMode { get; set; }
        public double? MinValue { get; set; }
        public double? MaxValue { get; set; }
        public double? Step { get; set; }
        public string BuiltinAction { get; set; }
        public string ActionId { get; set; }
        public Func<object> Getter { get; set; }
        public Action<object> Setter { get; set; }
        public Func<bool> IsVisible { get; set; }
        public Func<bool> IsEnabled { get; set; }
        public List<RebindActionSpec> Actions { get; set; }
        public List<RebindPresetSpec> Presets { get; set; }
        public Dictionary<string, string> Callouts { get; set; }
        public string LinkKey { get; set; }
        public string BindingControlId { get; set; }
        public SubtitlePreviewSpec SubtitlePreview { get; set; }
        public List<string> SupportedTypes { get; set; }
        public Func<string> DiagramLayoutFn { get; set; }
        public Func<Dictionary<string, string>> DiagramCalloutsFn { get; set; }
        public Func<string, List<string>> DiagramExtraHintsFn { get; set; }
        public bool NintendoConfirmEast { get; set; }
        public bool DetailsPane { get; set; }
        public bool ShowConflicts { get; set; }
        public bool AllowZipDrop { get; set; }
        public Action<string> OnStatus { get; set; }

        public ShellControlBinding()
        {
            NintendoConfirmEast = true;
        }
    }

    sealed class RowCard : Panel
    {
        public ShellControlBinding Binding { get; private set; }
        public InkLabel TitleLabel { get; private set; }
        public InkLabel SubtitleLabel { get; private set; }
        public Control FocusTarget { get; private set; }
        public List<Control> RightControls { get; private set; }
        public Panel SubPanel { get; private set; }

        readonly Action<object> _refreshBody;
        readonly Dictionary<string, string> _uiStrings;
        readonly string _dataDir;
        readonly Func<string> _gameDirFn;
        readonly Func<bool> _gameReadyFn;
        readonly Dictionary<Control, int> _preferredWidths = new Dictionary<Control, int>();
        public string VerifiedAccessibleLabel { get; private set; }
        public string VerifiedAccessibleDescription { get; private set; }
        public bool DesiredVisible { get; private set; }

        public RowCard(
            ShellControlBinding binding,
            Control focusTarget,
            List<Control> rightControls,
            Panel subPanel,
            Action<object> refreshBody,
            Dictionary<string, string> uiStrings,
            string dataDir,
            Func<string> gameDirFn,
            Func<bool> gameReadyFn)
        {
            Binding = binding;
            FocusTarget = focusTarget ?? this;
            RightControls = rightControls ?? new List<Control>();
            SubPanel = subPanel;
            _refreshBody = refreshBody;
            _uiStrings = uiStrings;
            _dataDir = dataDir;
            _gameDirFn = gameDirFn;
            _gameReadyFn = gameReadyFn;

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;

            TitleLabel = new InkLabel { Text = binding.Title, Font = Theme.BodyStrong, Ink = Ink.Primary, AutoSize = false };
            SubtitleLabel = new InkLabel { Text = binding.Subtitle ?? "", Font = Theme.Caption, Ink = Ink.Secondary, AutoSize = false };
            Controls.Add(TitleLabel);
            Controls.Add(SubtitleLabel);
            foreach (var c in RightControls)
            {
                _preferredWidths[c] = c.Width;
                Controls.Add(c);
            }
            if (SubPanel != null) Controls.Add(SubPanel);

            VerifiedAccessibleLabel = binding.Title;
            VerifiedAccessibleDescription = binding.Subtitle ?? "";
            DesiredVisible = true;
        }

        public void RefreshFromSession()
        {
            bool vis = Binding.IsVisible();
            bool en = Binding.IsEnabled();
            object raw = Binding.Getter();
            DesiredVisible = vis;
            Visible = vis;
            Enabled = en;
            TitleLabel.Ink = en ? Ink.Primary : Ink.Disabled;
            SubtitleLabel.Ink = en ? Ink.Secondary : Ink.Disabled;
            if (_refreshBody != null) _refreshBody(raw);

            object norm = UITreeBuilder.NormalizeControlValue(Binding.Type, raw, Binding.BuiltinAction, _dataDir, _gameDirFn(), _gameReadyFn());
            string fmt = UITreeBuilder.FormatControlValue(Binding.Type, norm, Binding.Choices, Binding.Unit, Binding.ButtonLabel, _uiStrings);
            string desc = !string.IsNullOrEmpty(Binding.Subtitle) ? Binding.Subtitle : fmt;
            VerifiedAccessibleLabel = Binding.Title;
            VerifiedAccessibleDescription = desc;
            FocusTarget.AccessibleName = VerifiedAccessibleLabel;
            FocusTarget.AccessibleDescription = VerifiedAccessibleDescription;
            foreach (var c in RightControls) c.Enabled = en;
            Invalidate();
        }

        public static int MeasureTextHeight(string text, Font font, int width)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int w = Math.Max(Theme.S(40), width);
            return TextRenderer.MeasureText(text, font, new Size(w, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + Theme.S(4);
        }

        public int LayoutAtWidth(int width)
        {
            Width = Math.Max(Theme.S(120), width);
            int padX = Theme.S(16), padY = Theme.S(12), gap = Theme.S(12);
            int innerW = Math.Max(Theme.S(80), Width - padX * 2);

            int rightW = 0;
            foreach (var c in RightControls)
            {
                if (!c.Visible) continue;
                var seg = c as SegmentedControl;
                if (seg != null)
                {
                    seg.LayoutForWidth(innerW);
                }
                else
                {
                    int prefW;
                    if (_preferredWidths.TryGetValue(c, out prefW))
                        c.Width = Math.Min(prefW, innerW);
                    else if (c.Width > innerW)
                        c.Width = innerW;
                    var il = c as InkLabel;
                    if (il != null && !string.IsNullOrEmpty(il.Text))
                        c.Height = Math.Max(Theme.S(24), MeasureTextHeight(il.Text, il.Font, c.Width));
                }
                rightW += c.Width + Theme.S(6);
            }
            if (rightW > 0) rightW -= Theme.S(6);

            bool stackVertically = rightW > innerW * 55 / 100 && RightControls.Count > 0;
            int labelW = stackVertically ? innerW : Math.Max(Theme.S(80), innerW - rightW - (rightW > 0 ? gap : 0));

            if (SubPanel is ControllerDiagramControl)
            {
                TitleLabel.Visible = false;
                SubtitleLabel.Visible = false;
                int subPanelH = ((ControllerDiagramControl)SubPanel).LayoutForWidth(innerW);
                SubPanel.SetBounds(padX, padY, innerW, subPanelH);
                Height = Math.Max(Theme.S(52), SubPanel.Bottom + padY);
                return Height;
            }
            TitleLabel.Visible = true;

            int titleH = MeasureTextHeight(TitleLabel.Text, TitleLabel.Font, labelW);
            int subH = string.IsNullOrEmpty(SubtitleLabel.Text) ? 0 : MeasureTextHeight(SubtitleLabel.Text, SubtitleLabel.Font, labelW);
            TitleLabel.SetBounds(padX, padY, labelW, Math.Max(Theme.S(20), titleH));
            if (subH > 0)
            {
                SubtitleLabel.Visible = true;
                SubtitleLabel.SetBounds(padX, TitleLabel.Bottom + Theme.S(2), labelW, subH);
            }
            else
            {
                SubtitleLabel.Visible = false;
                SubtitleLabel.SetBounds(padX, TitleLabel.Bottom, labelW, 0);
            }

            int textBottom = SubtitleLabel.Visible ? SubtitleLabel.Bottom : TitleLabel.Bottom;
            int topBlockBottom = textBottom;

            if (RightControls.Count > 0)
            {
                if (stackVertically)
                {
                    int rx = padX;
                    int ry = textBottom + Theme.S(8);
                    int maxH = 0;
                    foreach (var c in RightControls)
                    {
                        if (!c.Visible) continue;
                        if (rx > padX && rx + c.Width > padX + innerW)
                        {
                            rx = padX;
                            ry += maxH + Theme.S(6);
                            maxH = 0;
                        }
                        c.Location = new Point(rx, ry);
                        rx += c.Width + Theme.S(6);
                        if (c.Height > maxH) maxH = c.Height;
                    }
                    topBlockBottom = ry + maxH;
                }
                else
                {
                    int maxRightH = 0;
                    foreach (var c in RightControls) if (c.Visible && c.Height > maxRightH) maxRightH = c.Height;
                    int contentH = Math.Max(textBottom - padY, maxRightH);
                    int rx = Width - padX;
                    for (int i = RightControls.Count - 1; i >= 0; i--)
                    {
                        var c = RightControls[i];
                        if (!c.Visible) continue;
                        rx -= c.Width;
                        int cy = padY + (contentH - c.Height) / 2;
                        c.Location = new Point(rx, cy);
                        rx -= Theme.S(6);
                    }
                    topBlockBottom = padY + contentH;
                }
            }

            int totalH = topBlockBottom + padY;
            if (SubPanel != null)
            {
                int subTop = topBlockBottom + Theme.S(8);
                int subPanelH = SubPanel is SubtitlePreviewControl
                    ? Theme.S(104)
                    : (SubPanel is RadialWheelPreviewControl ? Theme.S(210) : ControlsFactory.LayoutOrderedSubPanel(SubPanel, innerW));
                SubPanel.SetBounds(padX, subTop, innerW, subPanelH);
                totalH = SubPanel.Bottom + padY;
            }
            Height = Math.Max(Theme.S(52), totalH);
            return Height;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Window);
            Theme.DrawSurface(e.Graphics, ClientRectangle, Theme.OverlayRadius, Theme.Card, Theme.CardStroke);
        }
    }

    internal sealed class SubtitlePreviewControl : Panel
    {
        static readonly Dictionary<string, string> PresetHex = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "original", "#E8ECEF" },
            { "white", "#FFFFFF" },
            { "yellow", "#FFE14D" },
            { "green", "#7CFC8A" },
            { "blue", "#66E0FF" },
            { "red", "#FF6666" },
            { "cyan", "#66E0FF" },
            { "amber", "#F0C040" },
        };

        readonly RuntimeSession _session;
        readonly SubtitlePreviewSpec _spec;
        readonly Dictionary<string, string> _ui;

        public SubtitlePreviewControl(RuntimeSession session, SubtitlePreviewSpec spec, Dictionary<string, string> ui)
        {
            _session = session;
            _spec = spec ?? new SubtitlePreviewSpec();
            _ui = ui ?? new Dictionary<string, string>();
            TabStop = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        static string NormHex(object raw)
        {
            var str = raw as string;
            if (string.IsNullOrEmpty(str)) return null;
            string s = str.Trim().TrimStart('#');
            int dummy;
            if (s.Length == 6 && int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out dummy))
                return "#" + s.ToUpperInvariant();
            return null;
        }

        static string ResolveSubtitleHex(RuntimeSession session, string presetId, string colorId)
        {
            if (!string.IsNullOrEmpty(presetId))
            {
                object pv = session.GetValue(presetId);
                string ps = pv is string ? ((string)pv).Trim().ToLowerInvariant() : "";
                if (ps == "custom")
                {
                    if (!string.IsNullOrEmpty(colorId))
                    {
                        string hx = NormHex(session.GetValue(colorId));
                        if (hx != null) return hx;
                    }
                    return "#FFFFFF";
                }
                string direct = NormHex(pv);
                if (direct != null) return direct;
                string mapped;
                if (PresetHex.TryGetValue(ps, out mapped)) return mapped;
            }
            if (!string.IsNullOrEmpty(colorId))
            {
                string hx = NormHex(session.GetValue(colorId));
                if (hx != null) return hx;
            }
            return "#FFFFFF";
        }

        static void AddRoundRect(System.Drawing.Drawing2D.GraphicsPath path, RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
            if (d <= 0f) { path.AddRectangle(r); return; }
            path.AddArc(r.X, r.Y, d, d, 180f, 90f);
            path.AddArc(r.Right - d, r.Y, d, d, 270f, 90f);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0f, 90f);
            path.AddArc(r.X, r.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.Clear(Theme.Card);

            var rect = new RectangleF(0.5f, 0.5f, ClientSize.Width - 1f, ClientSize.Height - 1f);
            using (var bgPath = new System.Drawing.Drawing2D.GraphicsPath())
            {
                AddRoundRect(bgPath, rect, Theme.S(8));
                using (var brush = new System.Drawing.Drawing2D.LinearGradientBrush(
                    rect,
                    Color.FromArgb(0x1C, 0x26, 0x21),
                    Color.FromArgb(0x0F, 0x15, 0x12),
                    45f))
                {
                    g.FillPath(brush, bgPath);
                }
            }

            bool enabled = true;
            if (!string.IsNullOrEmpty(_spec.EnabledControlId))
            {
                object enObj = _session.GetValue(_spec.EnabledControlId);
                enabled = enObj is bool ? (bool)enObj : (enObj != null && !string.Equals(enObj.ToString(), "false", StringComparison.OrdinalIgnoreCase) && !string.Equals(enObj.ToString(), "0", StringComparison.Ordinal));
            }

            float maxTextW = Math.Max(Theme.S(80), ClientSize.Width - Theme.S(36));
            if (!enabled)
            {
                string offText = ManifestLoader.UiText(_ui, "ui.subtitle_preview.off");
                using (var font = new Font(FontFamily.GenericSansSerif, 12f * Theme.Scale, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var fg = new SolidBrush(Color.FromArgb(184, 230, 235, 240)))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString(offText, font, fg, new RectangleF(Theme.S(16), 0, maxTextW, ClientSize.Height), sf);
                }
                return;
            }

            string hex = ResolveSubtitleHex(_session, _spec.ColorPresetControlId ?? "", _spec.ColorControlId ?? "");
            Color textColor = ControlsFactory.ParseHexColor(hex);

            double sizePct = 100.0;
            if (!string.IsNullOrEmpty(_spec.SizeControlId))
            {
                object szObj = _session.GetValue(_spec.SizeControlId);
                if (MiniJson.IsNumber(szObj)) sizePct = Convert.ToDouble(szObj, CultureInfo.InvariantCulture);
            }
            sizePct = Math.Max(50.0, Math.Min(200.0, sizePct));
            float fontPx = (float)Math.Max(10.0, Math.Min(26.0, 14.0 * sizePct / 100.0)) * Theme.Scale;

            double bgPct = 80.0;
            if (!string.IsNullOrEmpty(_spec.BackgroundControlId))
            {
                object bgObj = _session.GetValue(_spec.BackgroundControlId);
                if (MiniJson.IsNumber(bgObj)) bgPct = Convert.ToDouble(bgObj, CultureInfo.InvariantCulture);
            }
            bgPct = Math.Max(0.0, Math.Min(100.0, bgPct));

            string speaker = _spec.Speaker ?? "";
            string sample = _spec.Sample ?? "";
            string prefix = string.IsNullOrEmpty(speaker) ? "" : speaker + ": ";
            string fullText = prefix + sample;

            using (var regFont = new Font(FontFamily.GenericSansSerif, fontPx, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var boldFont = new Font(FontFamily.GenericSansSerif, fontPx, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fg = new SolidBrush(textColor))
            using (var measFmt = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormat.GenericTypographic.FormatFlags | StringFormatFlags.MeasureTrailingSpaces })
            using (var sf = new StringFormat(StringFormatFlags.NoClip) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                SizeF prefixSz = string.IsNullOrEmpty(prefix) ? SizeF.Empty : g.MeasureString(prefix, boldFont, PointF.Empty, measFmt);
                SizeF sampleSz = g.MeasureString(sample, regFont, PointF.Empty, measFmt);
                bool singleLine = !string.IsNullOrEmpty(prefix) && (prefixSz.Width + sampleSz.Width <= maxTextW);
                SizeF measured = singleLine
                    ? new SizeF(prefixSz.Width + sampleSz.Width + Theme.S(4), Math.Max(prefixSz.Height, sampleSz.Height))
                    : g.MeasureString(fullText, regFont, (int)maxTextW, sf);

                float padX = Theme.S(12);
                float padY = Theme.S(6);
                float pillW = Math.Min(ClientSize.Width - Theme.S(16), measured.Width + padX * 2f);
                float pillH = Math.Min(ClientSize.Height - Theme.S(12), measured.Height + padY * 2f);
                float pillX = (ClientSize.Width - pillW) * 0.5f;
                float pillY = (ClientSize.Height - pillH) * 0.5f;

                if (bgPct > 0.0)
                {
                    int alpha = Math.Max(0, Math.Min(255, (int)Math.Round(255.0 * bgPct / 100.0)));
                    using (var pillPath = new System.Drawing.Drawing2D.GraphicsPath())
                    using (var pillBrush = new SolidBrush(Color.FromArgb(alpha, 0, 0, 0)))
                    {
                        AddRoundRect(pillPath, new RectangleF(pillX, pillY, pillW, pillH), Theme.S(6));
                        g.FillPath(pillBrush, pillPath);
                    }
                }

                if (singleLine)
                {
                    float startX = (ClientSize.Width - (prefixSz.Width + sampleSz.Width)) * 0.5f;
                    float drawY = (ClientSize.Height - Math.Max(prefixSz.Height, sampleSz.Height)) * 0.5f;
                    g.DrawString(prefix, boldFont, fg, new PointF(startX, drawY), measFmt);
                    g.DrawString(sample, regFont, fg, new PointF(startX + prefixSz.Width, drawY), measFmt);
                }
                else
                {
                    g.DrawString(fullText, regFont, fg, new RectangleF((ClientSize.Width - maxTextW) * 0.5f, pillY, maxTextW, pillH), sf);
                }
            }
        }
    }

    internal sealed class CollapsibleSectionHeader : Control
    {
        bool _expanded = true;
        bool _collapsible;
        bool _hover;

        public string Subtitle { get; set; }
        public string ExpandLabel { get; set; }
        public string CollapseLabel { get; set; }
        public event EventHandler Toggled;

        public bool Collapsible
        {
            get { return _collapsible; }
            set
            {
                _collapsible = value;
                TabStop = value;
                Cursor = value ? Cursors.Hand : Cursors.Default;
                UpdateAccessibleDescription();
                Invalidate();
            }
        }

        public bool Expanded
        {
            get { return _expanded; }
            set
            {
                if (_expanded == value) return;
                _expanded = value;
                UpdateAccessibleDescription();
                Invalidate();
            }
        }

        public CollapsibleSectionHeader()
        {
            SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.Selectable,
                true);
            Subtitle = "";
            ExpandLabel = "";
            CollapseLabel = "";
            TabStop = false;
            AccessibleRole = AccessibleRole.PushButton;
        }

        void UpdateAccessibleDescription()
        {
            if (!_collapsible) { AccessibleDescription = Subtitle ?? ""; return; }
            string state = _expanded ? (CollapseLabel ?? "") : (ExpandLabel ?? "");
            AccessibleDescription = string.IsNullOrEmpty(Subtitle) ? state : (Subtitle + " " + state).Trim();
        }

        public void Toggle()
        {
            if (!_collapsible) return;
            _expanded = !_expanded;
            UpdateAccessibleDescription();
            Invalidate();
            var handler = Toggled;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            if (_collapsible)
            {
                Focus();
                Toggle();
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (_collapsible && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter))
            {
                Toggle();
                e.Handled = true;
            }
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; if (_collapsible) Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; if (_collapsible) Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        public int IdealHeight(int width)
        {
            int textW = Math.Max(Theme.S(80), width - (_collapsible ? Theme.S(32) : Theme.S(4)));
            int titleH = RowCard.MeasureTextHeight(Text ?? "", Theme.BodyStrong, textW);
            int subH = string.IsNullOrEmpty(Subtitle) ? 0 : RowCard.MeasureTextHeight(Subtitle, Theme.Caption, textW) + Theme.S(2);
            int pad = _collapsible ? Theme.S(12) : Theme.S(4);
            return Math.Max(Theme.S(_collapsible ? 36 : 24), titleH + subH + pad);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Window);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            if (_collapsible && (_hover || Focused))
            {
                Color bg = Focused ? Theme.CardLit : Theme.Card;
                Color border = Focused ? Theme.Accent : Theme.CardStroke;
                Theme.DrawSurface(g, ClientRectangle, Theme.OverlayRadius, bg, border);
            }
            int x = _collapsible ? Theme.S(10) : 0;
            if (_collapsible)
            {
                float cx = Theme.S(12);
                float cy = ClientSize.Height * 0.5f;
                float r = Theme.S(4);
                PointF[] tri = _expanded
                    ? new[] { new PointF(cx - r, cy - r * 0.5f), new PointF(cx + r, cy - r * 0.5f), new PointF(cx, cy + r * 0.7f) }
                    : new[] { new PointF(cx - r * 0.5f, cy - r), new PointF(cx + r * 0.7f, cy), new PointF(cx - r * 0.5f, cy + r) };
                using (var br = new SolidBrush(Theme.TextSecondary))
                    g.FillPolygon(br, tri);
                x = Theme.S(26);
            }
            int textW = Math.Max(Theme.S(60), ClientSize.Width - x - Theme.S(6));
            int y = _collapsible ? Theme.S(6) : Theme.S(2);
            int titleH = RowCard.MeasureTextHeight(Text ?? "", Theme.BodyStrong, textW);
            TextRenderer.DrawText(
                g,
                Text ?? "",
                Theme.BodyStrong,
                new Rectangle(x, y, textW, Math.Max(Theme.S(18), titleH)),
                Theme.Text,
                TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            if (!string.IsNullOrEmpty(Subtitle))
            {
                int sy = y + titleH + Theme.S(2);
                int subH = Math.Max(Theme.S(14), ClientSize.Height - sy - Theme.S(2));
                TextRenderer.DrawText(
                    g,
                    Subtitle,
                    Theme.Caption,
                    new Rectangle(x, sy, textW, subH),
                    Theme.TextSecondary,
                    TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            }
        }
    }

    internal sealed class RadialWheelPreviewControl : Panel
    {
        readonly RuntimeSession _session;
        readonly string _linkKey;
        readonly Dictionary<string, string> _ui;

        public RadialWheelPreviewControl(RuntimeSession session, string linkKey, Dictionary<string, string> ui)
        {
            _session = session;
            _linkKey = linkKey ?? "";
            _ui = ui ?? new Dictionary<string, string>(StringComparer.Ordinal);
            DoubleBuffered = true;
            TabStop = true;
            BackColor = Theme.Card;
        }

        bool WheelEnabled()
        {
            if (string.IsNullOrEmpty(_linkKey)) return true;
            string raw = (Convert.ToString(_session.GetValue(_linkKey), CultureInfo.InvariantCulture) ?? "").Trim().ToLowerInvariant();
            return raw != "" && raw != "none" && raw != "off";
        }

        static void AddRoundRect(System.Drawing.Drawing2D.GraphicsPath path, RectangleF r, float radius)
        {
            float d = Math.Min(Math.Min(r.Width, r.Height), radius * 2f);
            path.AddArc(r.X, r.Y, d, d, 180f, 90f);
            path.AddArc(r.Right - d, r.Y, d, d, 270f, 90f);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0f, 90f);
            path.AddArc(r.X, r.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
        }

        static void DrawWeaponIcon(Graphics g, int idx, float cx, float cy, float s, Color color)
        {
            using (var pen = new Pen(color, 1.8f * Math.Max(1f, Theme.Scale * 0.85f)))
            {
                pen.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                pen.LineJoin = System.Drawing.Drawing2D.LineJoin.Round;
                if (idx == 0)
                {
                    g.DrawLine(pen, cx - s * 0.65f, cy + s * 0.65f, cx + s * 0.65f, cy - s * 0.65f);
                    g.DrawLine(pen, cx - s * 0.45f, cy + s * 0.15f, cx - s * 0.15f, cy + s * 0.45f);
                }
                else if (idx == 1)
                {
                    g.DrawPolygon(pen, new[]
                    {
                        new PointF(cx - s * 0.65f, cy - s * 0.1f),
                        new PointF(cx + s * 0.55f, cy - s * 0.1f),
                        new PointF(cx + s * 0.55f, cy + s * 0.18f),
                        new PointF(cx - s * 0.2f, cy + s * 0.18f),
                        new PointF(cx - s * 0.35f, cy + s * 0.65f),
                        new PointF(cx - s * 0.6f, cy + s * 0.65f),
                    });
                }
                else if (idx == 2)
                {
                    float rr = s * 0.28f;
                    g.DrawEllipse(pen, cx - s * 0.05f - rr, cy - s * 0.05f - rr, rr * 2f, rr * 2f);
                    g.DrawLine(pen, cx + s * 0.23f, cy - s * 0.12f, cx + s * 0.72f, cy - s * 0.12f);
                    g.DrawLine(pen, cx - s * 0.33f, cy + s * 0.05f, cx - s * 0.58f, cy + s * 0.6f);
                }
                else if (idx == 3)
                {
                    g.DrawLine(pen, cx - s * 0.78f, cy + s * 0.12f, cx + s * 0.75f, cy - s * 0.18f);
                    g.DrawLine(pen, cx - s * 0.75f, cy + s * 0.3f, cx - s * 0.25f, cy + s * 0.2f);
                    g.DrawLine(pen, cx + s * 0.1f, cy + s * 0.06f, cx + s * 0.45f, cy - s * 0.01f);
                }
                else if (idx == 4)
                {
                    g.DrawLine(pen, cx - s * 0.78f, cy + s * 0.2f, cx + s * 0.78f, cy - s * 0.2f);
                    g.DrawLine(pen, cx - s * 0.1f, cy + s * 0.03f, cx + s * 0.02f, cy + s * 0.52f);
                    g.DrawLine(pen, cx - s * 0.35f, cy + s * 0.1f, cx - s * 0.48f, cy + s * 0.48f);
                }
                else if (idx == 5)
                {
                    g.DrawRectangle(pen, cx - s * 0.55f, cy - s * 0.22f, s * 1.1f, s * 0.34f);
                    g.DrawLine(pen, cx - s * 0.2f, cy + s * 0.12f, cx - s * 0.2f, cy + s * 0.62f);
                    g.DrawLine(pen, cx + s * 0.25f, cy + s * 0.12f, cx + s * 0.35f, cy + s * 0.55f);
                }
                else if (idx == 6)
                {
                    g.DrawRectangle(pen, cx - s * 0.72f, cy - s * 0.22f, s * 1.44f, s * 0.44f);
                    g.DrawLine(pen, cx - s * 0.15f, cy + s * 0.22f, cx - s * 0.22f, cy + s * 0.62f);
                    g.DrawLine(pen, cx + s * 0.25f, cy + s * 0.22f, cx + s * 0.25f, cy + s * 0.55f);
                }
                else
                {
                    float rr = s * 0.42f;
                    g.DrawEllipse(pen, cx - rr, cy + s * 0.12f - rr, rr * 2f, rr * 2f);
                    g.DrawPolygon(pen, new[]
                    {
                        new PointF(cx - s * 0.2f, cy - s * 0.32f),
                        new PointF(cx + s * 0.2f, cy - s * 0.32f),
                        new PointF(cx + s * 0.15f, cy - s * 0.58f),
                        new PointF(cx - s * 0.15f, cy - s * 0.58f),
                    });
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.Clear(Theme.Card);

            var rw = (_session != null && _session.Manifest != null && _session.Manifest.RadialWheelTheme != null)
                ? _session.Manifest.RadialWheelTheme
                : new RadialWheelTheme();
            Color secBase = ControlsFactory.ParseHexColor(rw.SectorBackground);
            Color selBase = ControlsFactory.ParseHexColor(rw.SelectedBackground);
            Color borderBase = ControlsFactory.ParseHexColor(rw.Border);
            Color selBorderBase = ControlsFactory.ParseHexColor(rw.SelectedBorder);
            Color iconBase = ControlsFactory.ParseHexColor(rw.Icon);
            Color selIconBase = ControlsFactory.ParseHexColor(rw.SelectedIcon);
            int cardAlpha = Math.Max(0, Math.Min(255, (int)Math.Round(255.0 * Math.Max(0.94, rw.SectorAlpha))));
            int secAlpha = Math.Max(0, Math.Min(255, (int)Math.Round(255.0 * rw.SectorAlpha)));
            int selAlpha = Math.Max(0, Math.Min(255, (int)Math.Round(255.0 * rw.SelectedAlpha)));

            var rect = new RectangleF(0.5f, 0.5f, ClientSize.Width - 1f, ClientSize.Height - 1f);
            using (var bgPath = new System.Drawing.Drawing2D.GraphicsPath())
            using (var bgBrush = new SolidBrush(Color.FromArgb(cardAlpha, secBase.R, secBase.G, secBase.B)))
            {
                AddRoundRect(bgPath, rect, Theme.S(8));
                g.FillPath(bgBrush, bgPath);
            }

            if (!WheelEnabled())
            {
                string offText = ManifestLoader.UiText(_ui, "ui.radial_preview.off");
                using (var font = new Font(FontFamily.GenericSansSerif, 12f * Theme.Scale, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var fg = new SolidBrush(Color.FromArgb(199, iconBase.R, iconBase.G, iconBase.B)))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString(offText, font, fg, new RectangleF(Theme.S(16), 0, Math.Max(Theme.S(60), ClientSize.Width - Theme.S(32)), ClientSize.Height), sf);
                }
                return;
            }

            float w = ClientSize.Width;
            float h = ClientSize.Height;
            float cx = w * 0.5f;
            float cy = h * 0.5f;
            double minDim = Math.Min(w, h);
            double scale = minDim / 300.0;
            double rawDiam = minDim * (rw.DiameterViewportRatio / 0.58) * 0.88;
            double diam = Math.Max(rw.MinDiameter * scale, Math.Min(rw.MaxDiameter * scale, rawDiam));
            float outerR = Math.Max(Theme.S(44), Math.Min((float)(minDim * 0.46), (float)(diam * 0.5)));
            float innerR = (float)(outerR * rw.InnerRadiusRatio);
            int slotCount = Math.Max(2, Math.Min(16, rw.SlotCount));
            int lit = Math.Min(1, slotCount - 1);
            double step = (2.0 * Math.PI) / slotCount;
            double gap = 0.04;
            for (int i = 0; i < slotCount; i++)
            {
                double centerAng = -Math.PI * 0.5 + i * step;
                float a0Deg = (float)((centerAng - step * 0.5 + gap) * 180.0 / Math.PI);
                float sweepDeg = (float)((step - 2.0 * gap) * 180.0 / Math.PI);
                using (var seg = new System.Drawing.Drawing2D.GraphicsPath())
                {
                    seg.AddArc(cx - outerR, cy - outerR, outerR * 2f, outerR * 2f, a0Deg, sweepDeg);
                    seg.AddArc(cx - innerR, cy - innerR, innerR * 2f, innerR * 2f, a0Deg + sweepDeg, -sweepDeg);
                    seg.CloseFigure();
                    Color fill = i == lit
                        ? Color.FromArgb(selAlpha, selBase.R, selBase.G, selBase.B)
                        : Color.FromArgb(secAlpha, secBase.R, secBase.G, secBase.B);
                    Color border = i == lit
                        ? Color.FromArgb(255, selBorderBase.R, selBorderBase.G, selBorderBase.B)
                        : Color.FromArgb(230, borderBase.R, borderBase.G, borderBase.B);
                    float penW = i == lit ? (float)rw.SelectedBorderWidth : 1f;
                    using (var br = new SolidBrush(fill))
                    using (var pen = new Pen(border, penW))
                    {
                        g.FillPath(br, seg);
                        g.DrawPath(pen, seg);
                    }
                }
                float midR = (outerR + innerR) * 0.5f;
                float ix = cx + (float)Math.Cos(centerAng) * midR;
                float iy = cy + (float)Math.Sin(centerAng) * midR;
                Color iconColor = i == lit
                    ? Color.FromArgb(255, selIconBase.R, selIconBase.G, selIconBase.B)
                    : Color.FromArgb(235, iconBase.R, iconBase.G, iconBase.B);
                DrawWeaponIcon(g, i % 8, ix, iy, Math.Min(Theme.S(14), (outerR - innerR) * 0.24f), iconColor);
            }
        }
    }

    static class ControlsFactory
    {
        static string Ui(Dictionary<string, string> ui, string key)
        {
            return ManifestLoader.UiText(ui, key);
        }

        internal static Color ParseHexColor(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return Color.White;
            string s = hex.TrimStart('#');
            int rgb;
            if (s.Length == 6 && int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb))
                return Color.FromArgb(255, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
            return Color.White;
        }

        static string ToHex(Color c)
        {
            return string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B);
        }

        public static RowCard Create(
            ShellControlBinding binding,
            RuntimeSession session,
            Form owner,
            Action onChanged,
            Action<ShellControlBinding> onAction,
            Func<string> gameDirFn,
            Func<bool> gameReadyFn)
        {
            var ui = session.Manifest.UiStrings;
            bool updating = false;
            Action<object> apply = val =>
            {
                if (updating) return;
                binding.Setter(val);
                onChanged();
            };

            string type = binding.Type;
            if (type == "toggle")
            {
                var sw = new ToggleSwitch
                {
                    OnText = Ui(ui, "ui.value.on"),
                    OffText = Ui(ui, "ui.value.off"),
                    Size = new Size(Theme.S(92), Theme.S(28)),
                };
                sw.CheckedChanged += (s, e) => apply(sw.Checked);
                return new RowCard(binding, sw, new List<Control> { sw }, null, v =>
                {
                    updating = true;
                    try { sw.Checked = v is bool && (bool)v; } finally { updating = false; }
                }, ui, session.DataDir, gameDirFn, gameReadyFn);
            }

            if (type == "choice")
            {
                var combo = new FluentComboBox
                {
                    Font = Theme.Body,
                };
                int maxW = Theme.S(160);
                foreach (var opt in binding.Choices)
                {
                    combo.Items.Add(opt.Label);
                    int w = TextRenderer.MeasureText(opt.Label, Theme.Body, new Size(int.MaxValue, Theme.S(28)), TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width + Theme.S(46);
                    if (w > maxW) maxW = w;
                }
                combo.Width = Math.Min(Theme.S(420), maxW);
                combo.DropDownWidth = Math.Max(combo.Width, maxW);
                combo.SelectedIndexChanged += (s, e) =>
                {
                    int idx = combo.SelectedIndex;
                    if (idx >= 0 && idx < binding.Choices.Count) apply(binding.Choices[idx].Value);
                };
                return new RowCard(binding, combo, new List<Control> { combo }, null, v =>
                {
                    updating = true;
                    try
                    {
                        int sel = 0;
                        for (int i = 0; i < binding.Choices.Count; i++)
                            if (MiniJson.ValuesEqual(v, binding.Choices[i].Value)) { sel = i; break; }
                        if (combo.Items.Count > 0) combo.SelectedIndex = sel;
                    }
                    finally { updating = false; }
                }, ui, session.DataDir, gameDirFn, gameReadyFn);
            }

            if (type == "segmented")
            {
                var seg = new SegmentedControl();
                var labels = new List<string>();
                foreach (var opt in binding.Choices) labels.Add(opt.Label);
                seg.SetItems(labels);
                seg.SelectedIndexChanged += (s, e) =>
                {
                    int idx = seg.SelectedIndex;
                    if (idx >= 0 && idx < binding.Choices.Count) apply(binding.Choices[idx].Value);
                };
                return new RowCard(binding, seg, new List<Control> { seg }, null, v =>
                {
                    updating = true;
                    try
                    {
                        int sel = 0;
                        for (int i = 0; i < binding.Choices.Count; i++)
                            if (MiniJson.ValuesEqual(v, binding.Choices[i].Value)) { sel = i; break; }
                        seg.SetSelectedSilent(sel);
                    }
                    finally { updating = false; }
                }, ui, session.DataDir, gameDirFn, gameReadyFn);
            }

            if (type == "slider")
            {
                double lo = binding.MinValue.HasValue ? binding.MinValue.Value : 0.0;
                double hi = binding.MaxValue.HasValue ? binding.MaxValue.Value : 100.0;
                double step = binding.Step.HasValue && binding.Step.Value > 0 ? binding.Step.Value : 1.0;
                int ticks = Math.Max(1, (int)Math.Round((hi - lo) / step));
                var bar = new FluentSlider
                {
                    Minimum = 0,
                    Maximum = ticks,
                    Size = new Size(Theme.S(160), Theme.S(28)),
                };
                var badge = new InkLabel
                {
                    Font = Theme.Body,
                    Ink = Ink.Secondary,
                    TextAlign = ContentAlignment.MiddleRight,
                    Size = new Size(Theme.S(76), Theme.S(26)),
                    AutoSize = false,
                };
                Action<double> setBadge = val =>
                {
                    badge.Text = UITreeBuilder.FormatControlValue("slider", val, binding.Choices, binding.Unit, "", ui);
                    badge.Invalidate();
                    badge.Update();
                };
                Func<object> currentOutVal = () =>
                {
                    double snapped = lo + bar.Value * step;
                    return Math.Abs(snapped - Math.Round(snapped)) < 1e-9 ? (object)(long)Math.Round(snapped) : Math.Round(snapped, 4);
                };
                bar.ValueChanging += (s, e) =>
                {
                    if (updating) return;
                    setBadge(Convert.ToDouble(currentOutVal(), CultureInfo.InvariantCulture));
                };
                bar.ValueCommitted += (s, e) =>
                {
                    if (updating) return;
                    object outVal = currentOutVal();
                    setBadge(Convert.ToDouble(outVal, CultureInfo.InvariantCulture));
                    apply(outVal);
                };
                return new RowCard(binding, bar, new List<Control> { bar, badge }, null, v =>
                {
                    updating = true;
                    try
                    {
                        double num = MiniJson.IsNumber(v) ? Convert.ToDouble(v, CultureInfo.InvariantCulture) : lo;
                        int pos = (int)Math.Round((num - lo) / step);
                        bar.Value = Math.Max(bar.Minimum, Math.Min(bar.Maximum, pos));
                        setBadge(num);
                    }
                    finally { updating = false; }
                }, ui, session.DataDir, gameDirFn, gameReadyFn);
            }

            if (type == "text" || type == "secret")
            {
                var box = new FluentTextBox
                {
                    Font = Theme.Body,
                    Size = new Size(Theme.S(210), Theme.S(28)),
                    UseSystemPasswordChar = (type == "secret"),
                };
                box.TextChanged += (s, e) => apply(box.Text);
                return new RowCard(binding, box, new List<Control> { box }, null, v =>
                {
                    updating = true;
                    try
                    {
                        string text = v == null ? "" : Convert.ToString(v, CultureInfo.InvariantCulture);
                        if (box.Text != text) box.Text = text;
                    }
                    finally { updating = false; }
                }, ui, session.DataDir, gameDirFn, gameReadyFn);
            }

            if (type == "number")
            {
                double lo = binding.MinValue.HasValue ? binding.MinValue.Value : 0.0;
                double hi = binding.MaxValue.HasValue ? binding.MaxValue.Value : 2147483647.0;
                var box = new FluentTextBox
                {
                    Font = Theme.Body,
                    Size = new Size(Theme.S(110), Theme.S(28)),
                };
                Action commitNumber = () =>
                {
                    if (updating) return;
                    double parsed;
                    if (!double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
                    {
                        object cur = binding.Getter();
                        if (cur == null || !double.TryParse(Convert.ToString(cur, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
                            parsed = lo;
                    }
                    double clamped = Math.Max(lo, Math.Min(hi, parsed));
                    object outVal = Math.Abs(clamped - Math.Round(clamped)) < 1e-9 ? (object)(long)Math.Round(clamped) : clamped;
                    updating = true;
                    try
                    {
                        string text = Convert.ToString(outVal, CultureInfo.InvariantCulture);
                        if (box.Text != text) box.Text = text;
                    }
                    finally { updating = false; }
                    apply(outVal);
                };
                box.Leave += (s, e) => commitNumber();
                box.KeyDown += (s, ke) =>
                {
                    if (ke.KeyCode == Keys.Enter)
                    {
                        commitNumber();
                        ke.Handled = true;
                        ke.SuppressKeyPress = true;
                    }
                };
                return new RowCard(binding, box, new List<Control> { box }, null, v =>
                {
                    updating = true;
                    try
                    {
                        string text = v == null ? "" : Convert.ToString(v, CultureInfo.InvariantCulture);
                        if (!box.ContainsFocus && box.Text != text) box.Text = text;
                    }
                    finally { updating = false; }
                }, ui, session.DataDir, gameDirFn, gameReadyFn);
            }

            if (type == "color")
            {
                var hexLbl = new InkLabel
                {
                    Font = Theme.Mono,
                    Ink = Ink.Secondary,
                    TextAlign = ContentAlignment.MiddleRight,
                    Size = new Size(Theme.S(78), Theme.S(28)),
                    AutoSize = false,
                };
                var swatch = new Button
                {
                    Size = new Size(Theme.S(46), Theme.S(28)),
                    FlatStyle = FlatStyle.Flat,
                    Cursor = Cursors.Hand,
                };
                swatch.FlatAppearance.BorderColor = Theme.ControlStroke;
                swatch.Click += (s, e) =>
                {
                    using (var dlg = new ColorDialog { Color = swatch.BackColor, FullOpen = true })
                    {
                        if (dlg.ShowDialog(owner) == DialogResult.OK)
                            apply(ToHex(dlg.Color));
                    }
                };
                return new RowCard(binding, swatch, new List<Control> { hexLbl, swatch }, null, v =>
                {
                    string h = v is string && !string.IsNullOrEmpty((string)v) ? ((string)v).ToUpperInvariant() : "#FFFFFF";
                    hexLbl.Text = h;
                    swatch.BackColor = ParseHexColor(h);
                }, ui, session.DataDir, gameDirFn, gameReadyFn);
            }

            if (type == "path_picker")
            {
                var btnBrowse = new FluentButton { Text = Ui(ui, "ui.path.browse") };
                btnBrowse.Width = btnBrowse.IdealWidth(76);
                var btnOpen = new FluentButton { Text = Ui(ui, "ui.path.open_folder") };
                btnOpen.Width = btnOpen.IdealWidth(96);
                btnBrowse.Click += (s, e) =>
                {
                    string picked = FolderPicker.Pick(owner, binding.Title, gameDirFn(), binding.PickerMode != "file");
                    if (!string.IsNullOrEmpty(picked)) apply(picked);
                };
                btnOpen.Click += (s, e) =>
                {
                    string target = binding.Getter() as string;
                    if (string.IsNullOrEmpty(target)) target = gameDirFn();
                    if (File.Exists(target)) target = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(target) && Directory.Exists(target))
                        Process.Start(new ProcessStartInfo("explorer.exe", "\"" + target + "\"") { UseShellExecute = false });
                };
                RowCard cardRef = null;
                cardRef = new RowCard(binding, btnBrowse, new List<Control> { btnBrowse, btnOpen }, null, v =>
                {
                    string sVal = v as string;
                    if (string.IsNullOrEmpty(sVal) && binding.BuiltinAction == "choose_game_folder" && gameReadyFn())
                        sVal = gameDirFn();
                    if (!string.IsNullOrEmpty(sVal) && binding.BuiltinAction == "choose_game_folder")
                        sVal = GameInstaller.DisplayGamePath(sVal);
                    if (cardRef != null)
                        cardRef.SubtitleLabel.Text = !string.IsNullOrEmpty(sVal) ? sVal : (binding.Subtitle ?? "");
                }, ui, session.DataDir, gameDirFn, gameReadyFn);
                return cardRef;
            }

            if (type == "action_row")
            {
                var btn = new FluentButton { Text = !string.IsNullOrEmpty(binding.ButtonLabel) ? binding.ButtonLabel : binding.Title };
                btn.Width = btn.IdealWidth(84);
                btn.Click += (s, e) => onAction(binding);
                return new RowCard(binding, btn, new List<Control> { btn }, null, null, ui, session.DataDir, gameDirFn, gameReadyFn);
            }

            if (type == "rebind_table")
            {
                var btn = new FluentButton { Text = Ui(ui, "ui.rebind.configure") };
                btn.Width = btn.IdealWidth(136);
                btn.Click += (s, e) => ShowRebindDialog(owner, binding, ui, onChanged, () => session.ActivePromptStyle());
                RowCard cardRef = null;
                cardRef = new RowCard(binding, btn, new List<Control> { btn }, null, v =>
                {
                    if (cardRef == null) return;
                    var d = v as IDictionary<string, object>;
                    var l = v as IList<object>;
                    int count = d != null ? d.Count : (l != null ? l.Count : 0);
                    if (count > 0)
                        cardRef.SubtitleLabel.Text = ManifestLoader.UiText(
                            ui,
                            count == 1 ? "ui.rebind.count_one" : "ui.rebind.count_other",
                            new KeyValuePair<string, string>("count", count.ToString(CultureInfo.InvariantCulture)));
                    else
                        cardRef.SubtitleLabel.Text = !string.IsNullOrEmpty(binding.Subtitle) ? binding.Subtitle : Ui(ui, "ui.rebind.default_summary");
                }, ui, session.DataDir, gameDirFn, gameReadyFn);
                return cardRef;
            }

            if (type == "info_row")
            {
                var valLbl = new InkLabel
                {
                    Font = Theme.Body,
                    Ink = Ink.Secondary,
                    TextAlign = ContentAlignment.MiddleRight,
                    Size = new Size(Theme.S(200), Theme.S(26)),
                    AutoSize = false,
                };
                var card = new RowCard(binding, null, new List<Control> { valLbl }, null, v =>
                {
                    valLbl.Text = v == null ? "" : Convert.ToString(v, CultureInfo.InvariantCulture);
                }, ui, session.DataDir, gameDirFn, gameReadyFn);
                card.TabStop = true;
                return card;
            }

            if (type == "subtitle_preview")
            {
                var preview = new SubtitlePreviewControl(session, binding.SubtitlePreview, ui);
                return new RowCard(binding, preview, new List<Control>(), preview, _ => preview.Invalidate(), ui, session.DataDir, gameDirFn, gameReadyFn);
            }

            if (type == "radial_wheel_preview")
            {
                var preview = new RadialWheelPreviewControl(session, binding.BindingControlId ?? binding.LinkKey, ui);
                return new RowCard(binding, preview, new List<Control>(), preview, _ => preview.Invalidate(), ui, session.DataDir, gameDirFn, gameReadyFn);
            }

            if (type == "ordered_list")
            {
                var subPanel = new Panel { BackColor = Theme.Card, TabStop = true };
                var modsCap = session.Manifest.Capabilities != null && session.Manifest.Capabilities.ContainsKey("mods")
                    ? session.Manifest.Capabilities["mods"] as IDictionary<string, object> : null;
                object allowZipO;
                bool canZipImport = binding.AllowZipDrop && modsCap != null && modsCap.TryGetValue("allowZipImport", out allowZipO) && allowZipO is bool && (bool)allowZipO;
                string[] selectedId = { null };
                if (canZipImport)
                {
                    subPanel.AllowDrop = true;
                    subPanel.DragEnter += (s, e) =>
                    {
                        if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
                        {
                            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                            if (files != null && files.Length > 0 && files[0] != null && files[0].EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                                e.Effect = DragDropEffects.Copy;
                        }
                    };
                    subPanel.DragDrop += (s, e) =>
                    {
                        var files = e.Data != null ? e.Data.GetData(DataFormats.FileDrop) as string[] : null;
                        if (files == null || files.Length == 0 || string.IsNullOrEmpty(files[0])) return;
                        if (!files[0].EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return;
                        ImportModZipFromShell(files[0], session, gameDirFn, binding, ui, apply);
                    };
                }
                return new RowCard(binding, subPanel, new List<Control>(), subPanel, v =>
                {
                    RebuildOrderedSubPanel(subPanel, v as IList<object>, binding, ui, apply, session, owner, gameDirFn, canZipImport, selectedId);
                }, ui, session.DataDir, gameDirFn, gameReadyFn);
            }

            if (type == "controller_diagram")
            {
                var supported = (binding.SupportedTypes != null && binding.SupportedTypes.Count > 0)
                    ? binding.SupportedTypes
                    : new List<string> { "xbox", "playstation" };
                Func<object, string> resolveLayout = val =>
                {
                    if (binding.DiagramLayoutFn != null) return binding.DiagramLayoutFn();
                    string s = (Convert.ToString(val, CultureInfo.InvariantCulture) ?? "").Trim().ToLowerInvariant();
                    if (s == "xbox" || s == "playstation" || s == "nintendo") return s;
                    string polled = (GamepadPoller.PollControllerState().Style ?? "").Trim().ToLowerInvariant();
                    return supported.Contains(polled) ? polled : supported[0];
                };
                string initLayout = resolveLayout(binding.Getter());
                var initCallouts = binding.DiagramCalloutsFn != null ? binding.DiagramCalloutsFn() : binding.Callouts;
                var diag = new ControllerDiagramControl(
                    binding.Title,
                    ui,
                    initCallouts,
                    supported,
                    initLayout,
                    binding.NintendoConfirmEast,
                    binding.DiagramExtraHintsFn);
                diag.PreferredHeightChanged += (s, e) =>
                {
                    if (onChanged != null) onChanged();
                };
                string lastResolvedLayout = initLayout;
                return new RowCard(binding, diag.FocusTarget, new List<Control>(), diag, v =>
                {
                    string curResolved = resolveLayout(v);
                    if (!string.Equals(curResolved, lastResolvedLayout, StringComparison.Ordinal))
                    {
                        lastResolvedLayout = curResolved;
                        diag.SetLayout(curResolved, false);
                    }
                    var nextCallouts = binding.DiagramCalloutsFn != null ? binding.DiagramCalloutsFn() : binding.Callouts;
                    diag.SetCallouts(nextCallouts);
                    diag.RefreshHints(false);
                }, ui, session.DataDir, gameDirFn, gameReadyFn);
            }

            return new RowCard(binding, null, new List<Control>(), null, null, ui, session.DataDir, gameDirFn, gameReadyFn);
        }

        static void ImportModZipFromShell(
            string zipPath,
            RuntimeSession session,
            Func<string> gameDirFn,
            ShellControlBinding binding,
            Dictionary<string, string> ui,
            Action<object> apply)
        {
            try
            {
                string gd = gameDirFn != null ? gameDirFn() : session.GameDir;
                var res = ModManager.ImportModZip(zipPath, gd, session.Manifest);
                var existing = binding.Getter() as IList<object>;
                var merged = ModManager.MergeDiscoveredMods(existing, new List<ModPackageInfo> { res.Mod });
                apply(merged);
                if (binding.OnStatus != null)
                    binding.OnStatus(ManifestLoader.UiText(ui, "ui.mods.imported", new KeyValuePair<string, string>("name", res.Mod.Name)));
            }
            catch (Exception ex)
            {
                if (binding.OnStatus != null)
                    binding.OnStatus(ManifestLoader.UiText(ui, "ui.mods.import_failed", new KeyValuePair<string, string>("reason", ex.Message)));
            }
        }

        static void DisposePictureBoxes(Control root)
        {
            foreach (Control c in root.Controls)
            {
                var pb = c as PictureBox;
                if (pb != null && pb.Image != null)
                {
                    var old = pb.Image;
                    pb.Image = null;
                    old.Dispose();
                }
                if (c.Controls.Count > 0) DisposePictureBoxes(c);
            }
        }

        static string OrderedEntryId(object entry, int idx)
        {
            var dict = entry as IDictionary<string, object>;
            if (dict != null)
            {
                object idObj;
                if (dict.TryGetValue("id", out idObj) && idObj is string && ((string)idObj).Length > 0)
                    return (string)idObj;
            }
            return "__idx_" + idx.ToString(CultureInfo.InvariantCulture);
        }

        static List<object> EnrichModItems(IList<object> rawItems, RuntimeSession session, Func<string> gameDirFn)
        {
            var outList = new List<object>();
            if (rawItems == null) return outList;
            Dictionary<string, ModPackageInfo> byId = null;
            try
            {
                string gd = gameDirFn != null ? gameDirFn() : session.GameDir;
                var discovered = ModManager.DiscoverMods(gd, session.Manifest);
                if (discovered.Count > 0)
                {
                    byId = new Dictionary<string, ModPackageInfo>(StringComparer.Ordinal);
                    for (int i = 0; i < discovered.Count; i++) byId[discovered[i].Id] = discovered[i];
                }
            }
            catch { }
            for (int i = 0; i < rawItems.Count; i++)
            {
                var entry = rawItems[i];
                var dict = entry as IDictionary<string, object>;
                if (dict != null && byId != null)
                {
                    object idO;
                    string eid = dict.TryGetValue("id", out idO) && idO is string ? (string)idO : "";
                    ModPackageInfo meta;
                    if (eid.Length > 0 && byId.TryGetValue(eid, out meta))
                    {
                        var clone = (Dictionary<string, object>)MiniJson.DeepClone(dict);
                        object vO;
                        if ((!clone.TryGetValue("version", out vO) || !(vO is string) || ((string)vO).Length == 0) && !string.IsNullOrEmpty(meta.Version))
                            clone["version"] = meta.Version;
                        if ((!clone.TryGetValue("author", out vO) || !(vO is string) || ((string)vO).Length == 0) && !string.IsNullOrEmpty(meta.Author))
                            clone["author"] = meta.Author;
                        if ((!clone.TryGetValue("description", out vO) || !(vO is string) || ((string)vO).Length == 0) && !string.IsNullOrEmpty(meta.Description))
                            clone["description"] = meta.Description;
                        if ((!clone.TryGetValue("thumbnailPath", out vO) || !(vO is string) || ((string)vO).Length == 0) && !string.IsNullOrEmpty(meta.ThumbnailPath))
                            clone["thumbnailPath"] = meta.ThumbnailPath;
                        IList<object> fList = clone.TryGetValue("files", out vO) ? vO as IList<object> : null;
                        if ((fList == null || fList.Count == 0) && meta.RelFiles.Count > 0)
                        {
                            var fl = new List<object>(meta.RelFiles.Count);
                            for (int j = 0; j < meta.RelFiles.Count; j++) fl.Add(meta.RelFiles[j]);
                            clone["files"] = fl;
                        }
                        outList.Add(clone);
                        continue;
                    }
                }
                outList.Add(entry);
            }
            return outList;
        }

        static Dictionary<string, ModConflictSummary> ComputeOrderedConflicts(IList<object> items)
        {
            var pkgs = new List<ModPackageInfo>();
            for (int i = 0; i < items.Count; i++)
            {
                var d = items[i] as IDictionary<string, object>;
                if (d == null) continue;
                string mid = OrderedEntryId(d, i);
                object nO, enO, fO;
                string name = d.TryGetValue("name", out nO) && nO is string ? (string)nO : mid;
                bool en = !d.TryGetValue("enabled", out enO) || !(enO is bool) || (bool)enO;
                var relFiles = new List<string>();
                var fList = d.TryGetValue("files", out fO) ? fO as IList<object> : null;
                if (fList != null)
                {
                    for (int j = 0; j < fList.Count; j++)
                        if (fList[j] is string) relFiles.Add((string)fList[j]);
                }
                pkgs.Add(new ModPackageInfo { Id = mid, Name = name, RelFiles = relFiles, Enabled = en });
            }
            return ModManager.ComputeModConflicts(pkgs);
        }

        static void PopulateDetailsPanel(
            Panel detailsPanel,
            IList<object> items,
            string selectedId,
            Dictionary<string, ModConflictSummary> conflicts,
            ShellControlBinding binding,
            Dictionary<string, string> ui,
            RuntimeSession session,
            Func<string> gameDirFn)
        {
            DisposePictureBoxes(detailsPanel);
            detailsPanel.Controls.Clear();
            var hdr = new InkLabel { Text = Ui(ui, "ui.mods.details_title"), Font = Theme.BodyStrong, Ink = Ink.Primary, AutoSize = false, Tag = "d_hdr" };
            detailsPanel.Controls.Add(hdr);
            IDictionary<string, object> chosen = null;
            int chosenIdx = -1;
            if (!string.IsNullOrEmpty(selectedId))
            {
                for (int i = 0; i < items.Count; i++)
                {
                    if (string.Equals(OrderedEntryId(items[i], i), selectedId, StringComparison.Ordinal))
                    {
                        chosen = items[i] as IDictionary<string, object>;
                        chosenIdx = i;
                        break;
                    }
                }
            }
            if (chosen == null)
            {
                var prompt = new InkLabel { Text = Ui(ui, "ui.mods.select_prompt"), Font = Theme.Caption, Ink = Ink.Tertiary, AutoSize = false, Tag = "d_prompt" };
                detailsPanel.Controls.Add(prompt);
                return;
            }
            string mid = OrderedEntryId(chosen, chosenIdx);
            object tO, nO, aO, vO, dO;
            string gd = gameDirFn != null ? gameDirFn() : session.GameDir;
            string thumbPath = chosen.TryGetValue("thumbnailPath", out tO) && tO is string ? (string)tO : "";
            if (!string.IsNullOrEmpty(thumbPath) && ModManager.IsSafeModThumbnail(thumbPath, gd, session.Manifest))
            {
                try
                {
                    byte[] bytes = File.ReadAllBytes(thumbPath);
                    using (var ms = new MemoryStream(bytes))
                    using (var loaded = Image.FromStream(ms))
                    {
                        var bmp = new Bitmap(loaded);
                        var pb = new PictureBox
                        {
                            Image = bmp,
                            SizeMode = PictureBoxSizeMode.Zoom,
                            Size = new Size(Theme.S(64), Theme.S(64)),
                            BackColor = Theme.Card,
                            Tag = "d_thumb",
                        };
                        detailsPanel.Controls.Add(pb);
                    }
                }
                catch { }
            }
            string title = chosen.TryGetValue("name", out nO) && nO is string && ((string)nO).Length > 0 ? (string)nO : mid;
            detailsPanel.Controls.Add(new InkLabel { Text = title, Font = Theme.Body, Ink = Ink.Primary, AutoSize = false, Tag = "d_title" });
            string author = chosen.TryGetValue("author", out aO) && aO is string ? ((string)aO).Trim() : "";
            string version = chosen.TryGetValue("version", out vO) && vO is string ? ((string)vO).Trim() : "";
            if (!string.IsNullOrEmpty(author) || !string.IsNullOrEmpty(version))
            {
                string av = ManifestLoader.UiText(
                    ui,
                    "ui.mods.author_version",
                    new KeyValuePair<string, string>("author", string.IsNullOrEmpty(author) ? "-" : author),
                    new KeyValuePair<string, string>("version", string.IsNullOrEmpty(version) ? "-" : version));
                detailsPanel.Controls.Add(new InkLabel { Text = av, Font = Theme.Caption, Ink = Ink.Secondary, AutoSize = false, Tag = "d_av" });
            }
            string desc = chosen.TryGetValue("description", out dO) && dO is string ? ((string)dO).Trim() : "";
            if (string.IsNullOrEmpty(desc)) desc = Ui(ui, "ui.mods.no_description");
            detailsPanel.Controls.Add(new InkLabel { Text = desc, Font = Theme.Caption, Ink = Ink.Secondary, AutoSize = false, Tag = "d_desc" });
            if (binding.ShowConflicts)
            {
                ModConflictSummary s;
                conflicts.TryGetValue(mid, out s);
                string ctext;
                bool isOver = false;
                if (s == null || s.ConflictFiles.Count == 0)
                {
                    ctext = Ui(ui, "ui.mods.conflicts_none");
                }
                else
                {
                    var parts = new List<string>
                    {
                        ManifestLoader.UiText(ui, "ui.mods.conflicts_count", new KeyValuePair<string, string>("count", s.ConflictFiles.Count.ToString(CultureInfo.InvariantCulture)))
                    };
                    if (s.WinningCount > 0)
                        parts.Add(ManifestLoader.UiText(ui, "ui.mods.conflict_wins", new KeyValuePair<string, string>("count", s.WinningCount.ToString(CultureInfo.InvariantCulture))));
                    if (s.OverriddenCount > 0)
                    {
                        isOver = true;
                        string winner = "";
                        if (s.OverriddenBy.Count > 0)
                        {
                            var sortedKeys = new List<string>(s.OverriddenBy.Keys);
                            sortedKeys.Sort(StringComparer.OrdinalIgnoreCase);
                            winner = s.OverriddenBy[sortedKeys[0]];
                        }
                        parts.Add(ManifestLoader.UiText(ui, "ui.mods.conflict_overridden", new KeyValuePair<string, string>("winner", winner), new KeyValuePair<string, string>("count", s.OverriddenCount.ToString(CultureInfo.InvariantCulture))));
                    }
                    ctext = string.Join("\n", parts.ToArray());
                }
                detailsPanel.Controls.Add(new InkLabel { Text = ctext, Font = Theme.Caption, Ink = isOver ? Ink.Warn : Ink.Tertiary, AutoSize = false, Tag = "d_conflict" });
            }
        }

        static void RebuildOrderedSubPanel(
            Panel subPanel,
            IList<object> rawItems,
            ShellControlBinding binding,
            Dictionary<string, string> ui,
            Action<object> apply,
            RuntimeSession session,
            Form owner,
            Func<string> gameDirFn,
            bool canZipImport,
            string[] selectedId)
        {
            bool richMode = binding.DetailsPane || binding.ShowConflicts || canZipImport;
            IList<object> items = richMode ? (IList<object>)EnrichModItems(rawItems, session, gameDirFn) : (rawItems ?? new List<object>());
            Dictionary<string, ModConflictSummary> conflicts = binding.ShowConflicts ? ComputeOrderedConflicts(items) : new Dictionary<string, ModConflictSummary>(StringComparer.Ordinal);

            subPanel.SuspendLayout();
            DisposePictureBoxes(subPanel);
            subPanel.Controls.Clear();

            if (canZipImport)
            {
                var btnImport = new FluentButton { Text = Ui(ui, "ui.mods.import_zip"), Tag = "toolbar_import" };
                btnImport.Width = btnImport.IdealWidth(112);
                btnImport.Click += (s, e) =>
                {
                    using (var ofd = new OpenFileDialog())
                    {
                        ofd.Title = Ui(ui, "ui.mods.import_zip");
                        ofd.Filter = "*.zip|*.zip";
                        ofd.Multiselect = false;
                        if (ofd.ShowDialog(owner) == DialogResult.OK && !string.IsNullOrEmpty(ofd.FileName))
                            ImportModZipFromShell(ofd.FileName, session, gameDirFn, binding, ui, apply);
                    }
                };
                subPanel.Controls.Add(btnImport);
                var dropHint = new InkLabel { Text = Ui(ui, "ui.mods.drop_hint"), Font = Theme.Caption, Ink = Ink.Tertiary, AutoSize = false, Tag = "drop_hint" };
                subPanel.Controls.Add(dropHint);
            }

            Panel detailsPanel = null;
            if (binding.DetailsPane)
            {
                detailsPanel = new Panel { BackColor = Theme.CardLit, Tag = "details" };
                PopulateDetailsPanel(detailsPanel, items, selectedId[0], conflicts, binding, ui, session, gameDirFn);
            }

            if (items == null || items.Count == 0)
            {
                var empty = new InkLabel { Text = Ui(ui, "ui.list.empty"), Font = Theme.Caption, Ink = Ink.Tertiary, AutoSize = false };
                subPanel.Controls.Add(empty);
                if (detailsPanel != null) subPanel.Controls.Add(detailsPanel);
                subPanel.ResumeLayout();
                return;
            }
            for (int i = 0; i < items.Count; i++)
            {
                int idx = i;
                var entry = items[i];
                string mid = OrderedEntryId(entry, idx);
                var dict = entry as IDictionary<string, object>;
                string label;
                string subText = "";
                bool isWarn = false;
                bool hasToggle = false;
                bool enabled = true;
                if (dict != null)
                {
                    object nObj, idObj, enObj, subObj, warnObj;
                    label = dict.TryGetValue("name", out nObj) && nObj is string ? (string)nObj
                        : (dict.TryGetValue("id", out idObj) && idObj != null ? idObj.ToString() : idx.ToString(CultureInfo.InvariantCulture));
                    var parts = new List<string>();
                    if (dict.TryGetValue("subtitle", out subObj) && subObj is string && !string.IsNullOrEmpty((string)subObj))
                        parts.Add((string)subObj);
                    if (dict.TryGetValue("warning", out warnObj) && warnObj is string && !string.IsNullOrEmpty((string)warnObj))
                    {
                        parts.Add((string)warnObj);
                        isWarn = true;
                    }
                    if (binding.ShowConflicts)
                    {
                        ModConflictSummary csum;
                        if (conflicts.TryGetValue(mid, out csum))
                        {
                            if (csum.OverriddenCount > 0)
                            {
                                string winner = "";
                                if (csum.OverriddenBy.Count > 0)
                                {
                                    var sortedKeys = new List<string>(csum.OverriddenBy.Keys);
                                    sortedKeys.Sort(StringComparer.OrdinalIgnoreCase);
                                    winner = csum.OverriddenBy[sortedKeys[0]];
                                }
                                parts.Add(ManifestLoader.UiText(ui, "ui.mods.conflict_overridden", new KeyValuePair<string, string>("winner", winner), new KeyValuePair<string, string>("count", csum.OverriddenCount.ToString(CultureInfo.InvariantCulture))));
                                isWarn = true;
                            }
                            else if (csum.WinningCount > 0)
                            {
                                parts.Add(ManifestLoader.UiText(ui, "ui.mods.conflict_wins", new KeyValuePair<string, string>("count", csum.WinningCount.ToString(CultureInfo.InvariantCulture))));
                            }
                        }
                    }
                    subText = string.Join(" | ", parts.ToArray());
                    hasToggle = true;
                    enabled = !dict.TryGetValue("enabled", out enObj) || !(enObj is bool) || (bool)enObj;
                }
                else
                {
                    label = entry == null ? "" : entry.ToString();
                }

                var row = new Panel { BackColor = Theme.CardLit };
                var lbl = new InkLabel { Text = label, Font = Theme.Body, Ink = Ink.Primary, AutoSize = false, Tag = "title" };
                var btnUp = new FluentButton { Text = Ui(ui, "ui.list.move_up"), Enabled = idx > 0 };
                btnUp.Width = btnUp.IdealWidth(76);
                var btnDown = new FluentButton { Text = Ui(ui, "ui.list.move_down"), Enabled = idx + 1 < items.Count };
                btnDown.Width = btnDown.IdealWidth(88);

                EventHandler onSelect = null;
                if (binding.DetailsPane && detailsPanel != null)
                {
                    onSelect = (s, e) =>
                    {
                        selectedId[0] = mid;
                        PopulateDetailsPanel(detailsPanel, items, selectedId[0], conflicts, binding, ui, session, gameDirFn);
                        int dh = LayoutDetailsPanel(detailsPanel, detailsPanel.Width);
                        detailsPanel.Height = dh;
                        var form = owner as LauncherForm;
                        if (form != null)
                        {
                            form.RelayoutActivePage();
                        }
                        else
                        {
                            var card = subPanel.Parent as RowCard;
                            if (card != null && card.Width > 0) card.LayoutAtWidth(card.Width);
                        }
                        detailsPanel.Invalidate();
                    };
                    row.Click += onSelect;
                    lbl.Click += onSelect;
                }

                btnUp.Click += (s, e) =>
                {
                    if (idx <= 0 || rawItems == null) return;
                    var copy = (List<object>)MiniJson.DeepClone(rawItems);
                    object tmp = copy[idx]; copy[idx] = copy[idx - 1]; copy[idx - 1] = tmp;
                    apply(copy);
                };
                btnDown.Click += (s, e) =>
                {
                    if (rawItems == null || idx + 1 >= rawItems.Count) return;
                    var copy = (List<object>)MiniJson.DeepClone(rawItems);
                    object tmp = copy[idx]; copy[idx] = copy[idx + 1]; copy[idx + 1] = tmp;
                    apply(copy);
                };

                row.Controls.Add(lbl);
                if (!string.IsNullOrEmpty(subText))
                {
                    var subLbl = new InkLabel
                    {
                        Text = subText,
                        Font = Theme.Caption,
                        Ink = isWarn ? Ink.Warn : Ink.Secondary,
                        AutoSize = false,
                        Tag = "sub",
                    };
                    if (onSelect != null)
                        subLbl.Click += onSelect;
                    row.Controls.Add(subLbl);
                }
                if (hasToggle)
                {
                    var sw = new ToggleSwitch { Checked = enabled, OnText = Ui(ui, "ui.value.on"), OffText = Ui(ui, "ui.value.off"), Size = new Size(Theme.S(76), Theme.S(26)) };
                    sw.CheckedChanged += (s, e) =>
                    {
                        if (rawItems == null) return;
                        var copy = (List<object>)MiniJson.DeepClone(rawItems);
                        var d = copy[idx] as IDictionary<string, object>;
                        if (d != null) { d["enabled"] = sw.Checked; apply(copy); }
                    };
                    row.Controls.Add(sw);
                }
                row.Controls.Add(btnUp);
                row.Controls.Add(btnDown);
                subPanel.Controls.Add(row);
            }
            if (detailsPanel != null) subPanel.Controls.Add(detailsPanel);
            subPanel.ResumeLayout();
        }

        static int LayoutDetailsPanel(Panel detailsPanel, int width)
        {
            int pad = Theme.S(10);
            int innerW = Math.Max(Theme.S(80), width - pad * 2);
            int y = pad;
            foreach (Control c in detailsPanel.Controls)
            {
                var pb = c as PictureBox;
                if (pb != null)
                {
                    int sz = Theme.S(64);
                    pb.SetBounds(pad, y, sz, sz);
                    y += sz + Theme.S(6);
                    continue;
                }
                var il = c as InkLabel;
                if (il != null)
                {
                    int h = Math.Max(Theme.S(18), RowCard.MeasureTextHeight(il.Text, il.Font, innerW));
                    il.SetBounds(pad, y, innerW, h);
                    y += h + Theme.S(4);
                }
            }
            return Math.Max(Theme.S(48), y + pad);
        }

        public static int LayoutOrderedSubPanel(Panel subPanel, int width)
        {
            int y = 0;
            Panel detailsPanel = null;
            foreach (Control item in subPanel.Controls)
            {
                string tag = item.Tag as string;
                if (string.Equals(tag, "toolbar_import", StringComparison.Ordinal))
                {
                    item.Location = new Point(0, y);
                    y += item.Height + Theme.S(6);
                    continue;
                }
                if (string.Equals(tag, "drop_hint", StringComparison.Ordinal))
                {
                    var hl = item as InkLabel;
                    if (hl != null)
                    {
                        int h = Math.Max(Theme.S(18), RowCard.MeasureTextHeight(hl.Text, hl.Font, width));
                        hl.SetBounds(0, y, width, h);
                        y += h + Theme.S(6);
                    }
                    continue;
                }
                if (string.Equals(tag, "details", StringComparison.Ordinal))
                {
                    detailsPanel = item as Panel;
                    continue;
                }
                var emptyLbl = item as InkLabel;
                if (emptyLbl != null)
                {
                    int h = Math.Max(Theme.S(22), RowCard.MeasureTextHeight(emptyLbl.Text, emptyLbl.Font, width));
                    emptyLbl.SetBounds(0, y, width, h);
                    y += h + Theme.S(4);
                    continue;
                }
                var row = item as Panel;
                if (row == null) continue;
                int pad = Theme.S(8);
                int innerRowW = Math.Max(Theme.S(80), width - pad * 2);
                int controlsW = 0;
                int maxCtrlH = 0;
                InkLabel title = null;
                InkLabel subLbl = null;
                foreach (Control c in row.Controls)
                {
                    var il = c as InkLabel;
                    if (il != null)
                    {
                        if (string.Equals(il.Tag as string, "sub", StringComparison.Ordinal)) subLbl = il;
                        else title = il;
                        continue;
                    }
                    controlsW += c.Width + Theme.S(6);
                    if (c.Height > maxCtrlH) maxCtrlH = c.Height;
                }
                if (controlsW > 0) controlsW -= Theme.S(6);

                bool stackRow = controlsW > innerRowW * 60 / 100 || controlsW + Theme.S(100) > innerRowW;
                if (stackRow)
                {
                    int labelW = innerRowW;
                    int th = title != null ? Math.Max(Theme.S(22), RowCard.MeasureTextHeight(title.Text, title.Font, labelW)) : 0;
                    int sh = subLbl != null ? Math.Max(Theme.S(16), RowCard.MeasureTextHeight(subLbl.Text, subLbl.Font, labelW)) : 0;
                    int cy = pad;
                    if (title != null)
                    {
                        title.SetBounds(pad, cy, labelW, th);
                        cy += th + (subLbl != null ? Theme.S(2) : Theme.S(6));
                    }
                    if (subLbl != null)
                    {
                        subLbl.SetBounds(pad, cy, labelW, sh);
                        cy += sh + Theme.S(6);
                    }
                    int rx = pad;
                    int lineH = 0;
                    foreach (Control c in row.Controls)
                    {
                        if (c is InkLabel) continue;
                        if (rx > pad && rx + c.Width > pad + innerRowW)
                        {
                            rx = pad;
                            cy += lineH + Theme.S(6);
                            lineH = 0;
                        }
                        c.Location = new Point(rx, cy);
                        rx += c.Width + Theme.S(6);
                        if (c.Height > lineH) lineH = c.Height;
                    }
                    int rowH = Math.Max(Theme.S(38), cy + lineH + pad);
                    row.SetBounds(0, y, width, rowH);
                    y += rowH + Theme.S(4);
                }
                else
                {
                    int labelW = Math.Max(Theme.S(80), innerRowW - controlsW - (controlsW > 0 ? Theme.S(8) : 0));
                    int th = title != null ? Math.Max(Theme.S(22), RowCard.MeasureTextHeight(title.Text, title.Font, labelW)) : 0;
                    int sh = subLbl != null ? Math.Max(Theme.S(16), RowCard.MeasureTextHeight(subLbl.Text, subLbl.Font, labelW)) : 0;
                    int textH = th + (subLbl != null ? Theme.S(2) + sh : 0);
                    int rowH = Math.Max(Theme.S(38), Math.Max(textH, maxCtrlH) + pad * 2);
                    row.SetBounds(0, y, width, rowH);
                    int ty = (rowH - textH) / 2;
                    if (title != null)
                    {
                        title.SetBounds(pad, ty, labelW, th);
                        ty += th + Theme.S(2);
                    }
                    if (subLbl != null)
                        subLbl.SetBounds(pad, ty, labelW, sh);
                    int rx = width - pad;
                    for (int k = row.Controls.Count - 1; k >= 0; k--)
                    {
                        var c = row.Controls[k];
                        if (c is InkLabel) continue;
                        rx -= c.Width;
                        c.Location = new Point(rx, (rowH - c.Height) / 2);
                        rx -= Theme.S(6);
                    }
                    y += rowH + Theme.S(4);
                }
            }
            if (detailsPanel != null)
            {
                y += Theme.S(4);
                int dh = LayoutDetailsPanel(detailsPanel, width);
                detailsPanel.SetBounds(0, y, width, dh);
                y += dh + Theme.S(4);
            }
            return Math.Max(Theme.S(22), y);
        }

        internal static class GamepadPoller
        {
            public static bool IsCapturingRebind;
            public static bool Disabled;

            [StructLayout(LayoutKind.Sequential)]
            struct JoyInfoEx
            {
                public uint dwSize;
                public uint dwFlags;
                public uint dwXpos;
                public uint dwYpos;
                public uint dwZpos;
                public uint dwRpos;
                public uint dwUpos;
                public uint dwVpos;
                public uint dwButtons;
                public uint dwButtonNumber;
                public uint dwPOV;
                public uint dwReserved1;
                public uint dwReserved2;
            }

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            struct JoyCapsW
            {
                public ushort wMid;
                public ushort wPid;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
                public string szPname;
                public uint wXmin, wXmax, wYmin, wYmax, wZmin, wZmax;
                public uint wNumButtons, wPeriodMin, wPeriodMax;
                public uint wRmin, wRmax, wUmin, wUmax, wVmin, wVmax;
                public uint wCaps, wMaxAxes, wNumAxes, wMaxButtons;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
                public string szRegKey;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
                public string szOEMVxD;
            }

            [DllImport("winmm.dll", EntryPoint = "joyGetPosEx")]
            static extern uint JoyGetPosEx(uint uJoyID, ref JoyInfoEx pji);

            [DllImport("winmm.dll", EntryPoint = "joyGetDevCapsW", CharSet = CharSet.Unicode)]
            static extern uint JoyGetDevCaps(uint uJoyID, out JoyCapsW pjc, uint cbjc);

            public static ControllerState PollControllerState()
            {
                if (Disabled)
                    return new ControllerState(false, new HashSet<string>(StringComparer.Ordinal), 0.0, 0.0, "none", "");
                ControllerState xState;
                List<string> xCanon;
                bool hasX = GamepadHid.TryPollXInput(out xState, out xCanon);

                ControllerState hState;
                List<string> hCanon;
                bool hasH = GamepadHid.TryPollHid(out hState, out hCanon);

                if (hasX || hasH)
                {
                    var mergedButtons = new HashSet<string>(StringComparer.Ordinal);
                    double mlX = 0.0;
                    double mlY = 0.0;
                    var devices = new List<KeyValuePair<string, int>>();
                    if (hasX && xState != null)
                    {
                        foreach (string b in xState.Buttons) mergedButtons.Add(b);
                        if (Math.Abs(xState.LX) > Math.Abs(mlX)) mlX = xState.LX;
                        if (Math.Abs(xState.LY) > Math.Abs(mlY)) mlY = xState.LY;
                        devices.Add(new KeyValuePair<string, int>(xState.DeviceName ?? "Xbox Controller", 0));
                    }
                    if (hasH && hState != null)
                    {
                        foreach (string b in hState.Buttons) mergedButtons.Add(b);
                        if (Math.Abs(hState.LX) > Math.Abs(mlX)) mlX = hState.LX;
                        if (Math.Abs(hState.LY) > Math.Abs(mlY)) mlY = hState.LY;
                        int vid = hState.Style == "playstation" ? ControllerHid.VendorSony : (hState.Style == "nintendo" ? ControllerHid.VendorNintendo : 0);
                        devices.Add(new KeyValuePair<string, int>(hState.DeviceName ?? "", vid));
                    }
                    string prefStyle;
                    string prefName;
                    ControllerNavProcessor.ChoosePreferredController(devices, out prefStyle, out prefName);
                    return new ControllerState(true, mergedButtons, mlX, mlY, prefStyle, prefName);
                }

                var buttons = new HashSet<string>(StringComparer.Ordinal);
                double lx = 0.0, ly = 0.0;
                bool connected = false;
                var winmmDevices = new List<KeyValuePair<string, int>>();
                var capsById = new Dictionary<uint, KeyValuePair<string, int>>();
                try
                {
                    for (uint id = 0; id < 4; id++)
                    {
                        JoyCapsW caps;
                        if (JoyGetDevCaps(id, out caps, (uint)Marshal.SizeOf(typeof(JoyCapsW))) == 0)
                        {
                            capsById[id] = new KeyValuePair<string, int>(caps.szPname ?? "", caps.wMid);
                        }
                    }
                }
                catch (DllNotFoundException) { }
                catch (EntryPointNotFoundException) { }

                try
                {
                    for (uint id = 0; id < 4; id++)
                    {
                        var info = new JoyInfoEx { dwSize = (uint)Marshal.SizeOf(typeof(JoyInfoEx)), dwFlags = 0xFF };
                        if (JoyGetPosEx(id, ref info) != 0) continue;
                        connected = true;
                        KeyValuePair<string, int> devInfo;
                        if (capsById.TryGetValue(id, out devInfo))
                            winmmDevices.Add(devInfo);
                        else
                            winmmDevices.Add(new KeyValuePair<string, int>("", 0));
                        if ((info.dwButtons & 1u) != 0) buttons.Add("a");
                        if ((info.dwButtons & 2u) != 0) buttons.Add("b");
                        if ((info.dwButtons & 16u) != 0) buttons.Add("lb");
                        if ((info.dwButtons & 32u) != 0) buttons.Add("rb");
                        if ((info.dwButtons & 64u) != 0) buttons.Add("select");
                        if ((info.dwButtons & 128u) != 0) buttons.Add("start");
                        if (info.dwPOV != 0xFFFF && info.dwPOV < 36000)
                        {
                            uint pov = info.dwPOV;
                            if (pov <= 4500 || pov >= 31500) buttons.Add("up");
                            if (pov >= 4500 && pov <= 13500) buttons.Add("right");
                            if (pov >= 13500 && pov <= 22500) buttons.Add("down");
                            if (pov >= 22500 && pov <= 31500) buttons.Add("left");
                        }
                        double nx = (info.dwXpos - 32768.0) / 32768.0;
                        double ny = (info.dwYpos - 32768.0) / 32768.0;
                        if (Math.Abs(nx) > Math.Abs(lx)) lx = nx;
                        if (Math.Abs(ny) > Math.Abs(ly)) ly = ny;
                    }
                }
                catch (DllNotFoundException) { }
                catch (EntryPointNotFoundException) { }
                string style = "none";
                string devName = "";
                if (connected)
                    ControllerNavProcessor.ChoosePreferredController(winmmDevices, out style, out devName);
                return new ControllerState(connected, buttons, lx, ly, style, devName);
            }

            public static List<string> GetPressedButtons()
            {
                if (Disabled)
                    return new List<string>();
                var merged = new List<string>();
                ControllerState xState;
                List<string> xCanon;
                if (GamepadHid.TryPollXInput(out xState, out xCanon) && xCanon != null)
                {
                    for (int i = 0; i < xCanon.Count; i++)
                        if (!merged.Contains(xCanon[i])) merged.Add(xCanon[i]);
                }

                ControllerState hState;
                List<string> hCanon;
                if (GamepadHid.TryPollHid(out hState, out hCanon) && hCanon != null)
                {
                    for (int i = 0; i < hCanon.Count; i++)
                        if (!merged.Contains(hCanon[i])) merged.Add(hCanon[i]);
                }
                if (merged.Count > 0)
                    return merged;

                var pressed = new List<string>();
                try
                {
                    for (uint id = 0; id < 4; id++)
                    {
                        var info = new JoyInfoEx { dwSize = (uint)Marshal.SizeOf(typeof(JoyInfoEx)), dwFlags = 0x80 };
                        if (JoyGetPosEx(id, ref info) != 0) continue;
                        for (int bit = 0; bit < 16; bit++)
                        {
                            if ((info.dwButtons & (1u << bit)) != 0)
                                pressed.Add("PadButton" + (bit + 1).ToString(CultureInfo.InvariantCulture));
                        }
                    }
                }
                catch (DllNotFoundException) { }
                catch (EntryPointNotFoundException) { }
                return pressed;
            }
        }

        sealed class ScanCodeMessageFilter : IMessageFilter
        {
            public int LastScanCode;
            public bool LastExtended;
            public Func<string, bool> OnMouseOrWheel;

            public bool PreFilterMessage(ref Message m)
            {
                if (m.Msg == 0x0100 || m.Msg == 0x0104)
                {
                    long lp = m.LParam.ToInt64();
                    LastScanCode = (int)((lp >> 16) & 0xFF);
                    LastExtended = (lp & 0x01000000) != 0;
                }
                else if (OnMouseOrWheel != null)
                {
                    string canon = null;
                    if (m.Msg == 0x0201) canon = "MouseLeft";
                    else if (m.Msg == 0x0204) canon = "MouseRight";
                    else if (m.Msg == 0x0207) canon = "MouseMiddle";
                    else if (m.Msg == 0x020B)
                    {
                        int xbtn = (int)((m.WParam.ToInt64() >> 16) & 0xFFFF);
                        if (xbtn == 1) canon = "MouseX1";
                        else if (xbtn == 2) canon = "MouseX2";
                    }
                    else if (m.Msg == 0x020A)
                    {
                        short delta = unchecked((short)((m.WParam.ToInt64() >> 16) & 0xFFFF));
                        canon = InputNames.FromWinFormsWheel(delta);
                    }
                    if (!string.IsNullOrEmpty(canon) && OnMouseOrWheel(canon))
                        return true;
                }
                return false;
            }
        }

        static void ShowRebindDialog(Form owner, ShellControlBinding binding, Dictionary<string, string> ui, Action onChanged, Func<string> styleFn = null)
        {
            using (var dlg = BuildRebindDialog(owner, binding, ui, onChanged, styleFn))
            {
                dlg.ShowDialog(owner);
            }
        }

        internal static Form BuildRebindDialog(Form owner, ShellControlBinding binding, Dictionary<string, string> ui, Action onChanged, Func<string> styleFn = null)
        {
            var dlg = new Form
            {
                Text = binding.Title,
                StartPosition = FormStartPosition.CenterParent,
                Size = new Size(Theme.S(620), Theme.S(460)),
                BackColor = Theme.Window,
                MinimizeBox = false,
                MaximizeBox = false,
                KeyPreview = true,
            };
            var padTimer = new Timer { Interval = 30 };
            {
                var scanFilter = new ScanCodeMessageFilter();
                Application.AddMessageFilter(scanFilter);
                var actions = binding.Actions ?? new List<RebindActionSpec>();
                var presets = binding.Presets ?? new List<RebindPresetSpec>();
                var working = InputNames.NormalizeBindingsMap(binding.Getter(), actions);

                var statusHost = new Panel
                {
                    Dock = DockStyle.Top,
                    Height = 0,
                    BackColor = Theme.Window,
                    Visible = false,
                };
                var statusLabel = new InkLabel
                {
                    Font = Theme.Caption,
                    Ink = Ink.Secondary,
                    AutoSize = false,
                };
                statusHost.Controls.Add(statusLabel);

                Action<string> setStatus = msg =>
                {
                    if (string.IsNullOrEmpty(msg))
                    {
                        statusLabel.Text = "";
                        statusHost.Visible = false;
                        statusHost.Height = 0;
                        return;
                    }
                    int sw = Math.Max(Theme.S(120), dlg.ClientSize.Width - Theme.S(28));
                    int sh = Math.Max(Theme.S(18), RowCard.MeasureTextHeight(msg, Theme.Caption, sw));
                    statusLabel.Text = msg;
                    statusLabel.SetBounds(Theme.S(14), Theme.S(6), sw, sh);
                    statusHost.Height = sh + Theme.S(12);
                    statusHost.Visible = true;
                };
                dlg.Resize += (s, e) => { if (statusHost.Visible) setStatus(statusLabel.Text); };

                FlowLayoutPanel presetBar = null;
                if (presets.Count > 0)
                {
                    presetBar = new FlowLayoutPanel
                    {
                        Dock = DockStyle.Top,
                        Height = Theme.S(40),
                        FlowDirection = FlowDirection.LeftToRight,
                        Padding = new Padding(Theme.S(14), Theme.S(6), Theme.S(14), 0),
                    };
                }

                var panel = new FlowLayoutPanel
                {
                    Dock = DockStyle.Fill,
                    FlowDirection = FlowDirection.TopDown,
                    WrapContents = false,
                    AutoScroll = true,
                    Padding = new Padding(Theme.S(14)),
                };
                var footerBar = new Panel { Dock = DockStyle.Bottom, Height = Theme.S(48), BackColor = Theme.Card };
                var btnReset = new FluentButton
                {
                    Text = Ui(ui, "ui.rebind.reset"),
                    Width = Theme.S(96),
                };
                var btnClose = new FluentButton
                {
                    Text = Ui(ui, "ui.rebind.close"),
                    Width = Theme.S(96),
                };
                Action layoutFooter = () =>
                {
                    btnClose.Location = new Point(Math.Max(Theme.S(120), footerBar.ClientSize.Width - btnClose.Width - Theme.S(14)), Theme.S(8));
                    btnReset.Location = new Point(Math.Max(Theme.S(12), btnClose.Left - btnReset.Width - Theme.S(10)), Theme.S(8));
                };
                footerBar.Resize += (s, e) => layoutFooter();
                btnClose.Click += (s, e) => dlg.Close();
                footerBar.Controls.Add(btnReset);
                footerBar.Controls.Add(btnClose);
                layoutFooter();

                var rowButtons = new Dictionary<string, FluentButton>(StringComparer.Ordinal);
                string capturingAct = null;
                string capturingSlot = null;
                var heldPadPressed = new HashSet<string>(StringComparer.Ordinal);
                Func<string> activeStyle = () => styleFn != null ? (styleFn() ?? "") : "";

                Func<string, string, string> slotText = (aid, slot) =>
                {
                    Dictionary<string, string> slots;
                    string val = null;
                    if (working.TryGetValue(aid, out slots)) slots.TryGetValue(slot, out val);
                    return string.IsNullOrEmpty(val) ? Ui(ui, "ui.rebind.unbound") : InputNames.DisplayLabel(val, slot == "gamepad" ? activeStyle() : "");
                };

                Action saveWorking = () =>
                {
                    var boxed = new Dictionary<string, object>(StringComparer.Ordinal);
                    foreach (var kv in working)
                    {
                        var sub = new Dictionary<string, object>(StringComparer.Ordinal);
                        foreach (var skv in kv.Value) sub[skv.Key] = skv.Value;
                        boxed[kv.Key] = sub;
                    }
                    binding.Setter(boxed);
                };

                Action stopCapture = () =>
                {
                    bool wasCapturing = GamepadPoller.IsCapturingRebind;
                    padTimer.Stop();
                    if (capturingAct != null && capturingSlot != null)
                    {
                        FluentButton prevBtn;
                        if (rowButtons.TryGetValue(capturingAct + ":" + capturingSlot, out prevBtn))
                            prevBtn.Text = slotText(capturingAct, capturingSlot);
                        capturingAct = null;
                        capturingSlot = null;
                    }
                    heldPadPressed.Clear();
                    if (wasCapturing)
                    {
                        var lf = owner as LauncherForm;
                        if (lf != null) lf.SyncControllerAfterCapture();
                    }
                    GamepadPoller.IsCapturingRebind = false;
                };

                Action refreshButtons = () =>
                {
                    foreach (var kv in rowButtons)
                    {
                        int sep = kv.Key.IndexOf(':');
                        if (sep > 0)
                            kv.Value.Text = slotText(kv.Key.Substring(0, sep), kv.Key.Substring(sep + 1));
                    }
                };

                Action<string, string> commitBinding = (act, canonical) =>
                {
                    string swappedWith, err;
                    var updated = InputNames.ApplyBinding(working, actions, act, canonical, out swappedWith, out err);
                    string padStyle = activeStyle();
                    if (err == "disallowed")
                    {
                        string actLabel = act;
                        foreach (var a in actions) if (a.Id == act) { actLabel = a.Label; break; }
                        setStatus(Ui(ui, "ui.rebind.disallowed_device")
                            .Replace("{input}", InputNames.DisplayLabel(canonical, padStyle))
                            .Replace("{action}", actLabel));
                        stopCapture();
                        return;
                    }
                    if (err != null) { stopCapture(); return; }
                    working = updated;
                    saveWorking();
                    if (!string.IsNullOrEmpty(swappedWith))
                    {
                        string otherLabel = swappedWith;
                        foreach (var a in actions) if (a.Id == swappedWith) { otherLabel = a.Label; break; }
                        setStatus(Ui(ui, "ui.rebind.swapped")
                            .Replace("{input}", InputNames.DisplayLabel(canonical, padStyle))
                            .Replace("{action}", otherLabel));
                    }
                    else
                    {
                        setStatus("");
                    }
                    refreshButtons();
                    onChanged();
                    stopCapture();
                };

                Action rebuildRows = () =>
                {
                    stopCapture();
                    panel.SuspendLayout();
                    panel.Controls.Clear();
                    rowButtons.Clear();

                    var items = new List<RebindActionSpec>(actions);
                    if (items.Count == 0 && working.Count > 0)
                    {
                        var sortedKeys = new List<string>(working.Keys);
                        sortedKeys.Sort(StringComparer.Ordinal);
                        foreach (var k in sortedKeys)
                        {
                            items.Add(new RebindActionSpec
                            {
                                Id = k,
                                Label = k,
                                Group = "default",
                                AllowedDevices = new List<string> { "keyboard", "mouse", "wheel" },
                                AllowEmpty = true,
                            });
                        }
                    }

                    if (items.Count == 0)
                    {
                        panel.Controls.Add(new InkLabel { Text = Ui(ui, "ui.rebind.default_summary"), Font = Theme.Body, Ink = Ink.Secondary, AutoSize = true });
                    }
                    else
                    {
                        foreach (var actSpec in items)
                        {
                            var act = actSpec;
                            bool hasKbm = act.AllowedDevices == null || act.AllowedDevices.Count == 0 || act.AllowedDevices.Contains("keyboard") || act.AllowedDevices.Contains("mouse") || act.AllowedDevices.Contains("wheel");
                            bool hasPad = act.AllowedDevices != null && act.AllowedDevices.Contains("gamepad");
                            int btnsW = 0;
                            if (hasKbm) btnsW += Theme.S(114) + (act.AllowEmpty ? Theme.S(64) : 0);
                            if (hasPad) btnsW += Theme.S(114) + (act.AllowEmpty ? Theme.S(64) : 0);
                            int rowW = Theme.S(568);
                            int lblW = Math.Max(Theme.S(120), rowW - btnsW - Theme.S(24));
                            int lblH = Math.Max(Theme.S(22), RowCard.MeasureTextHeight(act.Label ?? "", Theme.Body, lblW));
                            int rowH = Math.Max(Theme.S(40), lblH + Theme.S(16));
                            var row = new Panel { Width = rowW, Height = rowH, BackColor = Theme.Card, Margin = new Padding(0, 0, 0, Theme.S(6)) };
                            var lbl = new InkLabel { Text = act.Label, Font = Theme.Body, Ink = Ink.Primary, Location = new Point(Theme.S(10), (rowH - lblH) / 2), Size = new Size(lblW, lblH), AutoSize = false };
                            row.Controls.Add(lbl);

                            int rx = Theme.S(10) + lblW + Theme.S(10);
                            int btnY = (rowH - Theme.S(32)) / 2;
                            if (hasKbm)
                            {
                                var kbBtn = new FluentButton
                                {
                                    Text = slotText(act.Id, "keyboard"),
                                    AccessibleName = act.Label + ": " + Ui(ui, "ui.rebind.keyboard_slot"),
                                    Location = new Point(rx, btnY),
                                    Width = Theme.S(110),
                                };
                                rowButtons[act.Id + ":keyboard"] = kbBtn;
                                kbBtn.Click += (s, e) =>
                                {
                                    stopCapture();
                                    GamepadPoller.IsCapturingRebind = true;
                                    capturingAct = act.Id;
                                    capturingSlot = "keyboard";
                                    kbBtn.Text = "...";
                                    setStatus(Ui(ui, "ui.rebind.press_prompt"));
                                    heldPadPressed.Clear();
                                    foreach (var p in GamepadPoller.GetPressedButtons()) heldPadPressed.Add(p);
                                    padTimer.Start();
                                };
                                row.Controls.Add(kbBtn);
                                rx += Theme.S(114);
                                if (act.AllowEmpty)
                                {
                                    var clrKb = new FluentButton
                                    {
                                        Text = Ui(ui, "ui.rebind.clear"),
                                        AccessibleName = Ui(ui, "ui.rebind.clear") + " (" + Ui(ui, "ui.rebind.keyboard_slot") + "): " + act.Label,
                                        Location = new Point(rx, btnY),
                                        Width = Theme.S(58),
                                    };
                                    clrKb.Click += (s, e) =>
                                    {
                                        stopCapture();
                                        working = InputNames.ClearBinding(working, actions, act.Id, "keyboard");
                                        saveWorking();
                                        refreshButtons();
                                        onChanged();
                                    };
                                    row.Controls.Add(clrKb);
                                    rx += Theme.S(64);
                                }
                            }
                            if (hasPad)
                            {
                                var padBtn = new FluentButton
                                {
                                    Text = slotText(act.Id, "gamepad"),
                                    AccessibleName = act.Label + ": " + Ui(ui, "ui.rebind.gamepad_slot"),
                                    Location = new Point(rx, btnY),
                                    Width = Theme.S(110),
                                };
                                rowButtons[act.Id + ":gamepad"] = padBtn;
                                padBtn.Click += (s, e) =>
                                {
                                    stopCapture();
                                    GamepadPoller.IsCapturingRebind = true;
                                    capturingAct = act.Id;
                                    capturingSlot = "gamepad";
                                    padBtn.Text = "...";
                                    setStatus(Ui(ui, "ui.rebind.press_prompt"));
                                    heldPadPressed.Clear();
                                    foreach (var p in GamepadPoller.GetPressedButtons()) heldPadPressed.Add(p);
                                    padTimer.Start();
                                };
                                row.Controls.Add(padBtn);
                                rx += Theme.S(114);
                                if (act.AllowEmpty)
                                {
                                    var clrPad = new FluentButton
                                    {
                                        Text = Ui(ui, "ui.rebind.clear"),
                                        AccessibleName = Ui(ui, "ui.rebind.clear") + " (" + Ui(ui, "ui.rebind.gamepad_slot") + "): " + act.Label,
                                        Location = new Point(rx, btnY),
                                        Width = Theme.S(58),
                                    };
                                    clrPad.Click += (s, e) =>
                                    {
                                        stopCapture();
                                        working = InputNames.ClearBinding(working, actions, act.Id, "gamepad");
                                        saveWorking();
                                        refreshButtons();
                                        onChanged();
                                    };
                                    row.Controls.Add(clrPad);
                                }
                            }
                            panel.Controls.Add(row);
                        }
                    }
                    panel.ResumeLayout();
                };

                if (presetBar != null)
                {
                    foreach (var preSpec in presets)
                    {
                        var pre = preSpec;
                        var pbtn = new FluentButton { Text = pre.Label, AutoSize = true, Margin = new Padding(0, 0, Theme.S(6), 0) };
                        pbtn.Click += (s, e) =>
                        {
                            stopCapture();
                            working = InputNames.ApplyPreset(actions, pre);
                            saveWorking();
                            setStatus("");
                            onChanged();
                            rebuildRows();
                        };
                        presetBar.Controls.Add(pbtn);
                    }
                }

                btnReset.Click += (s, e) =>
                {
                    stopCapture();
                    working = InputNames.DefaultBindingsMap(actions);
                    saveWorking();
                    setStatus("");
                    onChanged();
                    rebuildRows();
                };

                dlg.KeyDown += (s, ke) =>
                {
                    if (capturingAct == null) return;
                    if (ke.KeyCode == Keys.Escape)
                    {
                        setStatus("");
                        stopCapture();
                    }
                    else if (capturingSlot != "gamepad")
                    {
                        string canon = InputNames.FromWindowsScanCode(scanFilter.LastScanCode, scanFilter.LastExtended)
                            ?? InputNames.FromWinFormsKey((int)ke.KeyCode);
                        if (!string.IsNullOrEmpty(canon)) commitBinding(capturingAct, canon);
                    }
                    ke.Handled = true;
                    ke.SuppressKeyPress = true;
                };

                scanFilter.OnMouseOrWheel = canon =>
                {
                    if (capturingAct == null || capturingSlot == "gamepad" || !dlg.ContainsFocus) return false;
                    if (footerBar.RectangleToScreen(footerBar.ClientRectangle).Contains(Control.MousePosition)) return false;
                    commitBinding(capturingAct, canon);
                    return true;
                };

                padTimer.Tick += (s, e) =>
                {
                    if (capturingAct == null) { padTimer.Stop(); return; }
                    var curPressed = new HashSet<string>(GamepadPoller.GetPressedButtons(), StringComparer.Ordinal);
                    heldPadPressed.IntersectWith(curPressed);
                    foreach (var p in curPressed)
                    {
                        if (heldPadPressed.Contains(p)) continue;
                        string canon = InputNames.FromGamepadButton(p);
                        if (string.IsNullOrEmpty(canon)) continue;
                        heldPadPressed.Add(p);
                        if (capturingSlot != "gamepad")
                        {
                            var lf = owner as LauncherForm;
                            bool nintendoEast = lf == null || lf.NintendoConfirmEast;
                            if (ControllerNavProcessor.IsCancelInput(canon, activeStyle(), nintendoEast))
                            {
                                setStatus("");
                                stopCapture();
                            }
                            break;
                        }
                        commitBinding(capturingAct, canon);
                        break;
                    }
                };

                bool cleanedUp = false;
                Action cleanup = () =>
                {
                    if (cleanedUp) return;
                    cleanedUp = true;
                    stopCapture();
                    Application.RemoveMessageFilter(scanFilter);
                    padTimer.Dispose();
                };
                dlg.Load += (s, e) => { Theme.StyleFrame(dlg); layoutFooter(); };
                dlg.FormClosed += (s, e) => cleanup();
                dlg.Disposed += (s, e) => cleanup();
                rebuildRows();
                dlg.Controls.Add(panel);
                if (presetBar != null) dlg.Controls.Add(presetBar);
                dlg.Controls.Add(statusHost);
                dlg.Controls.Add(footerBar);
                return dlg;
            }
        }
    }
}
