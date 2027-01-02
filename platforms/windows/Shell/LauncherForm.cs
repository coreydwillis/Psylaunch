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
    sealed class LauncherForm : Form
    {
        readonly RuntimeSession _session;
        readonly ResolvedManifest _manifest;
        readonly GameAdapterRunner _runner;
        readonly string _themeArg;
        readonly bool _isDemo;
        string _launchState = "idle";
        Process _gameProc;
        int _gamePid;
        DateTime _gameStartedUtc;
        string _activeLaunchMode = "default";
        bool _watchingExternal;
        DateTime _lastExternalScanUtc = DateTime.MinValue;
        readonly Timer _procTimer = new Timer { Interval = 250 };
        readonly Timer _padTimer = new Timer { Interval = 30 };
        readonly ControllerNavProcessor _padNav = new ControllerNavProcessor();
        bool _controllerConnected;
        string _controllerStyle = "none";

        readonly Panel _sidebar;
        readonly Panel _sideDivider;
        readonly InkLabel _brandLbl;
        readonly FluentTextBox _searchBox;
        readonly Panel _searchResults;
        readonly Panel _navContainer;
        readonly Panel _header;
        readonly FluentButton _btnBack;
        readonly InkLabel _headerTitle;
        readonly FluentButton _btnSimpleMode;
        readonly FluentButton _btnRestore;
        readonly Panel _contentHost;
        readonly Panel _statusBar;
        readonly InkLabel _statusLabel;
        readonly Panel _hintsBar;
        readonly InkLabel _hintsLabel;

        readonly HomePanel _homePanel;
        readonly Dictionary<string, NavItem> _navItems = new Dictionary<string, NavItem>(StringComparer.Ordinal);
        readonly Dictionary<string, Panel> _tabPages = new Dictionary<string, Panel>(StringComparer.Ordinal);
        readonly Dictionary<string, List<KeyValuePair<Control, List<RowCard>>>> _tabSections = new Dictionary<string, List<KeyValuePair<Control, List<RowCard>>>>(StringComparer.Ordinal);
        readonly HashSet<string> _collapsedSections = new HashSet<string>(StringComparer.Ordinal);
        bool _forceExpandAllSections;
        readonly Dictionary<string, RowCard> _renderedControls = new Dictionary<string, RowCard>(StringComparer.Ordinal);
        readonly Dictionary<string, RowCard> _hostingControls = new Dictionary<string, RowCard>(StringComparer.Ordinal);
        readonly Dictionary<string, IDictionary<string, object>> _sectionPredicates = new Dictionary<string, IDictionary<string, object>>(StringComparer.Ordinal);
        internal bool NintendoConfirmEast { get { return _manifest != null && _manifest.NintendoConfirmEast; } }
        Panel _hostingPage;
        FluentButton _btnStartHosting;
        FluentButton _btnImportHosting;
        FluentButton _btnExportHosting;
        Panel _browserPage;
        Panel _browserListHost;
        ListBox _browserList;
        InkLabel _browserTitleLbl;
        InkLabel _browserStatusLbl;
        FluentButton _btnBrowserRefresh;
        FluentButton _btnBrowserHost;
        FluentButton _btnBrowserJoin;
        FluentTextBox _browserDirectBox;
        FluentButton _btnBrowserDirectJoin;
        FluentButton _btnBrowserFilterAll;
        FluentButton _btnBrowserFilterOnline;
        FluentButton _btnBrowserFilterLocal;
        FluentButton _btnBrowserAdvanced;
        Panel _browserServerCard;
        InkLabel _browserServerLbl;
        FluentTextBox _browserServerBox;
        FluentButton _btnBrowserServerApply;
        FluentButton _btnBrowserServerReset;
        FluentButton _btnBrowserServerPing;
        Panel _multiplayerPage;
        Panel _multiplayerHeader;
        SegmentedControl _multiplayerSeg;
        string _multiplayerSubView = "join";
        LanBeaconScanner _lanScanner;
        bool _directJoinProbeInFlight;
        bool _browserPingInFlight;
        List<PsyNetLobby> _browserAllLobbies = new List<PsyNetLobby>();
        List<PsyNetLobby> _browserLobbies = new List<PsyNetLobby>();
        string _browserFilterMode = "all";
        string _browserLastStatus = "";
        bool _browserAdvancedExpanded;
        int _browserHoverIndex = -1;
        string _browserSelectedKey;
        System.Windows.Forms.Timer _psynetPollTimer;
        bool _psynetPollInFlight;
        PsyNetEndpoint _browserRelayEndpoint;
        string _hostingBuiltMode;
        PrepProgressDialog _activePrepDialog;
        string _activePage = "home";
        bool _updateVisible = false;
        string _updateMessage = "";
        ReleaseUpdate _availableUpdate;
        bool _updateInProgress;
        volatile bool _updateCancelRequested;
        string _lastPsyNetStatus = "";
        string _editionCacheDir;
        EditionVerification _editionCacheVal;
        List<GameInstallCandidate> _discoveredInstalls = new List<GameInstallCandidate>();
        List<GogInstallerInfo> _discoveredInstallers = new List<GogInstallerInfo>();
        bool _extractInProgress;
        volatile bool _extractCancelRequested;
        string _pendingRecoveryError;

        bool CanSelfInstallUpdate(out ReleaseAsset asset)
        {
            asset = null;
            if (_availableUpdate == null) return false;
            if (!SelfUpdater.DetectInstallMode(AppDomain.CurrentDomain.BaseDirectory).CanSelfInstall) return false;
            object upObj, prefObj;
            var upCap = _manifest.Capabilities != null && _manifest.Capabilities.TryGetValue("updater", out upObj) ? upObj as IDictionary<string, object> : null;
            string prefix = upCap != null && upCap.TryGetValue("assetPrefix", out prefObj) && prefObj is string ? (string)prefObj : "";
            var cand = SelfUpdater.SelectPlatformAsset(_availableUpdate, "windows", prefix);
            if (cand == null) return false;
            bool okExt = cand.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                || cand.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
            if (!okExt) return false;
            asset = cand;
            return true;
        }

        public void SetUpdateBanner(bool visible, string message)
        {
            _updateVisible = visible;
            _updateMessage = message ?? "";
            ReleaseAsset asset;
            bool canSelfInstall = CanSelfInstallUpdate(out asset);
            string actionLabel = canSelfInstall
                ? Ui("ui.update.install_restart")
                : Ui("ui.update.open_release");
            string dismissLabel = Ui(_updateInProgress ? "ui.update.cancel" : "ui.update.dismiss");
            _homePanel.ConfigureUpdateActions(visible && _availableUpdate != null, Ui("ui.update.whats_new"), actionLabel, dismissLabel);
            RefreshAll();
        }

        public void SetAvailableUpdate(ReleaseUpdate update)
        {
            _availableUpdate = update;
            if (update == null)
            {
                SetUpdateBanner(false, "");
                return;
            }
            SetUpdateBanner(true, Ui("ui.update.available") + ": " + update.Tag);
        }

        public LauncherForm(RuntimeSession session, GameAdapterRunner runner, string themeArg, bool isDemo = false)
        {
            _session = session;
            _manifest = session.Manifest;
            _runner = runner;
            _themeArg = themeArg;
            _isDemo = isDemo;

            AutoScaleMode = AutoScaleMode.None;
            Text = _manifest.ProductName;
            BackColor = Theme.Window;
            Font = Theme.Body;
            Size = new Size(Theme.S(980), Theme.S(720));
            MinimumSize = new Size(Theme.S(760), Theme.S(540));
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;

            _sidebar = new Panel { BackColor = Theme.Window, Dock = DockStyle.Left, Width = Theme.S(228) };
            _sideDivider = new Panel { BackColor = Theme.Divider, Dock = DockStyle.Left, Width = 1 };
            _brandLbl = new InkLabel { Text = _manifest.ProductName, Font = Theme.BodyStrong, Ink = Ink.Primary, AutoSize = false };
            _searchBox = new FluentTextBox
            {
                Font = Theme.Body,
                PlaceholderText = Ui("ui.search.placeholder"),
                AccessibleName = Ui("ui.search.placeholder"),
            };
            _searchBox.TextChanged += (s, e) => RefreshSearchResults();
            _searchResults = new Panel { BackColor = Theme.Card, Visible = false, AutoScroll = true };
            _navContainer = new Panel { BackColor = Theme.Window, AutoScroll = true };
            _sidebar.Controls.Add(_brandLbl);
            _sidebar.Controls.Add(_searchBox);
            _sidebar.Controls.Add(_searchResults);
            _sidebar.Controls.Add(_navContainer);

            var rightHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Window };
            _header = new Panel { Dock = DockStyle.Top, Height = Theme.S(52), BackColor = Theme.Window };
            var hdrLine = new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = Theme.Divider };
            _btnBack = new FluentButton
            {
                Text = Ui("ui.nav.back"),
                AccessibleName = Ui("ui.nav.back"),
                Visible = false,
            };
            _btnBack.Width = _btnBack.IdealWidth(76);
            _btnBack.Click += (s, e) => ShowPage("home");
            _headerTitle = new InkLabel { Text = Ui("ui.nav.home"), Font = Theme.Subtitle, Ink = Ink.Primary, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
            _btnSimpleMode = new FluentButton
            {
                Text = Ui("ui.simple_mode.label"),
                AccessibleName = Ui("ui.simple_mode.label"),
                Accent = _session.GetSimpleMode(),
                Visible = false,
            };
            _btnSimpleMode.Width = _btnSimpleMode.IdealWidth(104);
            var simpleTip = new ToolTip();
            simpleTip.SetToolTip(_btnSimpleMode, Ui("ui.simple_mode.tooltip"));
            _btnSimpleMode.Click += (s, e) =>
            {
                bool next = !_session.GetSimpleMode();
                _session.SetSimpleMode(next, true);
                _btnSimpleMode.Accent = next;
                _btnSimpleMode.Invalidate();
                RefreshAll();
            };
            _btnRestore = new FluentButton { Text = Ui("ui.tab.restore_defaults"), Visible = false };
            _btnRestore.Width = _btnRestore.IdealWidth(128);
            _btnRestore.Click += (s, e) => RestoreCurrentTabDefaults();
            _header.Controls.Add(_btnBack);
            _header.Controls.Add(_headerTitle);
            _header.Controls.Add(_btnSimpleMode);
            _header.Controls.Add(_btnRestore);
            _header.Controls.Add(hdrLine);

            _statusBar = new Panel { Dock = DockStyle.Bottom, Height = Theme.S(28), BackColor = Theme.Card, Visible = false };
            _statusLabel = new InkLabel { Font = Theme.Caption, Ink = Ink.Secondary, Dock = DockStyle.Fill, Padding = new Padding(Theme.S(14), Theme.S(6), Theme.S(14), 0) };
            _statusBar.Controls.Add(_statusLabel);

            _hintsBar = new Panel { Dock = DockStyle.Bottom, Height = Theme.S(26), BackColor = Theme.Card, Visible = false };
            _hintsLabel = new InkLabel { Font = Theme.Caption, Ink = Ink.Secondary, Dock = DockStyle.Fill, Padding = new Padding(Theme.S(14), Theme.S(4), Theme.S(14), 0) };
            _hintsBar.Controls.Add(_hintsLabel);

            _contentHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Window };
            rightHost.Controls.Add(_contentHost);
            rightHost.Controls.Add(_statusBar);
            rightHost.Controls.Add(_hintsBar);
            rightHost.Controls.Add(_header);

            Controls.Add(rightHost);
            Controls.Add(_sideDivider);
            Controls.Add(_sidebar);

            _homePanel = new HomePanel(_manifest) { Dock = DockStyle.Fill };
            _homePanel.LaunchClicked += () => StartGame();
            _homePanel.RowClicked += OnHomeRowClicked;
            _homePanel.ChooseGameClicked += OnChooseGame;
            _homePanel.MenuClicked += ShowOverflowMenu;
            _homePanel.UpdateNotesClicked += OpenGuide;
            _homePanel.UpdateActionClicked += OpenUpdateAction;
            _homePanel.UpdateDismissClicked += OnUpdateDismissOrCancel;
            _homePanel.FileDropped += HandleSelectedSource;
            _contentHost.Controls.Add(_homePanel);

            ControlsFactory.GamepadPoller.Disabled = IsSnapshotOrDump();
            BuildNavigationAndTabs();

            _procTimer.Tick += (s, e) => PollGameProcess();
            _padTimer.Tick += (s, e) => InjectControllerState(ControlsFactory.GamepadPoller.PollControllerState());
            if (!IsSnapshotOrDump())
                _padTimer.Start();
            FormClosed += (s, e) => { _padTimer.Stop(); GamepadHid.Stop(); };
            Activated += (s, e) =>
            {
                try { if (_session.ReloadExternalEdits()) RefreshAll(); }
                catch (IOException) { }
            };
            Resize += (s, e) => LayoutChrome();
            _header.Resize += (s, e) => LayoutChrome();
            _sidebar.Resize += (s, e) => LayoutChrome();
            _contentHost.Resize += (s, e) => LayoutActivePage();

            Load += (s, e) => { Theme.StyleFrame(this); Theme.RefreshControls(this); };
            LayoutChrome();
            RefreshAll();
            if (!_isDemo && !IsDemoOrSnapshot())
            {
                string jpath = Path.Combine(_session.DataDir, "addons", "journal.json");
                string mpath = Path.Combine(_session.DataDir, "mp-mod-suspension.json");
                if ((PathExistsOrReparse(jpath) || PathExistsOrReparse(mpath)) && !RunningGameTracker.IsGameRunningExternally(_session.DataDir, EffectiveGameDir(), _manifest, _runner, false))
                {
                    EnsurePendingRecoveryResolved();
                }
                if (_session.JsonStore.RecoveredFromCorruption)
                {
                    string bakName = Path.GetFileName(_session.JsonStore.CorruptBackupPath ?? "");
                    SetStatus(ManifestLoader.UiText(_manifest.UiStrings, "ui.settings.recovered_corrupt", new KeyValuePair<string, string>("backup", bakName)));
                }
                else if (_session.LegacyConfigImportedThisSession)
                {
                    SetStatus(!string.IsNullOrEmpty(_session.LegacyImportMessage) ? _session.LegacyImportMessage : Ui("ui.settings.legacy_imported"));
                }
            }
            ShowPage("home");
        }

        public void StartBackgroundDiscoveryIfNeeded()
        {
            if (!string.IsNullOrEmpty(_session.State.GameDir) || Directory.Exists(_session.GameDir)) return;
            var runner = _runner;
            string dataDir = _session.DataDir;
            bool installerEnabled = _manifest.CapabilityEnabled("installer");
            var t = new System.Threading.Thread(() =>
            {
                var verified = GameInstaller.DiscoverGameInstalls(_manifest, null, runner, dataDir);
                var installers = installerEnabled ? GameInstaller.DiscoverGogInstallers(_manifest) : new List<GogInstallerInfo>();
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke((Action)(() =>
                {
                    if (IsDisposed) return;
                    _discoveredInstalls = verified;
                    _discoveredInstallers = installers;
                    foreach (var c in verified)
                        _session.State.AddKnownInstall(c.Path, c.Source, c.Label, false);
                    if (verified.Count > 0)
                        _session.State.Save();
                    if (verified.Count == 1)
                    {
                        _session.SetGameDir(verified[0].Path);
                        InvalidateEditionCache();
                        RefreshAll();
                    }
                    else if (verified.Count > 1)
                    {
                        RefreshAll();
                        OnChooseGame();
                    }
                    else
                    {
                        RefreshAll();
                    }
                }));
            }) { IsBackground = true };
            t.Start();
        }

        string Ui(string key)
        {
            return ManifestLoader.UiText(_manifest.UiStrings, key);
        }

        string EffectiveGameDir()
        {
            return _session.GameDir;
        }

        void InvalidateEditionCache()
        {
            _editionCacheDir = null;
            _editionCacheVal = null;
        }

        EditionVerification GetEditionVerification(bool forceRefresh = false)
        {
            string gd = EffectiveGameDir() ?? "";
            if (!forceRefresh && _editionCacheVal != null && string.Equals(_editionCacheDir, gd, StringComparison.Ordinal))
                return _editionCacheVal;
            bool isDemo = Array.IndexOf(Environment.GetCommandLineArgs(), "--demo") >= 0;
            bool invokeAdapter = !isDemo && !IsSnapshotOrDump() && _runner != null;
            var res = GameInstaller.VerifyGameEdition(
                gd,
                _manifest,
                invokeAdapter ? _runner : null,
                invokeAdapter ? _session.DataDir : null,
                invokeAdapter);
            _editionCacheDir = gd;
            _editionCacheVal = res;
            return res;
        }

        bool GameReady()
        {
            return GetEditionVerification().Ready;
        }

        static string NavGlyph(string icon)
        {
            return Theme.IconGlyph(icon);
        }

        void BuildNavigationAndTabs()
        {
            foreach (var tab in _manifest.Tabs)
            {
                string tid = tab.Id;
                var nav = new NavItem
                {
                    PageId = tid,
                    Text = tab.Title,
                    Glyph = NavGlyph(tab.Icon),
                    AccessibleName = tab.Title,
                };
                nav.Click += (s, e) => ShowPage(tid);
                _navItems[tid] = nav;
                _navContainer.Controls.Add(nav);
            }
            BuildTabPages();
        }

        void BuildTabPages()
        {
            foreach (var kv in _tabPages)
            {
                _contentHost.Controls.Remove(kv.Value);
                kv.Value.Dispose();
            }
            _tabPages.Clear();
            _tabSections.Clear();
            _renderedControls.Clear();
            _hostingControls.Clear();
            _sectionPredicates.Clear();
            _hostingPage = null;
            _multiplayerPage = null;
            _multiplayerHeader = null;
            _multiplayerSeg = null;

            foreach (var tab in _manifest.Tabs)
            {
                string tid = tab.Id;
                if (tab.Kind == "hosting")
                {
                    _hostingPage = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Window, AutoScroll = true, Visible = (_activePage == tid) };
                    _tabPages[tid] = _hostingPage;
                    _contentHost.Controls.Add(_hostingPage);
                    RebuildHostingPage();
                }
                else if (tab.Kind == "room_browser")
                {
                    _browserPage = BuildRoomBrowserPage(tab);
                    _browserPage.Visible = (_activePage == tid);
                    _tabPages[tid] = _browserPage;
                    _contentHost.Controls.Add(_browserPage);
                }
                else if (tab.Kind == "multiplayer")
                {
                    _multiplayerPage = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Window, Visible = (_activePage == tid) };
                    _multiplayerHeader = new Panel { BackColor = Theme.Window };
                    _multiplayerSeg = new SegmentedControl();
                    _multiplayerSeg.SetItems(new[] { Ui("ui.multiplayer.view_join"), Ui("ui.multiplayer.view_host") });
                    _multiplayerSeg.SelectedIndex = _multiplayerSubView == "host" ? 1 : 0;
                    _multiplayerSeg.SelectedIndexChanged += (s, e) =>
                    {
                        SetMultiplayerSubView(_multiplayerSeg.SelectedIndex == 1 ? "host" : "join");
                    };
                    _multiplayerHeader.Controls.Add(_multiplayerSeg);
                    _browserPage = BuildRoomBrowserPage(tab);
                    _browserPage.Dock = DockStyle.None;
                    _hostingPage = new Panel { BackColor = Theme.Window, AutoScroll = true, Visible = false };
                    _multiplayerPage.Controls.Add(_multiplayerHeader);
                    _multiplayerPage.Controls.Add(_browserPage);
                    _multiplayerPage.Controls.Add(_hostingPage);
                    _tabPages[tid] = _multiplayerPage;
                    _contentHost.Controls.Add(_multiplayerPage);
                    RebuildHostingPage();
                    UpdateMultiplayerSubViewVisibility();
                }
                else
                {
                    var page = BuildSettingsPage(tab);
                    page.Visible = (_activePage == tid);
                    _tabPages[tid] = page;
                    _contentHost.Controls.Add(page);
                }
            }
        }

        Panel BuildSettingsPage(TabSpec tab)
        {
            var page = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Window, AutoScroll = true, Visible = false };
            var sections = new List<KeyValuePair<Control, List<RowCard>>>();
            foreach (var sec in tab.Sections)
            {
                string secKey = tab.Id + ":" + sec.Id;
                _sectionPredicates[secKey] = sec.VisibleWhen;
                Control headerCtrl;
                if (sec.Collapsible)
                {
                    if (sec.DefaultCollapsed) _collapsedSections.Add(secKey);
                    var hdr = new CollapsibleSectionHeader
                    {
                        Text = sec.Title,
                        Subtitle = sec.Subtitle ?? "",
                        ExpandLabel = ManifestLoader.UiText(_manifest.UiStrings, "ui.section.expand", new KeyValuePair<string, string>("title", sec.Title)),
                        CollapseLabel = ManifestLoader.UiText(_manifest.UiStrings, "ui.section.collapse", new KeyValuePair<string, string>("title", sec.Title)),
                        Collapsible = true,
                        Expanded = !sec.DefaultCollapsed,
                        AccessibleName = sec.Title,
                        Tag = secKey,
                    };
                    hdr.Toggled += (s, e) =>
                    {
                        if (hdr.Expanded) _collapsedSections.Remove(secKey);
                        else _collapsedSections.Add(secKey);
                        LayoutPage(page, tab.Id);
                    };
                    headerCtrl = hdr;
                }
                else
                {
                    var headerLbl = new InkLabel { Text = sec.Title, Font = Theme.BodyStrong, Ink = Ink.Primary, AutoSize = false };
                    headerLbl.Tag = secKey;
                    headerCtrl = headerLbl;
                }
                page.Controls.Add(headerCtrl);
                var cards = new List<RowCard>();
                foreach (var ctrl in sec.Controls)
                {
                    var capturedCtrl = ctrl;
                    var capturedSec = sec;
                    var capturedTab = tab;
                    var binding = new ShellControlBinding
                    {
                        Id = ctrl.Id,
                        Type = ctrl.Type,
                        Title = ctrl.Title,
                        Subtitle = ctrl.Subtitle,
                        Choices = _session.ResolveChoices(ctrl),
                        Unit = ctrl.Unit,
                        ButtonLabel = ctrl.ButtonLabel,
                        Placeholder = ctrl.Placeholder,
                        PickerMode = ctrl.PickerMode,
                        MinValue = ctrl.MinValue,
                        MaxValue = ctrl.MaxValue,
                        Step = ctrl.Step,
                        BuiltinAction = ctrl.BuiltinAction,
                        ActionId = ctrl.ActionId,
                        Actions = ctrl.Actions,
                        Presets = ctrl.Presets,
                        Callouts = ctrl.Callouts,
                        LinkKey = ctrl.LinkKey,
                        BindingControlId = ctrl.BindingControlId,
                        SubtitlePreview = ctrl.SubtitlePreview,
                        SupportedTypes = ctrl.Type == "controller_diagram" ? _session.ResolveDiagramSupportedTypes(ctrl) : null,
                        DiagramLayoutFn = ctrl.Type == "controller_diagram" ? (Func<string>)(() => _session.ResolveDiagramLayout(capturedCtrl)) : null,
                        DiagramCalloutsFn = ctrl.Type == "controller_diagram" ? (Func<Dictionary<string, string>>)(() => _session.ResolveDiagramCallouts(capturedCtrl)) : null,
                        DiagramExtraHintsFn = ctrl.Type == "controller_diagram" ? (Func<string, List<string>>)(lay => _session.ResolveDiagramExtraHints(capturedCtrl, lay)) : null,
                        NintendoConfirmEast = _manifest.NintendoConfirmEast,
                        DetailsPane = ctrl.DetailsPane,
                        ShowConflicts = ctrl.ShowConflicts,
                        AllowZipDrop = ctrl.AllowZipDrop,
                        OnStatus = SetStatus,
                        Getter = () => _session.GetValue(capturedCtrl.Id),
                        Setter = v =>
                        {
                            if (capturedCtrl.BuiltinAction == "choose_game_folder" && v is string && !string.IsNullOrEmpty((string)v))
                            {
                                string picked = (string)v;
                                _session.SetGameDir(GameInstaller.ResolveChosenGameDir(picked, _manifest) ?? picked);
                            }
                            _session.SetValue(capturedCtrl.Id, v, true, _runner);
                            if (capturedCtrl.Id == "appearance" && v is string)
                            {
                                Theme.SetThemeOverride((string)v);
                                ApplyThemeToAll();
                            }
                        },
                        IsVisible = () => _session.IsVisible(capturedTab.VisibleWhen) && !_session.IsTabHiddenBySimpleMode(capturedTab.Id) && _session.IsVisible(capturedSec.VisibleWhen) && _session.IsVisible(capturedCtrl.VisibleWhen) && !_session.IsControlHiddenBySimpleMode(capturedCtrl.Id),
                        IsEnabled = () => _session.IsControlEnabled(capturedCtrl),
                    };
                    var card = ControlsFactory.Create(binding, _session, this, RefreshAll, OnControlAction, EffectiveGameDir, GameReady);
                    _renderedControls[ctrl.Id] = card;
                    cards.Add(card);
                    page.Controls.Add(card);
                }
                sections.Add(new KeyValuePair<Control, List<RowCard>>(headerCtrl, cards));
            }
            _tabSections[tab.Id] = sections;
            return page;
        }

        void RebuildHostingPage(bool force = false)
        {
            if (_hostingPage == null) return;
            string curMode = _session.GetHostingMode();
            if (!force && _hostingBuiltMode == curMode && _hostingControls.Count > 0)
            {
                foreach (var rc in _hostingControls.Values) rc.RefreshFromSession();
                return;
            }
            _hostingPage.SuspendLayout();
            var oldControls = new Control[_hostingPage.Controls.Count];
            _hostingPage.Controls.CopyTo(oldControls, 0);
            _hostingPage.Controls.Clear();
            foreach (var old in oldControls) old.Dispose();
            _hostingControls.Clear();
            _hostingBuiltMode = curMode;

            string hostingTabId = "";
            foreach (var tab in _manifest.Tabs)
                if (tab.Kind == "hosting" || tab.Kind == "multiplayer") { hostingTabId = tab.Id; break; }
            var sections = new List<KeyValuePair<Control, List<RowCard>>>();

            foreach (var sec in UITreeBuilder.SynthesizeHostingSections(_session))
            {
                var headerLbl = new InkLabel { Text = sec.Title, Font = Theme.BodyStrong, Ink = Ink.Primary, AutoSize = false };
                _hostingPage.Controls.Add(headerLbl);
                var cards = new List<RowCard>();
                foreach (var c in sec.Controls)
                {
                    var captured = c;
                    Func<object> getter;
                    Action<object> setter;
                    if (captured.Id == "hosting_mode")
                    {
                        getter = () => _session.GetHostingMode();
                        setter = v => _session.SetHostingMode(Convert.ToString(v, CultureInfo.InvariantCulture), true);
                    }
                    else if (captured.Id == "hosting_world")
                    {
                        getter = () => _session.GetHostingWorld();
                        setter = v => _session.SetHostingWorld(Convert.ToString(v, CultureInfo.InvariantCulture), true);
                    }
                    else if (captured.Id == "hosting_room_name")
                    {
                        getter = () => _session.GetHostingRoomName();
                        setter = v => _session.SetHostingRoomName(Convert.ToString(v, CultureInfo.InvariantCulture), true);
                    }
                    else if (captured.Id == "hosting_visibility")
                    {
                        getter = () => _session.GetHostingVisibility();
                        setter = v => _session.SetHostingVisibility(Convert.ToString(v, CultureInfo.InvariantCulture), true);
                    }
                    else if (captured.Id == "hosting_room_code")
                    {
                        getter = () => _session.GetHostingRoomCode();
                        setter = v => _session.SetHostingRoomCode(Convert.ToString(v, CultureInfo.InvariantCulture));
                    }
                    else if (captured.Id == "hosting_password")
                    {
                        getter = () => _session.GetHostingPassword();
                        setter = v => _session.SetHostingPassword(Convert.ToString(v, CultureInfo.InvariantCulture));
                    }
                    else if (captured.Id == "hosting_port")
                    {
                        getter = () => _session.GetHostingPort();
                        setter = v => _session.SetHostingPort(Convert.ToInt32(v, CultureInfo.InvariantCulture), true);
                    }
                    else if (captured.Id == "hosting_save_slot")
                    {
                        getter = () => _session.GetHostingSaveSlot();
                        setter = v => _session.SetHostingSaveSlot(Convert.ToString(v, CultureInfo.InvariantCulture), true);
                    }
                    else if (captured.Id == "hosting_lan_ip")
                    {
                        getter = () => PsyNetClient.DetectLanIp();
                        setter = _ => { };
                    }
                    else
                    {
                        getter = () => _session.GetHostingRule(captured.RuleKey);
                        setter = v => _session.SetHostingRule(captured.RuleKey, v, true);
                    }
                    var binding = new ShellControlBinding
                    {
                        Id = captured.Id,
                        Type = captured.Type,
                        Title = captured.Title,
                        Subtitle = captured.Subtitle,
                        Choices = captured.Choices,
                        Unit = captured.Unit,
                        ButtonLabel = captured.ButtonLabel,
                        Placeholder = captured.Placeholder,
                        PickerMode = "",
                        MinValue = captured.MinValue,
                        MaxValue = captured.MaxValue,
                        Step = captured.Step,
                        Getter = getter,
                        Setter = setter,
                        IsVisible = () => captured.Visible && !_session.IsControlHiddenBySimpleMode(captured.Id),
                        IsEnabled = () => captured.Enabled,
                    };
                    var card = ControlsFactory.Create(binding, _session, this, RefreshAll, OnControlAction, EffectiveGameDir, GameReady);
                    card.RefreshFromSession();
                    _hostingControls[captured.Id] = card;
                    cards.Add(card);
                    _hostingPage.Controls.Add(card);
                }
                sections.Add(new KeyValuePair<Control, List<RowCard>>(headerLbl, cards));
            }
            if (!string.IsNullOrEmpty(hostingTabId))
                _tabSections[hostingTabId] = sections;
            _btnImportHosting = new FluentButton
            {
                Text = Ui("ui.hosting.import_setup"),
                AccessibleName = Ui("ui.hosting.import_setup"),
            };
            _btnImportHosting.Click += (s, e) => ImportHostingSetup();
            _hostingPage.Controls.Add(_btnImportHosting);
            _btnExportHosting = new FluentButton
            {
                Text = Ui("ui.hosting.export_setup"),
                AccessibleName = Ui("ui.hosting.export_setup"),
            };
            _btnExportHosting.Click += (s, e) => ExportHostingSetup();
            _hostingPage.Controls.Add(_btnExportHosting);
            _btnStartHosting = new FluentButton
            {
                Text = Ui("ui.hosting.start"),
                Accent = true,
                AccessibleName = Ui("ui.hosting.start"),
            };
            _btnStartHosting.Click += (s, e) => StartGame("multiplayer_host");
            _hostingPage.Controls.Add(_btnStartHosting);
            _hostingPage.ResumeLayout();
            if (_activePage == hostingTabId) LayoutActivePage();
        }

        void SetMultiplayerSubView(string mode)
        {
            string target = (mode == "host" && _manifest.Hosting != null) ? "host" : "join";
            _multiplayerSubView = target;
            if (_multiplayerSeg != null)
            {
                int wantIdx = target == "host" ? 1 : 0;
                if (_multiplayerSeg.SelectedIndex != wantIdx)
                    _multiplayerSeg.SelectedIndex = wantIdx;
            }
            UpdateMultiplayerSubViewVisibility();
            LayoutActivePage();
        }

        void UpdateMultiplayerSubViewVisibility()
        {
            if (_multiplayerPage == null) return;
            bool showHost = _multiplayerSubView == "host" && _manifest.Hosting != null;
            if (_browserPage != null) _browserPage.Visible = !showHost;
            if (_hostingPage != null) _hostingPage.Visible = showHost;
        }

        void RefreshAll()
        {
            var ed = GetEditionVerification();
            string statusTitle = ed.Title, statusSub = ed.Subtitle;
            bool live = !_isDemo && !IsDemoOrSnapshot();
            if (live && !string.IsNullOrEmpty(statusSub) && statusSub.IndexOf("<GAME_DIR>", StringComparison.Ordinal) >= 0)
                statusSub = statusSub.Replace("<GAME_DIR>", GameInstaller.DisplayGamePath(EffectiveGameDir()));
            _homePanel.UpdateStatus(statusTitle, statusSub, _launchState, _updateVisible, _updateMessage, _session.IsVisible);
            if (live && !ed.Ready)
            {
                var installPairs = new List<KeyValuePair<string, string>>();
                foreach (var ki in MergedKnownInstalls(false))
                    installPairs.Add(new KeyValuePair<string, string>(GameInstaller.DisplayGamePath(ki.Path), ki.Source));
                var installerPaths = new List<string>();
                foreach (var info in _discoveredInstallers)
                    if (!string.IsNullOrEmpty(info.InstallerExe)) installerPaths.Add(info.InstallerExe);
                _homePanel.UpdateOnboarding(
                    true,
                    _manifest.CapabilityEnabled("installer"),
                    installPairs,
                    installerPaths,
                    p => { _session.SetGameDir(p); InvalidateEditionCache(); RefreshAll(); },
                    exe => HandleSelectedSource(exe),
                    PickGameFolderDialog,
                    PickGogInstallerDialog,
                    StartOnboardingScan);
            }
            else
            {
                _homePanel.UpdateOnboarding(false, false, null, null, null, null, null, null, null);
            }

            string firstVisibleTab = null;
            bool activeTabHidden = false;
            foreach (var tab in _manifest.Tabs)
            {
                bool tabVis = _session.IsVisible(tab.VisibleWhen) && !_session.IsTabHiddenBySimpleMode(tab.Id);
                if (tabVis && firstVisibleTab == null) firstVisibleTab = tab.Id;
                if (tab.Id == _activePage && !tabVis) activeTabHidden = true;
                NavItem nav;
                if (_navItems.TryGetValue(tab.Id, out nav))
                {
                    nav.DesiredVisible = tabVis;
                    nav.Visible = tabVis;
                }
            }
            if (_btnSimpleMode != null)
            {
                _btnSimpleMode.Accent = _session.GetSimpleMode();
                _btnSimpleMode.Visible = _session.SimpleModeSupported && _activePage != "home";
            }
            foreach (var rc in _renderedControls.Values) rc.RefreshFromSession();
            RebuildHostingPage();

            if (activeTabHidden)
            {
                ShowPage(firstVisibleTab ?? "home");
                return;
            }
            SuspendLayout();
            try
            {
                LayoutChrome();
                if (!_allPagesLaidOut)
                {
                    foreach (var kv in _tabPages) LayoutPage(kv.Value, kv.Key);
                    _allPagesLaidOut = true;
                }
                LayoutActivePage();
            }
            finally { ResumeLayout(false); }
        }

        bool _allPagesLaidOut;

        void LayoutChrome()
        {
            if (ClientSize.Width > 0)
            {
                int targetSidebar = Math.Min(Theme.S(228), Math.Max(Theme.S(140), ClientSize.Width * 34 / 100));
                if (_sidebar.Width != targetSidebar) _sidebar.Width = targetSidebar;
            }
            int sp = Theme.S(12);
            int sw = _sidebar.ClientSize.Width;
            int brandW = Math.Max(Theme.S(60), sw - sp * 2);
            int brandH = Math.Max(Theme.S(26), RowCard.MeasureTextHeight(_brandLbl.Text, _brandLbl.Font, brandW));
            _brandLbl.SetBounds(sp, sp, brandW, brandH);
            _searchBox.SetBounds(sp, _brandLbl.Bottom + Theme.S(6), brandW, Theme.S(26));
            int belowSearch = _searchBox.Bottom + Theme.S(8);
            if (_searchResults.Visible)
            {
                int srH = Math.Min(Theme.S(220), Math.Max(Theme.S(40), _sidebar.ClientSize.Height - belowSearch - sp));
                _searchResults.SetBounds(sp, belowSearch, Math.Max(Theme.S(60), sw - sp * 2), srH);
                _navContainer.Visible = false;
            }
            else
            {
                _navContainer.Visible = true;
                _navContainer.SetBounds(Theme.S(6), belowSearch, Math.Max(Theme.S(60), sw - Theme.S(12)), Math.Max(Theme.S(40), _sidebar.ClientSize.Height - belowSearch - sp));
                int ny = 0;
                int navTabIdx = 0;
                foreach (Control c in _navContainer.Controls)
                {
                    if (!c.Visible) continue;
                    c.TabIndex = navTabIdx++;
                    c.SetBounds(0, ny, _navContainer.ClientSize.Width, Theme.S(38));
                    ny += Theme.S(40);
                }
            }

            _btnBack.Width = _btnBack.IdealWidth(76);
            _btnBack.SetBounds(Theme.S(14), (_header.ClientSize.Height - _btnBack.Height) / 2, _btnBack.Width, _btnBack.Height);
            _btnRestore.SetBounds(_header.ClientSize.Width - _btnRestore.Width - Theme.S(18), (_header.ClientSize.Height - _btnRestore.Height) / 2, _btnRestore.Width, _btnRestore.Height);
            _btnSimpleMode.Width = _btnSimpleMode.IdealWidth(104);
            int simpleRight = _btnRestore.Visible ? _btnRestore.Left - Theme.S(8) : _header.ClientSize.Width - Theme.S(18);
            _btnSimpleMode.SetBounds(simpleRight - _btnSimpleMode.Width, (_header.ClientSize.Height - _btnSimpleMode.Height) / 2, _btnSimpleMode.Width, _btnSimpleMode.Height);
            int titleX = _btnBack.Visible ? _btnBack.Right + Theme.S(12) : Theme.S(18);
            int titleRight = _btnSimpleMode.Visible ? _btnSimpleMode.Left - Theme.S(12) : (_btnRestore.Visible ? _btnRestore.Left - Theme.S(12) : _header.ClientSize.Width - Theme.S(18));
            int hdrW = Math.Max(Theme.S(100), titleRight - titleX);
            _headerTitle.SetBounds(titleX, 0, hdrW, _header.ClientSize.Height - 1);
            LayoutActivePage();
        }

        internal void RelayoutActivePage() { LayoutActivePage(); }

        void LayoutActivePage()
        {
            if (_activePage == "home")
            {
                _homePanel.LayoutChildren();
                return;
            }
            Panel page;
            if (_tabPages.TryGetValue(_activePage, out page))
            {
                if (_multiplayerPage != null && page == _multiplayerPage)
                {
                    int pad = Math.Min(Theme.S(20), Math.Max(Theme.S(10), _multiplayerPage.ClientSize.Width / 24));
                    int hdrH = Theme.S(48);
                    _multiplayerHeader.SetBounds(0, 0, _multiplayerPage.ClientSize.Width, hdrH);
                    if (_multiplayerSeg != null)
                    {
                        int segW = Math.Min(Math.Max(Theme.S(180), _multiplayerPage.ClientSize.Width - pad * 2), _multiplayerSeg.IdealWidth());
                        _multiplayerSeg.SetBounds(pad, Theme.S(10), segW, Theme.S(32));
                    }
                    int bodyH = Math.Max(Theme.S(100), _multiplayerPage.ClientSize.Height - hdrH);
                    if (_browserPage != null)
                        _browserPage.SetBounds(0, hdrH, _multiplayerPage.ClientSize.Width, bodyH);
                    if (_hostingPage != null)
                        _hostingPage.SetBounds(0, hdrH, _multiplayerPage.ClientSize.Width, bodyH);
                    if (_multiplayerSubView == "host" && _hostingPage != null)
                        LayoutPage(_hostingPage, _activePage);
                    else if (_browserPage != null)
                        LayoutBrowserPage();
                }
                else if (_browserPage != null && page == _browserPage)
                    LayoutBrowserPage();
                else
                    LayoutPage(page, _activePage);
            }
        }

        Panel BuildRoomBrowserPage(TabSpec tab)
        {
            var page = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Window, Visible = false };
            _browserTitleLbl = new InkLabel { Text = Ui("ui.browser.title"), Font = Theme.Title, Ink = Ink.Primary, AutoSize = false };
            _btnBrowserRefresh = new FluentButton { Text = Ui("ui.browser.refresh"), AccessibleName = Ui("ui.browser.refresh") };
            _btnBrowserRefresh.Click += (s, e) => ManualBrowserRefresh();
            _btnBrowserHost = new FluentButton { Text = Ui("ui.browser.host"), AccessibleName = Ui("ui.browser.host") };
            _btnBrowserHost.Click += (s, e) => OnBrowserHostClicked();
            _btnBrowserJoin = new FluentButton { Text = Ui("ui.browser.join"), AccessibleName = Ui("ui.browser.join"), Enabled = false };
            _btnBrowserJoin.Click += (s, e) => OnBrowserJoinClicked();

            _browserDirectBox = new FluentTextBox
            {
                Font = Theme.Body,
                PlaceholderText = Ui("ui.browser.direct_placeholder"),
                AccessibleName = Ui("ui.browser.direct_placeholder"),
            };
            _browserDirectBox.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    OnBrowserDirectJoinClicked();
                }
            };
            _btnBrowserDirectJoin = new FluentButton { Text = Ui("ui.browser.direct_join"), AccessibleName = Ui("ui.browser.direct_join") };
            _btnBrowserDirectJoin.Click += (s, e) => OnBrowserDirectJoinClicked();

            _btnBrowserFilterAll = new FluentButton { Text = Ui("ui.browser.filter_all"), AccessibleName = Ui("ui.browser.filter_all") };
            _btnBrowserFilterAll.Click += (s, e) => SetBrowserFilter("all");
            _btnBrowserFilterOnline = new FluentButton { Text = Ui("ui.browser.filter_online"), AccessibleName = Ui("ui.browser.filter_online") };
            _btnBrowserFilterOnline.Click += (s, e) => SetBrowserFilter("online");
            _btnBrowserFilterLocal = new FluentButton { Text = Ui("ui.browser.filter_local"), AccessibleName = Ui("ui.browser.filter_local") };
            _btnBrowserFilterLocal.Click += (s, e) => SetBrowserFilter("local");
            UpdateBrowserFilterButtons();

            _btnBrowserAdvanced = new FluentButton { Text = Ui("ui.browser.advanced"), AccessibleName = Ui("ui.browser.advanced") };
            _btnBrowserAdvanced.Click += (s, e) =>
            {
                _browserAdvancedExpanded = !_browserAdvancedExpanded;
                UpdateBrowserAdvancedToggle();
                LayoutBrowserPage();
            };
            UpdateBrowserAdvancedToggle();

            _browserServerCard = new Panel { BackColor = Theme.Window, Visible = _browserAdvancedExpanded };
            _browserServerCard.Paint += (s, e) =>
            {
                Theme.DrawSurface(e.Graphics, _browserServerCard.ClientRectangle, Theme.OverlayRadius, Theme.Card, Theme.CardStroke);
            };
            _browserServerCard.Resize += (s, e) => _browserServerCard.Invalidate();
            _browserServerLbl = new InkLabel { Text = Ui("ui.browser.server_label"), Font = Theme.BodyStrong, Ink = Ink.Primary, AutoSize = false };
            _browserServerBox = new FluentTextBox
            {
                Font = Theme.Body,
                PlaceholderText = Ui("ui.browser.server_placeholder"),
                AccessibleName = Ui("ui.browser.server_label"),
                Text = _session.GetPsyNetServerOverride(),
            };
            _browserServerBox.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    ApplyBrowserServerOverride();
                }
            };
            _btnBrowserServerPing = new FluentButton { Text = Ui("ui.browser.ping_server"), AccessibleName = Ui("ui.browser.ping_server") };
            _btnBrowserServerPing.Click += (s, e) => PingBrowserServer();
            _btnBrowserServerApply = new FluentButton { Text = Ui("ui.browser.server_apply"), AccessibleName = Ui("ui.browser.server_apply"), Accent = true };
            _btnBrowserServerApply.Click += (s, e) => ApplyBrowserServerOverride();
            _btnBrowserServerReset = new FluentButton { Text = Ui("ui.browser.server_reset"), AccessibleName = Ui("ui.browser.server_reset") };
            _btnBrowserServerReset.Click += (s, e) => ResetBrowserServerOverride();
            _browserServerCard.Controls.Add(_browserServerLbl);
            _browserServerCard.Controls.Add(_browserServerBox);
            _browserServerCard.Controls.Add(_btnBrowserServerPing);
            _browserServerCard.Controls.Add(_btnBrowserServerApply);
            _browserServerCard.Controls.Add(_btnBrowserServerReset);

            _browserStatusLbl = new InkLabel { Text = Ui("ui.browser.empty"), Font = Theme.Caption, Ink = Ink.Secondary, AutoSize = false };
            _browserListHost = new Panel { BackColor = Theme.Window };
            _browserListHost.Paint += (s, e) =>
            {
                Theme.DrawSurface(e.Graphics, _browserListHost.ClientRectangle, Theme.OverlayRadius, Theme.Card, Theme.CardStroke);
            };
            _browserListHost.Resize += (s, e) => _browserListHost.Invalidate();

            _browserList = new ListBox
            {
                BackColor = Theme.Card,
                ForeColor = Theme.Text,
                BorderStyle = BorderStyle.None,
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = Theme.S(60),
                Font = Theme.Body,
                IntegralHeight = false,
            };
            _browserList.DrawItem += OnBrowserListDrawItem;
            _browserList.SelectedIndexChanged += (s, e) => { UpdateBrowserJoinButton(); _browserList.Invalidate(); };
            _browserList.DoubleClick += (s, e) => OnBrowserJoinClicked();
            _browserList.MouseMove += (s, e) =>
            {
                int idx = _browserList.IndexFromPoint(e.Location);
                if (idx != _browserHoverIndex)
                {
                    int prev = _browserHoverIndex;
                    _browserHoverIndex = idx;
                    if (prev >= 0 && prev < _browserList.Items.Count) _browserList.Invalidate(_browserList.GetItemRectangle(prev));
                    if (idx >= 0 && idx < _browserList.Items.Count) _browserList.Invalidate(_browserList.GetItemRectangle(idx));
                }
            };
            _browserList.MouseLeave += (s, e) =>
            {
                if (_browserHoverIndex >= 0)
                {
                    int prev = _browserHoverIndex;
                    _browserHoverIndex = -1;
                    if (prev < _browserList.Items.Count) _browserList.Invalidate(_browserList.GetItemRectangle(prev));
                }
            };
            _browserListHost.Controls.Add(_browserList);

            page.Controls.Add(_browserTitleLbl);
            page.Controls.Add(_btnBrowserRefresh);
            page.Controls.Add(_btnBrowserHost);
            page.Controls.Add(_btnBrowserJoin);
            page.Controls.Add(_browserDirectBox);
            page.Controls.Add(_btnBrowserDirectJoin);
            page.Controls.Add(_btnBrowserFilterAll);
            page.Controls.Add(_btnBrowserFilterOnline);
            page.Controls.Add(_btnBrowserFilterLocal);
            page.Controls.Add(_btnBrowserAdvanced);
            page.Controls.Add(_browserServerCard);
            page.Controls.Add(_browserStatusLbl);
            page.Controls.Add(_browserListHost);

            if (IsDemoOrSnapshot())
            {
                object mpObj, pvObj;
                var mp = _manifest.Capabilities != null && _manifest.Capabilities.TryGetValue("multiplayer", out mpObj) ? mpObj as IDictionary<string, object> : null;
                int pv = (mp != null && mp.TryGetValue("protocolVersion", out pvObj) && MiniJson.IsNumber(pvObj))
                    ? Math.Max(1, Convert.ToInt32(pvObj, CultureInfo.InvariantCulture)) : 1;
                RenderBrowserLobbies(HostingIO.SampleBrowserLobbies(pv), "");
            }

            return page;
        }

        void UpdateBrowserFilterButtons()
        {
            if (_btnBrowserFilterAll != null) _btnBrowserFilterAll.Accent = _browserFilterMode == "all";
            if (_btnBrowserFilterOnline != null) _btnBrowserFilterOnline.Accent = _browserFilterMode == "online";
            if (_btnBrowserFilterLocal != null) _btnBrowserFilterLocal.Accent = _browserFilterMode == "local";
        }

        void UpdateBrowserAdvancedToggle()
        {
            if (_btnBrowserAdvanced != null) _btnBrowserAdvanced.Accent = _browserAdvancedExpanded;
            if (_browserServerCard != null) _browserServerCard.Visible = _browserAdvancedExpanded;
        }

        void SetBrowserFilter(string mode)
        {
            string norm = string.Equals(mode, "online", StringComparison.OrdinalIgnoreCase)
                ? "online"
                : (string.Equals(mode, "local", StringComparison.OrdinalIgnoreCase) ? "local" : "all");
            if (_browserFilterMode == norm) return;
            _browserFilterMode = norm;
            UpdateBrowserFilterButtons();
            RenderBrowserLobbies(_browserAllLobbies, _browserLastStatus);
        }

        void ApplyBrowserServerOverride()
        {
            if (_browserServerBox == null) return;
            string raw = (_browserServerBox.Text ?? "").Trim();
            bool ok = _session.SetPsyNetServerOverride(raw, true);
            if (!ok)
            {
                if (_browserStatusLbl != null)
                {
                    _browserStatusLbl.Text = Ui("ui.browser.server_invalid");
                    _browserStatusLbl.Visible = true;
                }
                LayoutBrowserPage();
                return;
            }
            _browserServerBox.Text = _session.GetPsyNetServerOverride();
            _browserLastStatus = "";
            ManualBrowserRefresh();
        }

        void ResetBrowserServerOverride()
        {
            _session.SetPsyNetServerOverride("", true);
            if (_browserServerBox != null) _browserServerBox.Text = "";
            _browserLastStatus = "";
            ManualBrowserRefresh();
        }

        void OnBrowserListDrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _browserLobbies.Count) return;
            var l = _browserLobbies[e.Index];
            bool selected = (e.State & DrawItemState.Selected) != 0;
            bool hovered = e.Index == _browserHoverIndex;

            using (var bgBr = new SolidBrush(Theme.Card))
                e.Graphics.FillRectangle(bgBr, e.Bounds);

            var oldSmooth = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

            var innerRect = new RectangleF(
                e.Bounds.X + Theme.S(6),
                e.Bounds.Y + Theme.S(3),
                Math.Max(20f, e.Bounds.Width - Theme.S(12)),
                Math.Max(16f, e.Bounds.Height - Theme.S(6)));
            if (selected)
            {
                Theme.DrawSurface(e.Graphics, innerRect, Theme.ControlRadius, Theme.Selection, Theme.CardStroke);
                using (var accBr = new SolidBrush(Theme.Accent))
                    e.Graphics.FillRectangle(accBr, innerRect.X + Theme.S(2), innerRect.Y + Theme.S(10), Theme.S(3), Math.Max(8f, innerRect.Height - Theme.S(20)));
            }
            else if (hovered)
            {
                Theme.DrawSurface(e.Graphics, innerRect, Theme.ControlRadius, Theme.ControlHover, null);
            }

            string title = !string.IsNullOrEmpty(l.HostName) ? l.HostName : (!string.IsNullOrEmpty(l.ServerName) ? l.ServerName : l.Code);
            string badgeText = l.IsLan ? Ui("ui.browser.badge_local") : Ui("ui.browser.badge_online");
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(l.Mode)) parts.Add(l.Mode);
            if (!string.IsNullOrEmpty(l.Level)) parts.Add(l.Level);
            parts.Add(l.Players.ToString(CultureInfo.InvariantCulture) + "/" + l.MaxPlayers.ToString(CultureInfo.InvariantCulture));
            if (l.HasPassword) parts.Add(Ui("ui.hosting.password"));
            if (!l.IsCompatible) parts.Add(Ui("ui.browser.incompatible"));
            else if (l.MaxPlayers > 0 && l.Players >= l.MaxPlayers) parts.Add(Ui("ui.browser.full"));
            string meta = string.Join(" - ", parts.ToArray());
            string ping = (l.PingMs.HasValue && l.PingMs.Value >= 0) ? (l.PingMs.Value.ToString(CultureInfo.InvariantCulture) + " ms") : "";

            int padX = Theme.S(18);
            int pingW = string.IsNullOrEmpty(ping) ? 0 : Theme.S(66);
            int availW = Math.Max(Theme.S(80), e.Bounds.Width - padX * 2 - pingW);
            Size badgeSz = TextRenderer.MeasureText(e.Graphics, badgeText, Theme.Caption, new Size(Theme.S(120), Theme.S(20)), TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            int badgeW = Math.Min(Math.Max(Theme.S(42), badgeSz.Width + Theme.S(14)), availW / 2);
            int badgeH = Theme.S(19);
            int titleAvailW = Math.Max(Theme.S(40), availW - badgeW - Theme.S(8));
            Size titleMeasured = TextRenderer.MeasureText(e.Graphics, title, Theme.BodyStrong, new Size(titleAvailW, Theme.S(22)), TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            int titleDrawW = Math.Min(titleAvailW, titleMeasured.Width + Theme.S(4));

            var titleRect = new Rectangle(e.Bounds.X + padX, e.Bounds.Y + Theme.S(9), titleDrawW, Theme.S(22));
            TextRenderer.DrawText(e.Graphics, title, Theme.BodyStrong, titleRect, Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            var badgeRect = new RectangleF(titleRect.Right + Theme.S(6), e.Bounds.Y + Theme.S(11), badgeW, badgeH);
            Color badgeBase = l.IsLan ? Theme.Good : Theme.Accent;
            Color badgeFill = Theme.Blend(badgeBase, Theme.Card, 0.16);
            Color badgeStroke = Theme.Blend(badgeBase, Theme.Card, 0.36);
            Color badgeFg = l.IsLan ? Theme.Good : Theme.AccentText;
            Theme.DrawSurface(e.Graphics, badgeRect, badgeH / 2f, badgeFill, badgeStroke);
            TextRenderer.DrawText(e.Graphics, badgeText, Theme.Caption, Rectangle.Round(badgeRect), badgeFg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

            var metaRect = new Rectangle(e.Bounds.X + padX, e.Bounds.Y + Theme.S(33), availW, Theme.S(18));
            TextRenderer.DrawText(e.Graphics, meta, Theme.Caption, metaRect, Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (pingW > 0)
            {
                var pingRect = new Rectangle(e.Bounds.Right - padX - pingW, e.Bounds.Y, pingW, e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, ping, Theme.Caption, pingRect, Theme.TextSecondary, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            }

            e.Graphics.SmoothingMode = oldSmooth;
            if (e.Index + 1 < _browserLobbies.Count && !selected && !hovered)
            {
                using (var pen = new Pen(Theme.CardStroke, 1f))
                    e.Graphics.DrawLine(pen, e.Bounds.X + padX, e.Bounds.Bottom - 1, e.Bounds.Right - padX, e.Bounds.Bottom - 1);
            }
        }

        void SetBrowserStatus(string text)
        {
            _browserLastStatus = text ?? "";
            if (_browserStatusLbl != null)
            {
                _browserStatusLbl.Text = _browserLastStatus;
                _browserStatusLbl.Visible = !string.IsNullOrEmpty(_browserLastStatus);
            }
            if (_browserPage != null && _browserPage.Visible) LayoutBrowserPage();
        }

        void PingBrowserServer()
        {
            if (IsDemoOrSnapshot() || _browserPingInFlight) return;
            object mpObj, enObj, gidObj;
            var mp = _manifest.Capabilities != null && _manifest.Capabilities.TryGetValue("multiplayer", out mpObj) ? mpObj as IDictionary<string, object> : null;
            if (mp == null || !mp.TryGetValue("enabled", out enObj) || !(enObj is bool) || !(bool)enObj) return;
            string gameId = (mp.TryGetValue("psynetGameId", out gidObj) && gidObj is string) ? ((string)gidObj).Trim() : "";
            if (string.IsNullOrEmpty(gameId))
            {
                SetBrowserStatus(Ui("ui.psynet.offline"));
                return;
            }
            string rawOverride = _browserServerBox != null ? (_browserServerBox.Text ?? "").Trim() : "";
            string targetHost = null;
            int targetPort = 0;
            if (!string.IsNullOrEmpty(rawOverride))
            {
                if (!PsyNetClient.TryParseHostPort(rawOverride, out targetHost, out targetPort, PsyNetClient.DefaultPort))
                {
                    SetBrowserStatus(Ui("ui.browser.server_invalid"));
                    return;
                }
            }
            else
            {
                var ep = PsyNetClient.DiscoverServer(_manifest.Capabilities, _session.DataDir, null, null, _session.GetPsyNetServerOverride());
                if (ep != null) { targetHost = ep.Host; targetPort = ep.Port; }
            }
            if (string.IsNullOrEmpty(targetHost) || targetPort <= 0)
            {
                SetBrowserStatus(Ui("ui.psynet.offline"));
                return;
            }
            _browserPingInFlight = true;
            SetBrowserStatus(Ui("ui.browser.loading"));
            var t = new System.Threading.Thread(() =>
            {
                var res = PsyNetClient.PingServer(targetHost, targetPort, gameId, 1.5);
                try
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke((Action)(() =>
                        {
                            _browserPingInFlight = false;
                            if (res.Ok)
                            {
                                string msg = ManifestLoader.UiText(
                                    _manifest.UiStrings,
                                    "ui.psynet.server_online",
                                    new KeyValuePair<string, string>("latency_ms", res.LatencyMs.ToString(CultureInfo.InvariantCulture)),
                                    new KeyValuePair<string, string>("public_rooms", res.PublicRooms.ToString(CultureInfo.InvariantCulture)));
                                if (!string.IsNullOrEmpty(res.ServerName))
                                    msg = msg + " - " + res.ServerName;
                                SetBrowserStatus(msg);
                            }
                            else
                            {
                                string key = !string.IsNullOrEmpty(res.ErrorStringKey) ? res.ErrorStringKey : PsyNetClient.ErrorKeyForCode(res.ErrorCode ?? "offline");
                                SetBrowserStatus(Ui(key));
                            }
                        }));
                    }
                    else _browserPingInFlight = false;
                }
                catch (Exception) { _browserPingInFlight = false; }
            });
            t.IsBackground = true;
            t.Start();
        }

        string ProbeStatusMessage(string statusCode, string target)
        {
            if (statusCode == "not_found") return Ui("ui.psynet.room_not_found");
            if (statusCode == "wrong_game") return Ui("ui.psynet.wrong_game");
            if (statusCode == "incompatible") return Ui("ui.browser.probe_incompatible");
            if (statusCode == "full") return Ui("ui.browser.probe_full");
            if (statusCode == "mods_disallowed") return Ui("ui.browser.probe_mods_disallowed");
            if (statusCode == "refused") return Ui("ui.browser.probe_refused");
            if (statusCode == "rate_limit") return Ui("ui.psynet.rate_limit");
            if (statusCode == "unsupported_game") return Ui("ui.psynet.unsupported_game");
            return ManifestLoader.UiText(_manifest.UiStrings, "ui.browser.probe_unreachable", new KeyValuePair<string, string>("target", target ?? ""));
        }

        bool PromptJoinPassword(out string password)
        {
            password = "";
            using (var dlg = new Form
            {
                Text = Ui("ui.browser.join"),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(Theme.S(340), Theme.S(130)),
                MaximizeBox = false,
                MinimizeBox = false,
                BackColor = Theme.Window,
                ForeColor = Theme.Text,
            })
            {
                var lbl = new InkLabel { Text = Ui("ui.browser.password_prompt"), Font = Theme.Body, Ink = Ink.Primary, Location = new Point(Theme.S(16), Theme.S(14)), Size = new Size(Theme.S(308), Theme.S(22)) };
                var box = new FluentTextBox { Font = Theme.Body, UseSystemPasswordChar = true, Location = new Point(Theme.S(16), Theme.S(44)), Size = new Size(Theme.S(308), Theme.S(28)) };
                var cancel = new FluentButton { Text = Ui("ui.launch.warnings.cancel"), Location = new Point(Theme.S(136), Theme.S(84)), Size = new Size(Theme.S(90), Theme.S(30)) };
                cancel.Click += (s, e) => { dlg.DialogResult = DialogResult.Cancel; dlg.Close(); };
                var ok = new FluentButton { Text = Ui("ui.browser.join"), Accent = true, Location = new Point(Theme.S(234), Theme.S(84)), Size = new Size(Theme.S(90), Theme.S(30)) };
                ok.Click += (s, e) => { dlg.DialogResult = DialogResult.OK; dlg.Close(); };
                dlg.Controls.Add(lbl);
                dlg.Controls.Add(box);
                dlg.Controls.Add(cancel);
                dlg.Controls.Add(ok);
                dlg.Shown += (s, e) => box.Focus();
                if (dlg.ShowDialog(this) != DialogResult.OK) return false;
                password = box.Text;
                return true;
            }
        }

        void OnBrowserDirectJoinClicked()
        {
            if (_browserDirectBox == null) return;
            string raw = (_browserDirectBox.Text ?? "").Trim();
            if (raw.Length == 0) return;
            object uObj;
            string scheme = (_manifest.Product != null && _manifest.Product.TryGetValue("uriScheme", out uObj)) ? (uObj as string ?? string.Empty).Trim() : string.Empty;
            string[] allowedSchemes = string.IsNullOrEmpty(scheme) ? null : new[] { scheme };
            string code;
            string host;
            int port;
            string server;
            Dictionary<string, object> invite;
            var parsed = PsyNetClient.ParseInvite(raw, PsyNetClient.DefaultPort, allowedSchemes);
            if (parsed != null)
            {
                invite = JoinIpc.BuildJoinLaunchInvite(parsed);
                invite["source"] = "direct_join";
                code = parsed.Code ?? "";
                host = parsed.Host ?? "";
                port = parsed.Port;
                server = host + ":" + port.ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                code = "";
                host = "";
                port = 0;
                server = "";
                if (raw.IndexOf(':') >= 0 && raw.IndexOf("://", StringComparison.Ordinal) < 0 && raw.IndexOf('@') < 0)
                {
                    int colonIdx = raw.LastIndexOf(':');
                    int pNum;
                    if (colonIdx >= 0 && int.TryParse(raw.Substring(colonIdx + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out pNum) && pNum >= 1 && pNum <= 65535)
                    {
                        host = raw.Substring(0, colonIdx).Trim();
                        port = pNum;
                        server = raw;
                    }
                    else
                    {
                        code = raw;
                    }
                }
                else
                {
                    code = raw;
                    var ep = PsyNetClient.DiscoverServer(_manifest.Capabilities, _session.DataDir, null, null, _session.GetPsyNetServerOverride());
                    if (ep != null)
                    {
                        host = ep.Host;
                        port = ep.Port;
                        server = ep.Host + ":" + ep.Port.ToString(CultureInfo.InvariantCulture);
                    }
                }
                invite = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "code", code },
                    { "host", host },
                    { "port", (long)port },
                    { "server", server },
                    { "source", "direct_join" },
                };
            }

            Action<string> doLaunch = pw =>
            {
                if (code.Length > 0) _session.SetHostingRoomCode(code);
                if (!string.IsNullOrEmpty(pw)) _session.SetHostingPassword(pw);
                StartGame("multiplayer_join", invite);
            };

            object mpObj, ppObj;
            var mp = _manifest.Capabilities != null && _manifest.Capabilities.TryGetValue("multiplayer", out mpObj) ? mpObj as IDictionary<string, object> : null;
            bool preProbe = mp != null && mp.TryGetValue("preJoinProbe", out ppObj) && ppObj is bool && (bool)ppObj;
            if (IsDemoOrSnapshot() || !preProbe)
            {
                doLaunch("");
                return;
            }
            if (_directJoinProbeInFlight) return;
            _directJoinProbeInFlight = true;
            SetBrowserStatus(Ui("ui.browser.probing"));

            object gidObj, pvObj, hpObj;
            string gameId = (mp.TryGetValue("psynetGameId", out gidObj) && gidObj is string) ? ((string)gidObj).Trim() : "";
            long pv = (mp.TryGetValue("protocolVersion", out pvObj) && MiniJson.IsNumber(pvObj)) ? Math.Max(1L, Convert.ToInt64(pvObj, CultureInfo.InvariantCulture)) : 1L;
            var hostProbe = (mp.TryGetValue("hostProbe", out hpObj)) ? hpObj as IDictionary<string, object> : null;
            bool hasProbeHook = false;
            object hooksObj;
            if (_runner != null && _manifest.Adapter != null && _manifest.Adapter.TryGetValue("hooks", out hooksObj) && hooksObj is IList<object>)
            {
                foreach (object h in (IList<object>)hooksObj)
                {
                    if (h is string && (string)h == "probe_host") { hasProbeHook = true; break; }
                }
            }
            var runner = _runner;
            string gameDir = EffectiveGameDir();
            string dataDir = _session.DataDir;
            var settingsSnap = _session.AllSettingsSnapshot(false);
            var ctrlCtx = _session.BuildControllerContext();
            string targetLabel = !string.IsNullOrEmpty(server) ? server : (!string.IsNullOrEmpty(code) ? code : raw);

            var t = new System.Threading.Thread(() =>
            {
                string errMsg = "";
                bool needPw = false;
                if (hasProbeHook && runner != null)
                {
                    try
                    {
                        var payload = new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            { "host", host },
                            { "port", (long)port },
                            { "code", code },
                            { "server", server },
                            { "gameId", gameId },
                            { "protocolVersion", pv },
                            { "controller", ctrlCtx },
                        };
                        var ares = runner.Invoke("probe_host", gameDir, dataDir, settingsSnap, payload, null, null);
                        if (ares.Ok && ares.Result != null)
                        {
                            object scObj, hpBoolObj;
                            string sc = ares.Result.TryGetValue("statusCode", out scObj) && scObj is string ? (string)scObj : "unreachable";
                            if (sc == "ok")
                                needPw = ares.Result.TryGetValue("hasPassword", out hpBoolObj) && hpBoolObj is bool && (bool)hpBoolObj;
                            else
                                errMsg = ProbeStatusMessage(sc, targetLabel);
                        }
                        else
                        {
                            errMsg = ProbeStatusMessage("unreachable", targetLabel);
                        }
                    }
                    catch (Exception)
                    {
                        errMsg = ProbeStatusMessage("unreachable", targetLabel);
                    }
                }
                else if (!string.IsNullOrEmpty(code) && !string.IsNullOrEmpty(host) && port > 0 && !string.IsNullOrEmpty(gameId))
                {
                    var lres = PsyNetClient.LookupRoom(host, port, gameId, code, 1.5, pv);
                    if (!lres.Ok)
                    {
                        if (lres.ErrorCode == "wrong_game" || lres.ErrorCode == "not_found" || lres.ErrorCode == "unsupported_game" || lres.ErrorCode == "rate_limit")
                        {
                            string ek = !string.IsNullOrEmpty(lres.ErrorStringKey) ? lres.ErrorStringKey : PsyNetClient.ErrorKeyForCode(lres.ErrorCode);
                            errMsg = Ui(ek);
                        }
                        else
                        {
                            errMsg = ProbeStatusMessage("unreachable", targetLabel);
                        }
                    }
                    else if (lres.Lobby != null)
                    {
                        if (!lres.Lobby.IsCompatible) errMsg = Ui("ui.browser.probe_incompatible");
                        else if (lres.Lobby.MaxPlayers > 0 && lres.Lobby.Players >= lres.Lobby.MaxPlayers) errMsg = Ui("ui.browser.probe_full");
                        else needPw = lres.Lobby.HasPassword;
                    }
                }
                else if (hostProbe != null && !string.IsNullOrEmpty(host) && port > 0)
                {
                    object reqObj, prefObj, tmObj;
                    string reqHex = hostProbe.TryGetValue("requestHex", out reqObj) && reqObj is string ? (string)reqObj : "";
                    string prefHex = hostProbe.TryGetValue("responsePrefixHex", out prefObj) && prefObj is string ? (string)prefObj : "";
                    int timeoutMs = hostProbe.TryGetValue("timeoutMs", out tmObj) && MiniJson.IsNumber(tmObj) ? Convert.ToInt32(tmObj, CultureInfo.InvariantCulture) : 1500;
                    var pres = PsyNetClient.ProbeUdpHost(host, port, reqHex, prefHex, timeoutMs);
                    if (pres.StatusCode != "ok")
                        errMsg = ProbeStatusMessage(pres.StatusCode, host + ":" + port.ToString(CultureInfo.InvariantCulture));
                }

                try
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke((Action)(() =>
                        {
                            _directJoinProbeInFlight = false;
                            if (!string.IsNullOrEmpty(errMsg))
                            {
                                SetBrowserStatus(errMsg);
                                return;
                            }
                            SetBrowserStatus("");
                            string pw = "";
                            if (needPw && !PromptJoinPassword(out pw)) return;
                            doLaunch(pw);
                        }));
                    }
                    else _directJoinProbeInFlight = false;
                }
                catch (Exception) { _directJoinProbeInFlight = false; }
            });
            t.IsBackground = true;
            t.Start();
        }

        static bool IsDemoOrSnapshot()
        {
            foreach (var a in Environment.GetCommandLineArgs())
                if (a == "--demo" || a == "--snapshot") return true;
            return false;
        }

        static bool IsSnapshotOrDump()
        {
            foreach (var a in Environment.GetCommandLineArgs())
                if (a == "--snapshot" || a == "--dump-ui-tree") return true;
            return false;
        }

        void LayoutBrowserPage()
        {
            if (_browserPage == null) return;
            int pad = Math.Min(Theme.S(20), Math.Max(Theme.S(10), _browserPage.ClientSize.Width / 24));
            int contentW = Math.Max(Theme.S(120), _browserPage.ClientSize.Width - pad * 2);
            int y = Theme.S(16);

            int jw = _btnBrowserJoin.IdealWidth(90);
            int hw = _btnBrowserHost.IdealWidth(110);
            int rw = _btnBrowserRefresh.IdealWidth(90);
            int bh = _btnBrowserJoin.Height;
            _btnBrowserJoin.SetBounds(pad + contentW - jw, y, jw, bh);
            _btnBrowserHost.SetBounds(_btnBrowserJoin.Left - Theme.S(8) - hw, y, hw, bh);
            _btnBrowserRefresh.SetBounds(_btnBrowserHost.Left - Theme.S(8) - rw, y, rw, bh);
            int titleW = Math.Max(Theme.S(80), _btnBrowserRefresh.Left - pad - Theme.S(12));
            _browserTitleLbl.SetBounds(pad, y, titleW, bh);
            y += bh + Theme.S(10);

            if (_browserDirectBox != null && _btnBrowserDirectJoin != null)
            {
                int dw = _btnBrowserDirectJoin.IdealWidth(110);
                int dh = Math.Max(Theme.S(28), _btnBrowserDirectJoin.Height);
                _btnBrowserDirectJoin.SetBounds(pad + contentW - dw, y, dw, dh);
                int boxW = Math.Max(Theme.S(80), _btnBrowserDirectJoin.Left - pad - Theme.S(8));
                _browserDirectBox.SetBounds(pad, y + (dh - Theme.S(28)) / 2, boxW, Theme.S(28));
                y += dh + Theme.S(10);
            }

            if (_btnBrowserFilterAll != null && _btnBrowserFilterOnline != null && _btnBrowserFilterLocal != null && _btnBrowserAdvanced != null)
            {
                int fh = Math.Max(Theme.S(28), _btnBrowserFilterAll.Height);
                int gap = Theme.S(6);
                int advGap = Theme.S(8);
                int fAllW = _btnBrowserFilterAll.IdealWidth(52);
                int fOnW = _btnBrowserFilterOnline.IdealWidth(68);
                int fLocW = _btnBrowserFilterLocal.IdealWidth(86);
                int advW = Math.Min(contentW, _btnBrowserAdvanced.IdealWidth(84));
                _btnBrowserFilterAll.SetBounds(pad, y, fAllW, fh);
                _btnBrowserFilterOnline.SetBounds(_btnBrowserFilterAll.Right + gap, y, fOnW, fh);
                _btnBrowserFilterLocal.SetBounds(_btnBrowserFilterOnline.Right + gap, y, fLocW, fh);
                if (_btnBrowserFilterLocal.Right + advGap + advW <= pad + contentW)
                {
                    _btnBrowserAdvanced.SetBounds(pad + contentW - advW, y, advW, fh);
                    y += fh + Theme.S(10);
                }
                else
                {
                    _btnBrowserAdvanced.SetBounds(pad, y + fh + Theme.S(8), advW, fh);
                    y += fh * 2 + Theme.S(18);
                }
            }

            if (_browserServerCard != null && _browserAdvancedExpanded)
            {
                _browserServerCard.Visible = true;
                int cPad = Theme.S(12);
                int innerW = Math.Max(Theme.S(120), contentW - cPad * 2);
                int lblW = Math.Min(innerW, Math.Max(Theme.S(96), TextRenderer.MeasureText(_browserServerLbl.Text, _browserServerLbl.Font).Width + Theme.S(8)));
                int pingW = _btnBrowserServerPing != null ? _btnBrowserServerPing.IdealWidth(84) : 0;
                int applyW = _btnBrowserServerApply.IdealWidth(68);
                int resetW = _btnBrowserServerReset.IdealWidth(68);
                int ctrlH = Theme.S(28);
                int rowGap = Theme.S(8);
                int minBoxW = Theme.S(130);
                int btnsW = (pingW > 0 ? pingW + Theme.S(6) : 0) + applyW + Theme.S(6) + resetW;
                if (lblW + Theme.S(10) + minBoxW + Theme.S(8) + btnsW <= innerW)
                {
                    int cardH = cPad * 2 + ctrlH;
                    _browserServerCard.SetBounds(pad, y, contentW, cardH);
                    _browserServerLbl.SetBounds(cPad, cPad, lblW, ctrlH);
                    _btnBrowserServerReset.SetBounds(contentW - cPad - resetW, cPad, resetW, ctrlH);
                    _btnBrowserServerApply.SetBounds(_btnBrowserServerReset.Left - Theme.S(6) - applyW, cPad, applyW, ctrlH);
                    int leftBtnEdge = _btnBrowserServerApply.Left;
                    if (_btnBrowserServerPing != null)
                    {
                        _btnBrowserServerPing.SetBounds(_btnBrowserServerApply.Left - Theme.S(6) - pingW, cPad, pingW, ctrlH);
                        leftBtnEdge = _btnBrowserServerPing.Left;
                    }
                    int boxX = _browserServerLbl.Right + Theme.S(8);
                    int boxW = Math.Max(Theme.S(80), leftBtnEdge - boxX - Theme.S(8));
                    _browserServerBox.SetBounds(boxX, cPad, boxW, ctrlH);
                    y += cardH + Theme.S(10);
                }
                else
                {
                    int cardH = cPad * 2 + ctrlH * 2 + rowGap;
                    _browserServerCard.SetBounds(pad, y, contentW, cardH);
                    _browserServerLbl.SetBounds(cPad, cPad, innerW, ctrlH);
                    int ry = cPad + ctrlH + rowGap;
                    _btnBrowserServerReset.SetBounds(contentW - cPad - resetW, ry, resetW, ctrlH);
                    _btnBrowserServerApply.SetBounds(_btnBrowserServerReset.Left - Theme.S(6) - applyW, ry, applyW, ctrlH);
                    int leftBtnEdge = _btnBrowserServerApply.Left;
                    if (_btnBrowserServerPing != null)
                    {
                        _btnBrowserServerPing.SetBounds(_btnBrowserServerApply.Left - Theme.S(6) - pingW, ry, pingW, ctrlH);
                        leftBtnEdge = _btnBrowserServerPing.Left;
                    }
                    int boxW = Math.Max(Theme.S(80), leftBtnEdge - cPad - Theme.S(8));
                    _browserServerBox.SetBounds(cPad, ry, boxW, ctrlH);
                    y += cardH + Theme.S(10);
                }
            }
            else if (_browserServerCard != null)
            {
                _browserServerCard.Visible = false;
            }

            if (_browserStatusLbl.Visible)
            {
                _browserStatusLbl.SetBounds(pad, y, contentW, Theme.S(22));
                y += Theme.S(26);
            }

            int listH = Math.Max(Theme.S(120), _browserPage.ClientSize.Height - y - pad);
            int hostInset = Theme.S(4);
            _browserListHost.SetBounds(pad, y, contentW, listH);
            _browserList.SetBounds(hostInset, hostInset, Math.Max(Theme.S(40), contentW - hostInset * 2), Math.Max(Theme.S(40), listH - hostInset * 2));
        }

        static string LobbyKey(PsyNetLobby l)
        {
            return l.Code + "|" + l.HostIp + "|" + l.Port.ToString(CultureInfo.InvariantCulture);
        }

        void UpdateBrowserJoinButton()
        {
            if (_browserList == null || _btnBrowserJoin == null) return;
            int idx = _browserList.SelectedIndex;
            if (idx >= 0 && idx < _browserLobbies.Count)
            {
                var l = _browserLobbies[idx];
                _browserSelectedKey = LobbyKey(l);
                bool joinable = l.IsCompatible && (l.MaxPlayers <= 0 || l.Players < l.MaxPlayers);
                _btnBrowserJoin.Enabled = joinable && GameReady() && _launchState == "idle";
            }
            else
            {
                _browserSelectedKey = null;
                _btnBrowserJoin.Enabled = false;
            }
        }

        void RenderBrowserLobbies(List<PsyNetLobby> lobbies, string statusText)
        {
            _browserAllLobbies = lobbies != null ? new List<PsyNetLobby>(lobbies) : new List<PsyNetLobby>();
            _browserLastStatus = statusText ?? "";
            _browserLobbies = HostingIO.FilterBrowserLobbies(_browserAllLobbies, _browserFilterMode);
            if (_browserList == null) return;
            bool hadFocus = _browserList.Focused;
            string prevKey = _browserSelectedKey;

            _browserList.BeginUpdate();
            _browserList.Items.Clear();
            int selIdx = -1;
            for (int i = 0; i < _browserLobbies.Count; i++)
            {
                var l = _browserLobbies[i];
                string title = !string.IsNullOrEmpty(l.HostName) ? l.HostName : (!string.IsNullOrEmpty(l.ServerName) ? l.ServerName : l.Code);
                var parts = new List<string>();
                if (!string.IsNullOrEmpty(l.Mode)) parts.Add(l.Mode);
                if (!string.IsNullOrEmpty(l.Level)) parts.Add(l.Level);
                parts.Add(l.Players.ToString(CultureInfo.InvariantCulture) + "/" + l.MaxPlayers.ToString(CultureInfo.InvariantCulture));
                if (l.HasPassword) parts.Add(Ui("ui.hosting.password"));
                if (!l.IsCompatible) parts.Add(Ui("ui.browser.incompatible"));
                else if (l.MaxPlayers > 0 && l.Players >= l.MaxPlayers) parts.Add(Ui("ui.browser.full"));
                if (l.PingMs.HasValue && l.PingMs.Value >= 0) parts.Add(l.PingMs.Value.ToString(CultureInfo.InvariantCulture) + " ms");
                _browserList.Items.Add(title + "  (" + string.Join(" - ", parts.ToArray()) + ")");
                if (prevKey != null && LobbyKey(l) == prevKey) selIdx = i;
            }
            if (selIdx >= 0) _browserList.SelectedIndex = selIdx;
            _browserList.EndUpdate();

            if (hadFocus) _browserList.Focus();
            UpdateBrowserJoinButton();

            if (!string.IsNullOrEmpty(_browserLastStatus))
            {
                _browserStatusLbl.Text = _browserLastStatus;
                _browserStatusLbl.Visible = true;
            }
            else if (_browserLobbies.Count == 0)
            {
                string emptyKey = _browserFilterMode == "local"
                    ? "ui.browser.empty_local"
                    : (_browserFilterMode == "online" ? "ui.browser.empty_online" : "ui.browser.empty");
                _browserStatusLbl.Text = Ui(emptyKey);
                _browserStatusLbl.Visible = true;
            }
            else
            {
                _browserStatusLbl.Visible = false;
            }
            if (_browserPage != null && _browserPage.Visible) LayoutBrowserPage();
        }

        void ManualBrowserRefresh()
        {
            if (IsDemoOrSnapshot()) return;
            if (_browserStatusLbl != null)
            {
                _browserStatusLbl.Text = Ui("ui.browser.loading");
                _browserStatusLbl.Visible = true;
            }
            PollPsyNetOnce();
        }

        void OnBrowserHostClicked()
        {
            var activeTab = _manifest.TabById(_activePage);
            if (activeTab != null && activeTab.Kind == "multiplayer" && _multiplayerPage != null && _manifest.Hosting != null)
            {
                SetMultiplayerSubView("host");
                return;
            }
            foreach (var tab in _manifest.Tabs)
            {
                if (tab.Kind == "hosting")
                {
                    ShowPage(tab.Id);
                    return;
                }
            }
            StartGame("multiplayer_host");
        }

        void OnBrowserJoinClicked()
        {
            if (_browserList == null) return;
            int idx = _browserList.SelectedIndex;
            if (idx < 0 || idx >= _browserLobbies.Count) return;
            var lobby = _browserLobbies[idx];
            if (!lobby.IsCompatible || (lobby.MaxPlayers > 0 && lobby.Players >= lobby.MaxPlayers)) return;

            string pw = "";
            if (lobby.HasPassword && !PromptJoinPassword(out pw)) return;

            _session.SetHostingRoomCode(lobby.Code);
            if (!string.IsNullOrEmpty(pw)) _session.SetHostingPassword(pw);
            PsyNetEndpoint relayEp = lobby.IsLan ? null : _browserRelayEndpoint;
            string invHost = relayEp != null ? relayEp.Host : lobby.HostIp;
            int invPort = relayEp != null ? relayEp.Port : lobby.Port;
            var invite = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "code", lobby.Code },
                { "host", invHost },
                { "port", (long)invPort },
                { "server", invHost + ":" + invPort.ToString(CultureInfo.InvariantCulture) },
                { "source", "room_browser" },
            };
            StartGame("multiplayer_join", invite);
        }

        void LayoutPage(Panel page, string tabId)
        {
            List<KeyValuePair<Control, List<RowCard>>> sections;
            if (!_tabSections.TryGetValue(tabId, out sections)) return;
            int pad = Math.Min(Theme.S(20), Math.Max(Theme.S(10), page.ClientSize.Width / 24));
            int contentW = Math.Max(Theme.S(120), page.ClientSize.Width - pad * 2 - SystemInformation.VerticalScrollBarWidth);
            int y = Theme.S(16);
            int tabIdx = 0;
            foreach (var sec in sections)
            {
                string key = sec.Key.Tag as string;
                IDictionary<string, object> pred = null;
                if (key != null) _sectionPredicates.TryGetValue(key, out pred);
                bool anyVisible = false;
                foreach (var card in sec.Value) if (card.DesiredVisible) { anyVisible = true; break; }
                bool secVis = anyVisible && _session.IsVisible(pred);
                sec.Key.Visible = secVis;
                if (!secVis)
                {
                    foreach (var card in sec.Value) card.Visible = false;
                    continue;
                }

                var colHdr = sec.Key as CollapsibleSectionHeader;
                bool expanded = true;
                if (colHdr != null && colHdr.Collapsible)
                {
                    expanded = _forceExpandAllSections || (key == null || !_collapsedSections.Contains(key));
                    colHdr.Expanded = expanded;
                    colHdr.TabIndex = tabIdx++;
                    int hdrH = colHdr.IdealHeight(contentW);
                    colHdr.SetBounds(pad, y, contentW, hdrH);
                    y += hdrH + Theme.S(6);
                }
                else
                {
                    sec.Key.SetBounds(pad, y, contentW, Theme.S(24));
                    y += Theme.S(28);
                }
                foreach (var card in sec.Value)
                {
                    if (!card.DesiredVisible || !expanded)
                    {
                        card.Visible = false;
                        continue;
                    }
                    card.Visible = true;
                    card.FocusTarget.TabIndex = tabIdx++;
                    int h = card.LayoutAtWidth(contentW);
                    card.Location = new Point(pad, y);
                    y += h + Theme.S(6);
                }
                y += Theme.S(10);
            }
            if (page == _hostingPage && _btnStartHosting != null)
            {
                int bw = _btnStartHosting.IdealWidth(120);
                _btnStartHosting.SetBounds(pad + contentW - bw, y, bw, _btnStartHosting.Height);
                _btnStartHosting.TabIndex = tabIdx++;
                _btnStartHosting.Enabled = GameReady() && _launchState == "idle";
                int rx = _btnStartHosting.Left - Theme.S(8);
                if (_btnExportHosting != null)
                {
                    int ew = _btnExportHosting.IdealWidth(100);
                    _btnExportHosting.SetBounds(rx - ew, y, ew, _btnExportHosting.Height);
                    _btnExportHosting.TabIndex = tabIdx++;
                    rx = _btnExportHosting.Left - Theme.S(8);
                }
                if (_btnImportHosting != null)
                {
                    int iw = _btnImportHosting.IdealWidth(100);
                    _btnImportHosting.SetBounds(rx - iw, y, iw, _btnImportHosting.Height);
                    _btnImportHosting.TabIndex = tabIdx++;
                }
                y += _btnStartHosting.Height + Theme.S(10);
            }
            page.AutoScrollMinSize = new Size(0, y + Theme.S(16));
        }

        public void ShowPage(string pageId)
        {
            SuspendLayout();
            try
            {
                _activePage = pageId;
                bool isHome = pageId == "home";
                _homePanel.Visible = isHome;
                _sidebar.Visible = !isHome;
                _sideDivider.Visible = !isHome;
                _header.Visible = !isHome;
                _btnBack.Visible = !isHome;
                if (_btnSimpleMode != null) _btnSimpleMode.Visible = _session.SimpleModeSupported && !isHome;
                foreach (var kv in _tabPages) kv.Value.Visible = (kv.Key == pageId);
                foreach (var kv in _navItems) { kv.Value.Selected = (kv.Key == pageId); kv.Value.Invalidate(); }

                if (isHome)
                {
                    _headerTitle.Text = Ui("ui.nav.home");
                    _btnRestore.Visible = false;
                }
                else
                {
                    var tab = _manifest.TabById(pageId);
                    _headerTitle.Text = tab != null ? tab.Title : pageId;
                    _btnRestore.Visible = tab != null && tab.RestoreDefaults;
                }
                LayoutChrome();
                LayoutActivePage();
                UpdateControllerHints();
            }
            finally { ResumeLayout(true); }
            PerformLayout();
            if (pageId == "home") _homePanel.LayoutChildren();
        }

        public void ShowHostingPage()
        {
            foreach (var tab in _manifest.Tabs)
            {
                if (tab.Kind == "hosting")
                {
                    ShowPage(tab.Id);
                    return;
                }
            }
            foreach (var tab in _manifest.Tabs)
            {
                if (tab.Kind == "multiplayer")
                {
                    ShowPage(tab.Id);
                    SetMultiplayerSubView("host");
                    return;
                }
            }
            if (_tabPages.ContainsKey("hosting"))
                ShowPage("hosting");
        }

        void UpdateControllerHints()
        {
            if (_hintsBar == null || _hintsLabel == null) return;
            if (!_controllerConnected)
            {
                _hintsBar.Visible = false;
                return;
            }
            string key;
            string detKey;
            if (_controllerStyle == "nintendo")
            {
                bool east = _manifest.NintendoConfirmEast;
                key = _activePage == "home"
                    ? (east ? "ui.controller.hints_home_nintendo" : "ui.controller.hints_home_nintendo_south")
                    : (east ? "ui.controller.hints_pages_nintendo" : "ui.controller.hints_pages_nintendo_south");
                detKey = "ui.controller.detected_nintendo";
            }
            else if (_controllerStyle == "playstation")
            {
                key = _activePage == "home" ? "ui.controller.hints_home" : "ui.controller.hints_pages";
                detKey = "ui.controller.detected_playstation";
            }
            else
            {
                key = _activePage == "home" ? "ui.controller.hints_home" : "ui.controller.hints_pages";
                detKey = "ui.controller.detected_xbox";
            }
            string text = Ui(key);
            string det = Ui(detKey);
            _hintsLabel.Text = (!string.IsNullOrEmpty(det) && !string.IsNullOrEmpty(text)) ? (det + "   " + text) : text;
            _hintsBar.Visible = !string.IsNullOrEmpty(text);
        }

        public void SyncControllerAfterCapture()
        {
            _padNav.SyncHeldButtons(ControlsFactory.GamepadPoller.PollControllerState());
        }

        public List<string> InjectControllerState(ControllerState state, long? nowMs = null, bool? isFocused = null)
        {
            bool conn = state != null && state.Connected;
            string style = state != null ? (state.Style ?? "none") : "none";
            string devName = state != null ? (state.DeviceName ?? "") : "";
            bool detChanged = _session.SetDetectedController(conn, style, devName);
            if (conn != _controllerConnected || style != _controllerStyle)
            {
                _controllerConnected = conn;
                _controllerStyle = style;
                UpdateControllerHints();
            }
            if (detChanged)
            {
                foreach (var kv in _renderedControls)
                {
                    var card = kv.Value;
                    if (card != null && card.Binding != null &&
                        (card.Binding.Type == "controller_diagram" ||
                         (card.Binding.Type == "info_row" && card.Binding.Id == "controller_status")))
                    {
                        card.RefreshFromSession();
                    }
                }
            }
            long ts = nowMs.HasValue ? nowMs.Value : unchecked((uint)Environment.TickCount);
            Form activeForm = Form.ActiveForm ?? this;
            bool focused = isFocused.HasValue ? isFocused.Value : (activeForm != null && activeForm.ContainsFocus);
            var actions = _padNav.Poll(
                state ?? new ControllerState(),
                ts,
                focused,
                _launchState != "idle",
                ControlsFactory.GamepadPoller.IsCapturingRebind,
                _manifest.NintendoConfirmEast);
            foreach (var act in actions)
                HandleControllerAction(act);
            return actions;
        }

        static Control GetFocusedLeafControl(ContainerControl root)
        {
            Control c = root != null ? root.ActiveControl : null;
            while (c is ContainerControl)
            {
                var next = ((ContainerControl)c).ActiveControl;
                if (next == null || next == c) break;
                c = next;
            }
            return c;
        }

        public void HandleControllerAction(string action)
        {
            Form activeForm = Form.ActiveForm ?? this;
            Control leaf = GetFocusedLeafControl(activeForm);
            if (action == "move_up" || action == "move_down")
            {
                bool forward = action == "move_down";
                if (leaf is ListBox)
                {
                    var lb = (ListBox)leaf;
                    if (lb.Items.Count > 0)
                    {
                        int next = lb.SelectedIndex + (forward ? 1 : -1);
                        if (next < 0) next = 0;
                        if (next >= lb.Items.Count) next = lb.Items.Count - 1;
                        lb.SelectedIndex = next;
                        return;
                    }
                }
                activeForm.SelectNextControl(leaf ?? activeForm, forward, true, true, true);
                return;
            }
            if (action == "move_left" || action == "move_right")
            {
                int delta = action == "move_right" ? 1 : -1;
                if (leaf is TrackBar)
                {
                    var tb = (TrackBar)leaf;
                    int step = Math.Max(1, tb.SmallChange);
                    tb.Value = Math.Max(tb.Minimum, Math.Min(tb.Maximum, tb.Value + delta * step));
                    return;
                }
                if (leaf is NumericUpDown)
                {
                    var nud = (NumericUpDown)leaf;
                    decimal next = nud.Value + delta * nud.Increment;
                    nud.Value = Math.Max(nud.Minimum, Math.Min(nud.Maximum, next));
                    return;
                }
                if (leaf is FluentSlider)
                {
                    ((FluentSlider)leaf).CommitDelta(delta);
                    return;
                }
                if (leaf is FluentComboBox)
                {
                    var cb = (FluentComboBox)leaf;
                    if (cb.Items.Count > 0)
                        cb.SelectedIndex = Math.Max(0, Math.Min(cb.Items.Count - 1, cb.SelectedIndex + delta));
                    return;
                }
                if (leaf is ToggleSwitch)
                {
                    ((ToggleSwitch)leaf).Checked = delta > 0;
                    return;
                }
                if (leaf is SegmentedControl)
                {
                    var seg = (SegmentedControl)leaf;
                    int count = seg.Controls.Count;
                    if (count > 0) seg.SelectedIndex = Math.Max(0, Math.Min(count - 1, seg.SelectedIndex + delta));
                    return;
                }
                activeForm.SelectNextControl(leaf ?? activeForm, delta > 0, true, true, true);
                return;
            }
            if (action == "select")
            {
                if (leaf is TextBox || leaf is FluentTextBox)
                {
                    if (ControllerNavProcessor.IsSteamGamepadUI())
                    {
                        try { Process.Start(new ProcessStartInfo(ControllerNavProcessor.SteamKeyboardUri) { UseShellExecute = true }); }
                        catch { }
                    }
                    return;
                }
                if (leaf is CollapsibleSectionHeader) { ((CollapsibleSectionHeader)leaf).Toggle(); return; }
                if (leaf is FluentButton) { ((FluentButton)leaf).PerformClick(); return; }
                if (leaf is NavItem) { ((NavItem)leaf).PerformClick(); return; }
                if (leaf is HomeRowCard) { ((HomeRowCard)leaf).PerformClick(); return; }
                if (leaf is ToggleSwitch) { var sw = (ToggleSwitch)leaf; sw.Checked = !sw.Checked; return; }
                if (leaf is CheckBox) { var cb = (CheckBox)leaf; cb.Checked = !cb.Checked; return; }
                if (leaf is Button) { ((Button)leaf).PerformClick(); return; }
                if (leaf is FluentComboBox) { var cmb = (FluentComboBox)leaf; cmb.DroppedDown = !cmb.DroppedDown; return; }
                return;
            }
            if (action == "back")
            {
                if (leaf is FluentComboBox && ((FluentComboBox)leaf).DroppedDown)
                {
                    ((FluentComboBox)leaf).DroppedDown = false;
                    return;
                }
                if (activeForm != this)
                {
                    if (_activePrepDialog != null && activeForm == _activePrepDialog)
                    {
                        _activePrepDialog.TriggerCancelOrClose();
                        return;
                    }
                    activeForm.DialogResult = DialogResult.Cancel;
                    activeForm.Close();
                    return;
                }
                if (_activePage != "home")
                {
                    ShowPage("home");
                    _homePanel.Focus();
                }
                return;
            }
            if (action == "page_prev" || action == "page_next")
            {
                if (activeForm != this || _activePage == "home" || _manifest.Tabs.Count == 0) return;
                var visibleTabs = new List<string>();
                foreach (var t in _manifest.Tabs)
                    if (_session.IsVisible(t.VisibleWhen) && !_session.IsTabHiddenBySimpleMode(t.Id)) visibleTabs.Add(t.Id);
                if (visibleTabs.Count == 0) return;
                int idx = visibleTabs.IndexOf(_activePage);
                if (idx < 0) idx = 0;
                int step = action == "page_prev" ? -1 : 1;
                string nxt = visibleTabs[(idx + step + visibleTabs.Count) % visibleTabs.Count];
                ShowPage(nxt);
                Panel pg;
                if (_tabPages.TryGetValue(nxt, out pg)) pg.SelectNextControl(null, true, true, true, true);
                return;
            }
            if (action == "launch")
            {
                if (activeForm == this && _launchState == "idle") StartGame();
            }
        }

        void RefreshSearchResults()
        {
            _searchResults.Controls.Clear();
            string q = (_searchBox.Text ?? "").Trim();
            if (q.Length == 0)
            {
                _searchResults.Visible = false;
                LayoutChrome();
                return;
            }
            var rawHits = SettingsSearch.Search(_manifest, q, Math.Max(24, _manifest.ControlsById.Count));
            var hits = new List<SearchHit>();
            foreach (var hit in rawHits)
            {
                var tab = _manifest.TabById(hit.TabId);
                if (tab == null || !_session.IsVisible(tab.VisibleWhen) || _session.IsTabHiddenBySimpleMode(tab.Id)) continue;
                SectionSpec sec = null;
                foreach (var s in tab.Sections) if (s.Id == hit.SectionId) { sec = s; break; }
                if (sec == null || !_session.IsVisible(sec.VisibleWhen)) continue;
                ControlSpec ctrl = null;
                foreach (var c in sec.Controls) if (c.Id == hit.ControlId) { ctrl = c; break; }
                if (ctrl == null || !_session.IsVisible(ctrl.VisibleWhen) || _session.IsControlHiddenBySimpleMode(ctrl.Id)) continue;
                hits.Add(hit);
                if (hits.Count >= 12) break;
            }
            int y = Theme.S(4);
            int w = Math.Max(Theme.S(100), _sidebar.ClientSize.Width - Theme.S(28));
            if (hits.Count == 0)
            {
                var empty = new InkLabel { Text = Ui("ui.search.empty"), Font = Theme.Caption, Ink = Ink.Secondary, Location = new Point(Theme.S(6), y), Size = new Size(w, Theme.S(24)) };
                _searchResults.Controls.Add(empty);
            }
            else
            {
                foreach (var hit in hits)
                {
                    var captured = hit;
                    var btn = new FluentButton { Text = hit.Title, Location = new Point(Theme.S(2), y), Size = new Size(w, Theme.S(30)) };
                    btn.Click += (s, e) =>
                    {
                        _searchBox.Text = "";
                        _collapsedSections.Remove(captured.TabId + ":" + captured.SectionId);
                        ShowPage(captured.TabId);
                        RowCard rc;
                        if (_renderedControls.TryGetValue(captured.ControlId, out rc)) rc.FocusTarget.Focus();
                    };
                    _searchResults.Controls.Add(btn);
                    y += Theme.S(34);
                }
            }
            _searchResults.Visible = true;
            LayoutChrome();
        }

        void RestoreCurrentTabDefaults()
        {
            if (_activePage == "home") return;
            try
            {
                _session.RestoreTabDefaults(_activePage, true);
            }
            catch (Exception ex)
            {
                SetStatus(ex.Message);
            }
            RefreshAll();
            foreach (var tab in _manifest.Tabs)
            {
                if (tab.Id == _activePage && tab.Kind == "hosting")
                {
                    RebuildHostingPage(true);
                    break;
                }
            }
        }

        void OnHomeRowClicked(HomeRowSpec row)
        {
            if (row.ActionKind == "open_tab" && !string.IsNullOrEmpty(row.ActionTarget)) ShowPage(row.ActionTarget);
            else if (row.ActionKind == "launch_mode") StartGame(string.IsNullOrEmpty(row.ActionTarget) ? "default" : row.ActionTarget);
            else if (row.ActionKind == "adapter_action" && !string.IsNullOrEmpty(row.ActionTarget)) RunAdapterAction(row.ActionTarget);
            else if (row.ActionKind == "open_link" && row.ActionTarget.StartsWith("https://", StringComparison.Ordinal))
                Process.Start(new ProcessStartInfo(row.ActionTarget) { UseShellExecute = true });
        }

        void RunAdapterAction(string actionId)
        {
            if (string.IsNullOrEmpty(actionId) || _runner == null) return;
            if (actionId == "prepare_install" || actionId == "prepare_recomp")
            {
                StartPreparation(actionId);
                return;
            }
            var payload = new Dictionary<string, object>(StringComparer.Ordinal) { { "actionId", actionId }, { "controller", _session.BuildControllerContext() } };
            var res = _runner.Invoke("run_action", EffectiveGameDir(), _session.DataDir, _session.AllSettingsSnapshot(false), payload, _session.CollectSecretValues(), null);
            if (res.Ok && res.Result != null)
            {
                object msg, refObj;
                if (res.Result.TryGetValue("message", out msg) && msg != null)
                    SetStatus(msg.ToString());
                if (res.Result.TryGetValue("refreshSettings", out refObj) && refObj is bool && (bool)refObj)
                {
                    InvalidateEditionCache();
                    _session.ReloadAllStores();
                    RefreshAll();
                }
            }
            else if (!res.Ok && !string.IsNullOrEmpty(res.ErrorMessage))
                SetStatus(res.ErrorMessage);
        }

        void OnControlAction(ShellControlBinding binding)
        {
            if (binding.BuiltinAction == "open_game_folder") OpenFolder(EffectiveGameDir());
            else if (binding.BuiltinAction == "open_saves_folder" || binding.BuiltinAction == "open_logs_folder" || binding.BuiltinAction == "open_data_folder")
            {
                Directory.CreateDirectory(_session.DataDir);
                OpenFolder(_session.DataDir);
            }
            else if (binding.BuiltinAction == "generate_problem_report") GenerateProblemReport();
            else if (binding.BuiltinAction == "check_for_updates") CheckForUpdates();
            else if (binding.BuiltinAction == "create_snapshot")
            {
                object scObj, enObj;
                var sc = _manifest.Capabilities != null && _manifest.Capabilities.TryGetValue("snapshots", out scObj) ? scObj as IDictionary<string, object> : null;
                if (!(sc != null && sc.TryGetValue("enabled", out enObj) && enObj is bool && (bool)enObj)) return;
                try
                {
                    var info = _session.CreateSnapshot();
                    SetStatus(ManifestLoader.UiText(_manifest.UiStrings, "ui.snapshots.created", new KeyValuePair<string, string>("id", info.Id)));
                }
                catch (Exception ex)
                {
                    SetStatus(ManifestLoader.UiText(_manifest.UiStrings, "ui.snapshots.failed", new KeyValuePair<string, string>("reason", ex.Message)));
                }
            }
            else if (binding.BuiltinAction == "manage_snapshots")
            {
                object scObj, enObj;
                var sc = _manifest.Capabilities != null && _manifest.Capabilities.TryGetValue("snapshots", out scObj) ? scObj as IDictionary<string, object> : null;
                if (!(sc != null && sc.TryGetValue("enabled", out enObj) && enObj is bool && (bool)enObj)) return;
                ShowSnapshotsDialog();
            }
            else if (binding.BuiltinAction == "open_link")
            {
                object linksObj, targetObj;
                var links = _manifest.Product != null && _manifest.Product.TryGetValue("links", out linksObj) ? linksObj as IDictionary<string, object> : null;
                if (links != null && !string.IsNullOrEmpty(binding.LinkKey) && links.TryGetValue(binding.LinkKey, out targetObj))
                {
                    string target = targetObj as string;
                    if (!string.IsNullOrEmpty(target) && target.StartsWith("https://", StringComparison.Ordinal))
                        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
                }
            }
            else if ((binding.ActionId == "prepare_install" || binding.ActionId == "prepare_recomp") && _runner != null) StartPreparation(binding.ActionId);
            else if (!string.IsNullOrEmpty(binding.ActionId) && _runner != null)
            {
                var payload = new Dictionary<string, object>(StringComparer.Ordinal) { { "actionId", binding.ActionId }, { "controller", _session.BuildControllerContext() } };
                var res = _runner.Invoke("run_action", EffectiveGameDir(), _session.DataDir, _session.AllSettingsSnapshot(false), payload, _session.CollectSecretValues(), null);
                if (res.Ok && res.Result != null)
                {
                    object msg, refObj;
                    if (res.Result.TryGetValue("message", out msg) && msg != null)
                        SetStatus(msg.ToString());
                    if (res.Result.TryGetValue("refreshSettings", out refObj) && refObj is bool && (bool)refObj)
                    {
                        InvalidateEditionCache();
                        _session.ReloadAllStores();
                        RefreshAll();
                    }
                }
                else if (!res.Ok && !string.IsNullOrEmpty(res.ErrorMessage))
                    SetStatus(res.ErrorMessage);
            }
        }

        void GenerateProblemReport()
        {
            var ed = GetEditionVerification();
            string report = ProblemReportGenerator.Generate(
                _manifest,
                _session.DataDir,
                EffectiveGameDir(),
                ed.Status,
                ed.Subtitle,
                _session.AllSettingsSnapshot(false),
                _session.CollectSecretValues(),
                null,
                _runner);
            string outPath = Path.Combine(_session.DataDir, "problem-report.txt");
            ProblemReportGenerator.Write(outPath, report);
            SetStatus(Ui("ui.report.saved") + ": problem-report.txt");
        }

        public void CheckExternalGameOnStartup()
        {
            if (_isDemo || IsDemoOrSnapshot() || IsSnapshotOrDump() || _launchState != "idle")
                return;
            string dataDir = _session.DataDir;
            string gameDir = EffectiveGameDir();
            var manifest = _manifest;
            var runner = _runner;
            var t = new System.Threading.Thread(() =>
            {
                bool running = RunningGameTracker.IsGameRunningExternally(dataDir, gameDir, manifest, runner, false);
                if (!running || IsDisposed || !IsHandleCreated) return;
                BeginInvoke((Action)(() =>
                {
                    if (_launchState != "idle") return;
                    EnterExternalWatchMode();
                }));
            }) { IsBackground = true };
            t.Start();
        }

        void EnterExternalWatchMode()
        {
            _watchingExternal = true;
            _launchState = "running";
            _lastExternalScanUtc = DateTime.UtcNow;
            SetStatus(Ui("ui.launch.already_running"));
            _procTimer.Start();
            RefreshAll();
        }

        bool IsGameActiveOrExternal()
        {
            if (_launchState != "idle") return true;
            if (_isDemo || IsDemoOrSnapshot()) return false;
            return RunningGameTracker.IsGameRunningExternally(_session.DataDir, EffectiveGameDir(), _manifest, _runner, false);
        }

        public void CheckUpdatesOnStartupIfNeeded()
        {
            object upObj, enObj;
            var upCap = _manifest.Capabilities != null && _manifest.Capabilities.TryGetValue("updater", out upObj) ? upObj as IDictionary<string, object> : null;
            bool enabled = upCap != null && upCap.TryGetValue("enabled", out enObj) && enObj is bool && (bool)enObj;
            if (enabled && _session.State.ShouldAutoCheckUpdates())
                CheckForUpdates(true);
        }

        void OnUpdateDismissOrCancel()
        {
            if (_updateInProgress)
            {
                _updateCancelRequested = true;
                return;
            }
            if (_availableUpdate != null)
            {
                try { _session.State.SetDismissedUpdateTag(_availableUpdate.Tag); } catch { }
                SetAvailableUpdate(null);
            }
        }

        void CheckForUpdates(bool quiet = false)
        {
            object repoObj, upObj;
            string repo = _manifest.Product != null && _manifest.Product.TryGetValue("repository", out repoObj) && repoObj is string ? (string)repoObj : "";
            var upCap = _manifest.Capabilities != null && _manifest.Capabilities.TryGetValue("updater", out upObj) ? upObj as IDictionary<string, object> : null;
            object enObj, prefObj;
            bool enabled = upCap != null && upCap.TryGetValue("enabled", out enObj) && enObj is bool && (bool)enObj;
            if (string.IsNullOrEmpty(repo) || !enabled)
            {
                if (!quiet) SetStatus(Ui("ui.update.up_to_date"));
                return;
            }
            string prefix = upCap.TryGetValue("assetPrefix", out prefObj) && prefObj is string ? (string)prefObj : "";
            bool includePre = string.Equals(_session.GetValue("update_channel") as string, "prerelease", StringComparison.Ordinal);
            string currentTag = "v" + _manifest.ProductVersion;
            string etag = _session.State.UpdateEtag;
            string resetUtc = _session.State.UpdateRateLimitResetUtc;
            string cachePath = Path.Combine(_session.DataDir, "updates", "releases-cache.json");
            var t = new System.Threading.Thread(() =>
            {
                try
                {
                    var res = SelfUpdater.CheckForUpdatesDetailed(repo, currentTag, prefix, includePre, etag, resetUtc, cachePath);
                    if (IsDisposed || !IsHandleCreated) return;
                    BeginInvoke((Action)(() =>
                    {
                        try
                        {
                            _session.State.SetLastUpdateCheckUtc();
                            _session.State.SetUpdateEtag(res.ETag);
                            _session.State.SetUpdateRateLimitResetUtc(res.RateLimitResetUtc);
                        }
                        catch { }
                        if (string.Equals(res.Status, "rate_limited", StringComparison.Ordinal))
                        {
                            if (!quiet) SetStatus(Ui("ui.update.rate_limited"));
                            return;
                        }
                        if (res.Update == null)
                        {
                            SetAvailableUpdate(null);
                            if (!quiet) SetStatus(Ui("ui.update.up_to_date"));
                        }
                        else if (quiet && string.Equals(res.Update.Tag, _session.State.DismissedUpdateTag, StringComparison.Ordinal))
                        {
                            SetAvailableUpdate(null);
                        }
                        else
                        {
                            SetAvailableUpdate(res.Update);
                        }
                    }));
                }
                catch (Exception ex)
                {
                    if (IsDisposed || !IsHandleCreated) return;
                    BeginInvoke((Action)(() =>
                    {
                        if (quiet)
                            try { _session.State.SetLastUpdateCheckUtc(); } catch { }
                        else
                            SetStatus(ex.Message);
                    }));
                }
            }) { IsBackground = true };
            t.Start();
        }

        void OpenUpdateAction()
        {
            if (_updateInProgress) return;
            var upd = _availableUpdate;
            if (upd == null) return;
            ReleaseAsset asset;
            if (CanSelfInstallUpdate(out asset))
            {
                if (IsGameActiveOrExternal())
                {
                    SetStatus(Ui("ui.update.game_running"));
                    return;
                }
                object upObj, maxObj, kindObj;
                var upCap = _manifest.Capabilities != null && _manifest.Capabilities.TryGetValue("updater", out upObj) ? upObj as IDictionary<string, object> : null;
                long maxBytes = upCap != null && upCap.TryGetValue("maxAssetBytes", out maxObj) && MiniJson.IsNumber(maxObj)
                    ? Convert.ToInt64(maxObj, CultureInfo.InvariantCulture)
                    : SelfUpdater.DefaultMaxAssetBytes;
                string installerKind = upCap != null && upCap.TryGetValue("windowsInstallerKind", out kindObj) && kindObj is string
                    ? (string)kindObj
                    : "auto";
                _updateCancelRequested = false;
                string dlPath;
                try
                {
                    dlPath = SelfUpdater.SafeAssetDownloadPath(Path.Combine(_session.DataDir, "updates"), asset.Name);
                }
                catch (Exception ex)
                {
                    SetStatus(ex.Message);
                    return;
                }
                _updateInProgress = true;
                _homePanel.SetUpdateBusy(true, Ui("ui.update.cancel"));
                string installDir = AppDomain.CurrentDomain.BaseDirectory;
                string dataDir = _session.DataDir;
                string exePath = Application.ExecutablePath;
                int currentPid = Process.GetCurrentProcess().Id;
                string[] rawArgs = Environment.GetCommandLineArgs();
                var forwardArgs = new List<string>();
                for (int i = 1; i < rawArgs.Length; i++) forwardArgs.Add(rawArgs[i]);
                SetStatus(ManifestLoader.UiText(_manifest.UiStrings, "ui.update.downloading", new KeyValuePair<string, string>("tag", upd.Tag)));
                int lastPct = -1;
                var t = new System.Threading.Thread(() =>
                {
                    bool handoffScheduled = false;
                    try
                    {
                        SelfUpdater.VerifyAndDownloadAsset(
                            upd,
                            asset,
                            dlPath,
                            null,
                            null,
                            maxBytes,
                            SelfUpdater.DefaultStreamTimeoutMs,
                            () => _updateCancelRequested,
                            (written, total) =>
                            {
                                if (total <= 0) return;
                                int pct = (int)Math.Min(100L, (written * 100L) / total);
                                if (pct == lastPct) return;
                                lastPct = pct;
                                if (IsDisposed || !IsHandleCreated) return;
                                string msg = ManifestLoader.UiText(
                                    _manifest.UiStrings,
                                    "ui.update.downloading_progress",
                                    new KeyValuePair<string, string>("tag", upd.Tag),
                                    new KeyValuePair<string, string>("percent", pct.ToString(CultureInfo.InvariantCulture)));
                                BeginInvoke((Action)(() => SetStatus(msg)));
                            });
                        if (_updateCancelRequested)
                            throw new OperationCanceledException("Update canceled");
                        bool isIdle = true;
                        if (!IsDisposed && IsHandleCreated)
                        {
                            Invoke((Action)(() =>
                            {
                                isIdle = !IsGameActiveOrExternal();
                                if (isIdle)
                                    SetStatus(ManifestLoader.UiText(_manifest.UiStrings, "ui.update.installing", new KeyValuePair<string, string>("tag", upd.Tag)));
                            }));
                        }
                        if (!isIdle)
                        {
                            if (!IsDisposed && IsHandleCreated)
                            {
                                BeginInvoke((Action)(() =>
                                {
                                    _updateInProgress = false;
                                    _homePanel.SetUpdateBusy(false, Ui("ui.update.dismiss"));
                                    SetStatus(Ui("ui.update.game_running"));
                                }));
                            }
                            return;
                        }
                        new UpdateTransactionManager(dataDir).ScheduleOutOfProcessInstallerUpdate(
                            dlPath, installDir, exePath, forwardArgs, upd.Tag, currentPid, null, installerKind);
                        handoffScheduled = true;
                        if (IsDisposed || !IsHandleCreated) return;
                        BeginInvoke((Action)(() => Application.Exit()));
                    }
                    catch (OperationCanceledException)
                    {
                        if (IsDisposed || !IsHandleCreated) return;
                        BeginInvoke((Action)(() =>
                        {
                            _updateInProgress = false;
                            _homePanel.SetUpdateBusy(false, Ui("ui.update.dismiss"));
                            SetStatus(Ui("ui.update.canceled"));
                        }));
                    }
                    catch (Exception ex)
                    {
                        if (IsDisposed || !IsHandleCreated) return;
                        BeginInvoke((Action)(() =>
                        {
                            _updateInProgress = false;
                            _homePanel.SetUpdateBusy(false, Ui("ui.update.dismiss"));
                            SetStatus(ex.Message);
                        }));
                    }
                    finally
                    {
                        if (!handoffScheduled)
                        {
                            try { if (File.Exists(dlPath)) File.Delete(dlPath); } catch { }
                        }
                    }
                }) { IsBackground = true };
                t.Start();
                return;
            }
            if (SelfUpdater.IsTrustedGitHubUrl(upd.HtmlUrl))
                Process.Start(new ProcessStartInfo(upd.HtmlUrl) { UseShellExecute = true });
        }

        void StartPreparation(
            string actionId = null,
            IDictionary<string, object> payload = null,
            bool autoCloseOnSuccess = false,
            Action onSuccess = null)
        {
            if (_runner == null) return;
            if (_activePrepDialog != null && !_activePrepDialog.IsDisposed)
            {
                if (!_activePrepDialog.Visible) _activePrepDialog.Show(this);
                _activePrepDialog.BringToFront();
                _activePrepDialog.Activate();
                return;
            }
            bool allowCancel = _manifest.PreparationSupportsCancel(actionId);
            bool allowHide = _manifest.PreparationSupportsHide(actionId);
            object prObj;
            var prCap = _manifest.Capabilities != null && _manifest.Capabilities.TryGetValue("problemReport", out prObj) ? prObj as IDictionary<string, object> : null;
            var patterns = new List<string>();
            object pObj;
            if (prCap != null && prCap.TryGetValue("redactPatterns", out pObj) && pObj is IList<object>)
                foreach (var p in (IList<object>)pObj) if (p is string) patterns.Add((string)p);
            var coord = new PreparationCoordinator(_session.DataDir, EffectiveGameDir(), null, patterns, allowCancel);
            var dlg = new PrepProgressDialog(
                coord,
                _runner,
                _session.DataDir,
                _session.AllSettingsSnapshot(false),
                _session.CollectSecretValues(),
                _manifest.UiStrings,
                SetStatus,
                _manifest,
                allowCancel,
                allowHide,
                comp =>
                {
                    if (!string.IsNullOrEmpty(comp.ValidatedGameDir))
                        _session.SetGameDir(comp.ValidatedGameDir);
                    if (comp.RefreshSettings)
                        _session.ReloadAllStores();
                    InvalidateEditionCache();
                    RefreshAll();
                },
                payload,
                autoCloseOnSuccess,
                onSuccess);
            _activePrepDialog = dlg;
            dlg.FormClosed += (s, e) =>
            {
                if (_activePrepDialog == dlg) _activePrepDialog = null;
                if (!dlg.IsDisposed) dlg.Dispose();
                InvalidateEditionCache();
                RefreshAll();
            };
            dlg.Show(this);
        }

        void ApplyThemeToAll()
        {
            BackColor = Theme.Window;
            if (_sidebar != null) _sidebar.BackColor = Theme.Window;
            if (_sideDivider != null) _sideDivider.BackColor = Theme.Divider;
            if (_navContainer != null) _navContainer.BackColor = Theme.Window;
            if (_searchResults != null) _searchResults.BackColor = Theme.Card;
            if (_header != null)
            {
                _header.BackColor = Theme.Window;
                if (_header.Parent != null) _header.Parent.BackColor = Theme.Window;
                foreach (Control hc in _header.Controls)
                {
                    if (hc is Panel && hc.Height == 1) hc.BackColor = Theme.Divider;
                }
            }
            if (_statusBar != null) _statusBar.BackColor = Theme.Card;
            if (_hintsBar != null) _hintsBar.BackColor = Theme.Card;
            if (_contentHost != null) _contentHost.BackColor = Theme.Window;
            if (_hostingPage != null) _hostingPage.BackColor = Theme.Window;
            if (_browserPage != null) _browserPage.BackColor = Theme.Window;
            if (_multiplayerPage != null) _multiplayerPage.BackColor = Theme.Window;
            if (_multiplayerHeader != null) _multiplayerHeader.BackColor = Theme.Window;
            if (_browserServerCard != null) { _browserServerCard.BackColor = Theme.Window; _browserServerCard.Invalidate(); }
            if (_browserListHost != null) { _browserListHost.BackColor = Theme.Window; _browserListHost.Invalidate(); }
            if (_browserList != null) { _browserList.BackColor = Theme.Card; _browserList.ForeColor = Theme.Text; _browserList.Invalidate(); }
            if (_homePanel != null) _homePanel.BackColor = Theme.Window;
            foreach (var p in _tabPages.Values)
            {
                if (p != null) p.BackColor = Theme.Window;
            }
            Theme.RefreshControls(this);
            Theme.StyleFrame(this);
            Invalidate(true);
            Update();
        }

        void ShowOverflowMenu(Control anchor)
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add(Ui("ui.home.menu.settings"), null, (s, e) =>
            {
                foreach (var tab in _manifest.Tabs)
                {
                    if (_session.IsVisible(tab.VisibleWhen)) { ShowPage(tab.Id); return; }
                }
            });
            menu.Items.Add(Ui("ui.home.menu.whats_new"), null, (s, e) => OpenGuide());
            menu.Items.Add(Ui("ui.home.menu.problem_report"), null, (s, e) => GenerateProblemReport());
            menu.Items.Add(Ui("ui.home.menu.open_game_folder"), null, (s, e) => OpenFolder(EffectiveGameDir()));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Ui("ui.home.menu.about"), null, (s, e) => MessageBox.Show(this, _manifest.ProductName + " v" + _manifest.ProductVersion + "\n" + _manifest.ProductSubtitle, _manifest.ProductName));
            Theme.StyleMenu(menu);
            menu.Show(anchor, new Point(0, anchor.Height));
        }

        void OpenGuide()
        {
            if (_availableUpdate != null)
            {
                ReleaseAsset asset;
                string actionLabel = CanSelfInstallUpdate(out asset)
                    ? Ui("ui.update.install_restart")
                    : Ui("ui.update.open_release");
                using (var dlg = new WhatsNewDialog(_availableUpdate, _manifest.UiStrings, OpenUpdateAction, actionLabel))
                    dlg.ShowDialog(this);
                return;
            }
            object linksObj;
            if (_manifest.Product != null && _manifest.Product.TryGetValue("links", out linksObj) && linksObj is IDictionary<string, object>)
            {
                object g;
                if (((IDictionary<string, object>)linksObj).TryGetValue("guide", out g) && g is string && ((string)g).StartsWith("https://", StringComparison.Ordinal))
                    Process.Start(new ProcessStartInfo((string)g) { UseShellExecute = true });
            }
        }

        void OpenFolder(string path)
        {
            if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = false });
        }

        List<GameInstallCandidate> MergedKnownInstalls(bool snapshotDemo)
        {
            var result = new List<GameInstallCandidate>();
            if (snapshotDemo)
            {
                result.Add(new GameInstallCandidate { Path = "<GAME_DIR>", Source = "steam", Label = _manifest.ProductName });
                return result;
            }
            var seen = new HashSet<string>(Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            Action<string, string, string> add = (pathStr, source, label) =>
            {
                string cleaned = (pathStr ?? "").Trim();
                if (cleaned.Length == 0 || !seen.Add(cleaned)) return;
                result.Add(new GameInstallCandidate { Path = cleaned, Source = string.IsNullOrEmpty(source) ? "native" : source, Label = label ?? "" });
            };
            List<string> missing;
            string active = EffectiveGameDir() ?? "";
            if (active.Length > 0 && GameInstaller.HasFileMarkers(active, _manifest, out missing))
            {
                string src = "native";
                string lbl = "";
                foreach (var ki in _session.State.KnownInstalls)
                {
                    string kp;
                    if (ki.TryGetValue("path", out kp) && string.Equals(kp, active, Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    {
                        ki.TryGetValue("source", out src);
                        ki.TryGetValue("label", out lbl);
                        break;
                    }
                }
                add(active, src, lbl);
            }
            foreach (var cand in _discoveredInstalls)
                add(cand.Path, cand.Source, cand.Label);
            foreach (var ki in _session.State.KnownInstalls)
            {
                string kp, ks, kl;
                if (ki.TryGetValue("path", out kp) && !string.IsNullOrEmpty(kp) && GameInstaller.HasFileMarkers(kp, _manifest, out missing))
                {
                    ki.TryGetValue("source", out ks);
                    ki.TryGetValue("label", out kl);
                    add(kp, ks, kl);
                }
            }
            return result;
        }

        void StartOnboardingScan()
        {
            if (_isDemo || IsDemoOrSnapshot()) return;
            var runner = _runner;
            string dataDir = _session.DataDir;
            bool installerEnabled = _manifest.CapabilityEnabled("installer");
            var t = new System.Threading.Thread(() =>
            {
                var found = GameInstaller.DiscoverGameInstalls(_manifest, null, runner, dataDir);
                var installers = installerEnabled ? GameInstaller.DiscoverGogInstallers(_manifest) : new List<GogInstallerInfo>();
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke((Action)(() =>
                {
                    if (IsDisposed) return;
                    _discoveredInstalls = found;
                    _discoveredInstallers = installers;
                    foreach (var c in found)
                        _session.State.AddKnownInstall(c.Path, c.Source, c.Label, false);
                    if (found.Count > 0)
                        _session.State.Save();
                    RefreshAll();
                }));
            }) { IsBackground = true };
            t.Start();
        }

        void PickGameFolderDialog()
        {
            string picked = FolderPicker.Pick(this, Ui("ui.installer.choose_folder"), EffectiveGameDir(), true);
            if (!string.IsNullOrEmpty(picked)) HandleSelectedSource(picked);
        }

        void PickGogInstallerDialog()
        {
            using (var ofd = new OpenFileDialog
            {
                Title = Ui("ui.installer.choose_installer"),
                Filter = Ui("ui.installer.filter_exe") + "|*.exe;*.EXE|" + Ui("ui.installer.filter_all") + "|*.*",
                CheckFileExists = true,
            })
            {
                if (ofd.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(ofd.FileName))
                    HandleSelectedSource(ofd.FileName);
            }
        }

        void HandleSelectedSource(string picked)
        {
            if (string.IsNullOrEmpty(picked)) return;
            var gog = GameInstaller.InspectGogInstaller(picked, _manifest);
            if (gog.Found)
            {
                if (!gog.Complete)
                {
                    SetStatus(Ui("ui.installer.missing_parts") + ": " + string.Join(", ", gog.MissingParts.ToArray()));
                    return;
                }
                if (_extractInProgress) return;
                _extractInProgress = true;
                _extractCancelRequested = false;
                SetStatus(Ui("ui.installer.extracting"));

                var dlg = new Form
                {
                    Text = Ui("ui.home.choose_game"),
                    BackColor = Theme.Window,
                    Font = Theme.Body,
                    ClientSize = new Size(Theme.S(440), Theme.S(148)),
                    FormBorderStyle = FormBorderStyle.FixedDialog,
                    StartPosition = FormStartPosition.CenterParent,
                    MaximizeBox = false,
                    MinimizeBox = false,
                };
                var msgLbl = new InkLabel
                {
                    Text = Ui("ui.installer.extracting"),
                    Font = Theme.Body,
                    Ink = Ink.Primary,
                    AutoSize = false,
                    Location = new Point(Theme.S(16), Theme.S(16)),
                    Size = new Size(Theme.S(408), Theme.S(36)),
                };
                var pb = new ProgressBar
                {
                    Location = new Point(Theme.S(16), Theme.S(58)),
                    Size = new Size(Theme.S(408), Theme.S(22)),
                    Value = 5,
                };
                var btnCancel = new FluentButton { Text = Ui("ui.prep.cancel") };
                btnCancel.Width = btnCancel.IdealWidth(96);
                btnCancel.Location = new Point(dlg.ClientSize.Width - Theme.S(16) - btnCancel.Width, Theme.S(98));
                btnCancel.Click += (s, e) => { _extractCancelRequested = true; };
                dlg.Controls.Add(msgLbl);
                dlg.Controls.Add(pb);
                dlg.Controls.Add(btnCancel);
                Theme.StyleFrame(dlg);
                Theme.RefreshControls(dlg);
                dlg.Show(this);

                var t = new System.Threading.Thread(() =>
                {
                    try
                    {
                        string dest = GameInstaller.ExtractGogInstaller(
                            picked,
                            _manifest,
                            null,
                            null,
                            null,
                            (frac, text) =>
                            {
                                if (IsDisposed || !IsHandleCreated) return;
                                BeginInvoke((Action)(() =>
                                {
                                    if (!dlg.IsDisposed)
                                    {
                                        msgLbl.Text = text ?? "";
                                        int pct = Math.Max(0, Math.Min(100, (int)Math.Round(frac * 100.0)));
                                        pb.Value = pct;
                                    }
                                    SetStatus(text ?? "");
                                }));
                            },
                            () => _extractCancelRequested);
                        if (IsDisposed || !IsHandleCreated) return;
                        BeginInvoke((Action)(() =>
                        {
                            _extractInProgress = false;
                            if (!dlg.IsDisposed) dlg.Close();
                            dlg.Dispose();
                            _session.SetGameDir(dest);
                            InvalidateEditionCache();
                            SetStatus(Ui("ui.installer.complete"));
                            RefreshAll();
                        }));
                    }
                    catch (InstallerCanceledException)
                    {
                        if (IsDisposed || !IsHandleCreated) return;
                        BeginInvoke((Action)(() =>
                        {
                            _extractInProgress = false;
                            if (!dlg.IsDisposed) dlg.Close();
                            dlg.Dispose();
                            SetStatus(Ui("ui.installer.canceled"));
                        }));
                    }
                    catch (Exception ex)
                    {
                        string msg = ex.Message;
                        if (IsDisposed || !IsHandleCreated) return;
                        BeginInvoke((Action)(() =>
                        {
                            _extractInProgress = false;
                            if (!dlg.IsDisposed) dlg.Close();
                            dlg.Dispose();
                            SetStatus(msg);
                        }));
                    }
                }) { IsBackground = true };
                t.Start();
                return;
            }
            string resolved = GameInstaller.ResolveChosenGameDir(picked, _manifest) ?? picked;
            _session.SetGameDir(resolved);
            InvalidateEditionCache();
            SetStatus(GameInstaller.DisplayGamePath(resolved));
            RefreshAll();
        }

        Form BuildChooseGameDialog(bool snapshotDemo)
        {
            bool installerEnabled = _manifest.CapabilityEnabled("installer");
            int width = Theme.S(480);
            int pad = Theme.S(16);
            int innerW = width - pad * 2;
            int y = pad;

            var dlg = new Form
            {
                Text = Ui("ui.home.choose_game"),
                BackColor = Theme.Window,
                Font = Theme.Body,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MaximizeBox = false,
                MinimizeBox = false,
            };

            string activePath = snapshotDemo ? "<GAME_DIR>" : (EffectiveGameDir() ?? "");
            bool activeReady = snapshotDemo ? true : GetEditionVerification().Ready;
            var installs = MergedKnownInstalls(snapshotDemo);

            if (installs.Count > 0)
            {
                string hdr = Ui("ui.onboarding.detected_installs");
                int hh = RowCard.MeasureTextHeight(hdr, Theme.BodyStrong, innerW) + Theme.S(2);
                dlg.Controls.Add(new InkLabel { Text = hdr, Font = Theme.BodyStrong, Ink = Ink.Primary, AutoSize = false, Location = new Point(pad, y), Size = new Size(innerW, hh) });
                y += hh + Theme.S(8);
                string activeLabel = Ui("ui.onboarding.active_copy");
                string useLabel = Ui("ui.onboarding.use_copy");
                foreach (var item in installs)
                {
                    string ipath = item.Path;
                    string disp = snapshotDemo ? ipath : GameInstaller.DisplayGamePath(ipath);
                    string src = string.IsNullOrEmpty(item.Source) ? "native" : item.Source;
                    bool isActive = activeReady && string.Equals(ipath, activePath, Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

                    int rightW;
                    Control rightCtrl;
                    if (isActive)
                    {
                        var badge = new InkLabel
                        {
                            Text = activeLabel,
                            Font = Theme.Caption,
                            Ink = Ink.Accent,
                            AutoSize = false,
                            TextAlign = ContentAlignment.MiddleCenter,
                        };
                        rightW = TextRenderer.MeasureText(activeLabel, Theme.Caption).Width + Theme.S(16);
                        badge.Size = new Size(Math.Max(Theme.S(56), rightW), Theme.S(24));
                        rightCtrl = badge;
                    }
                    else
                    {
                        var btnUse = new FluentButton { Text = useLabel, AccessibleName = useLabel };
                        btnUse.Width = btnUse.IdealWidth(72);
                        rightW = btnUse.Width;
                        btnUse.Click += (s, e) =>
                        {
                            _session.SetGameDir(ipath);
                            InvalidateEditionCache();
                            RefreshAll();
                            dlg.Close();
                        };
                        rightCtrl = btnUse;
                    }
                    int tw = Math.Max(Theme.S(120), innerW - rightW - Theme.S(10));
                    int ph = RowCard.MeasureTextHeight(disp, Theme.Body, tw) + Theme.S(2);
                    int sh = RowCard.MeasureTextHeight(src, Theme.Caption, tw) + Theme.S(2);
                    int rh = Math.Max(rightCtrl.Height, ph + sh);
                    dlg.Controls.Add(new InkLabel { Text = disp, Font = Theme.Body, Ink = Ink.Primary, AutoSize = false, Location = new Point(pad, y), Size = new Size(tw, ph) });
                    dlg.Controls.Add(new InkLabel { Text = src, Font = Theme.Caption, Ink = Ink.Secondary, AutoSize = false, Location = new Point(pad, y + ph), Size = new Size(tw, sh) });
                    rightCtrl.Location = new Point(pad + innerW - rightW, y + (rh - rightCtrl.Height) / 2);
                    dlg.Controls.Add(rightCtrl);
                    y += rh + Theme.S(8);
                }
            }

            if (_manifest.InstallerRuntimes != null && _manifest.InstallerRuntimes.Count >= 2)
            {
                string rtLabel = Ui("ui.onboarding.runtime_label");
                int lw = TextRenderer.MeasureText(rtLabel, Theme.Body).Width + Theme.S(12);
                var lblRt = new InkLabel { Text = rtLabel, Font = Theme.Body, Ink = Ink.Primary, AutoSize = false, Location = new Point(pad, y + Theme.S(4)), Size = new Size(lw, Theme.S(24)) };
                var combo = new FluentComboBox { Location = new Point(pad + lw + Theme.S(8), y), Size = new Size(Math.Max(Theme.S(120), innerW - lw - Theme.S(8)), Theme.S(32)) };
                int selIdx = 0;
                string curRt = _session.State.PreferredRuntime ?? "";
                for (int i = 0; i < _manifest.InstallerRuntimes.Count; i++)
                {
                    var opt = _manifest.InstallerRuntimes[i];
                    combo.Items.Add(opt.Label);
                    if (string.Equals(Convert.ToString(opt.Value, CultureInfo.InvariantCulture), curRt, StringComparison.Ordinal))
                        selIdx = i;
                }
                combo.SelectedIndex = selIdx;
                combo.SelectedIndexChanged += (s, e) =>
                {
                    int idx = combo.SelectedIndex;
                    if (idx >= 0 && idx < _manifest.InstallerRuntimes.Count)
                        _session.State.SetPreferredRuntime(Convert.ToString(_manifest.InstallerRuntimes[idx].Value, CultureInfo.InvariantCulture));
                };
                dlg.Controls.Add(lblRt);
                dlg.Controls.Add(combo);
                y += Theme.S(40);
            }

            if (!snapshotDemo && installerEnabled && _discoveredInstallers.Count > 0)
            {
                string gogHdr = Ui("ui.onboarding.detected_installers");
                int gh = RowCard.MeasureTextHeight(gogHdr, Theme.BodyStrong, innerW) + Theme.S(2);
                dlg.Controls.Add(new InkLabel { Text = gogHdr, Font = Theme.BodyStrong, Ink = Ink.Primary, AutoSize = false, Location = new Point(pad, y), Size = new Size(innerW, gh) });
                y += gh + Theme.S(6);
                string unpackLabel = Ui("ui.onboarding.unpack_installer");
                foreach (var info in _discoveredInstallers)
                {
                    if (string.IsNullOrEmpty(info.InstallerExe)) continue;
                    string exePath = info.InstallerExe;
                    var btnUnpack = new FluentButton { Text = unpackLabel, AccessibleName = unpackLabel };
                    btnUnpack.Width = btnUnpack.IdealWidth(80);
                    int tw = Math.Max(Theme.S(120), innerW - btnUnpack.Width - Theme.S(10));
                    string fname = Path.GetFileName(exePath);
                    string dirText = GameInstaller.DisplayGamePath(Path.GetDirectoryName(exePath) ?? "");
                    int ph = RowCard.MeasureTextHeight(fname, Theme.Body, tw) + Theme.S(2);
                    int sh = RowCard.MeasureTextHeight(dirText, Theme.Caption, tw) + Theme.S(2);
                    int rh = Math.Max(btnUnpack.Height, ph + sh);
                    dlg.Controls.Add(new InkLabel { Text = fname, Font = Theme.Body, Ink = Ink.Primary, AutoSize = false, Location = new Point(pad, y), Size = new Size(tw, ph) });
                    dlg.Controls.Add(new InkLabel { Text = dirText, Font = Theme.Caption, Ink = Ink.Secondary, AutoSize = false, Location = new Point(pad, y + ph), Size = new Size(tw, sh) });
                    btnUnpack.Location = new Point(pad + innerW - btnUnpack.Width, y + (rh - btnUnpack.Height) / 2);
                    btnUnpack.Click += (s, e) => { dlg.Close(); HandleSelectedSource(exePath); };
                    dlg.Controls.Add(btnUnpack);
                    y += rh + Theme.S(6);
                }
            }

            y += Theme.S(8);
            var btnFolder = new FluentButton { Text = Ui("ui.installer.choose_folder"), Accent = true };
            btnFolder.Width = btnFolder.IdealWidth(120);
            var btnClose = new FluentButton { Text = Ui("ui.prep.close") };
            btnClose.Width = btnClose.IdealWidth(84);
            FluentButton btnInst = null;
            if (installerEnabled)
            {
                btnInst = new FluentButton { Text = Ui("ui.installer.choose_installer") };
                btnInst.Width = btnInst.IdealWidth(120);
            }
            if (!snapshotDemo)
            {
                btnFolder.Click += (s, e) => { dlg.Close(); PickGameFolderDialog(); };
                if (btnInst != null) btnInst.Click += (s, e) => { dlg.Close(); PickGogInstallerDialog(); };
                btnClose.Click += (s, e) => dlg.Close();
            }
            int bx = pad;
            int rowH = btnFolder.Height;
            btnFolder.Location = new Point(bx, y);
            dlg.Controls.Add(btnFolder);
            bx += btnFolder.Width + Theme.S(8);
            if (btnInst != null)
            {
                if (bx + btnInst.Width > width - pad)
                {
                    bx = pad;
                    y += rowH + Theme.S(6);
                }
                btnInst.Location = new Point(bx, y);
                dlg.Controls.Add(btnInst);
                bx += btnInst.Width + Theme.S(8);
                rowH = Math.Max(rowH, btnInst.Height);
            }
            if (bx + btnClose.Width > width - pad)
            {
                y += rowH + Theme.S(6);
                btnClose.Location = new Point(width - pad - btnClose.Width, y);
            }
            else
            {
                btnClose.Location = new Point(width - pad - btnClose.Width, y);
            }
            dlg.Controls.Add(btnClose);
            y += Math.Max(rowH, btnClose.Height) + pad;
            dlg.ClientSize = new Size(width, Math.Max(Theme.S(140), y));
            Theme.StyleFrame(dlg);
            Theme.RefreshControls(dlg);
            return dlg;
        }

        void OnChooseGame()
        {
            using (var dlg = BuildChooseGameDialog(false))
            {
                dlg.ShowDialog(this);
            }
        }

        void ShowSnapshotsDialog()
        {
            int width = Theme.S(520);
            int pad = Theme.S(16);
            var dlg = new Form
            {
                Text = Ui("ui.snapshots.title"),
                BackColor = Theme.Window,
                Font = Theme.Body,
                ClientSize = new Size(width, Theme.S(340)),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MaximizeBox = false,
                MinimizeBox = false,
            };
            var listPanel = new Panel
            {
                Location = new Point(pad, pad),
                Size = new Size(width - pad * 2, Theme.S(260)),
                AutoScroll = true,
                BackColor = Theme.Card,
            };
            dlg.Controls.Add(listPanel);

            Action populate = null;
            populate = () =>
            {
                while (listPanel.Controls.Count > 0)
                {
                    var old = listPanel.Controls[0];
                    listPanel.Controls.RemoveAt(0);
                    old.Dispose();
                }
                var snaps = _session.ListSnapshots();
                int innerW = listPanel.ClientSize.Width - Theme.S(16) - SystemInformation.VerticalScrollBarWidth;
                int sy = Theme.S(8);
                if (snaps.Count == 0)
                {
                    string empty = Ui("ui.snapshots.empty");
                    int eh = RowCard.MeasureTextHeight(empty, Theme.Body, Math.Max(Theme.S(120), innerW)) + Theme.S(2);
                    listPanel.Controls.Add(new InkLabel { Text = empty, Font = Theme.Body, Ink = Ink.Secondary, AutoSize = false, Location = new Point(Theme.S(8), sy), Size = new Size(Math.Max(Theme.S(120), innerW), eh) });
                    return;
                }
                string restoreLabel = Ui("ui.snapshots.restore");
                string deleteLabel = Ui("ui.snapshots.delete");
                foreach (var snap in snaps)
                {
                    string sid = snap.Id;
                    string summary = ManifestLoader.UiText(
                        _manifest.UiStrings,
                        "ui.snapshots.item_summary",
                        new KeyValuePair<string, string>("date", snap.CreatedAtUtc),
                        new KeyValuePair<string, string>("count", snap.FileCount.ToString(CultureInfo.InvariantCulture)));
                    var btnDel = new FluentButton { Text = deleteLabel };
                    btnDel.Width = btnDel.IdealWidth(72);
                    var btnRes = new FluentButton { Text = restoreLabel };
                    btnRes.Width = btnRes.IdealWidth(76);
                    int tw = Math.Max(Theme.S(100), innerW - btnDel.Width - btnRes.Width - Theme.S(16));
                    int th = Math.Max(btnRes.Height, RowCard.MeasureTextHeight(summary, Theme.Body, tw) + Theme.S(2));
                    listPanel.Controls.Add(new InkLabel { Text = summary, Font = Theme.Body, Ink = Ink.Primary, AutoSize = false, Location = new Point(Theme.S(8), sy), Size = new Size(tw, th) });
                    btnRes.Location = new Point(Theme.S(8) + tw + Theme.S(6), sy + (th - btnRes.Height) / 2);
                    btnDel.Location = new Point(btnRes.Right + Theme.S(6), sy + (th - btnDel.Height) / 2);
                    btnRes.Click += (s, e) =>
                    {
                        try
                        {
                            var info = _session.RestoreSnapshot(sid);
                            InvalidateEditionCache();
                            RefreshAll();
                            SetStatus(ManifestLoader.UiText(_manifest.UiStrings, "ui.snapshots.restored", new KeyValuePair<string, string>("id", info.Id)));
                        }
                        catch (Exception ex)
                        {
                            SetStatus(ManifestLoader.UiText(_manifest.UiStrings, "ui.snapshots.failed", new KeyValuePair<string, string>("reason", ex.Message)));
                        }
                    };
                    btnDel.Click += (s, e) =>
                    {
                        try
                        {
                            _session.DeleteSnapshot(sid);
                            SetStatus(ManifestLoader.UiText(_manifest.UiStrings, "ui.snapshots.deleted", new KeyValuePair<string, string>("id", sid)));
                            populate();
                        }
                        catch (Exception ex)
                        {
                            SetStatus(ManifestLoader.UiText(_manifest.UiStrings, "ui.snapshots.failed", new KeyValuePair<string, string>("reason", ex.Message)));
                        }
                    };
                    listPanel.Controls.Add(btnRes);
                    listPanel.Controls.Add(btnDel);
                    sy += th + Theme.S(8);
                }
            };

            var btnCreate = new FluentButton { Text = Ui("ui.snapshots.create"), Accent = true };
            btnCreate.Width = btnCreate.IdealWidth(120);
            btnCreate.Location = new Point(pad, listPanel.Bottom + Theme.S(12));
            btnCreate.Click += (s, e) =>
            {
                try
                {
                    var info = _session.CreateSnapshot();
                    SetStatus(ManifestLoader.UiText(_manifest.UiStrings, "ui.snapshots.created", new KeyValuePair<string, string>("id", info.Id)));
                    populate();
                }
                catch (Exception ex)
                {
                    SetStatus(ManifestLoader.UiText(_manifest.UiStrings, "ui.snapshots.failed", new KeyValuePair<string, string>("reason", ex.Message)));
                }
            };
            var btnClose = new FluentButton { Text = Ui("ui.prep.close") };
            btnClose.Width = btnClose.IdealWidth(84);
            btnClose.Location = new Point(width - pad - btnClose.Width, listPanel.Bottom + Theme.S(12));
            btnClose.Click += (s, e) => dlg.Close();
            dlg.Controls.Add(btnCreate);
            dlg.Controls.Add(btnClose);
            Theme.StyleFrame(dlg);
            Theme.RefreshControls(dlg);
            populate();
            dlg.ShowDialog(this);
            dlg.Dispose();
        }

        void SetStatus(string message)
        {
            _statusLabel.Text = message ?? "";
            _statusBar.Visible = !string.IsNullOrEmpty(message);
        }

        bool WriteLaunchSessionIfNeeded(string launchMode, IDictionary<string, object> invite)
        {
            if (IsDemoOrSnapshot()) return false;
            var payload = _session.BuildLaunchSessionPayload(launchMode, invite);
            if (payload == null) return false;
            PsyNetFiles.WriteSession(_session.DataDir, payload);
            return true;
        }

        void DeleteLaunchSessionQuietly()
        {
            try { PsyNetFiles.DeleteSession(_session.DataDir); }
            catch (Exception) { }
        }

        void StartGame(string launchMode = "default", IDictionary<string, object> invite = null, bool skipPreLaunch = false)
        {
            if (_launchState != "idle") return;
            var ed = GetEditionVerification();
            if (!ed.Ready)
            {
                SetStatus(string.IsNullOrEmpty(ed.Subtitle) ? Ui("ui.home.status.missing_game") : ed.Subtitle);
                return;
            }
            if (!_isDemo && !IsDemoOrSnapshot() &&
                RunningGameTracker.IsGameRunningExternally(_session.DataDir, EffectiveGameDir(), _manifest, _runner, false))
            {
                EnterExternalWatchMode();
                return;
            }
            if (!_isDemo && !IsDemoOrSnapshot() && !EnsurePendingRecoveryResolved())
                return;
            if (!skipPreLaunch && !_isDemo && !IsDemoOrSnapshot() && _runner != null &&
                PreparationCoordinator.NeedsPreLaunchPrepare(_manifest, _session.DataDir, EffectiveGameDir()))
            {
                SetStatus(Ui("ui.launch.rebuilding"));
                var prepPayload = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "reason", "pre_launch" },
                    { "launchMode", string.IsNullOrEmpty(launchMode) ? "default" : launchMode },
                };
                StartPreparation(
                    "prepare_recomp",
                    prepPayload,
                    true,
                    () =>
                    {
                        PreparationCoordinator.RecordPreLaunchStamp(_manifest, _session.DataDir, EffectiveGameDir());
                        StartGame(launchMode, invite, true);
                    });
                return;
            }
            if (launchMode == "multiplayer_host" && !_isDemo && !IsDemoOrSnapshot())
            {
                object mpObj, chpObj;
                var mpCap = _manifest.Capabilities != null && _manifest.Capabilities.TryGetValue("multiplayer", out mpObj) ? mpObj as IDictionary<string, object> : null;
                if (mpCap != null && mpCap.TryGetValue("checkHostPort", out chpObj) && chpObj is bool && (bool)chpObj)
                {
                    int hPort = _session.GetHostingPort();
                    if (hPort < 1 || hPort > 65535)
                    {
                        SetStatus(Ui("ui.hosting.port_invalid"));
                        return;
                    }
                    var pCheck = PsyNetClient.CheckUdpPortAvailable(hPort);
                    if (!pCheck.Available && pCheck.ErrorCode == "port_in_use")
                    {
                        SetStatus(ManifestLoader.UiText(_manifest.UiStrings, "ui.hosting.port_in_use", new KeyValuePair<string, string>("port", hPort.ToString(CultureInfo.InvariantCulture))));
                        return;
                    }
                }
            }
            bool suspendedMods = false;
            if (!_isDemo && ModManager.IsMultiplayerLaunchMode(launchMode))
            {
                try
                {
                    var susp = ModManager.SuspendModsForMp(_session);
                    if (susp.SuspendedCount > 0)
                    {
                        suspendedMods = true;
                        SetStatus(Ui("ui.mods.mp_suspended"));
                        RefreshAll();
                    }
                }
                catch (Exception ex)
                {
                    SetStatus(ex.Message);
                    return;
                }
            }
            bool wroteSession;
            try { wroteSession = WriteLaunchSessionIfNeeded(launchMode, invite); }
            catch (Exception ex)
            {
                if (suspendedMods) RestoreModsQuietly(true);
                SetStatus(ex.Message);
                return;
            }
            LaunchPlan plan;
            try { plan = _session.AssembleLaunchPlan(_runner, launchMode, invite); }
            catch (Exception ex)
            {
                if (wroteSession) DeleteLaunchSessionQuietly();
                if (suspendedMods) RestoreModsQuietly(true);
                SetStatus(ex.Message);
                return;
            }
            if (string.IsNullOrEmpty(plan.Executable))
            {
                if (wroteSession) DeleteLaunchSessionQuietly();
                if (suspendedMods) RestoreModsQuietly(true);
                return;
            }
            if (plan.PreflightWarnings != null && plan.PreflightWarnings.Count > 0)
            {
                if (!ConfirmPreflightWarnings(plan.PreflightWarnings))
                {
                    if (wroteSession) DeleteLaunchSessionQuietly();
                    if (suspendedMods) RestoreModsQuietly(true);
                    return;
                }
            }
            SpawnLaunchPlan(plan, launchMode, invite, wroteSession, suspendedMods);
        }

        static bool PathExistsOrReparse(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            try
            {
                File.GetAttributes(path);
                return true;
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
            catch { return true; }
        }

        bool EnsurePendingRecoveryResolved()
        {
            string jpath = Path.Combine(_session.DataDir, "addons", "journal.json");
            string mpath = Path.Combine(_session.DataDir, "mp-mod-suspension.json");
            bool hasJournal = PathExistsOrReparse(jpath);
            bool hasMp = PathExistsOrReparse(mpath);
            if (string.IsNullOrEmpty(_pendingRecoveryError) && !hasJournal && !hasMp)
                return true;
            if (hasJournal)
            {
                try
                {
                    var rec = StagedAddonInstaller.RecoverInterruptedAddon(_session.DataDir, EffectiveGameDir());
                    if (rec != null)
                        SetStatus(ManifestLoader.UiText(_manifest.UiStrings, "ui.addons.staged_recovered", new KeyValuePair<string, string>("id", rec.Id), new KeyValuePair<string, string>("count", rec.RecoveredCount.ToString(CultureInfo.InvariantCulture))));
                }
                catch (Exception ex)
                {
                    _pendingRecoveryError = ex.Message;
                    SetStatus(_pendingRecoveryError);
                    return false;
                }
            }
            if (hasMp)
            {
                try
                {
                    var res = ModManager.RestoreSuspendedMods(_session, false);
                    if (res.RestoredCount > 0)
                    {
                        SetStatus(ManifestLoader.UiText(_manifest.UiStrings, "ui.mods.mp_restored", new KeyValuePair<string, string>("count", res.RestoredCount.ToString(CultureInfo.InvariantCulture))));
                        RefreshAll();
                    }
                }
                catch (Exception ex)
                {
                    _pendingRecoveryError = ex.Message;
                    SetStatus(_pendingRecoveryError);
                    return false;
                }
            }
            _pendingRecoveryError = null;
            return true;
        }

        int RestoreModsQuietly(bool showStatus)
        {
            try
            {
                var res = ModManager.RestoreSuspendedMods(_session, false);
                _pendingRecoveryError = null;
                if (res.RestoredCount > 0)
                {
                    if (showStatus)
                        SetStatus(ManifestLoader.UiText(_manifest.UiStrings, "ui.mods.mp_restored", new KeyValuePair<string, string>("count", res.RestoredCount.ToString(CultureInfo.InvariantCulture))));
                    RefreshAll();
                }
                return res.RestoredCount;
            }
            catch (Exception ex)
            {
                _pendingRecoveryError = ex.Message;
                if (showStatus) SetStatus(ex.Message);
                return 0;
            }
        }

        bool ConfirmPreflightWarnings(IList<string> warnings)
        {
            using (var dlg = new Form())
            {
                dlg.Text = Ui("ui.launch.warnings.title");
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.BackColor = Theme.Window;
                dlg.Font = Theme.Body;
                dlg.ClientSize = new Size(Theme.S(440), Theme.S(180));

                var lbl = new InkLabel
                {
                    Text = string.Join("\n", warnings),
                    Font = Theme.Body,
                    Ink = Ink.Primary,
                    AutoSize = false,
                    Location = new Point(Theme.S(16), Theme.S(16)),
                    Size = new Size(Theme.S(408), Theme.S(104)),
                };
                var btnCancel = new FluentButton
                {
                    Text = Ui("ui.launch.warnings.cancel"),
                };
                btnCancel.Width = btnCancel.IdealWidth(80);
                var btnCont = new FluentButton
                {
                    Text = Ui("ui.launch.warnings.continue"),
                    Accent = true,
                };
                btnCont.Width = btnCont.IdealWidth(90);
                int by = Theme.S(132);
                btnCont.Location = new Point(Theme.S(424) - btnCont.Width, by);
                btnCancel.Location = new Point(btnCont.Left - Theme.S(8) - btnCancel.Width, by);
                btnCancel.Click += (s, e) => { dlg.DialogResult = DialogResult.Cancel; dlg.Close(); };
                btnCont.Click += (s, e) => { dlg.DialogResult = DialogResult.OK; dlg.Close(); };

                dlg.Controls.Add(lbl);
                dlg.Controls.Add(btnCancel);
                dlg.Controls.Add(btnCont);
                return dlg.ShowDialog(this) == DialogResult.OK;
            }
        }

        void SpawnLaunchPlan(LaunchPlan plan, string launchMode = "default", IDictionary<string, object> invite = null, bool wroteSession = false, bool suspendedMods = false)
        {
            string exe = GameAdapterRunner.ResolveLaunchExecutable(plan.Executable, plan.Cwd);
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
            {
                if (wroteSession) DeleteLaunchSessionQuietly();
                if (suspendedMods) RestoreModsQuietly(false);
                SetStatus(ManifestLoader.UiText(_manifest.UiStrings, "ui.launch.exe_not_found", new KeyValuePair<string, string>("executable", plan.Executable)));
                return;
            }
            if (!wroteSession)
            {
                try { wroteSession = WriteLaunchSessionIfNeeded(launchMode, invite); }
                catch (Exception ex)
                {
                    if (suspendedMods) RestoreModsQuietly(false);
                    SetStatus(ex.Message);
                    return;
                }
            }
            string effMode = string.IsNullOrEmpty(launchMode) ? "default" : launchMode;
            _lastPsyNetStatus = "";
            _activeLaunchMode = effMode;
            _watchingExternal = false;
            _launchState = "starting";
            RefreshAll();
            try
            {
                var psi = new ProcessStartInfo(exe)
                {
                    WorkingDirectory = plan.Cwd,
                    UseShellExecute = false,
                    Arguments = GameAdapterRunner.JoinQuotedArgs(plan.Args),
                };
                if (plan.UnsetEnv != null)
                    foreach (var key in plan.UnsetEnv)
                        psi.EnvironmentVariables.Remove(key);
                foreach (var kv in plan.Env) psi.EnvironmentVariables[kv.Key] = kv.Value;
                if (!plan.Env.ContainsKey("PSYLAUNCH_DATA_DIR"))
                    psi.EnvironmentVariables["PSYLAUNCH_DATA_DIR"] = _session.DataDir;
                if (!plan.Env.ContainsKey("PSYNET_SESSION_PATH"))
                    psi.EnvironmentVariables["PSYNET_SESSION_PATH"] = Path.Combine(_session.DataDir, PsyNetFiles.SessionFilename);
                if (!plan.Env.ContainsKey("PSYNET_STATUS_PATH"))
                    psi.EnvironmentVariables["PSYNET_STATUS_PATH"] = Path.Combine(_session.DataDir, PsyNetFiles.StatusFilename);
                foreach (var kv in plan.SecretEnv) psi.EnvironmentVariables[kv.Key] = kv.Value;
                _gameProc = Process.Start(psi);
                if (_gameProc == null)
                {
                    _launchState = "idle";
                    _activeLaunchMode = "default";
                    if (wroteSession) DeleteLaunchSessionQuietly();
                    if (suspendedMods) RestoreModsQuietly(false);
                    RefreshAll();
                    return;
                }
                _gamePid = _gameProc.Id;
                _gameStartedUtc = DateTime.UtcNow;
                RunningGameTracker.RecordGameStarted(_session.DataDir, _gamePid, exe);
                _launchState = "running";
                _procTimer.Start();
                if (_runner != null)
                {
                    var runner = _runner;
                    string gd = EffectiveGameDir();
                    string dd = _session.DataDir;
                    var settings = _session.AllSettingsSnapshot(false);
                    var secrets = _session.CollectSecretValues();
                    int pid = _gamePid;
                    string exeForHook = exe;
                    var t = new System.Threading.Thread(() =>
                    {
                        var payload = new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            { "pid", (long)pid },
                            { "launchMode", effMode },
                            { "executable", exeForHook },
                        };
                        runner.InvokeOptional("on_game_launched", gd, dd, settings, payload, secrets, null);
                    }) { IsBackground = true };
                    t.Start();
                }
            }
            catch (Exception ex)
            {
                _launchState = "idle";
                _activeLaunchMode = "default";
                _gamePid = 0;
                if (wroteSession) DeleteLaunchSessionQuietly();
                if (suspendedMods) RestoreModsQuietly(false);
                SetStatus(ex.Message);
            }
            RefreshAll();
        }

        void PollGameProcess()
        {
            if (_watchingExternal)
            {
                if ((DateTime.UtcNow - _lastExternalScanUtc).TotalSeconds < 2.5)
                    return;
                _lastExternalScanUtc = DateTime.UtcNow;
                if (RunningGameTracker.IsGameRunningExternally(_session.DataDir, EffectiveGameDir(), _manifest, _runner, false))
                    return;
                _procTimer.Stop();
                _watchingExternal = false;
                _launchState = "idle";
                _lastPsyNetStatus = "";
                RestoreModsQuietly(true);
                RefreshAll();
                return;
            }
            if (_gameProc != null && !_gameProc.HasExited)
            {
                var st = PsyNetFiles.ReadStatus(_session.DataDir);
                string text = PsyNetFiles.FormatStatus(st, _manifest.UiStrings);
                if (!string.IsNullOrEmpty(text) && !string.Equals(text, _lastPsyNetStatus, StringComparison.Ordinal))
                {
                    _lastPsyNetStatus = text;
                    SetStatus(text);
                }
                return;
            }
            int exitCode = 0;
            try { if (_gameProc != null) exitCode = _gameProc.ExitCode; } catch { }
            int pid = _gamePid;
            string effMode = _activeLaunchMode;
            long durationMs = _gameStartedUtc > DateTime.MinValue
                ? Math.Max(0L, (long)(DateTime.UtcNow - _gameStartedUtc).TotalMilliseconds)
                : 0L;
            _procTimer.Stop();
            _gameProc = null;
            _gamePid = 0;
            _gameStartedUtc = DateTime.MinValue;
            _launchState = "idle";
            _activeLaunchMode = "default";
            _lastPsyNetStatus = "";
            string dataDir = _session.DataDir;
            RunningGameTracker.ClearGameRecord(dataDir, pid);
            DeleteLaunchSessionQuietly();
            RestoreModsQuietly(exitCode == 0);
            RefreshAll();
            if (_runner != null)
            {
                var runner = _runner;
                string gd = EffectiveGameDir();
                var settings = _session.AllSettingsSnapshot(false);
                var secrets = _session.CollectSecretValues();
                var t = new System.Threading.Thread(() =>
                {
                    bool suppressWarning = false;
                    bool refreshSettings = false;
                    string failureMsg = "";
                    var payload = new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        { "pid", (long)pid },
                        { "exitCode", (long)exitCode },
                        { "launchMode", effMode },
                        { "durationMs", durationMs },
                    };
                    var exitRes = runner.InvokeOptional("on_game_exited", gd, dataDir, settings, payload, secrets, null);
                    if (exitRes != null && exitRes.Ok && exitRes.Result != null)
                    {
                        object supObj, refObj, failObj;
                        if (exitRes.Result.TryGetValue("suppressExitWarning", out supObj) && supObj is bool)
                            suppressWarning = (bool)supObj;
                        if (exitRes.Result.TryGetValue("refreshSettings", out refObj) && refObj is bool)
                            refreshSettings = (bool)refObj;
                        if (exitRes.Result.TryGetValue("failureMessage", out failObj) && failObj is string)
                            failureMsg = ((string)failObj).Trim();
                    }
                    if (IsDisposed || !IsHandleCreated) return;
                    BeginInvoke((Action)(() =>
                    {
                        if (refreshSettings)
                        {
                            InvalidateEditionCache();
                            _session.ReloadAllStores();
                            RefreshAll();
                        }
                        if (!suppressWarning)
                        {
                            if (!string.IsNullOrEmpty(failureMsg))
                                SetStatus(ManifestLoader.UiText(_manifest.UiStrings, "ui.launch.exited_failed", new KeyValuePair<string, string>("reason", failureMsg)));
                            else if (exitCode != 0)
                                SetStatus(ManifestLoader.UiText(_manifest.UiStrings, "ui.launch.exited_nonzero", new KeyValuePair<string, string>("code", exitCode.ToString(CultureInfo.InvariantCulture))));
                        }
                    }));
                }) { IsBackground = true };
                t.Start();
            }
            else if (exitCode != 0)
            {
                SetStatus(ManifestLoader.UiText(_manifest.UiStrings, "ui.launch.exited_nonzero", new KeyValuePair<string, string>("code", exitCode.ToString(CultureInfo.InvariantCulture))));
            }
        }

        public Dictionary<string, object> BuildVerifiedUITree()
        {
            string resolvedTheme = (_themeArg == "light" || _themeArg == "dark") ? _themeArg : (Theme.Dark ? "dark" : "light");
            var tree = UITreeBuilder.BuildUITree(_session, resolvedTheme, GameReady(), null, _launchState, _updateVisible, _updateMessage);
            var navList = tree["navigation"] as IList<object>;
            if (navList != null)
            {
                foreach (var obj in navList)
                {
                    var d = obj as IDictionary<string, object>;
                    if (d == null) continue;
                    NavItem nav;
                    if (_navItems.TryGetValue((string)d["id"], out nav))
                    {
                        d["visible"] = nav.DesiredVisible;
                        d["tabOrder"] = (nav.DesiredVisible && nav.TabStop) ? (object)(long)nav.TabIndex : -1L;
                        d["accessibleLabel"] = nav.AccessibleName ?? d["accessibleLabel"];
                    }
                }
            }
            var homeDict = tree["home"] as IDictionary<string, object>;
            if (homeDict != null)
            {
                var heroDict = homeDict["hero"] as IDictionary<string, object>;
                if (heroDict != null)
                    heroDict["tabOrder"] = _homePanel.BtnMenu.TabStop ? (long)_homePanel.BtnMenu.TabIndex : -1L;
                var launchDict = homeDict["launchButton"] as IDictionary<string, object>;
                if (launchDict != null)
                    launchDict["tabOrder"] = _homePanel.LaunchBtn.TabStop ? (long)_homePanel.LaunchBtn.TabIndex : -1L;
                var rowDicts = homeDict["rows"] as IList<object>;
                if (rowDicts != null)
                {
                    foreach (var rObj in rowDicts)
                    {
                        var rd = rObj as IDictionary<string, object>;
                        if (rd == null) continue;
                        string rid = (string)rd["id"];
                        foreach (var card in _homePanel.RowCards)
                        {
                            if (card.Spec.Id == rid)
                            {
                                rd["tabOrder"] = (card.DesiredVisible && card.TabStop) ? (object)(long)card.TabIndex : -1L;
                                break;
                            }
                        }
                    }
                }
                var footerDict = homeDict["gameCopyFooter"] as IDictionary<string, object>;
                if (footerDict != null)
                    footerDict["tabOrder"] = _homePanel.BtnChooseGame.TabStop ? (long)_homePanel.BtnChooseGame.TabIndex : -1L;
            }
            var tabs = tree["tabs"] as IList<object>;
            if (tabs != null)
            {
                bool prevForce = _forceExpandAllSections;
                _forceExpandAllSections = true;
                try
                {
                    foreach (var kv in _tabPages) LayoutPage(kv.Value, kv.Key);
                    foreach (var tObj in tabs)
                    {
                        var td = tObj as IDictionary<string, object>;
                        var secs = td != null ? td["sections"] as IList<object> : null;
                        if (secs == null) continue;
                        var tabOrderPairs = new List<KeyValuePair<IDictionary<string, object>, int>>();
                        foreach (var sObj in secs)
                        {
                            var sd = sObj as IDictionary<string, object>;
                            var ctrls = sd != null ? sd["controls"] as IList<object> : null;
                            if (ctrls == null) continue;
                            foreach (var cObj in ctrls)
                            {
                                var cd = cObj as IDictionary<string, object>;
                                if (cd == null) continue;
                                string cid = (string)cd["id"];
                                RowCard rc;
                                if (_renderedControls.TryGetValue(cid, out rc) || _hostingControls.TryGetValue(cid, out rc))
                                {
                                    bool effVis = (bool)td["visible"] && (bool)sd["visible"] && rc.DesiredVisible;
                                    cd["visible"] = effVis;
                                    cd["enabled"] = rc.Enabled;
                                    cd["tabOrder"] = -1L;
                                    if (effVis && rc.FocusTarget.TabStop)
                                        tabOrderPairs.Add(new KeyValuePair<IDictionary<string, object>, int>(cd, rc.FocusTarget.TabIndex));
                                    cd["accessibleLabel"] = rc.VerifiedAccessibleLabel;
                                    cd["accessibleDescription"] = rc.VerifiedAccessibleDescription;
                                }
                            }
                        }
                        var indexed = new List<int>();
                        for (int i = 0; i < tabOrderPairs.Count; i++) indexed.Add(i);
                        indexed.Sort((a, b) =>
                        {
                            int cmp = tabOrderPairs[a].Value.CompareTo(tabOrderPairs[b].Value);
                            return cmp != 0 ? cmp : a.CompareTo(b);
                        });
                        for (int i = 0; i < indexed.Count; i++)
                            tabOrderPairs[indexed[i]].Key["tabOrder"] = (long)i;
                    }
                }
                finally
                {
                    _forceExpandAllSections = prevForce;
                    foreach (var kv in _tabPages) LayoutPage(kv.Value, kv.Key);
                }
            }
            return tree;
        }

        public List<string> VerifyLayout()
        {
            var problems = new List<string>();
            var origSize = Size;
            var origPage = _activePage;
            bool prevForce = _forceExpandAllSections;
            _forceExpandAllSections = true;
            var pages = new List<string> { "home" };
            foreach (var tab in _manifest.Tabs) if (_session.IsVisible(tab.VisibleWhen)) pages.Add(tab.Id);

            try
            {
                foreach (var testSize in new[] { MinimumSize, origSize })
                {
                    Size = testSize;
                    PerformLayout();
                    LayoutChrome();
                    foreach (var pageId in pages)
                    {
                        ShowPage(pageId);
                        Application.DoEvents();
                        if (pageId == "home")
                        {
                            var visibleHome = new List<Control>();
                            foreach (Control c in _homePanel.Controls) if (c.Visible) visibleHome.Add(c);
                            for (int i = 0; i < visibleHome.Count; i++)
                            {
                                if (visibleHome[i].Right > _homePanel.ClientSize.Width + 2 || visibleHome[i].Left < -2)
                                    problems.Add("home at " + testSize + ": control sticks out horizontally: " + visibleHome[i].Text);
                                for (int j = i + 1; j < visibleHome.Count; j++)
                                    if (visibleHome[i].Bounds.IntersectsWith(visibleHome[j].Bounds))
                                        problems.Add("home at " + testSize + ": overlapping controls " + visibleHome[i].Text + " / " + visibleHome[j].Text);
                            }
                        }
                        else
                        {
                            List<KeyValuePair<Control, List<RowCard>>> sections;
                            if (!_tabSections.TryGetValue(pageId, out sections)) continue;
                            foreach (var sec in sections)
                            {
                                foreach (var card in sec.Value)
                                {
                                    if (!card.Visible) continue;
                                    var inside = card.ClientRectangle;
                                    var visChildren = new List<Control>();
                                    foreach (Control c in card.Controls) if (c.Visible) visChildren.Add(c);
                                    for (int i = 0; i < visChildren.Count; i++)
                                    {
                                        var ch = visChildren[i];
                                        if (!inside.Contains(ch.Bounds))
                                            problems.Add(pageId + " at " + testSize + ": control '" + ch.Text + "' overflows card '" + card.Binding.Id + "'");
                                        var lbl = ch as InkLabel;
                                        if (lbl != null && !string.IsNullOrEmpty(lbl.Text))
                                        {
                                            int needed = RowCard.MeasureTextHeight(lbl.Text, lbl.Font, lbl.Width);
                                            if (needed > lbl.Height + 6)
                                                problems.Add(pageId + " at " + testSize + ": label clipped in '" + card.Binding.Id + "' (" + needed + " > " + lbl.Height + ")");
                                        }
                                        for (int j = i + 1; j < visChildren.Count; j++)
                                            if (ch.Bounds.IntersectsWith(visChildren[j].Bounds))
                                                problems.Add(pageId + " at " + testSize + ": overlap inside card '" + card.Binding.Id + "'");
                                    }
                                }
                            }
                        }
                    }
                }
            }
            finally
            {
                _forceExpandAllSections = prevForce;
                Size = origSize;
                ShowPage(origPage);
            }
            return problems;
        }

        public int SaveSnapshots(string folder)
        {
            Directory.CreateDirectory(folder);
            string mode = Theme.Dark ? "dark" : "light";
            var pages = new List<string> { "home" };
            foreach (var tab in _manifest.Tabs) if (_session.IsVisible(tab.VisibleWhen)) pages.Add(tab.Id);

            var problems = VerifyLayout();
            foreach (var pageId in pages)
            {
                ShowPage(pageId);
                for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(25); }
                using (var bmp = new Bitmap(Width, Height))
                {
                    DrawToBitmap(bmp, new Rectangle(Point.Empty, Size));
                    bmp.Save(Path.Combine(folder, "windows-" + pageId + "-" + mode + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                }
            }

            var dialogs = new List<string> { "rebind", "choose-game", "prep", "whats-new" };
            foreach (var dname in dialogs)
            {
                using (var dlg = BuildDialogForSnapshot(dname))
                {
                    dlg.Show(this);
                    for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(25); }
                    using (var bmp = new Bitmap(dlg.Width, dlg.Height))
                    {
                        dlg.DrawToBitmap(bmp, new Rectangle(Point.Empty, dlg.Size));
                        bmp.Save(Path.Combine(folder, "windows-dialog-" + dname + "-" + mode + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                    }
                    dlg.Close();
                }
            }

            var pageObjs = new List<object>();
            foreach (var p in pages) pageObjs.Add(p);
            var probObjs = new List<object>();
            foreach (var pr in problems) probObjs.Add(pr);
            var report = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "ok", problems.Count == 0 },
                { "platform", "windows" },
                { "theme", mode },
                { "scale", Math.Round((double)Theme.Scale, 2) },
                { "pages", pageObjs },
                { "problems", probObjs },
            };
            AtomicFiles.WriteText(Path.Combine(folder, "windows-layout-" + mode + ".json"), MiniJson.Write(report, true));
            return problems.Count == 0 ? 0 : 1;
        }

        Form BuildDialogForSnapshot(string name)
        {
            if (name == "rebind")
            {
                var snapActions = new List<RebindActionSpec>();
                if (_manifest.Tabs != null)
                {
                    foreach (var tab in _manifest.Tabs)
                    {
                        if (tab.Sections == null) continue;
                        foreach (var sec in tab.Sections)
                        {
                            if (sec.Controls == null) continue;
                            foreach (var ctrl in sec.Controls)
                            {
                                if (ctrl.Type == "rebind_table" && ctrl.Actions != null && ctrl.Actions.Count > 0)
                                {
                                    int take = Math.Min(4, ctrl.Actions.Count);
                                    for (int i = 0; i < take; i++)
                                        snapActions.Add(ctrl.Actions[i]);
                                    break;
                                }
                            }
                            if (snapActions.Count > 0) break;
                        }
                        if (snapActions.Count > 0) break;
                    }
                }
                if (snapActions.Count == 0)
                {
                    snapActions.Add(new RebindActionSpec
                    {
                        Id = "primary",
                        Label = Ui("ui.rebind.keyboard_slot"),
                        Group = "movement",
                        AllowedDevices = new List<string> { "keyboard", "mouse", "wheel", "gamepad" },
                        DefaultBindings = new Dictionary<string, string>(StringComparer.Ordinal) { { "keyboard", "Space" }, { "gamepad", "GamepadSouth" } },
                        AllowEmpty = true,
                    });
                    snapActions.Add(new RebindActionSpec
                    {
                        Id = "secondary",
                        Label = Ui("ui.rebind.gamepad_slot"),
                        Group = "movement",
                        AllowedDevices = new List<string> { "keyboard", "mouse" },
                        DefaultBindings = new Dictionary<string, string>(StringComparer.Ordinal) { { "keyboard", "KeyE" } },
                        AllowEmpty = true,
                    });
                }
                var defaultsRaw = InputNames.DefaultBindingsMap(snapActions);
                var defaultsBoxed = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var kv in defaultsRaw)
                {
                    var inner = new Dictionary<string, object>(StringComparer.Ordinal);
                    foreach (var skv in kv.Value) inner[skv.Key] = skv.Value;
                    defaultsBoxed[kv.Key] = inner;
                }
                var binding = new ShellControlBinding
                {
                    Id = "snapshot_rebind",
                    Type = "rebind_table",
                    Title = Ui("ui.rebind.configure"),
                    Subtitle = string.Empty,
                    ButtonLabel = Ui("ui.rebind.configure"),
                    Actions = snapActions,
                    Presets = new List<RebindPresetSpec>(),
                    Getter = () => defaultsBoxed,
                    Setter = _ => { },
                };
                return ControlsFactory.BuildRebindDialog(this, binding, _manifest.UiStrings, () => { }, () => _session.ActivePromptStyle());
            }
            if (name == "choose-game")
            {
                return BuildChooseGameDialog(true);
            }
            if (name == "prep")
            {
                var dlg = new Form
                {
                    Text = Ui("ui.prep.title"),
                    BackColor = Theme.Window,
                    Font = Theme.Body,
                    ClientSize = new Size(Theme.S(440), Theme.S(170)),
                    FormBorderStyle = FormBorderStyle.FixedDialog,
                    StartPosition = FormStartPosition.CenterParent,
                    MaximizeBox = false,
                    MinimizeBox = false,
                };
                dlg.Controls.Add(new InkLabel { Text = Ui("ui.prep.starting"), Font = Theme.Body, Ink = Ink.Primary, Location = new Point(Theme.S(16), Theme.S(20)), Size = new Size(Theme.S(408), Theme.S(24)) });
                var pb = new ProgressBar { Location = new Point(Theme.S(16), Theme.S(56)), Size = new Size(Theme.S(408), Theme.S(22)), Value = 45 };
                var bHide = new FluentButton { Text = Ui("ui.prep.hide") };
                bHide.Width = bHide.IdealWidth(80);
                var bCancel = new FluentButton { Text = Ui("ui.prep.cancel"), Accent = true };
                bCancel.Width = bCancel.IdealWidth(80);
                bCancel.Location = new Point(Theme.S(424) - bCancel.Width, Theme.S(116));
                bHide.Location = new Point(bCancel.Left - Theme.S(8) - bHide.Width, Theme.S(116));
                dlg.Controls.Add(pb);
                dlg.Controls.Add(bHide);
                dlg.Controls.Add(bCancel);
                return dlg;
            }
            var upd = new ReleaseUpdate { Tag = "v0.1.0", Title = "v0.1.0", Notes = _manifest.ProductName + " v0.1.0", HtmlUrl = "https://example.com" };
            return new WhatsNewDialog(upd, _manifest.UiStrings, () => { }, Ui("ui.update.open_release"));
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_DPICHANGED = 0x02E0;
            if (m.Msg == WM_DPICHANGED && m.LParam != IntPtr.Zero)
            {
                int newDpi = (int)(m.WParam.ToInt64() & 0xFFFF);
                int left = Marshal.ReadInt32(m.LParam, 0);
                int top = Marshal.ReadInt32(m.LParam, 4);
                int right = Marshal.ReadInt32(m.LParam, 8);
                int bottom = Marshal.ReadInt32(m.LParam, 12);
                base.WndProc(ref m);
                if (Theme.UpdateMonitorDpi(newDpi))
                {
                    RebuildForScaleChange(new Rectangle(left, top, Math.Max(100, right - left), Math.Max(100, bottom - top)));
                }
                return;
            }
            base.WndProc(ref m);
        }

        void RebuildForScaleChange(Rectangle suggestedBounds)
        {
            SuspendLayout();
            Font = Theme.Body;
            MinimumSize = new Size(Theme.S(760), Theme.S(540));
            _brandLbl.Font = Theme.BodyStrong;
            _searchBox.Font = Theme.Body;
            _header.Height = Theme.S(52);
            _headerTitle.Font = Theme.Subtitle;
            _btnRestore.Font = Theme.Body;
            _btnRestore.Height = Theme.S(32);
            _btnRestore.Width = _btnRestore.IdealWidth(128);
            _statusBar.Height = Theme.S(28);
            _statusLabel.Font = Theme.Caption;
            _statusLabel.Padding = new Padding(Theme.S(14), Theme.S(6), Theme.S(14), 0);
            if (_browserList != null)
            {
                _browserList.Font = Theme.Body;
                _browserList.ItemHeight = Theme.S(60);
            }
            foreach (var nav in _navItems.Values)
            {
                nav.Font = Theme.Body;
                nav.Height = Theme.S(38);
            }
            _homePanel.ApplyScale();
            BuildTabPages();
            Bounds = suggestedBounds;
            ResumeLayout(true);
            RefreshAll();
            ShowPage(_activePage);
        }

        private DiscordJoinListener _discordListener;

        public void StartDiscordListenerIfNeeded()
        {
            object mpObj;
            if (_manifest.Capabilities == null || !_manifest.Capabilities.TryGetValue("multiplayer", out mpObj)) return;
            var mp = mpObj as IDictionary<string, object>;
            object enObj;
            if (mp == null || !mp.TryGetValue("enabled", out enObj) || !(enObj is bool) || !(bool)enObj) return;
            object dObj;
            string discordId = (_manifest.Product != null && _manifest.Product.TryGetValue("discordAppId", out dObj)) ? (dObj as string ?? string.Empty).Trim() : string.Empty;
            if (string.IsNullOrEmpty(discordId) || _discordListener != null) return;
            object uObj;
            string scheme = (_manifest.Product != null && _manifest.Product.TryGetValue("uriScheme", out uObj)) ? (uObj as string ?? string.Empty).Trim() : string.Empty;
            string[] allowed = string.IsNullOrEmpty(scheme) ? null : new[] { scheme };
            _discordListener = new DiscordJoinListener(discordId, inv =>
            {
                try
                {
                    if (!IsDisposed && IsHandleCreated)
                        BeginInvoke((Action)(() => HandleIncomingInvite(inv)));
                }
                catch (Exception) { }
            }, allowed);
            _discordListener.Start();
        }

        public void HandleIncomingInviteRaw(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return;
            object uObj;
            string scheme = (_manifest.Product != null && _manifest.Product.TryGetValue("uriScheme", out uObj)) ? (uObj as string ?? string.Empty).Trim() : string.Empty;
            string[] allowed = string.IsNullOrEmpty(scheme) ? null : new[] { scheme };
            var inv = PsyNetClient.ParseInvite(raw, PsyNetClient.DefaultPort, allowed);
            if (inv != null) HandleIncomingInvite(inv);
        }

        public void HandleIncomingInvite(PsyNetInvite invite)
        {
            if (invite == null) return;
            object mpObj;
            if (_manifest.Capabilities == null || !_manifest.Capabilities.TryGetValue("multiplayer", out mpObj)) return;
            var mp = mpObj as IDictionary<string, object>;
            object enObj;
            if (mp == null || !mp.TryGetValue("enabled", out enObj) || !(enObj is bool) || !(bool)enObj) return;

            var configured = PsyNetClient.DiscoverServer(_manifest.Capabilities, _session.DataDir, null, null, _session.GetPsyNetServerOverride());
            if (JoinIpc.InviteUsesCustomServer(invite, configured))
            {
                string msg = ManifestLoader.UiText(_manifest.UiStrings, "ui.psynet.server_changed", new KeyValuePair<string, string>("server", invite.Server));
                if (MessageBox.Show(this, msg, _manifest.ProductName, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                    return;
            }

            if (_gameProc != null && !_gameProc.HasExited)
            {
                long pv = 1;
                object pvObj;
                if (mp.TryGetValue("protocolVersion", out pvObj) && MiniJson.IsNumber(pvObj))
                    pv = Math.Max(1L, Convert.ToInt64(pvObj, CultureInfo.InvariantCulture));
                object gidObj;
                string gid = (mp.TryGetValue("psynetGameId", out gidObj) && gidObj is string) ? (string)gidObj : "demo";
                PsyNetFiles.WriteSession(_session.DataDir, JoinIpc.BuildJoinSessionPayload(invite, gid, pv));
            }
            else
            {
                StartGame("multiplayer_join", JoinIpc.BuildJoinLaunchInvite(invite));
            }
        }

        public void StartPsyNetPollingIfNeeded()
        {
            object mpObj;
            if (_manifest.Capabilities == null || !_manifest.Capabilities.TryGetValue("multiplayer", out mpObj)) return;
            var mp = mpObj as IDictionary<string, object>;
            object enObj;
            if (mp == null || !mp.TryGetValue("enabled", out enObj) || !(enObj is bool) || !(bool)enObj) return;
            if (_psynetPollTimer != null) return;
            _psynetPollTimer = new System.Windows.Forms.Timer();
            _psynetPollTimer.Tick += (s, e) =>
            {
                _psynetPollTimer.Stop();
                PollPsyNetOnce();
            };
            PollPsyNetOnce();
        }

        void ScheduleNextPsyNetPoll()
        {
            if (_psynetPollTimer == null || IsDisposed) return;
            bool active = _activePage == "home";
            if (!active)
            {
                foreach (var tab in _manifest.Tabs)
                {
                    if (tab.Id == _activePage && (tab.Kind == "hosting" || tab.Kind == "room_browser" || tab.Kind == "multiplayer"))
                    {
                        active = true;
                        break;
                    }
                }
            }
            _psynetPollTimer.Interval = active ? 10000 : 30000;
            _psynetPollTimer.Start();
        }

        LanBeaconScanner EnsureLanScannerIfConfigured()
        {
            if (_isDemo || IsDemoOrSnapshot()) return null;
            object mpObj, enObj, lanObj, portObj, prefObj, fmtObj, ttlObj, pvObj;
            var mp = _manifest.Capabilities != null && _manifest.Capabilities.TryGetValue("multiplayer", out mpObj) ? mpObj as IDictionary<string, object> : null;
            if (mp == null || !mp.TryGetValue("enabled", out enObj) || !(enObj is bool) || !(bool)enObj) return null;
            if (!mp.TryGetValue("lanDiscovery", out lanObj)) return null;
            var lan = lanObj as IDictionary<string, object>;
            if (lan == null) return null;
            if (!lan.TryGetValue("port", out portObj) || !MiniJson.IsNumber(portObj)) return null;
            int port = Convert.ToInt32(portObj, CultureInfo.InvariantCulture);
            string prefix = (lan.TryGetValue("prefix", out prefObj) && prefObj is string) ? ((string)prefObj).Trim() : "";
            if (port < 1 || port > 65535 || string.IsNullOrEmpty(prefix)) return null;
            if (_lanScanner != null) return _lanScanner;
            string fmt = (lan.TryGetValue("format", out fmtObj) && fmtObj is string && !string.IsNullOrEmpty((string)fmtObj)) ? (string)fmtObj : "version_last";
            double ttl = (lan.TryGetValue("ttlSeconds", out ttlObj) && MiniJson.IsNumber(ttlObj)) ? Convert.ToDouble(ttlObj, CultureInfo.InvariantCulture) : 6.0;
            long pv = (mp.TryGetValue("protocolVersion", out pvObj) && MiniJson.IsNumber(pvObj)) ? Math.Max(1L, Convert.ToInt64(pvObj, CultureInfo.InvariantCulture)) : 1L;
            var scanner = new LanBeaconScanner(port, prefix, fmt, ttl, pv);
            scanner.Start();
            _lanScanner = scanner;
            return scanner;
        }

        void PollPsyNetOnce()
        {
            object mpObj;
            if (_manifest.Capabilities == null || !_manifest.Capabilities.TryGetValue("multiplayer", out mpObj)) return;
            var mp = mpObj as IDictionary<string, object>;
            object enObj;
            if (mp == null || !mp.TryGetValue("enabled", out enObj) || !(enObj is bool) || !(bool)enObj) return;
            if (_psynetPollInFlight) return;

            if (_launchState != "idle" || !Visible || WindowState == FormWindowState.Minimized)
            {
                ScheduleNextPsyNetPoll();
                return;
            }
            var scanner = EnsureLanScannerIfConfigured();
            var lanRooms = scanner != null ? scanner.Poll() : new List<PsyNetLobby>();
            object gidObj;
            string gameId = (mp.TryGetValue("psynetGameId", out gidObj) && gidObj is string) ? ((string)gidObj).Trim() : "";
            if (string.IsNullOrEmpty(gameId))
            {
                _homePanel.SetPlayersOnline("");
                if (lanRooms.Count > 0 && _browserPage != null)
                    RenderBrowserLobbies(lanRooms, "");
                ScheduleNextPsyNetPoll();
                return;
            }
            _psynetPollInFlight = true;
            long pv = 1;
            object pvObj;
            if (mp.TryGetValue("protocolVersion", out pvObj) && MiniJson.IsNumber(pvObj))
                pv = Math.Max(1L, Convert.ToInt64(pvObj, CultureInfo.InvariantCulture));

            object lrObj;
            bool localFromAdapter = mp.TryGetValue("localRoomsFromAdapter", out lrObj) && (lrObj is bool) && (bool)lrObj;
            var caps = _manifest.Capabilities;
            string dataDir = _session.DataDir;
            string gameDir = _session.GameDir;
            string serverOverride = _session.GetPsyNetServerOverride();
            var runner = _runner;
            var t = new System.Threading.Thread(() =>
            {
                var localRooms = new List<PsyNetLobby>(lanRooms);
                if (localFromAdapter && runner != null)
                {
                    try
                    {
                        var payload = new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            { "gameId", gameId },
                            { "protocolVersion", pv },
                        };
                        var ares = runner.Invoke("list_local_rooms", gameDir, dataDir, new Dictionary<string, object>(), payload, null, null);
                        object roomsObj;
                        if (ares.Ok && ares.Result != null && ares.Result.TryGetValue("rooms", out roomsObj))
                            localRooms = HostingIO.MergeLobbies(localRooms, HostingIO.ParseLocalRooms(roomsObj, (int)pv));
                    }
                    catch (Exception) { }
                }

                var ep = PsyNetClient.DiscoverServer(caps, dataDir, null, null, serverOverride);
                if (ep == null)
                {
                    try
                    {
                        if (!IsDisposed && IsHandleCreated)
                        {
                            BeginInvoke((Action)(() =>
                            {
                                _psynetPollInFlight = false;
                                _browserRelayEndpoint = null;
                                _homePanel.SetPlayersOnline("");
                                if (_browserPage != null)
                                    RenderBrowserLobbies(localRooms, localRooms.Count == 0 ? Ui("ui.psynet.offline") : "");
                                ScheduleNextPsyNetPoll();
                            }));
                        }
                        else
                        {
                            _psynetPollInFlight = false;
                        }
                    }
                    catch (Exception) { _psynetPollInFlight = false; }
                    return;
                }
                var res = PsyNetClient.ListLobbies(ep.Host, ep.Port, gameId, 1.5, pv);
                try
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke((Action)(() =>
                        {
                            _psynetPollInFlight = false;
                            if (res.Ok)
                            {
                                _browserRelayEndpoint = ep;
                                int count = HostingIO.ComputePlayersOnline(res.Lobbies);
                                _homePanel.SetPlayersOnline(HostingIO.FormatPlayersOnline(_manifest, count));
                                if (_browserPage != null)
                                    RenderBrowserLobbies(HostingIO.MergeLobbies(res.Lobbies, localRooms), "");
                            }
                            else
                            {
                                _browserRelayEndpoint = null;
                                _homePanel.SetPlayersOnline("");
                                if (_browserPage != null)
                                {
                                    string errStatus = "";
                                    if (localRooms.Count == 0)
                                    {
                                        string key = !string.IsNullOrEmpty(res.ErrorStringKey) ? res.ErrorStringKey : PsyNetClient.ErrorKeyForCode(res.ErrorCode ?? "offline");
                                        errStatus = Ui(key).Replace("{min_version}", res.MinVersion ?? "");
                                    }
                                    RenderBrowserLobbies(localRooms, errStatus);
                                }
                            }
                            ScheduleNextPsyNetPoll();
                        }));
                    }
                    else
                    {
                        _psynetPollInFlight = false;
                    }
                }
                catch (Exception) { _psynetPollInFlight = false; }
            });
            t.IsBackground = true;
            t.Start();
        }

        void ExportHostingSetup()
        {
            var ctx = _session.BuildHostingContext() ?? new Dictionary<string, object>();
            bool hasSecrets = !string.IsNullOrEmpty(_session.GetHostingRoomCode()) || !string.IsNullOrEmpty(_session.GetHostingPassword());
            bool includeSecrets = false;
            if (hasSecrets)
            {
                includeSecrets = MessageBox.Show(this, Ui("ui.hosting.include_secrets_prompt"), Ui("ui.hosting.export_setup"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
            }
            using (var dlg = new SaveFileDialog { FileName = "hosting-setup.json", Filter = "JSON (*.json)|*.json" })
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    try
                    {
                        byte[] bytes = HostingIO.ExportSetupBytes(_manifest, ctx, includeSecrets, _session.GetHostingRoomCode(), _session.GetHostingPassword());
                        AtomicFiles.WriteText(dlg.FileName, System.Text.Encoding.UTF8.GetString(bytes));
                    }
                    catch (InvalidOperationException) { }
                }
            }
        }

        void ImportHostingSetup()
        {
            using (var dlg = new OpenFileDialog { Filter = "JSON (*.json)|*.json" })
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    try
                    {
                        var fi = new FileInfo(dlg.FileName);
                        if (!fi.Exists || fi.Length > HostingIO.MaxBytes)
                        {
                            SetStatus(Ui("ui.hosting.import_failed").Replace("{reason}", fi.Exists ? "file_too_large" : "not_found"));
                            return;
                        }
                        byte[] raw = File.ReadAllBytes(dlg.FileName);
                        var imp = HostingIO.ImportSetup(_manifest, raw);
                        if (!imp.Ok)
                        {
                            SetStatus(Ui("ui.hosting.import_failed").Replace("{reason}", string.IsNullOrEmpty(imp.Error) ? "invalid" : imp.Error));
                            return;
                        }
                        if (imp.Mode != null) _session.SetHostingMode(imp.Mode, false);
                        if (imp.World != null) _session.SetHostingWorld(imp.World, false);
                        if (imp.RoomName != null) _session.SetHostingRoomName(imp.RoomName, false);
                        if (imp.Visibility != null) _session.SetHostingVisibility(imp.Visibility, false);
                        if (imp.Port.HasValue) _session.SetHostingPort(imp.Port.Value, false);
                        if (imp.SaveSlot != null) _session.SetHostingSaveSlot(imp.SaveSlot, false);
                        if (imp.RoomCode != null) _session.SetHostingRoomCode(imp.RoomCode);
                        if (imp.Password != null) _session.SetHostingPassword(imp.Password);
                        foreach (var kv in imp.Rules)
                            _session.SetHostingRule(kv.Key, kv.Value, false);
                        _session.JsonStore.Save();
                        RebuildHostingPage(true);
                        if (imp.SkippedFields.Count > 0)
                            SetStatus(ManifestLoader.UiText(_manifest.UiStrings, "ui.hosting.import_skipped", new KeyValuePair<string, string>("fields", string.Join(", ", imp.SkippedFields.ToArray()))));
                    }
                    catch (Exception ex)
                    {
                        SetStatus(Ui("ui.hosting.import_failed").Replace("{reason}", ex.Message));
                    }
                }
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_psynetPollTimer != null)
            {
                _psynetPollTimer.Stop();
                _psynetPollTimer.Dispose();
                _psynetPollTimer = null;
            }
            if (_discordListener != null)
            {
                _discordListener.Stop();
                _discordListener = null;
            }
            if (_lanScanner != null)
            {
                _lanScanner.Stop();
                _lanScanner = null;
            }
            _procTimer.Stop();
            _procTimer.Dispose();
            base.OnFormClosed(e);
        }
    }
}
