// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Psylaunch.Shell
{
    sealed class LaunchButton : Control
    {
        public string TitleText { get; set; }
        public string SubtitleText { get; set; }
        bool hover, down;

        public LaunchButton(string title, string subtitle)
        {
            TitleText = title ?? "";
            SubtitleText = subtitle ?? "";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { down = true; Focus(); Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { if (down) { down = false; Invalidate(); } base.OnMouseUp(e); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { OnClick(EventArgs.Empty); e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color fill = !Enabled ? Theme.AccentDisabled : down ? Theme.AccentPressed : hover ? Theme.AccentHover : Theme.Accent;
            Color fg = Enabled ? Theme.OnAccent : Theme.OnAccentDisabled;
            Theme.DrawSurface(e.Graphics, ClientRectangle, Theme.OverlayRadius, fill, null);

            int iconSize = Theme.S(34);
            int totalTextW = Math.Max(Theme.S(120), Width - Theme.S(80));
            int titleH = TextRenderer.MeasureText(TitleText, Theme.Title, new Size(totalTextW, Height), TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Height;
            int subH = string.IsNullOrEmpty(SubtitleText) ? 0 : TextRenderer.MeasureText(SubtitleText, Theme.Body, new Size(totalTextW, Height), TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Height;
            int blockH = titleH + subH;
            int ty = (Height - blockH) / 2;
            int iconX = Theme.S(26);
            Theme.DrawGlyph(e.Graphics, Theme.GlyphPlay, Theme.Icons(18f), new Rectangle(iconX, (Height - iconSize) / 2, iconSize, iconSize), fg);
            int tx = iconX + iconSize + Theme.S(12);
            TextRenderer.DrawText(e.Graphics, TitleText, Theme.Title, new Rectangle(tx, ty, Width - tx - Theme.S(20), titleH + Theme.S(2)), fg,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            if (subH > 0)
            {
                TextRenderer.DrawText(e.Graphics, SubtitleText, Theme.Body, new Rectangle(tx, ty + titleH, Width - tx - Theme.S(20), subH + Theme.S(2)), fg,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            }
        }
    }

    sealed class HomeRowCard : Control
    {
        public HomeRowSpec Spec { get; private set; }
        public bool DesiredVisible { get; set; }
        public string DynamicBadgeText { get; set; }
        bool hover;

        public string EffectiveBadge
        {
            get
            {
                if (Spec.DynamicBadge == "psynet_online_players" && !string.IsNullOrEmpty(DynamicBadgeText))
                    return DynamicBadgeText;
                return Spec.Badge ?? "";
            }
        }

        public HomeRowCard(HomeRowSpec spec)
        {
            Spec = spec;
            DesiredVisible = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            TabStop = true;
            Text = spec.Title;
            AccessibleName = spec.Title;
            AccessibleDescription = spec.Subtitle ?? "";
            Height = Theme.S(60);
        }

        public void PerformClick() { if (Enabled) OnClick(EventArgs.Empty); }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { OnClick(EventArgs.Empty); e.Handled = true; }
            base.OnKeyDown(e);
        }

        public int MeasureHeightForWidth(int width)
        {
            int rightX = width - Theme.S(14) - Theme.S(22);
            string badge = EffectiveBadge;
            if (!string.IsNullOrEmpty(badge))
            {
                int bw = TextRenderer.MeasureText(badge, Theme.Caption, new Size(int.MaxValue, Theme.S(22)), TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width + Theme.S(16);
                rightX -= bw + Theme.S(10);
            }
            int tx = Theme.S(48);
            int tw = Math.Max(Theme.S(80), rightX - tx);
            int th = TextRenderer.MeasureText(Spec.Title, Theme.BodyStrong, new Size(tw, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            int sh = string.IsNullOrEmpty(Spec.Subtitle) ? 0 : TextRenderer.MeasureText(Spec.Subtitle, Theme.Caption, new Size(tw, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            return Math.Max(Theme.S(60), th + sh + Theme.S(22));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Window);
            Theme.DrawSurface(e.Graphics, ClientRectangle, Theme.OverlayRadius, hover && Enabled ? Theme.CardLit : Theme.Card, Theme.CardStroke);
            Color fg = Enabled ? Theme.Text : Theme.TextDisabled;
            Color subFg = Enabled ? Theme.TextSecondary : Theme.TextDisabled;
            Theme.DrawGlyph(e.Graphics, Theme.IconGlyph(Spec.Icon), Theme.Icon16, new Rectangle(Theme.S(14), 0, Theme.S(26), Height), fg);

            int rightX = Width - Theme.S(14);
            Theme.DrawGlyph(e.Graphics, Theme.GlyphChevronRight, Theme.Icon12, new Rectangle(rightX - Theme.S(16), 0, Theme.S(16), Height), subFg);
            rightX -= Theme.S(22);

            string badge = EffectiveBadge;
            if (!string.IsNullOrEmpty(badge))
            {
                int bw = TextRenderer.MeasureText(badge, Theme.Caption, new Size(int.MaxValue, Height), TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width + Theme.S(16);
                int bh = Theme.S(22);
                var pill = new Rectangle(rightX - bw, (Height - bh) / 2, bw, bh);
                Theme.DrawSurface(e.Graphics, pill, bh / 2f, Theme.Selection, null);
                TextRenderer.DrawText(e.Graphics, badge, Theme.Caption, pill, Theme.AccentText,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                rightX -= bw + Theme.S(10);
            }

            int tx = Theme.S(48);
            int tw = Math.Max(Theme.S(80), rightX - tx);
            int th = TextRenderer.MeasureText(Spec.Title, Theme.BodyStrong, new Size(tw, Height), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            int sh = string.IsNullOrEmpty(Spec.Subtitle) ? 0 : TextRenderer.MeasureText(Spec.Subtitle, Theme.Caption, new Size(tw, Height), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            int ty = (Height - (th + sh)) / 2;
            TextRenderer.DrawText(e.Graphics, Spec.Title, Theme.BodyStrong, new Rectangle(tx, ty, tw, th + Theme.S(2)), fg,
                TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            if (sh > 0)
                TextRenderer.DrawText(e.Graphics, Spec.Subtitle, Theme.Caption, new Rectangle(tx, ty + th, tw, sh + Theme.S(2)), subFg,
                    TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
    }

    sealed class HomePanel : Panel
    {
        readonly ResolvedManifest _manifest;
        readonly FluentButton _btnMenu;
        readonly InfoBar _updateBar;
        Image _heroIcon;
        public FluentButton BtnMenu { get { return _btnMenu; } }
        public LaunchButton LaunchBtn { get; private set; }
        public List<HomeRowCard> RowCards { get; private set; }
        public FluentButton BtnChooseGame { get; private set; }

        Rectangle _rectHero;
        Rectangle _rectFooter;
        string _statusTitle = "";
        string _statusSubtitle = "";
        readonly InkLabel _lblPlayersOnline;
        readonly Panel _onboardingPanel;
        int _onboardingHeight;

        public void SetPlayersOnline(string text)
        {
            string clean = text ?? "";
            _lblPlayersOnline.Text = clean;
            _lblPlayersOnline.AccessibleName = clean;
            _lblPlayersOnline.Visible = !string.IsNullOrEmpty(clean);
            if (RowCards != null)
            {
                foreach (var card in RowCards)
                {
                    if (card.Spec.DynamicBadge == "psynet_online_players")
                    {
                        card.DynamicBadgeText = clean;
                        card.Invalidate();
                    }
                }
            }
            LayoutChildren();
            Invalidate();
        }

        public void UpdateOnboarding(
            bool show,
            bool installerEnabled,
            IList<KeyValuePair<string, string>> installs,
            IList<string> installerPaths,
            Action<string> onUseInstall,
            Action<string> onUnpackInstaller,
            Action onChooseFolder,
            Action onChooseInstaller,
            Action onRescan)
        {
            while (_onboardingPanel.Controls.Count > 0)
            {
                var c = _onboardingPanel.Controls[0];
                _onboardingPanel.Controls.RemoveAt(0);
                c.Dispose();
            }
            _onboardingPanel.Tag = new object[] { installerEnabled, installs, installerPaths, onUseInstall, onUnpackInstaller, onChooseFolder, onChooseInstaller, onRescan };
            _onboardingPanel.Visible = show;
            if (!show)
            {
                _onboardingHeight = 0;
                return;
            }
            LayoutOnboardingContents(Math.Max(Theme.S(200), _onboardingPanel.Width > 0 ? _onboardingPanel.Width : Theme.S(600)));
        }

        void LayoutOnboardingContents(int width)
        {
            if (!_onboardingPanel.Visible || _onboardingPanel.Tag == null) return;
            var args = (object[])_onboardingPanel.Tag;
            bool installerEnabled = (bool)args[0];
            var installs = args[1] as IList<KeyValuePair<string, string>>;
            var installerPaths = args[2] as IList<string>;
            var onUseInstall = args[3] as Action<string>;
            var onUnpackInstaller = args[4] as Action<string>;
            var onChooseFolder = args[5] as Action;
            var onChooseInstaller = args[6] as Action;
            var onRescan = args[7] as Action;

            _onboardingPanel.SuspendLayout();
            while (_onboardingPanel.Controls.Count > 0)
            {
                var c = _onboardingPanel.Controls[0];
                _onboardingPanel.Controls.RemoveAt(0);
                c.Dispose();
            }
            int pad = Theme.S(14);
            int innerW = Math.Max(Theme.S(120), width - pad * 2);
            int y = pad;

            string title = ManifestLoader.UiText(_manifest.UiStrings, "ui.onboarding.title");
            int titleH = RowCard.MeasureTextHeight(title, Theme.BodyStrong, innerW) + Theme.S(2);
            _onboardingPanel.Controls.Add(new InkLabel { Text = title, Font = Theme.BodyStrong, Ink = Ink.Primary, AutoSize = false, Location = new Point(pad, y), Size = new Size(innerW, titleH) });
            y += titleH + Theme.S(4);

            string subKey = installerEnabled ? "ui.onboarding.subtitle_installer" : "ui.onboarding.subtitle_folder";
            string sub = ManifestLoader.UiText(_manifest.UiStrings, subKey);
            int subH = RowCard.MeasureTextHeight(sub, Theme.Caption, innerW) + Theme.S(2);
            _onboardingPanel.Controls.Add(new InkLabel { Text = sub, Font = Theme.Caption, Ink = Ink.Secondary, AutoSize = false, Location = new Point(pad, y), Size = new Size(innerW, subH) });
            y += subH + Theme.S(10);

            if (installs != null && installs.Count > 0)
            {
                string hdr = ManifestLoader.UiText(_manifest.UiStrings, "ui.onboarding.detected_installs");
                int hh = RowCard.MeasureTextHeight(hdr, Theme.BodyStrong, innerW) + Theme.S(2);
                _onboardingPanel.Controls.Add(new InkLabel { Text = hdr, Font = Theme.BodyStrong, Ink = Ink.Primary, AutoSize = false, Location = new Point(pad, y), Size = new Size(innerW, hh) });
                y += hh + Theme.S(6);
                string useLabel = ManifestLoader.UiText(_manifest.UiStrings, "ui.onboarding.use_copy");
                foreach (var item in installs)
                {
                    string p = item.Key;
                    string src = item.Value ?? "native";
                    var btnUse = new FluentButton { Text = useLabel, AccessibleName = useLabel };
                    btnUse.Width = btnUse.IdealWidth(76);
                    int tw = Math.Max(Theme.S(80), innerW - btnUse.Width - Theme.S(10));
                    int ph = RowCard.MeasureTextHeight(p, Theme.Body, tw) + Theme.S(2);
                    int sh = RowCard.MeasureTextHeight(src, Theme.Caption, tw) + Theme.S(2);
                    int rh = Math.Max(btnUse.Height, ph + sh);
                    _onboardingPanel.Controls.Add(new InkLabel { Text = p, Font = Theme.Body, Ink = Ink.Primary, AutoSize = false, Location = new Point(pad, y), Size = new Size(tw, ph) });
                    _onboardingPanel.Controls.Add(new InkLabel { Text = src, Font = Theme.Caption, Ink = Ink.Secondary, AutoSize = false, Location = new Point(pad, y + ph), Size = new Size(tw, sh) });
                    btnUse.Location = new Point(pad + innerW - btnUse.Width, y + (rh - btnUse.Height) / 2);
                    btnUse.Click += (s, e) => { if (onUseInstall != null) onUseInstall(p); };
                    _onboardingPanel.Controls.Add(btnUse);
                    y += rh + Theme.S(6);
                }
                y += Theme.S(4);
            }

            if (installerEnabled && installerPaths != null && installerPaths.Count > 0)
            {
                string hdr = ManifestLoader.UiText(_manifest.UiStrings, "ui.onboarding.detected_installers");
                int hh = RowCard.MeasureTextHeight(hdr, Theme.BodyStrong, innerW) + Theme.S(2);
                _onboardingPanel.Controls.Add(new InkLabel { Text = hdr, Font = Theme.BodyStrong, Ink = Ink.Primary, AutoSize = false, Location = new Point(pad, y), Size = new Size(innerW, hh) });
                y += hh + Theme.S(6);
                string unpackLabel = ManifestLoader.UiText(_manifest.UiStrings, "ui.onboarding.unpack_installer");
                foreach (var exe in installerPaths)
                {
                    string exePath = exe;
                    string fname = System.IO.Path.GetFileName(exePath);
                    string dirText = GameInstaller.DisplayGamePath(System.IO.Path.GetDirectoryName(exePath) ?? "");
                    var btnUnpack = new FluentButton { Text = unpackLabel, AccessibleName = unpackLabel };
                    btnUnpack.Width = btnUnpack.IdealWidth(84);
                    int tw = Math.Max(Theme.S(80), innerW - btnUnpack.Width - Theme.S(10));
                    int ph = RowCard.MeasureTextHeight(fname, Theme.Body, tw) + Theme.S(2);
                    int sh = RowCard.MeasureTextHeight(dirText, Theme.Caption, tw) + Theme.S(2);
                    int rh = Math.Max(btnUnpack.Height, ph + sh);
                    _onboardingPanel.Controls.Add(new InkLabel { Text = fname, Font = Theme.Body, Ink = Ink.Primary, AutoSize = false, Location = new Point(pad, y), Size = new Size(tw, ph) });
                    _onboardingPanel.Controls.Add(new InkLabel { Text = dirText, Font = Theme.Caption, Ink = Ink.Secondary, AutoSize = false, Location = new Point(pad, y + ph), Size = new Size(tw, sh) });
                    btnUnpack.Location = new Point(pad + innerW - btnUnpack.Width, y + (rh - btnUnpack.Height) / 2);
                    btnUnpack.Click += (s, e) => { if (onUnpackInstaller != null) onUnpackInstaller(exePath); };
                    _onboardingPanel.Controls.Add(btnUnpack);
                    y += rh + Theme.S(6);
                }
                y += Theme.S(4);
            }

            int bx = pad;
            var btnFolder = new FluentButton { Text = ManifestLoader.UiText(_manifest.UiStrings, "ui.installer.choose_folder"), Accent = true };
            btnFolder.Width = btnFolder.IdealWidth(120);
            btnFolder.Location = new Point(bx, y);
            btnFolder.Click += (s, e) => { if (onChooseFolder != null) onChooseFolder(); };
            _onboardingPanel.Controls.Add(btnFolder);
            bx += btnFolder.Width + Theme.S(8);
            int rowMaxH = btnFolder.Height;

            if (installerEnabled)
            {
                var btnInst = new FluentButton { Text = ManifestLoader.UiText(_manifest.UiStrings, "ui.installer.choose_installer") };
                btnInst.Width = btnInst.IdealWidth(120);
                if (bx + btnInst.Width > pad + innerW && bx > pad)
                {
                    bx = pad;
                    y += rowMaxH + Theme.S(6);
                }
                btnInst.Location = new Point(bx, y);
                btnInst.Click += (s, e) => { if (onChooseInstaller != null) onChooseInstaller(); };
                _onboardingPanel.Controls.Add(btnInst);
                bx += btnInst.Width + Theme.S(8);
                rowMaxH = Math.Max(rowMaxH, btnInst.Height);
            }

            var btnScan = new FluentButton { Text = ManifestLoader.UiText(_manifest.UiStrings, "ui.onboarding.rescan") };
            btnScan.Width = btnScan.IdealWidth(96);
            if (bx + btnScan.Width > pad + innerW && bx > pad)
            {
                bx = pad;
                y += rowMaxH + Theme.S(6);
            }
            btnScan.Location = new Point(bx, y);
            btnScan.Click += (s, e) => { if (onRescan != null) onRescan(); };
            _onboardingPanel.Controls.Add(btnScan);
            rowMaxH = Math.Max(rowMaxH, btnScan.Height);

            _onboardingHeight = y + rowMaxH + pad;
            _onboardingPanel.ResumeLayout(true);
        }

        public event Action LaunchClicked;
        public event Action<HomeRowSpec> RowClicked;
        public event Action ChooseGameClicked;
        public event Action<Control> MenuClicked;
        public event Action UpdateNotesClicked;
        public event Action UpdateActionClicked;
        public event Action UpdateDismissClicked;
        public event Action<string> FileDropped;

        public HomePanel(ResolvedManifest manifest)
        {
            _manifest = manifest;
            string accentHex;
            if (manifest.ProductTheme != null && manifest.ProductTheme.TryGetValue("accent", out accentHex))
                Theme.SetAccentOverride(accentHex);
            if (!string.IsNullOrEmpty(manifest.ProductIconPath))
            {
                string pngPath = manifest.ProductIconPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                    ? manifest.ProductIconPath
                    : System.IO.Path.ChangeExtension(manifest.ProductIconPath, ".png");
                if (!string.IsNullOrEmpty(pngPath) && System.IO.File.Exists(pngPath))
                {
                    try { _heroIcon = Image.FromFile(pngPath); }
                    catch { _heroIcon = null; }
                }
            }
            RowCards = new List<HomeRowCard>();
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Window;
            AutoScroll = true;
            AllowDrop = true;
            DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            DragDrop += (s, e) =>
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && files.Length > 0 && FileDropped != null) FileDropped(files[0]);
            };

            string menuLabel = ManifestLoader.UiText(manifest.UiStrings, "ui.home.menu");
            _btnMenu = new FluentButton { Text = menuLabel, AccessibleName = menuLabel, TabIndex = 0 };
            _btnMenu.Width = _btnMenu.IdealWidth(76);
            _btnMenu.Click += (s, e) => { if (MenuClicked != null) MenuClicked(_btnMenu); };

            _updateBar = new InfoBar { Visible = false };
            _updateBar.NotesClicked += () => { if (UpdateNotesClicked != null) UpdateNotesClicked(); };
            _updateBar.ActionClicked += () => { if (UpdateActionClicked != null) UpdateActionClicked(); };
            _updateBar.DismissClicked += () => { if (UpdateDismissClicked != null) UpdateDismissClicked(); };

            LaunchBtn = new LaunchButton(manifest.Home.LaunchTitle, manifest.Home.LaunchSubtitle)
            {
                AccessibleName = manifest.Home.LaunchTitle,
                AccessibleDescription = manifest.Home.LaunchSubtitle,
                TabIndex = 1,
            };
            LaunchBtn.Click += (s, e) => { if (LaunchClicked != null) LaunchClicked(); };

            _lblPlayersOnline = new InkLabel
            {
                Font = Theme.Caption,
                Ink = Ink.Secondary,
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleLeft,
                Visible = false,
            };

            _onboardingPanel = new Panel { Visible = false, BackColor = Theme.Card };
            _onboardingPanel.Paint += (s, e) =>
            {
                Theme.DrawSurface(e.Graphics, new Rectangle(0, 0, _onboardingPanel.Width, _onboardingPanel.Height), Theme.OverlayRadius, Theme.Card, Theme.CardStroke);
            };

            Controls.Add(_btnMenu);
            Controls.Add(_updateBar);
            Controls.Add(_lblPlayersOnline);
            Controls.Add(LaunchBtn);

            int tabIdx = 2;
            foreach (var r in manifest.Home.Rows)
            {
                var card = new HomeRowCard(r) { TabIndex = tabIdx++ };
                card.Click += (s, e) => { if (RowClicked != null) RowClicked(r); };
                RowCards.Add(card);
                Controls.Add(card);
            }

            Controls.Add(_onboardingPanel);

            string chooseLabel = ManifestLoader.UiText(manifest.UiStrings, "ui.home.choose_game");
            BtnChooseGame = new FluentButton { Text = chooseLabel, AccessibleName = chooseLabel, TabIndex = tabIdx };
            BtnChooseGame.Width = BtnChooseGame.IdealWidth(118);
            BtnChooseGame.Click += (s, e) => { if (ChooseGameClicked != null) ChooseGameClicked(); };
            Controls.Add(BtnChooseGame);
        }

        public void ConfigureUpdateActions(bool showButtons, string notesText, string actionText, string dismissText = null)
        {
            _updateBar.ConfigureButtons(showButtons, notesText, actionText, dismissText);
            LayoutChildren();
        }

        public void SetUpdateBusy(bool busy, string dismissOrCancelText = null)
        {
            _updateBar.BtnAction.Enabled = !busy;
            if (!string.IsNullOrEmpty(dismissOrCancelText))
            {
                _updateBar.BtnDismiss.Text = dismissOrCancelText;
                LayoutChildren();
                _updateBar.Invalidate();
            }
        }

        public void UpdateStatus(string statusTitle, string statusSubtitle, string launchState, bool updateVisible, string updateMessage, Func<IDictionary<string, object>, bool> isVisible)
        {
            _statusTitle = statusTitle ?? "";
            _statusSubtitle = statusSubtitle ?? "";
            BtnChooseGame.AccessibleDescription = _statusSubtitle;
            _updateBar.Visible = updateVisible && !string.IsNullOrEmpty(updateMessage);
            _updateBar.Message = updateMessage ?? "";

            string startLabel = ManifestLoader.UiText(_manifest.UiStrings, "ui.home.starting");
            string runLabel = ManifestLoader.UiText(_manifest.UiStrings, "ui.home.running");
            LaunchBtn.TitleText = launchState == "starting" ? startLabel : (launchState == "running" ? runLabel : _manifest.Home.LaunchTitle);
            LaunchBtn.AccessibleName = LaunchBtn.TitleText;
            LaunchBtn.Enabled = launchState == "idle";

            _btnMenu.TabIndex = 0;
            LaunchBtn.TabIndex = 1;
            int ti = 2;
            foreach (var card in RowCards)
            {
                bool vis = isVisible(card.Spec.VisibleWhen);
                card.DesiredVisible = vis;
                card.Visible = vis;
                card.Enabled = launchState == "idle" && isVisible(card.Spec.EnabledWhen);
                if (vis) card.TabIndex = ti++;
            }
            BtnChooseGame.TabIndex = ti;
            LayoutChildren();
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutChildren();
        }

        public void LayoutChildren()
        {
            if (ClientSize.Width <= 0) return;
            int pad = Math.Min(Theme.S(20), Math.Max(Theme.S(10), ClientSize.Width / 24));
            int avail = Math.Max(Theme.S(120), ClientSize.Width - pad * 2 - SystemInformation.VerticalScrollBarWidth);
            int colW = Math.Min(Theme.S(660), avail);
            int x = Math.Max(pad, (ClientSize.Width - SystemInformation.VerticalScrollBarWidth - colW) / 2);
            int y = Theme.S(16);

            _btnMenu.Width = Math.Min(_btnMenu.IdealWidth(76), Math.Max(Theme.S(48), colW / 3));
            int iconPad = _heroIcon != null ? Theme.S(72) : 0;
            int heroTextW = Math.Max(Theme.S(80), colW - _btnMenu.Width - Theme.S(48) - iconPad);
            int subH = string.IsNullOrEmpty(_manifest.ProductSubtitle) ? 0 : RowCard.MeasureTextHeight(_manifest.ProductSubtitle, Theme.Body, heroTextW);
            int heroH = Math.Max(Theme.S(96), Theme.S(14) + (!string.IsNullOrEmpty(_manifest.ProductEyebrow) ? Theme.S(18) : 0) + Theme.S(28) + subH + Theme.S(14));
            _rectHero = new Rectangle(x, y, colW, heroH);
            _btnMenu.SetBounds(_rectHero.Right - _btnMenu.Width - Theme.S(16), _rectHero.Y + (_rectHero.Height - _btnMenu.Height) / 2, _btnMenu.Width, _btnMenu.Height);
            y = _rectHero.Bottom + Theme.S(14);

            if (_updateBar.Visible)
            {
                _updateBar.SetBounds(x, y, colW, _updateBar.MeasureNeededHeight(colW));
                y = _updateBar.Bottom + Theme.S(12);
            }

            if (_lblPlayersOnline.Visible)
            {
                _lblPlayersOnline.SetBounds(x, y, colW, Theme.S(24));
                y = _lblPlayersOnline.Bottom + Theme.S(8);
            }

            LaunchBtn.SetBounds(x, y, colW, Theme.S(80));
            y = LaunchBtn.Bottom + Theme.S(14);

            foreach (var card in RowCards)
            {
                if (!card.DesiredVisible) continue;
                int cardH = card.MeasureHeightForWidth(colW);
                card.SetBounds(x, y, colW, cardH);
                y = card.Bottom + Theme.S(6);
            }

            if (_onboardingPanel.Visible)
            {
                LayoutOnboardingContents(colW);
                _onboardingPanel.SetBounds(x, y, colW, _onboardingHeight);
                y = _onboardingPanel.Bottom + Theme.S(12);
            }

            y += Theme.S(8);
            _rectFooter = new Rectangle(x, y, colW, Theme.S(64));
            BtnChooseGame.Width = Math.Min(BtnChooseGame.IdealWidth(118), Math.Max(Theme.S(64), colW / 2));
            BtnChooseGame.SetBounds(_rectFooter.Right - BtnChooseGame.Width - Theme.S(14), _rectFooter.Y + (_rectFooter.Height - BtnChooseGame.Height) / 2, BtnChooseGame.Width, BtnChooseGame.Height);
            AutoScrollMinSize = new Size(0, _rectFooter.Bottom + Theme.S(20));
        }

        public void ApplyScale()
        {
            _btnMenu.Font = Theme.Body;
            _btnMenu.Height = Theme.S(32);
            _updateBar.Height = Theme.S(48);
            BtnChooseGame.Font = Theme.Body;
            BtnChooseGame.Height = Theme.S(32);
            LayoutChildren();
            Invalidate(true);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _heroIcon != null)
            {
                _heroIcon.Dispose();
                _heroIcon = null;
            }
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (_rectHero.Width <= 0) return;
            var g = e.Graphics;
            var pt = _manifest.ProductTheme;
            string hex;
            Color heroStart = (pt != null && pt.TryGetValue("heroStart", out hex) ? Theme.TryParseHex(hex) : null) ?? Color.FromArgb(0x1B, 0x28, 0x38);
            Color heroEnd = (pt != null && pt.TryGetValue("heroEnd", out hex) ? Theme.TryParseHex(hex) : null) ?? Color.FromArgb(0x0F, 0x17, 0x2A);
            Color pillBg = (pt != null && pt.TryGetValue("pillBackground", out hex) ? Theme.TryParseHex(hex) : null) ?? Color.FromArgb(90, 249, 115, 22);
            Color pillFg = (pt != null && pt.TryGetValue("pillForeground", out hex) ? Theme.TryParseHex(hex) : null) ?? Color.FromArgb(0xFF, 0xED, 0xD5);
            using (var path = Theme.Round(_rectHero, Theme.OverlayRadius))
            using (var br = new LinearGradientBrush(_rectHero, heroStart, heroEnd, LinearGradientMode.ForwardDiagonal))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillPath(br, path);
            }

            int hx = _rectHero.X + Theme.S(20);
            if (_heroIcon != null)
            {
                int iconSz = Theme.S(56);
                int iconY = _rectHero.Y + (_rectHero.Height - iconSz) / 2;
                var prevMode = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(_heroIcon, new Rectangle(hx, iconY, iconSz, iconSz));
                g.InterpolationMode = prevMode;
                hx += iconSz + Theme.S(16);
            }
            int hw = Math.Max(Theme.S(80), _btnMenu.Left - hx - Theme.S(12));
            int hy = _rectHero.Y + Theme.S(14);
            if (!string.IsNullOrEmpty(_manifest.ProductEyebrow))
            {
                TextRenderer.DrawText(g, _manifest.ProductEyebrow, Theme.Caption, new Rectangle(hx, hy, hw, Theme.S(18)), Color.FromArgb(205, 248, 250, 252), TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                hy += Theme.S(18);
            }
            var titleSz = TextRenderer.MeasureText(_manifest.ProductName, Theme.Subtitle, new Size(hw, Theme.S(30)), TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, _manifest.ProductName, Theme.Subtitle, new Rectangle(hx, hy, Math.Min(hw, titleSz.Width + Theme.S(4)), Theme.S(28)), Color.White, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            if (!string.IsNullOrEmpty(_manifest.ProductVersion))
            {
                string ver = "v" + _manifest.ProductVersion;
                int vw = TextRenderer.MeasureText(ver, Theme.Caption, new Size(Theme.S(120), Theme.S(20)), TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width + Theme.S(14);
                int vx = hx + titleSz.Width + Theme.S(10);
                if (vx + vw < _btnMenu.Left - Theme.S(8))
                {
                    var pill = new Rectangle(vx, hy + Theme.S(4), vw, Theme.S(20));
                    Theme.DrawSurface(g, pill, Theme.S(10), pillBg, null);
                    TextRenderer.DrawText(g, ver, Theme.Caption, pill, pillFg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                }
            }
            hy += Theme.S(28);
            if (!string.IsNullOrEmpty(_manifest.ProductSubtitle))
                TextRenderer.DrawText(g, _manifest.ProductSubtitle, Theme.Body, new Rectangle(hx, hy, hw, Math.Max(Theme.S(22), _rectHero.Bottom - hy - Theme.S(10))), Color.FromArgb(220, 248, 250, 252), TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);

            Theme.DrawSurface(g, _rectFooter, Theme.OverlayRadius, Theme.Card, Theme.CardStroke);
            int fx = _rectFooter.X + Theme.S(16);
            int fw = Math.Max(Theme.S(100), BtnChooseGame.Left - fx - Theme.S(12));
            TextRenderer.DrawText(g, _statusTitle, Theme.BodyStrong, new Rectangle(fx, _rectFooter.Y + Theme.S(12), fw, Theme.S(22)), Theme.Text, TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            if (!string.IsNullOrEmpty(_statusSubtitle))
                TextRenderer.DrawText(g, _statusSubtitle, Theme.Caption, new Rectangle(fx, _rectFooter.Y + Theme.S(34), fw, Theme.S(20)), Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }
}
