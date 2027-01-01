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
        bool _playstation;
        readonly FluentButton _btnXbox;
        readonly FluentButton _btnPlayStation;
        readonly ControllerDiagramCanvas _canvas;

        public Control FocusTarget { get { return _btnXbox; } }

        public bool PlayStation
        {
            get { return _playstation; }
            set
            {
                if (_playstation == value) return;
                _playstation = value;
                _canvas.PlayStation = value;
                UpdateButtons();
                _canvas.UpdateAccessibility();
                _canvas.Invalidate();
            }
        }

        public ControllerDiagramControl(
            string title,
            Dictionary<string, string> ui,
            Dictionary<string, string> callouts,
            bool defaultPlayStation)
        {
            _playstation = defaultPlayStation;
            Height = Theme.S(316);
            BackColor = Theme.Card;

            var hdr = new InkLabel
            {
                Text = string.IsNullOrEmpty(title) ? ui["ui.controller.diagram_title"] : title,
                Font = Theme.BodyStrong,
                Ink = Ink.Primary,
                Location = new Point(Theme.S(14), Theme.S(12)),
                Size = new Size(Theme.S(260), Theme.S(26)),
            };
            Controls.Add(hdr);

            _btnXbox = new FluentButton
            {
                Text = ui["ui.controller.layout_xbox"],
                AccessibleName = ui["ui.controller.layout_xbox"],
                Width = Theme.S(92),
                Height = Theme.S(28),
            };
            _btnXbox.Click += (s, e) => PlayStation = false;

            _btnPlayStation = new FluentButton
            {
                Text = ui["ui.controller.layout_playstation"],
                AccessibleName = ui["ui.controller.layout_playstation"],
                Width = Theme.S(104),
                Height = Theme.S(28),
            };
            _btnPlayStation.Click += (s, e) => PlayStation = true;

            Controls.Add(_btnXbox);
            Controls.Add(_btnPlayStation);

            _canvas = new ControllerDiagramCanvas(_playstation, ui, callouts)
            {
                Location = new Point(Theme.S(12), Theme.S(46)),
            };
            Controls.Add(_canvas);

            UpdateButtons();
            LayoutChildren();
            Resize += (s, e) => LayoutChildren();
        }

        void UpdateButtons()
        {
            _btnXbox.Accent = !_playstation;
            _btnPlayStation.Accent = _playstation;
            _btnXbox.Invalidate();
            _btnPlayStation.Invalidate();
        }

        void LayoutChildren()
        {
            int pad = Theme.S(12);
            int right = Width - pad;
            _btnPlayStation.Location = new Point(right - _btnPlayStation.Width, Theme.S(10));
            _btnXbox.Location = new Point(_btnPlayStation.Left - Theme.S(6) - _btnXbox.Width, Theme.S(10));
            _canvas.Size = new Size(Math.Max(Theme.S(320), Width - pad * 2), Math.Max(Theme.S(200), Height - Theme.S(56)));
        }
    }

    sealed class ControllerDiagramCanvas : Control
    {
        public bool PlayStation;
        readonly Dictionary<string, string> _ui;
        readonly Dictionary<string, string> _callouts;

        public ControllerDiagramCanvas(
            bool playStation,
            Dictionary<string, string> ui,
            Dictionary<string, string> callouts)
        {
            PlayStation = playStation;
            _ui = ui ?? new Dictionary<string, string>(StringComparer.Ordinal);
            _callouts = callouts ?? new Dictionary<string, string>(StringComparer.Ordinal);
            DoubleBuffered = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AccessibleRole = AccessibleRole.Graphic;
            UpdateAccessibility();
        }

        public void UpdateAccessibility()
        {
            bool ps = PlayStation;
            AccessibleName = Ui("ui.controller.diagram_title") + ": " + Ui(ps ? "ui.controller.layout_playstation" : "ui.controller.layout_xbox");
            var parts = new List<string>
            {
                Ui(ps ? "ui.controller.slot_l2_ps" : "ui.controller.slot_l2_xbox") + " " + CalloutText("L2"),
                Ui(ps ? "ui.controller.slot_l1_ps" : "ui.controller.slot_l1_xbox") + " " + CalloutText("L1"),
                Ui(ps ? "ui.controller.slot_view_ps" : "ui.controller.slot_view_xbox") + " " + CalloutText("View"),
                Ui("ui.controller.slot_left_stick") + " " + CalloutText("LeftStick"),
                Ui("ui.controller.slot_dpad") + " " + CalloutText("Dpad"),
                Ui(ps ? "ui.controller.slot_r2_ps" : "ui.controller.slot_r2_xbox") + " " + CalloutText("R2"),
                Ui(ps ? "ui.controller.slot_r1_ps" : "ui.controller.slot_r1_xbox") + " " + CalloutText("R1"),
                Ui(ps ? "ui.controller.slot_menu_ps" : "ui.controller.slot_menu_xbox") + " " + CalloutText("Menu"),
                Ui(ps ? "ui.controller.slot_face_ps" : "ui.controller.slot_face_xbox") + " " + CalloutText("Face"),
                Ui("ui.controller.slot_right_stick") + " " + CalloutText("RightStick"),
            };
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
            float cx = w * 0.5f;
            float cy = h * 0.5f;
            float scale = Math.Min(w / 620f, h / 230f);
            if (scale < 0.5f) scale = 0.5f;

            Func<float, float, PointF> P = (x, y) => new PointF(cx + x * scale, cy + y * scale);

            bool dark = Theme.Dark;
            Color bodyTop = dark ? Color.FromArgb(62, 62, 74) : Color.FromArgb(246, 247, 251);
            Color bodyBot = dark ? Color.FromArgb(36, 36, 44) : Color.FromArgb(218, 222, 232);
            Color bodyStroke = dark ? Color.FromArgb(108, 108, 126) : Color.FromArgb(156, 162, 178);
            Color trimFill = dark ? Color.FromArgb(28, 28, 34) : Color.FromArgb(46, 48, 58);
            Color wellFill = dark ? Color.FromArgb(24, 24, 30) : Color.FromArgb(202, 207, 218);
            Color capTop = dark ? Color.FromArgb(84, 84, 98) : Color.FromArgb(250, 251, 254);
            Color capBot = dark ? Color.FromArgb(52, 52, 62) : Color.FromArgb(222, 226, 236);
            Color capStroke = dark ? Color.FromArgb(132, 132, 152) : Color.FromArgb(142, 148, 164);
            Color lineCol = dark ? Color.FromArgb(115, 115, 134) : Color.FromArgb(150, 156, 172);
            Color shadowCol = dark ? Color.FromArgb(60, 0, 0, 0) : Color.FromArgb(28, 20, 25, 40);

            using (var trigPath = BuildShoulderPath(P, -78f, -44f, -66f, -54f))
            using (var trigPathR = BuildShoulderPath(P, 44f, 78f, -66f, -54f))
            using (var bumpPath = BuildShoulderPath(P, -86f, -38f, -58f, -44f))
            using (var bumpPathR = BuildShoulderPath(P, 38f, 86f, -58f, -44f))
            using (var tb = new SolidBrush(wellFill))
            using (var bb = new SolidBrush(dark ? Color.FromArgb(50, 50, 62) : Color.FromArgb(212, 216, 228)))
            using (var sp = new Pen(bodyStroke, 1.2f * scale))
            {
                g.FillPath(tb, trigPath); g.DrawPath(sp, trigPath);
                g.FillPath(tb, trigPathR); g.DrawPath(sp, trigPathR);
                g.FillPath(bb, bumpPath); g.DrawPath(sp, bumpPath);
                g.FillPath(bb, bumpPathR); g.DrawPath(sp, bumpPathR);
            }

            using (var body = PlayStation ? BuildPlayStationBody(P) : BuildXboxBody(P))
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
                using (var gb = new LinearGradientBrush(bounds, bodyTop, bodyBot, LinearGradientMode.Vertical))
                    g.FillPath(gb, body);

                if (PlayStation)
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
                        using (var fb = new SolidBrush(Color.FromArgb(dark ? 120 : 210, trimFill)))
                            g.FillPath(fb, trim);
                    }
                }

                using (var sp = new Pen(bodyStroke, 1.6f * scale))
                    g.DrawPath(sp, body);
            }

            PointF ltPt = P(-60f, -60f);
            PointF lbPt = P(-62f, -50f);
            PointF rtPt = P(60f, -60f);
            PointF rbPt = P(62f, -50f);
            PointF viewPt = PlayStation ? P(-43f, -34f) : P(-18f, -18f);
            PointF menuPt = PlayStation ? P(43f, -34f) : P(18f, -18f);
            PointF lsPt = PlayStation ? P(-36f, 12f) : P(-54f, -14f);
            PointF dpadPt = PlayStation ? P(-66f, -16f) : P(-30f, 18f);
            PointF facePt = PlayStation ? P(66f, -16f) : P(54f, -14f);
            PointF rsPt = PlayStation ? P(36f, 12f) : P(30f, 18f);

            if (PlayStation)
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
            }
            else
            {
                var guide = P(0f, -38f);
                float gr = 10f * scale;
                using (var gb = new SolidBrush(dark ? Color.FromArgb(40, 40, 48) : Color.FromArgb(248, 250, 254)))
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

            if (PlayStation) DrawSplitDPad(g, dpadPt, scale, wellFill, capTop, capStroke);
            else DrawXboxDPad(g, dpadPt, scale, wellFill, capTop, capStroke);

            float fd = 13.5f * scale;
            if (PlayStation)
            {
                DrawFaceButton(g, facePt.X, facePt.Y - fd, scale, "△", wellFill, Color.FromArgb(64, 214, 178));
                DrawFaceButton(g, facePt.X - fd, facePt.Y, scale, "□", wellFill, Color.FromArgb(228, 128, 210));
                DrawFaceButton(g, facePt.X + fd, facePt.Y, scale, "○", wellFill, Color.FromArgb(238, 108, 118));
                DrawFaceButton(g, facePt.X, facePt.Y + fd, scale, "×", wellFill, Color.FromArgb(116, 168, 246));
            }
            else
            {
                DrawFaceButton(g, facePt.X, facePt.Y - fd, scale, "Y", wellFill, Color.FromArgb(240, 200, 72));
                DrawFaceButton(g, facePt.X - fd, facePt.Y, scale, "X", wellFill, Color.FromArgb(90, 165, 245));
                DrawFaceButton(g, facePt.X + fd, facePt.Y, scale, "B", wellFill, Color.FromArgb(235, 95, 105));
                DrawFaceButton(g, facePt.X, facePt.Y + fd, scale, "A", wellFill, Color.FromArgb(92, 205, 118));
            }

            float leftTextRight = cx - 134f * scale;
            float rightTextLeft = cx + 134f * scale;
            using (var linePen = new Pen(lineCol, 1f))
            using (var dotBrush = new SolidBrush(Theme.Accent))
            using (var titleFont = new Font(Theme.Caption.FontFamily, Math.Max(10f, 11f * scale), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var subFont = new Font(Theme.Caption.FontFamily, Math.Max(9.5f, 10f * scale), FontStyle.Regular, GraphicsUnit.Pixel))
            using (var titleBrush = new SolidBrush(Theme.Text))
            using (var subBrush = new SolidBrush(Theme.TextSecondary))
            {
                DrawCallout(g, w, scale, linePen, dotBrush, titleFont, subFont, titleBrush, subBrush,
                    ltPt, leftTextRight, cy - 64f * scale, true,
                    Ui(PlayStation ? "ui.controller.slot_l2_ps" : "ui.controller.slot_l2_xbox"), CalloutText("L2"));
                DrawCallout(g, w, scale, linePen, dotBrush, titleFont, subFont, titleBrush, subBrush,
                    lbPt, leftTextRight, cy - 32f * scale, true,
                    Ui(PlayStation ? "ui.controller.slot_l1_ps" : "ui.controller.slot_l1_xbox"), CalloutText("L1"));
                DrawCallout(g, w, scale, linePen, dotBrush, titleFont, subFont, titleBrush, subBrush,
                    viewPt, leftTextRight, cy + 2f * scale, true,
                    Ui(PlayStation ? "ui.controller.slot_view_ps" : "ui.controller.slot_view_xbox"), CalloutText("View"));
                DrawCallout(g, w, scale, linePen, dotBrush, titleFont, subFont, titleBrush, subBrush,
                    lsPt, leftTextRight, cy + 36f * scale, true,
                    Ui("ui.controller.slot_left_stick"), CalloutText("LeftStick"));
                DrawCallout(g, w, scale, linePen, dotBrush, titleFont, subFont, titleBrush, subBrush,
                    dpadPt, leftTextRight, cy + 70f * scale, true,
                    Ui("ui.controller.slot_dpad"), CalloutText("Dpad"));

                DrawCallout(g, w, scale, linePen, dotBrush, titleFont, subFont, titleBrush, subBrush,
                    rtPt, rightTextLeft, cy - 64f * scale, false,
                    Ui(PlayStation ? "ui.controller.slot_r2_ps" : "ui.controller.slot_r2_xbox"), CalloutText("R2"));
                DrawCallout(g, w, scale, linePen, dotBrush, titleFont, subFont, titleBrush, subBrush,
                    rbPt, rightTextLeft, cy - 32f * scale, false,
                    Ui(PlayStation ? "ui.controller.slot_r1_ps" : "ui.controller.slot_r1_xbox"), CalloutText("R1"));
                DrawCallout(g, w, scale, linePen, dotBrush, titleFont, subFont, titleBrush, subBrush,
                    menuPt, rightTextLeft, cy + 2f * scale, false,
                    Ui(PlayStation ? "ui.controller.slot_menu_ps" : "ui.controller.slot_menu_xbox"), CalloutText("Menu"));
                DrawCallout(g, w, scale, linePen, dotBrush, titleFont, subFont, titleBrush, subBrush,
                    facePt, rightTextLeft, cy + 36f * scale, false,
                    Ui(PlayStation ? "ui.controller.slot_face_ps" : "ui.controller.slot_face_xbox"), CalloutText("Face"));
                DrawCallout(g, w, scale, linePen, dotBrush, titleFont, subFont, titleBrush, subBrush,
                    rsPt, rightTextLeft, cy + 70f * scale, false,
                    Ui("ui.controller.slot_right_stick"), CalloutText("RightStick"));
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
            path.AddBezier(P(68f, 62f), P(56f, 44f), P(44f, 34f), P(26f, 32f));
            path.AddBezier(P(26f, 32f), P(10f, 30f), P(-10f, 30f), P(-26f, 32f));
            path.AddBezier(P(-26f, 32f), P(-44f, 34f), P(-56f, 44f), P(-68f, 62f));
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
            path.AddBezier(P(-40f, -52f), P(-16f, -54f), P(16f, -54f), P(40f, -52f));
            path.AddBezier(P(40f, -52f), P(70f, -50f), P(92f, -38f), P(102f, -12f));
            path.AddBezier(P(102f, -12f), P(114f, 22f), P(122f, 62f), P(106f, 78f));
            path.AddBezier(P(106f, 78f), P(95f, 86f), P(80f, 76f), P(70f, 54f));
            path.AddBezier(P(70f, 54f), P(60f, 36f), P(48f, 32f), P(28f, 32f));
            path.AddBezier(P(28f, 32f), P(10f, 32f), P(-10f, 32f), P(-28f, 32f));
            path.AddBezier(P(-28f, 32f), P(-48f, 32f), P(-60f, 36f), P(-70f, 54f));
            path.AddBezier(P(-70f, 54f), P(-80f, 76f), P(-95f, 86f), P(-106f, 78f));
            path.AddBezier(P(-106f, 78f), P(-122f, 62f), P(-114f, 22f), P(-102f, -12f));
            path.AddBezier(P(-102f, -12f), P(-92f, -38f), P(-70f, -50f), P(-40f, -52f));
            path.CloseFigure();
            return path;
        }

        static void DrawStick(Graphics g, PointF c, float scale, Color well, Color capTop, Color capBot, Color stroke)
        {
            float rw = 16.5f * scale;
            float rc = 12.2f * scale;
            using (var wb = new SolidBrush(well))
            using (var sp = new Pen(stroke, 1.2f * scale))
            {
                g.FillEllipse(wb, c.X - rw, c.Y - rw, rw * 2f, rw * 2f);
                g.DrawEllipse(sp, c.X - rw, c.Y - rw, rw * 2f, rw * 2f);
            }
            var rect = new RectangleF(c.X - rc, c.Y - rc, rc * 2f, rc * 2f);
            using (var gb = new LinearGradientBrush(rect, capTop, capBot, LinearGradientMode.Vertical))
            using (var sp = new Pen(stroke, 1.2f * scale))
            {
                g.FillEllipse(gb, rect);
                g.DrawEllipse(sp, rect);
            }
        }

        static void DrawXboxDPad(Graphics g, PointF c, float scale, Color well, Color capTop, Color stroke)
        {
            float rw = 16f * scale;
            using (var wb = new SolidBrush(well))
                g.FillEllipse(wb, c.X - rw, c.Y - rw, rw * 2f, rw * 2f);
            float arm = 12.5f * scale;
            float thick = 4.4f * scale;
            using (var p = new GraphicsPath())
            {
                p.AddRectangle(new RectangleF(c.X - thick, c.Y - arm, thick * 2f, arm * 2f));
                p.AddRectangle(new RectangleF(c.X - arm, c.Y - thick, arm * 2f, thick * 2f));
                using (var fb = new SolidBrush(capTop))
                using (var sp = new Pen(stroke, 1.0f * scale))
                {
                    g.FillPath(fb, p);
                    g.DrawPath(sp, p);
                }
            }
        }

        static void DrawSplitDPad(Graphics g, PointF c, float scale, Color well, Color capTop, Color stroke)
        {
            float rw = 17f * scale;
            using (var wb = new SolidBrush(well))
                g.FillEllipse(wb, c.X - rw, c.Y - rw, rw * 2f, rw * 2f);
            float d = 8.5f * scale;
            float sz = 4.2f * scale;
            using (var fb = new SolidBrush(capTop))
            using (var sp = new Pen(stroke, 1.0f * scale))
            {
                var rects = new[]
                {
                    new RectangleF(c.X - sz, c.Y - d - sz, sz * 2f, sz * 2f),
                    new RectangleF(c.X - sz, c.Y + d - sz, sz * 2f, sz * 2f),
                    new RectangleF(c.X - d - sz, c.Y - sz, sz * 2f, sz * 2f),
                    new RectangleF(c.X + d - sz, c.Y - sz, sz * 2f, sz * 2f),
                };
                foreach (var r in rects)
                {
                    g.FillRectangle(fb, r);
                    g.DrawRectangle(sp, r.X, r.Y, r.Width, r.Height);
                }
            }
        }

        static void DrawFaceButton(Graphics g, float x, float y, float scale, string glyph, Color fill, Color ring)
        {
            float r = 7.4f * scale;
            using (var fb = new SolidBrush(fill))
            using (var rp = new Pen(ring, 1.6f * scale))
            using (var tb = new SolidBrush(ring))
            using (var f = new Font(Theme.Caption.FontFamily, Math.Max(8f, 9f * scale), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.FillEllipse(fb, x - r, y - r, r * 2f, r * 2f);
                g.DrawEllipse(rp, x - r, y - r, r * 2f, r * 2f);
                g.DrawString(glyph, f, tb, new RectangleF(x - r, y - r + 0.5f, r * 2f, r * 2f), sf);
            }
        }

        static void DrawPill(Graphics g, PointF c, float w, float h, float angleDeg, Color fill, Color stroke, float scale)
        {
            GraphicsState st = g.Save();
            g.TranslateTransform(c.X, c.Y);
            g.RotateTransform(angleDeg);
            using (var fb = new SolidBrush(fill))
            using (var sp = new Pen(stroke, 1.0f * scale))
            {
                g.FillRectangle(fb, -w * 0.5f, -h * 0.5f, w, h);
                g.DrawRectangle(sp, -w * 0.5f, -h * 0.5f, w, h);
            }
            g.Restore(st);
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
            RectangleF rect = alignRight
                ? new RectangleF(4f, labelY - 14f * scale, Math.Max(40f, textEdgeX - pad - 4f), 28f * scale)
                : new RectangleF(textEdgeX + pad, labelY - 14f * scale, Math.Max(40f, totalW - (textEdgeX + pad) - 4f), 28f * scale);

            using (var sf = new StringFormat
            {
                Alignment = alignRight ? StringAlignment.Far : StringAlignment.Near,
                LineAlignment = StringAlignment.Near,
                Trimming = StringTrimming.EllipsisCharacter,
                FormatFlags = StringFormatFlags.NoWrap,
            })
            {
                if (string.IsNullOrEmpty(sub))
                {
                    sf.LineAlignment = StringAlignment.Center;
                    g.DrawString(title, titleFont, titleBrush, rect, sf);
                }
                else
                {
                    var r1 = new RectangleF(rect.X, rect.Y, rect.Width, rect.Height * 0.52f);
                    var r2 = new RectangleF(rect.X, rect.Y + rect.Height * 0.48f, rect.Width, rect.Height * 0.52f);
                    g.DrawString(title, titleFont, titleBrush, r1, sf);
                    g.DrawString(sub, subFont, subBrush, r2, sf);
                }
            }
        }
    }
}
