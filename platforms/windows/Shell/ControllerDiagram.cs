// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace Psylaunch.Shell
{
    sealed class ControllerDiagramControl : Panel
    {
        static readonly string[] ValidLayouts = { "xbox", "playstation", "nintendo" };

        readonly List<string> _supportedLayouts;
        readonly List<KeyValuePair<string, FluentButton>> _layoutButtons = new List<KeyValuePair<string, FluentButton>>();
        readonly InkLabel _hdr;
        readonly ControllerDiagramCanvas _canvas;
        readonly InkLabel _hintLbl;
        readonly Dictionary<string, string> _ui;
        readonly bool _nintendoConfirmEast;
        readonly Func<string, List<string>> _extraHintsFn;
        List<string> _extraHints = new List<string>();
        string _activeLayout;
        string _lastHintText = "";
        int _lastMeasuredHintH = -1;
        bool _inLayout;

        public event EventHandler PreferredHeightChanged;

        public Control FocusTarget
        {
            get { return _layoutButtons.Count > 1 ? (Control)_layoutButtons[0].Value : _canvas; }
        }

        public string ActiveLayout { get { return _activeLayout; } }

        public ControllerDiagramControl(
            string title,
            Dictionary<string, string> ui,
            Dictionary<string, string> callouts,
            IList<string> supportedLayouts = null,
            string initialLayout = "xbox",
            bool nintendoConfirmEast = true,
            Func<string, List<string>> extraHintsFn = null)
        {
            _ui = ui ?? new Dictionary<string, string>(StringComparer.Ordinal);
            _nintendoConfirmEast = nintendoConfirmEast;
            _extraHintsFn = extraHintsFn;
            _supportedLayouts = NormalizeLayouts(supportedLayouts);
            string initLow = (initialLayout ?? "").Trim().ToLowerInvariant();
            _activeLayout = _supportedLayouts.Contains(initLow) ? initLow : _supportedLayouts[0];
            if (_extraHintsFn != null)
            {
                var initHints = _extraHintsFn(_activeLayout);
                if (initHints != null) _extraHints = new List<string>(initHints);
            }

            BackColor = Theme.Card;
            Height = Theme.S(326);

            _hdr = new InkLabel
            {
                Text = string.IsNullOrEmpty(title) ? Ui("ui.controller.diagram_title") : title,
                Font = Theme.BodyStrong,
                Ink = Ink.Primary,
                AutoSize = false,
            };
            Controls.Add(_hdr);

            if (_supportedLayouts.Count > 1)
            {
                foreach (string lay in _supportedLayouts)
                {
                    string captured = lay;
                    string lbl = Ui(LayoutLabelKey(lay));
                    var btn = new FluentButton
                    {
                        Text = lbl,
                        AccessibleName = lbl,
                        Height = Theme.S(28),
                    };
                    btn.Click += (s, e) => SetLayout(captured);
                    _layoutButtons.Add(new KeyValuePair<string, FluentButton>(lay, btn));
                    Controls.Add(btn);
                }
            }

            _canvas = new ControllerDiagramCanvas(_activeLayout, _ui, callouts);
            Controls.Add(_canvas);

            _hintLbl = new InkLabel
            {
                Font = Theme.Caption,
                Ink = Ink.Secondary,
                AutoSize = false,
                TextAlign = ContentAlignment.TopCenter,
                UseMnemonic = false,
            };
            Controls.Add(_hintLbl);

            UpdateButtons();
            LayoutForWidth(Math.Max(Theme.S(320), Width));
            Resize += (s, e) =>
            {
                if (!_inLayout) LayoutForWidth(Width);
            };
        }

        static List<string> NormalizeLayouts(IList<string> raw)
        {
            var result = new List<string>();
            if (raw != null)
            {
                foreach (var item in raw)
                {
                    string low = (item ?? "").Trim().ToLowerInvariant();
                    if (Array.IndexOf(ValidLayouts, low) >= 0 && !result.Contains(low))
                        result.Add(low);
                }
            }
            if (result.Count == 0)
            {
                result.Add("xbox");
                result.Add("playstation");
            }
            return result;
        }

        string Ui(string key)
        {
            string val;
            return _ui.TryGetValue(key, out val) ? val : "";
        }

        internal static string LayoutLabelKey(string layout)
        {
            if (layout == "playstation") return "ui.controller.layout_playstation";
            if (layout == "nintendo") return "ui.controller.layout_nintendo";
            return "ui.controller.layout_xbox";
        }

        internal static string HintKey(string layout, bool nintendoConfirmEast)
        {
            if (layout == "playstation") return "ui.controller.diagram_hint_ps";
            if (layout == "nintendo") return nintendoConfirmEast ? "ui.controller.diagram_hint_nintendo" : "ui.controller.diagram_hint_nintendo_south";
            return "ui.controller.diagram_hint_xbox";
        }

        string BuildHintText()
        {
            var lines = new List<string>();
            if (_extraHints != null)
            {
                foreach (var line in _extraHints)
                {
                    if (!string.IsNullOrEmpty(line) && !string.IsNullOrEmpty(line.Trim()))
                        lines.Add(line);
                }
            }
            string menuHint = Ui(HintKey(_activeLayout, _nintendoConfirmEast));
            if (!string.IsNullOrEmpty(menuHint))
                lines.Add(menuHint);
            return string.Join("\n", lines.ToArray());
        }

        public void SetLayout(string layout, bool notifyHeight = true)
        {
            string low = (layout ?? "").Trim().ToLowerInvariant();
            if (!_supportedLayouts.Contains(low) || low == _activeLayout) return;
            _activeLayout = low;
            _canvas.LayoutMode = low;
            if (_extraHintsFn != null)
            {
                var nextHints = _extraHintsFn(_activeLayout);
                _extraHints = nextHints != null ? new List<string>(nextHints) : new List<string>();
            }
            UpdateButtons();
            _canvas.UpdateAccessibility();
            _canvas.Invalidate();
            RefreshHintLayout(notifyHeight);
        }

        public void SetCallouts(Dictionary<string, string> callouts)
        {
            if (_canvas.UpdateCallouts(callouts))
            {
                _canvas.UpdateAccessibility();
                _canvas.Invalidate();
            }
        }

        public void RefreshHints(bool notifyHeight = true)
        {
            if (_extraHintsFn == null) return;
            var incoming = _extraHintsFn(_activeLayout) ?? new List<string>();
            bool same = incoming.Count == _extraHints.Count;
            if (same)
            {
                for (int i = 0; i < incoming.Count; i++)
                {
                    if (!string.Equals(incoming[i], _extraHints[i], StringComparison.Ordinal))
                    {
                        same = false;
                        break;
                    }
                }
            }
            if (!same)
            {
                _extraHints = new List<string>(incoming);
                RefreshHintLayout(notifyHeight);
            }
        }

        void RefreshHintLayout(bool notifyHeight)
        {
            string hintText = BuildHintText();
            if (string.Equals(hintText, _lastHintText, StringComparison.Ordinal)) return;
            _lastHintText = hintText;
            _hintLbl.Text = hintText;
            _hintLbl.Visible = !string.IsNullOrEmpty(hintText);
            int availW = Math.Max(Theme.S(200), Width - Theme.S(24));
            int newHintH = string.IsNullOrEmpty(hintText)
                ? 0
                : Math.Max(Theme.S(18), RowCard.MeasureTextHeight(hintText, _hintLbl.Font, availW));
            if (notifyHeight && !_inLayout && newHintH != _lastMeasuredHintH)
            {
                var handler = PreferredHeightChanged;
                if (handler != null) handler(this, EventArgs.Empty);
            }
        }

        void UpdateButtons()
        {
            foreach (var kv in _layoutButtons)
            {
                kv.Value.Accent = kv.Key == _activeLayout;
                kv.Value.Invalidate();
            }
        }

        public int LayoutForWidth(int width)
        {
            _inLayout = true;
            try
            {
                int pad = Theme.S(12);
                int gap = Theme.S(6);
                int availW = Math.Max(Theme.S(200), width - pad * 2);

                int btnsW = 0;
                for (int i = 0; i < _layoutButtons.Count; i++)
                {
                    var b = _layoutButtons[i].Value;
                    b.Height = Theme.S(28);
                    b.Width = Math.Min(availW, b.IdealWidth(72));
                    btnsW += b.Width + (i > 0 ? gap : 0);
                }

                int titleW = TextRenderer.MeasureText(
                    _hdr.Text,
                    _hdr.Font,
                    new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.NoPrefix).Width + Theme.S(4);

                int canvasTop;
                if (_layoutButtons.Count == 0 || titleW + Theme.S(12) + btnsW <= availW)
                {
                    int rightX = pad + availW;
                    int firstBtnLeft = rightX;
                    for (int i = _layoutButtons.Count - 1; i >= 0; i--)
                    {
                        var b = _layoutButtons[i].Value;
                        rightX -= b.Width;
                        b.Location = new Point(rightX, Theme.S(10));
                        firstBtnLeft = rightX;
                        rightX -= gap;
                    }
                    int hdrW = _layoutButtons.Count > 0 ? Math.Max(Theme.S(80), firstBtnLeft - pad - Theme.S(8)) : availW;
                    _hdr.SetBounds(pad, Theme.S(12), hdrW, Theme.S(24));
                    canvasTop = Theme.S(46);
                }
                else
                {
                    int hdrH = Math.Max(Theme.S(22), RowCard.MeasureTextHeight(_hdr.Text, _hdr.Font, availW));
                    _hdr.SetBounds(pad, Theme.S(10), availW, hdrH);

                    int bx = pad;
                    int by = _hdr.Bottom + Theme.S(6);
                    int rowMaxH = 0;
                    for (int i = 0; i < _layoutButtons.Count; i++)
                    {
                        var b = _layoutButtons[i].Value;
                        if (bx > pad && bx + b.Width > pad + availW)
                        {
                            bx = pad;
                            by += rowMaxH + gap;
                            rowMaxH = 0;
                        }
                        b.Location = new Point(bx, by);
                        bx += b.Width + gap;
                        if (b.Height > rowMaxH) rowMaxH = b.Height;
                    }
                    canvasTop = by + rowMaxH + Theme.S(8);
                }

                int canvasH = Theme.S(248);
                _canvas.SetBounds(pad, canvasTop, availW, canvasH);
                string hintText = BuildHintText();
                _lastHintText = hintText;
                _hintLbl.Text = hintText;
                if (string.IsNullOrEmpty(hintText))
                {
                    _hintLbl.Visible = false;
                    _lastMeasuredHintH = 0;
                    return _canvas.Bottom + Theme.S(8);
                }
                int hintH = Math.Max(Theme.S(18), RowCard.MeasureTextHeight(hintText, _hintLbl.Font, availW));
                _hintLbl.SetBounds(pad, _canvas.Bottom + Theme.S(4), availW, hintH);
                _hintLbl.Visible = true;
                _lastMeasuredHintH = hintH;
                return _hintLbl.Bottom + Theme.S(10);
            }
            finally
            {
                _inLayout = false;
            }
        }
    }

    sealed class ControllerDiagramCanvas : Control
    {
        public string LayoutMode;
        readonly Dictionary<string, string> _ui;
        Dictionary<string, string> _callouts;

        public ControllerDiagramCanvas(
            string layoutMode,
            Dictionary<string, string> ui,
            Dictionary<string, string> callouts)
        {
            LayoutMode = layoutMode ?? "xbox";
            _ui = ui ?? new Dictionary<string, string>(StringComparer.Ordinal);
            _callouts = callouts != null
                ? new Dictionary<string, string>(callouts, StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal);
            DoubleBuffered = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AccessibleRole = AccessibleRole.Graphic;
            UpdateAccessibility();
        }

        public bool UpdateCallouts(Dictionary<string, string> next)
        {
            var incoming = next ?? new Dictionary<string, string>(StringComparer.Ordinal);
            if (incoming.Count == _callouts.Count)
            {
                bool same = true;
                foreach (var kv in incoming)
                {
                    string existing;
                    if (!_callouts.TryGetValue(kv.Key, out existing) || !string.Equals(existing, kv.Value, StringComparison.Ordinal))
                    {
                        same = false;
                        break;
                    }
                }
                if (same) return false;
            }
            _callouts = new Dictionary<string, string>(incoming, StringComparer.Ordinal);
            return true;
        }

        static Dictionary<string, string> SlotKeys(string layout)
        {
            if (layout == "playstation")
            {
                return new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    { "L2", "ui.controller.slot_l2_ps" },
                    { "L1", "ui.controller.slot_l1_ps" },
                    { "View", "ui.controller.slot_view_ps" },
                    { "LeftStick", "ui.controller.slot_left_stick" },
                    { "Dpad", "ui.controller.slot_dpad" },
                    { "R2", "ui.controller.slot_r2_ps" },
                    { "R1", "ui.controller.slot_r1_ps" },
                    { "Menu", "ui.controller.slot_menu_ps" },
                    { "Face", "ui.controller.slot_face_ps" },
                    { "RightStick", "ui.controller.slot_right_stick" },
                };
            }
            if (layout == "nintendo")
            {
                return new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    { "L2", "ui.controller.slot_l2_nintendo" },
                    { "L1", "ui.controller.slot_l1_nintendo" },
                    { "View", "ui.controller.slot_view_nintendo" },
                    { "LeftStick", "ui.controller.slot_left_stick_nintendo" },
                    { "Dpad", "ui.controller.slot_dpad" },
                    { "R2", "ui.controller.slot_r2_nintendo" },
                    { "R1", "ui.controller.slot_r1_nintendo" },
                    { "Menu", "ui.controller.slot_menu_nintendo" },
                    { "Face", "ui.controller.slot_face_nintendo" },
                    { "RightStick", "ui.controller.slot_right_stick_nintendo" },
                };
            }
            return new Dictionary<string, string>(StringComparer.Ordinal)
            {
                { "L2", "ui.controller.slot_l2_xbox" },
                { "L1", "ui.controller.slot_l1_xbox" },
                { "View", "ui.controller.slot_view_xbox" },
                { "LeftStick", "ui.controller.slot_left_stick" },
                { "Dpad", "ui.controller.slot_dpad" },
                { "R2", "ui.controller.slot_r2_xbox" },
                { "R1", "ui.controller.slot_r1_xbox" },
                { "Menu", "ui.controller.slot_menu_xbox" },
                { "Face", "ui.controller.slot_face_xbox" },
                { "RightStick", "ui.controller.slot_right_stick" },
            };
        }

        public void UpdateAccessibility()
        {
            string lay = LayoutMode ?? "xbox";
            var sk = SlotKeys(lay);
            AccessibleName = Ui("ui.controller.diagram_title") + ": " + Ui(ControllerDiagramControl.LayoutLabelKey(lay));
            string[] order = { "L2", "L1", "View", "LeftStick", "Dpad", "R2", "R1", "Menu", "Face", "RightStick" };
            var parts = new List<string>();
            foreach (var slot in order)
            {
                string part = (Ui(sk[slot]) + " " + CalloutText(slot)).Trim();
                if (part.Length > 0) parts.Add(part);
            }
            AccessibleDescription = string.Join(", ", parts);
        }

        string Ui(string key)
        {
            string val;
            return _ui.TryGetValue(key, out val) ? val : "";
        }

        string CalloutText(string slotKey)
        {
            string val;
            return _callouts.TryGetValue(slotKey, out val) ? val : "";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Theme.Card);

            float w = Width;
            float h = Height;
            float drawH = Math.Max(80f, h);
            float cx = w * 0.5f;
            float cy = drawH * 0.46f;
            float scale = Math.Min(w / 650f, drawH / 230f);
            if (scale < 0.5f) scale = 0.5f;

            Func<float, float, PointF> P = (x, y) => new PointF(cx + x * scale, cy + y * scale);

            string lay = LayoutMode ?? "xbox";
            bool ps = lay == "playstation";
            bool nin = lay == "nintendo";
            bool dark = Theme.Dark;

            Color bodyTop = dark ? Color.FromArgb(62, 62, 74) : Color.FromArgb(246, 247, 251);
            Color bodyBot = dark ? Color.FromArgb(36, 36, 44) : Color.FromArgb(218, 222, 232);
            Color bodyStroke = dark ? Color.FromArgb(108, 108, 126) : Color.FromArgb(150, 156, 172);
            Color trimFill = dark ? Color.FromArgb(125, 28, 28, 34) : Color.FromArgb(210, 46, 48, 58);
            Color gripFill = dark ? Color.FromArgb(170, 32, 34, 42) : Color.FromArgb(190, 68, 72, 84);
            Color wellFill = dark ? Color.FromArgb(24, 24, 30) : Color.FromArgb(202, 207, 218);
            Color faceFill = dark ? Color.FromArgb(24, 24, 30) : Color.FromArgb(46, 50, 60);
            Color bumpFill = dark ? Color.FromArgb(50, 50, 62) : Color.FromArgb(212, 216, 228);
            Color capTop = dark ? Color.FromArgb(84, 84, 98) : Color.FromArgb(250, 251, 254);
            Color capBot = dark ? Color.FromArgb(52, 52, 62) : Color.FromArgb(222, 226, 236);
            Color capStroke = dark ? Color.FromArgb(132, 132, 152) : Color.FromArgb(138, 144, 160);
            Color lineCol = dark ? Color.FromArgb(115, 115, 134) : Color.FromArgb(142, 148, 164);
            Color shadowCol = dark ? Color.FromArgb(60, 0, 0, 0) : Color.FromArgb(30, 20, 25, 40);
            Color guideFill = dark ? Color.FromArgb(40, 40, 48) : Color.FromArgb(248, 250, 254);

            // Triggers and bumpers behind the shoulders
            using (var trigPath = BuildShoulderPath(P, -78f, -44f, -66f, -54f))
            using (var trigPathR = BuildShoulderPath(P, 44f, 78f, -66f, -54f))
            using (var bumpPath = BuildShoulderPath(P, -86f, -38f, -58f, -44f))
            using (var bumpPathR = BuildShoulderPath(P, 38f, 86f, -58f, -44f))
            using (var tb = new SolidBrush(wellFill))
            using (var bb = new SolidBrush(bumpFill))
            using (var sp = new Pen(bodyStroke, 1.2f * scale))
            {
                g.FillPath(tb, trigPath); g.DrawPath(sp, trigPath);
                g.FillPath(tb, trigPathR); g.DrawPath(sp, trigPathR);
                g.FillPath(bb, bumpPath); g.DrawPath(sp, bumpPath);
                g.FillPath(bb, bumpPathR); g.DrawPath(sp, bumpPathR);
            }

            using (var body = ps ? BuildPlayStationBody(P) : (nin ? BuildNintendoBody(P) : BuildXboxBody(P)))
            {
                using (var shift = new Matrix())
                {
                    shift.Translate(0f, 3.5f * scale);
                    using (var shadow = (GraphicsPath)body.Clone())
                    {
                        shadow.Transform(shift);
                        using (var sb = new SolidBrush(shadowCol))
                            g.FillPath(sb, shadow);
                    }
                }
                RectangleF bounds = body.GetBounds();
                if (bounds.Width >= 1f && bounds.Height >= 1f)
                {
                    using (var gb = new LinearGradientBrush(bounds, bodyTop, bodyBot, LinearGradientMode.Vertical))
                        g.FillPath(gb, body);
                }

                GraphicsState clipState = g.Save();
                try
                {
                    g.SetClip(body, CombineMode.Intersect);
                    if (ps)
                    {
                        using (var trim = new GraphicsPath())
                        {
                            trim.StartFigure();
                            trim.AddBezier(P(-44f, -10f), P(-24f, -6f), P(24f, -6f), P(44f, -10f));
                            trim.AddBezier(P(44f, -10f), P(62f, -4f), P(72f, 20f), P(64f, 38f));
                            trim.AddBezier(P(64f, 38f), P(48f, 32f), P(24f, 32f), P(0f, 32f));
                            trim.AddBezier(P(0f, 32f), P(-24f, 32f), P(-48f, 32f), P(-64f, 38f));
                            trim.AddBezier(P(-64f, 38f), P(-72f, 20f), P(-62f, -4f), P(-44f, -10f));
                            trim.CloseFigure();
                            using (var fb = new SolidBrush(trimFill))
                                g.FillPath(fb, trim);
                        }
                    }
                    else if (nin)
                    {
                        using (var gb = new SolidBrush(gripFill))
                        {
                            for (int sIdx = 0; sIdx < 2; sIdx++)
                            {
                                float side = sIdx == 0 ? -1f : 1f;
                                using (var grip = new GraphicsPath())
                                {
                                    grip.StartFigure();
                                    grip.AddBezier(P(side * 76f, -16f), P(side * 96f, -12f), P(side * 116f, 20f), P(side * 114f, 76f));
                                    grip.AddLine(P(side * 114f, 76f), P(side * 66f, 76f));
                                    grip.AddBezier(P(side * 66f, 76f), P(side * 64f, 36f), P(side * 66f, 4f), P(side * 76f, -16f));
                                    grip.CloseFigure();
                                    g.FillPath(gb, grip);
                                }
                            }
                        }
                    }
                }
                finally
                {
                    g.Restore(clipState);
                }

                using (var sp = new Pen(bodyStroke, 1.6f * scale))
                    g.DrawPath(sp, body);
            }

            PointF ltPt = P(-60f, -60f);
            PointF lbPt = P(-62f, -50f);
            PointF rtPt = P(60f, -60f);
            PointF rbPt = P(62f, -50f);
            PointF viewPt = ps ? P(-43f, -34f) : (nin ? P(-21f, -28f) : P(-18f, -18f));
            PointF menuPt = ps ? P(43f, -34f) : (nin ? P(21f, -28f) : P(18f, -18f));
            PointF lsPt = ps ? P(-36f, 12f) : P(-54f, -14f);
            PointF dpadPt = ps ? P(-66f, -16f) : P(-30f, 18f);
            PointF facePt = ps ? P(66f, -16f) : P(54f, -14f);
            PointF rsPt = ps ? P(36f, 12f) : P(30f, 18f);

            if (ps)
            {
                using (var tp = new GraphicsPath())
                {
                    tp.AddPolygon(new[] { P(-34f, -52f), P(34f, -52f), P(29f, -18f), P(-29f, -18f) });
                    using (var tb = new SolidBrush(wellFill))
                    using (var tpen = new Pen(Theme.Accent, 1.5f * scale))
                    {
                        g.FillPath(tb, tp);
                        g.DrawPath(tpen, tp);
                    }
                }
                DrawPill(g, viewPt, 5f * scale, 10f * scale, -14f, capTop, capStroke, scale);
                DrawPill(g, menuPt, 5f * scale, 10f * scale, 14f, capTop, capStroke, scale);
                using (var fb = new SolidBrush(capTop))
                using (var sp = new Pen(capStroke, 1.0f * scale))
                {
                    var psb = P(0f, 12f);
                    float r = 6f * scale;
                    g.FillEllipse(fb, psb.X - r, psb.Y - r, r * 2f, r * 2f);
                    g.DrawEllipse(sp, psb.X - r, psb.Y - r, r * 2f, r * 2f);
                }
                using (var db = new SolidBrush(bodyStroke))
                {
                    for (int row = 0; row < 2; row++)
                    {
                        for (int col = -2; col <= 2; col++)
                        {
                            var dp = P(col * 3.8f, -6f + row * 3.5f);
                            g.FillEllipse(db, dp.X - 0.9f * scale, dp.Y - 0.9f * scale, 1.8f * scale, 1.8f * scale);
                        }
                    }
                }
            }
            else if (nin)
            {
                DrawPill(g, viewPt, 10f * scale, 5.2f * scale, 0f, capTop, capStroke, scale);
                DrawPill(g, menuPt, 10f * scale, 5.2f * scale, 0f, capTop, capStroke, scale);
                using (var symFont = new Font(Theme.Caption.FontFamily, Math.Max(6.5f, 7.5f * scale), FontStyle.Bold, GraphicsUnit.Pixel))
                using (var symBrush = new SolidBrush(Theme.Text))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString("-", symFont, symBrush, new RectangleF(viewPt.X - 6f * scale, viewPt.Y - 6f * scale, 12f * scale, 12f * scale), sf);
                    g.DrawString("+", symFont, symBrush, new RectangleF(menuPt.X - 6f * scale, menuPt.Y - 6f * scale, 12f * scale, 12f * scale), sf);
                }
                var capPt = P(-14f, -8f);
                using (var cp = RoundRectPath(capPt.X - 4.8f * scale, capPt.Y - 4.8f * scale, 9.6f * scale, 9.6f * scale, 2.0f * scale))
                using (var fb = new SolidBrush(capTop))
                using (var sp = new Pen(capStroke, 1.0f * scale))
                {
                    g.FillPath(fb, cp);
                    g.DrawPath(sp, cp);
                }
                var homePt = P(14f, -8f);
                float hr = 5.6f * scale;
                using (var hb = new SolidBrush(guideFill))
                using (var hp = new Pen(Theme.Accent, 1.4f * scale))
                {
                    g.FillEllipse(hb, homePt.X - hr, homePt.Y - hr, hr * 2f, hr * 2f);
                    g.DrawEllipse(hp, homePt.X - hr, homePt.Y - hr, hr * 2f, hr * 2f);
                }
            }
            else
            {
                var guide = P(0f, -38f);
                float gr = 10f * scale;
                using (var gb = new SolidBrush(guideFill))
                using (var gp = new Pen(Theme.Accent, 1.8f * scale))
                {
                    g.FillEllipse(gb, guide.X - gr, guide.Y - gr, gr * 2f, gr * 2f);
                    g.DrawEllipse(gp, guide.X - gr, guide.Y - gr, gr * 2f, gr * 2f);
                }
                using (var fb = new SolidBrush(capTop))
                using (var sp = new Pen(capStroke, 1.0f * scale))
                {
                    float sr = 5.2f * scale;
                    g.FillEllipse(fb, viewPt.X - sr, viewPt.Y - sr, sr * 2f, sr * 2f);
                    g.DrawEllipse(sp, viewPt.X - sr, viewPt.Y - sr, sr * 2f, sr * 2f);
                    g.FillEllipse(fb, menuPt.X - sr, menuPt.Y - sr, sr * 2f, sr * 2f);
                    g.DrawEllipse(sp, menuPt.X - sr, menuPt.Y - sr, sr * 2f, sr * 2f);
                }
                DrawPill(g, P(0f, -6f), 9f * scale, 4.5f * scale, 0f, capTop, capStroke, scale);
            }

            DrawStick(g, lsPt, scale, wellFill, capTop, capBot, capStroke);
            DrawStick(g, rsPt, scale, wellFill, capTop, capBot, capStroke);

            if (ps) DrawSplitDPad(g, dpadPt, scale, capTop, capStroke);
            else DrawCrossDPad(g, dpadPt, scale, wellFill, capTop, capStroke);

            float fd = 13.5f * scale;
            if (ps)
            {
                DrawFaceButton(g, facePt.X, facePt.Y - fd, scale, "△", faceFill, Color.FromArgb(64, 214, 178));
                DrawFaceButton(g, facePt.X - fd, facePt.Y, scale, "□", faceFill, Color.FromArgb(228, 128, 210));
                DrawFaceButton(g, facePt.X + fd, facePt.Y, scale, "○", faceFill, Color.FromArgb(238, 108, 118));
                DrawFaceButton(g, facePt.X, facePt.Y + fd, scale, "×", faceFill, Color.FromArgb(116, 168, 246));
            }
            else if (nin)
            {
                DrawFaceButton(g, facePt.X, facePt.Y - fd, scale, "X", faceFill, Color.FromArgb(91, 143, 249));
                DrawFaceButton(g, facePt.X - fd, facePt.Y, scale, "Y", faceFill, Color.FromArgb(92, 205, 118));
                DrawFaceButton(g, facePt.X + fd, facePt.Y, scale, "A", faceFill, Color.FromArgb(235, 95, 105));
                DrawFaceButton(g, facePt.X, facePt.Y + fd, scale, "B", faceFill, Color.FromArgb(240, 200, 72));
            }
            else
            {
                DrawFaceButton(g, facePt.X, facePt.Y - fd, scale, "Y", faceFill, Color.FromArgb(240, 200, 72));
                DrawFaceButton(g, facePt.X - fd, facePt.Y, scale, "X", faceFill, Color.FromArgb(90, 165, 245));
                DrawFaceButton(g, facePt.X + fd, facePt.Y, scale, "B", faceFill, Color.FromArgb(235, 95, 105));
                DrawFaceButton(g, facePt.X, facePt.Y + fd, scale, "A", faceFill, Color.FromArgb(92, 205, 118));
            }

            var sk = SlotKeys(lay);
            float leftTextRight = cx - 124f * scale;
            float rightTextLeft = cx + 124f * scale;
            using (var linePen = new Pen(lineCol, 1f))
            using (var dotBrush = new SolidBrush(Theme.Accent))
            using (var titleFont = new Font(Theme.Caption.FontFamily, Math.Max(10f, 11.2f * scale), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var subFont = new Font(Theme.Caption.FontFamily, Math.Max(9.0f, 9.8f * scale), FontStyle.Regular, GraphicsUnit.Pixel))
            using (var titleBrush = new SolidBrush(Theme.Text))
            using (var subBrush = new SolidBrush(Theme.TextSecondary))
            {
                DrawCallout(g, w, scale, linePen, dotBrush, titleFont, subFont, titleBrush, subBrush,
                    ltPt, leftTextRight, cy - 68f * scale, true, Ui(sk["L2"]), CalloutText("L2"));
                DrawCallout(g, w, scale, linePen, dotBrush, titleFont, subFont, titleBrush, subBrush,
                    lbPt, leftTextRight, cy - 34f * scale, true, Ui(sk["L1"]), CalloutText("L1"));
                DrawCallout(g, w, scale, linePen, dotBrush, titleFont, subFont, titleBrush, subBrush,
                    viewPt, leftTextRight, cy, true, Ui(sk["View"]), CalloutText("View"));
                DrawCallout(g, w, scale, linePen, dotBrush, titleFont, subFont, titleBrush, subBrush,
                    lsPt, leftTextRight, cy + 35f * scale, true, Ui(sk["LeftStick"]), CalloutText("LeftStick"));
                DrawCallout(g, w, scale, linePen, dotBrush, titleFont, subFont, titleBrush, subBrush,
                    dpadPt, leftTextRight, cy + 72f * scale, true, Ui(sk["Dpad"]), CalloutText("Dpad"));

                DrawCallout(g, w, scale, linePen, dotBrush, titleFont, subFont, titleBrush, subBrush,
                    rtPt, rightTextLeft, cy - 68f * scale, false, Ui(sk["R2"]), CalloutText("R2"));
                DrawCallout(g, w, scale, linePen, dotBrush, titleFont, subFont, titleBrush, subBrush,
                    rbPt, rightTextLeft, cy - 34f * scale, false, Ui(sk["R1"]), CalloutText("R1"));
                DrawCallout(g, w, scale, linePen, dotBrush, titleFont, subFont, titleBrush, subBrush,
                    menuPt, rightTextLeft, cy, false, Ui(sk["Menu"]), CalloutText("Menu"));
                DrawCallout(g, w, scale, linePen, dotBrush, titleFont, subFont, titleBrush, subBrush,
                    facePt, rightTextLeft, cy + 35f * scale, false, Ui(sk["Face"]), CalloutText("Face"));
                DrawCallout(g, w, scale, linePen, dotBrush, titleFont, subFont, titleBrush, subBrush,
                    rsPt, rightTextLeft, cy + 72f * scale, false, Ui(sk["RightStick"]), CalloutText("RightStick"));
            }
        }

        static GraphicsPath BuildShoulderPath(Func<float, float, PointF> P, float x0, float x1, float y0, float y1)
        {
            var path = new GraphicsPath();
            float xm = (x0 + x1) * 0.5f;
            path.AddBezier(P(x0, y1), P(x0 + 2f, y0), P(x1 - 2f, y0), P(x1, y1));
            path.AddLine(P(x1, y1), P(xm, y1));
            path.CloseFigure();
            return path;
        }

        static GraphicsPath BuildXboxBody(Func<float, float, PointF> P)
        {
            var path = new GraphicsPath();
            path.StartFigure();
            path.AddBezier(P(-42f, -54f), P(-16f, -58f), P(16f, -58f), P(42f, -54f));
            path.AddBezier(P(42f, -54f), P(68f, -52f), P(90f, -44f), P(98f, -20f));
            path.AddBezier(P(98f, -20f), P(112f, 16f), P(122f, 54f), P(108f, 72f));
            path.AddBezier(P(108f, 72f), P(98f, 82f), P(80f, 78f), P(68f, 62f));
            path.AddBezier(P(68f, 62f), P(59f, 50f), P(50f, 43f), P(38f, 41f));
            path.AddBezier(P(38f, 41f), P(16f, 39f), P(-16f, 39f), P(-38f, 41f));
            path.AddBezier(P(-38f, 41f), P(-50f, 43f), P(-59f, 50f), P(-68f, 62f));
            path.AddBezier(P(-68f, 62f), P(-80f, 78f), P(-98f, 82f), P(-108f, 72f));
            path.AddBezier(P(-108f, 72f), P(-122f, 54f), P(-112f, 16f), P(-98f, -20f));
            path.AddBezier(P(-98f, -20f), P(-90f, -44f), P(-68f, -52f), P(-42f, -54f));
            path.CloseFigure();
            return path;
        }

        static GraphicsPath BuildPlayStationBody(Func<float, float, PointF> P)
        {
            var path = new GraphicsPath();
            path.StartFigure();
            path.AddBezier(P(-44f, -54f), P(-18f, -54f), P(18f, -54f), P(44f, -54f));
            path.AddBezier(P(44f, -54f), P(72f, -52f), P(96f, -44f), P(102f, -18f));
            path.AddBezier(P(102f, -18f), P(116f, 20f), P(124f, 56f), P(108f, 74f));
            path.AddBezier(P(108f, 74f), P(96f, 82f), P(78f, 76f), P(66f, 52f));
            path.AddBezier(P(66f, 52f), P(58f, 36f), P(44f, 32f), P(28f, 32f));
            path.AddBezier(P(28f, 32f), P(10f, 32f), P(-10f, 32f), P(-28f, 32f));
            path.AddBezier(P(-28f, 32f), P(-44f, 32f), P(-58f, 36f), P(-66f, 52f));
            path.AddBezier(P(-66f, 52f), P(-78f, 76f), P(-96f, 82f), P(-108f, 74f));
            path.AddBezier(P(-108f, 74f), P(-124f, 56f), P(-116f, 20f), P(-102f, -18f));
            path.AddBezier(P(-102f, -18f), P(-96f, -44f), P(-72f, -52f), P(-44f, -54f));
            path.CloseFigure();
            return path;
        }

        static GraphicsPath BuildNintendoBody(Func<float, float, PointF> P)
        {
            var path = new GraphicsPath();
            path.StartFigure();
            path.AddBezier(P(-46f, -52f), P(-18f, -55f), P(18f, -55f), P(46f, -52f));
            path.AddBezier(P(46f, -52f), P(76f, -49f), P(96f, -38f), P(102f, -14f));
            path.AddBezier(P(102f, -14f), P(112f, 18f), P(118f, 52f), P(103f, 69f));
            path.AddBezier(P(103f, 69f), P(92f, 81f), P(76f, 77f), P(65f, 62f));
            path.AddBezier(P(65f, 62f), P(56f, 50f), P(46f, 44f), P(34f, 42f));
            path.AddBezier(P(34f, 42f), P(14f, 41f), P(-14f, 41f), P(-34f, 42f));
            path.AddBezier(P(-34f, 42f), P(-46f, 44f), P(-56f, 50f), P(-65f, 62f));
            path.AddBezier(P(-65f, 62f), P(-76f, 77f), P(-92f, 81f), P(-103f, 69f));
            path.AddBezier(P(-103f, 69f), P(-118f, 52f), P(-112f, 18f), P(-102f, -14f));
            path.AddBezier(P(-102f, -14f), P(-96f, -38f), P(-76f, -49f), P(-46f, -52f));
            path.CloseFigure();
            return path;
        }

        static void DrawStick(Graphics g, PointF c, float scale, Color well, Color capTop, Color capBot, Color stroke)
        {
            float ro = 16.5f * scale;
            float ri = 11.2f * scale;
            float rr = 7.4f * scale;
            using (var wb = new SolidBrush(well))
            using (var sp = new Pen(stroke, 1.2f * scale))
            using (var rp = new Pen(Color.FromArgb(95, stroke), 1.0f * scale))
            {
                g.FillEllipse(wb, c.X - ro, c.Y - ro, ro * 2f, ro * 2f);
                g.DrawEllipse(rp, c.X - ro, c.Y - ro, ro * 2f, ro * 2f);
                var capRect = new RectangleF(c.X - ri, c.Y - ri, ri * 2f, ri * 2f);
                using (var cb = new LinearGradientBrush(capRect, capTop, capBot, LinearGradientMode.Vertical))
                    g.FillEllipse(cb, capRect);
                g.DrawEllipse(sp, capRect);
                g.DrawEllipse(rp, c.X - rr, c.Y - rr, rr * 2f, rr * 2f);
            }
        }

        static void DrawCrossDPad(Graphics g, PointF c, float scale, Color well, Color fill, Color stroke)
        {
            float dish = 15.5f * scale;
            using (var wb = new SolidBrush(well))
            using (var wp = new Pen(Color.FromArgb(100, stroke), 1.0f * scale))
            {
                g.FillEllipse(wb, c.X - dish, c.Y - dish, dish * 2f, dish * 2f);
                g.DrawEllipse(wp, c.X - dish, c.Y - dish, dish * 2f, dish * 2f);
            }
            float a = 4.6f * scale;
            float b = 12.2f * scale;
            using (var p = new GraphicsPath())
            {
                p.AddPolygon(new[]
                {
                    new PointF(c.X - a, c.Y - b), new PointF(c.X + a, c.Y - b),
                    new PointF(c.X + a, c.Y - a), new PointF(c.X + b, c.Y - a),
                    new PointF(c.X + b, c.Y + a), new PointF(c.X + a, c.Y + a),
                    new PointF(c.X + a, c.Y + b), new PointF(c.X - a, c.Y + b),
                    new PointF(c.X - a, c.Y + a), new PointF(c.X - b, c.Y + a),
                    new PointF(c.X - b, c.Y - a), new PointF(c.X - a, c.Y - a),
                });
                using (var fb = new SolidBrush(fill))
                using (var sp = new Pen(stroke, 1.0f * scale))
                {
                    g.FillPath(fb, p);
                    g.DrawPath(sp, p);
                }
            }
        }

        static void DrawSplitDPad(Graphics g, PointF c, float scale, Color fill, Color stroke)
        {
            using (var fb = new SolidBrush(fill))
            using (var sp = new Pen(stroke, 1.0f * scale))
            {
                PointF[][] arrows =
                {
                    new[] { new PointF(c.X - 4.5f * scale, c.Y - 14f * scale), new PointF(c.X + 4.5f * scale, c.Y - 14f * scale), new PointF(c.X + 4.5f * scale, c.Y - 6.5f * scale), new PointF(c.X, c.Y - 2.5f * scale), new PointF(c.X - 4.5f * scale, c.Y - 6.5f * scale) },
                    new[] { new PointF(c.X - 4.5f * scale, c.Y + 14f * scale), new PointF(c.X + 4.5f * scale, c.Y + 14f * scale), new PointF(c.X + 4.5f * scale, c.Y + 6.5f * scale), new PointF(c.X, c.Y + 2.5f * scale), new PointF(c.X - 4.5f * scale, c.Y + 6.5f * scale) },
                    new[] { new PointF(c.X - 14f * scale, c.Y - 4.5f * scale), new PointF(c.X - 14f * scale, c.Y + 4.5f * scale), new PointF(c.X - 6.5f * scale, c.Y + 4.5f * scale), new PointF(c.X - 2.5f * scale, c.Y), new PointF(c.X - 6.5f * scale, c.Y - 4.5f * scale) },
                    new[] { new PointF(c.X + 14f * scale, c.Y - 4.5f * scale), new PointF(c.X + 14f * scale, c.Y + 4.5f * scale), new PointF(c.X + 6.5f * scale, c.Y + 4.5f * scale), new PointF(c.X + 2.5f * scale, c.Y), new PointF(c.X + 6.5f * scale, c.Y - 4.5f * scale) },
                };
                foreach (var poly in arrows)
                {
                    using (var p = new GraphicsPath())
                    {
                        p.AddPolygon(poly);
                        g.FillPath(fb, p);
                        g.DrawPath(sp, p);
                    }
                }
            }
        }

        static void DrawFaceButton(Graphics g, float x, float y, float scale, string glyph, Color fill, Color ring)
        {
            float r = 7.2f * scale;
            using (var fb = new SolidBrush(fill))
            using (var rp = new Pen(Color.FromArgb(Theme.Dark ? 215 : 240, ring), 1.4f * scale))
            using (var tb = new SolidBrush(ring))
            using (var f = new Font(Theme.Caption.FontFamily, Math.Max(7.5f, 8.8f * scale), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.FillEllipse(fb, x - r, y - r, r * 2f, r * 2f);
                g.DrawEllipse(rp, x - r, y - r, r * 2f, r * 2f);
                g.DrawString(glyph, f, tb, new RectangleF(x - r, y - r + 0.5f, r * 2f, r * 2f), sf);
            }
        }

        static void DrawPill(Graphics g, PointF c, float pw, float ph, float angleDeg, Color fill, Color stroke, float scale)
        {
            GraphicsState st = g.Save();
            g.TranslateTransform(c.X, c.Y);
            if (angleDeg != 0f) g.RotateTransform(angleDeg);
            using (var p = RoundRectPath(-pw * 0.5f, -ph * 0.5f, pw, ph, Math.Min(pw, ph) * 0.5f))
            using (var fb = new SolidBrush(fill))
            using (var sp = new Pen(stroke, 1.0f * scale))
            {
                g.FillPath(fb, p);
                g.DrawPath(sp, p);
            }
            g.Restore(st);
        }

        static GraphicsPath RoundRectPath(float x, float y, float w, float h, float r)
        {
            var path = new GraphicsPath();
            float d = Math.Min(r * 2f, Math.Min(w, h));
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + w - d, y, d, d, 270, 90);
            path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            path.AddArc(x, y + h - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        static void DrawCallout(
            Graphics g, float totalW, float scale, Pen linePen, Brush dotBrush,
            Font titleFont, Font subFont, Brush titleBrush, Brush subBrush,
            PointF anchor, float textEdgeX, float labelY, bool alignRight,
            string title, string sub)
        {
            float elbowX = alignRight ? textEdgeX + 10f * scale : textEdgeX - 10f * scale;
            g.DrawLine(linePen, anchor.X, anchor.Y, elbowX, labelY);
            g.DrawLine(linePen, elbowX, labelY, textEdgeX, labelY);
            float dr = 2.5f * scale;
            g.FillEllipse(dotBrush, anchor.X - dr, anchor.Y - dr, dr * 2f, dr * 2f);

            float pad = 6f * scale;
            float colW = Math.Max(40f, alignRight ? (textEdgeX - pad - 4f) : (totalW - (textEdgeX + pad) - 4f));
            float colX = alignRight ? 4f : (textEdgeX + pad);
            var hAlign = alignRight ? StringAlignment.Far : StringAlignment.Near;

            using (var titleSf = new StringFormat
            {
                Alignment = hAlign,
                LineAlignment = string.IsNullOrEmpty(sub) ? StringAlignment.Center : StringAlignment.Far,
                Trimming = StringTrimming.EllipsisCharacter,
                FormatFlags = StringFormatFlags.NoWrap,
            })
            using (var subSf = new StringFormat
            {
                Alignment = hAlign,
                LineAlignment = StringAlignment.Near,
                Trimming = StringTrimming.EllipsisCharacter,
            })
            {
                if (string.IsNullOrEmpty(sub))
                {
                    var rect = new RectangleF(colX, labelY - 12f * scale, colW, 24f * scale);
                    g.DrawString(title, titleFont, titleBrush, rect, titleSf);
                }
                else
                {
                    var r1 = new RectangleF(colX, labelY - 15f * scale, colW, 14f * scale);
                    var r2 = new RectangleF(colX, labelY - 1f * scale, colW, 24f * scale);
                    g.DrawString(title, titleFont, titleBrush, r1, titleSf);
                    g.DrawString(sub, subFont, subBrush, r2, subSf);
                }
            }
        }
    }
}
