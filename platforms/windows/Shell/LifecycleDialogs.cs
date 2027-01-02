// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace Psylaunch.Shell
{
    sealed class WhatsNewDialog : Form
    {
        public WhatsNewDialog(ReleaseUpdate update, Dictionary<string, string> ui, Action openRelease, string actionLabel = null)
        {
            string whatsNew = ManifestLoader.UiText(ui, "ui.update.whats_new");
            string openLabel = !string.IsNullOrEmpty(actionLabel)
                ? actionLabel
                : (ManifestLoader.UiText(ui, "ui.update.open_release"));
            string closeLabel = ManifestLoader.UiText(ui, "ui.prep.close");

            Text = whatsNew + " (" + update.Tag + ")";
            BackColor = Theme.Window;
            Font = Theme.Body;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            Load += (s, e) => Theme.StyleFrame(this);

            int maxW = Math.Max(360, Screen.PrimaryScreen != null ? Screen.PrimaryScreen.WorkingArea.Width - 80 : 520);
            int maxH = Math.Max(280, Screen.PrimaryScreen != null ? Screen.PrimaryScreen.WorkingArea.Height - 80 : 380);
            ClientSize = new Size(Math.Min(Theme.S(500), maxW), Math.Min(Theme.S(360), maxH));

            int pad = Theme.S(16);
            var title = new InkLabel
            {
                Text = update.Title ?? update.Tag,
                Font = Theme.Subtitle,
                Ink = Ink.Primary,
                AutoSize = false,
                Bounds = new Rectangle(pad, pad, ClientSize.Width - pad * 2, Theme.S(28)),
            };
            int notesTop = title.Bottom + Theme.S(10);
            int notesH = Math.Max(Theme.S(100), ClientSize.Height - title.Bottom - Theme.S(76));
            var notesCard = new Panel
            {
                BackColor = Theme.Window,
                Bounds = new Rectangle(pad, notesTop, ClientSize.Width - pad * 2, notesH),
            };
            notesCard.Paint += (s, e) => Theme.DrawSurface(e.Graphics, notesCard.ClientRectangle, Theme.ControlRadius, Theme.Card, Theme.CardStroke);
            var notes = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                ScrollBars = ScrollBars.Vertical,
                Text = (update.Notes ?? "").Replace("\n", "\r\n"),
                BackColor = Theme.Card,
                ForeColor = Theme.Text,
                Font = Theme.Body,
                Bounds = new Rectangle(Theme.S(10), Theme.S(8), notesCard.Width - Theme.S(20), notesCard.Height - Theme.S(16)),
            };
            notesCard.Controls.Add(notes);
            var btnClose = new FluentButton { Text = closeLabel, Accent = true };
            btnClose.Width = btnClose.IdealWidth(84);
            btnClose.Click += (s, e) => Close();

            var btnOpen = new FluentButton { Text = openLabel };
            btnOpen.Width = btnOpen.IdealWidth(130);
            btnOpen.Click += (s, e) => { if (openRelease != null) openRelease(); };

            int by = ClientSize.Height - pad - Theme.S(32);
            btnClose.SetBounds(ClientSize.Width - pad - btnClose.Width, by, btnClose.Width, Theme.S(32));
            btnOpen.SetBounds(btnClose.Left - Theme.S(8) - btnOpen.Width, by, btnOpen.Width, Theme.S(32));

            Controls.Add(title);
            Controls.Add(notesCard);
            Controls.Add(btnOpen);
            Controls.Add(btnClose);
            Shown += (s, e) => { notes.SelectionLength = 0; btnClose.Focus(); };
        }
    }

    sealed class PrepProgressDialog : Form
    {
        readonly InkLabel _stepLbl;
        readonly InkLabel _msgLbl;
        readonly ProgressBar _bar;
        readonly FluentButton _btnExport;
        readonly FluentButton _btnHide;
        readonly FluentButton _btnCancel;
        readonly PreparationCoordinator _coord;
        readonly string _dataDir;
        readonly IList<string> _secrets;
        readonly Action<string> _onStatus;
        readonly Dictionary<string, string> _ui;
        readonly ResolvedManifest _manifest;
        readonly bool _allowCancel;
        readonly bool _allowHide;
        readonly Action<PreparationCompletion> _onCompleted;
        readonly bool _autoCloseOnSuccess;
        readonly Action _onSuccess;
        bool _finished;

        internal string StepText { get { return _stepLbl.Text; } }
        internal string MessageText { get { return _msgLbl.Text; } }
        internal bool CancelButtonEnabled { get { return _btnCancel.Enabled; } }
        internal string CancelButtonText { get { return _btnCancel.Text; } }
        internal bool ExportButtonVisible { get { return _btnExport.Visible; } }
        internal bool HideButtonVisible { get { return _btnHide.Visible; } }
        internal bool IsFinished { get { return _finished; } }
        internal PreparationResult LastResult { get; private set; }
        internal PreparationCompletion LastCompletion { get; private set; }

        string Ui(string key)
        {
            return ManifestLoader.UiText(_ui, key);
        }

        internal void TriggerCancelOrClose()
        {
            if (_finished) Close();
            else if (_allowCancel) _coord.Cancel();
        }

        internal void TriggerExportFailureLog()
        {
            string outPath = Path.Combine(_dataDir, "prepare-failure.log");
            _coord.ExportFailureLog(outPath, _secrets);
            if (_onStatus != null) _onStatus(Ui("ui.prep.export_log") + ": prepare-failure.log");
        }

        void UpdateExportBounds(int pad, int by)
        {
            int rightEdge = _btnHide.Visible ? _btnHide.Left : _btnCancel.Left;
            _btnExport.SetBounds(pad, by, Math.Min(_btnExport.Width, Math.Max(Theme.S(80), rightEdge - pad - Theme.S(8))), Theme.S(32));
        }

        public PrepProgressDialog(
            PreparationCoordinator coord,
            GameAdapterRunner runner,
            string dataDir,
            IDictionary<string, object> settings,
            IList<string> secrets,
            Dictionary<string, string> ui,
            Action<string> onStatus,
            ResolvedManifest manifest = null,
            bool allowCancel = true,
            bool allowHide = true,
            Action<PreparationCompletion> onCompleted = null,
            IDictionary<string, object> payload = null,
            bool autoCloseOnSuccess = false,
            Action onSuccess = null)
        {
            _coord = coord;
            _dataDir = dataDir;
            _secrets = secrets;
            _ui = ui;
            _onStatus = onStatus;
            _manifest = manifest;
            _allowCancel = allowCancel;
            _allowHide = allowHide;
            _onCompleted = onCompleted;
            _autoCloseOnSuccess = autoCloseOnSuccess;
            _onSuccess = onSuccess;

            Text = Ui("ui.prep.title");
            BackColor = Theme.Window;
            Font = Theme.Body;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            Load += (s, e) => Theme.StyleFrame(this);
            FormClosing += (s, e) =>
            {
                if (!_finished)
                {
                    if (!_allowCancel && e.CloseReason == CloseReason.UserClosing)
                    {
                        e.Cancel = true;
                        return;
                    }
                    if (_allowCancel) _coord.Cancel();
                }
            };

            int maxW = Math.Max(340, Screen.PrimaryScreen != null ? Screen.PrimaryScreen.WorkingArea.Width - 80 : 460);
            ClientSize = new Size(Math.Min(Theme.S(460), maxW), Theme.S(208));

            int pad = Theme.S(16);
            int w = ClientSize.Width - pad * 2;
            _stepLbl = new InkLabel
            {
                Text = Ui("ui.prep.starting"),
                Font = Theme.BodyStrong,
                Ink = Ink.Primary,
                AutoSize = false,
                Bounds = new Rectangle(pad, pad, w, Theme.S(24)),
            };
            _bar = new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Value = 0,
                Bounds = new Rectangle(pad, _stepLbl.Bottom + Theme.S(10), w, Theme.S(22)),
            };
            _msgLbl = new InkLabel
            {
                Text = _allowCancel ? "" : Ui("ui.prep.cannot_cancel"),
                Font = Theme.Caption,
                Ink = Ink.Secondary,
                AutoSize = false,
                Bounds = new Rectangle(pad, _bar.Bottom + Theme.S(10), w, Theme.S(50)),
            };

            _btnCancel = new FluentButton { Text = Ui("ui.prep.cancel"), Accent = true, Enabled = _allowCancel };
            _btnCancel.Width = _btnCancel.IdealWidth(84);
            _btnCancel.Click += (s, e) => TriggerCancelOrClose();

            _btnHide = new FluentButton { Text = Ui("ui.prep.hide"), Visible = _allowHide };
            _btnHide.Width = _btnHide.IdealWidth(76);
            _btnHide.Click += (s, e) => Hide();

            _btnExport = new FluentButton { Text = Ui("ui.prep.export_log"), Visible = false };
            _btnExport.Width = _btnExport.IdealWidth(136);
            _btnExport.Click += (s, e) => TriggerExportFailureLog();

            int by = ClientSize.Height - pad - Theme.S(32);
            _btnCancel.SetBounds(ClientSize.Width - pad - _btnCancel.Width, by, _btnCancel.Width, Theme.S(32));
            _btnHide.SetBounds(_btnCancel.Left - Theme.S(8) - _btnHide.Width, by, _btnHide.Width, Theme.S(32));
            UpdateExportBounds(pad, by);

            Controls.Add(_stepLbl);
            Controls.Add(_bar);
            Controls.Add(_msgLbl);
            Controls.Add(_btnExport);
            Controls.Add(_btnHide);
            Controls.Add(_btnCancel);

            Shown += (s, e) =>
            {
                var worker = new Thread(() =>
                {
                    var res = _coord.Run(runner, settings, payload, _secrets, null, (frac, msg, step) =>
                    {
                        if (IsDisposed || !IsHandleCreated) return;
                        try
                        {
                            BeginInvoke((Action)(() =>
                            {
                                int pct = Math.Max(0, Math.Min(100, (int)Math.Round(frac * 100.0)));
                                _bar.Value = pct;
                                if (!string.IsNullOrEmpty(step)) _stepLbl.Text = step;
                                if (!_allowCancel && string.IsNullOrEmpty(msg))
                                    _msgLbl.Text = Ui("ui.prep.cannot_cancel");
                                else
                                    _msgLbl.Text = msg ?? "";
                            }));
                        }
                        catch { }
                    });
                    if (IsDisposed || !IsHandleCreated) return;
                    try
                    {
                        BeginInvoke((Action)(() =>
                        {
                            _finished = true;
                            LastResult = res;
                            if (res.Ok)
                            {
                                _bar.Value = 100;
                                var comp = _manifest != null
                                    ? PreparationCoordinator.ResolveCompletion(res, _manifest)
                                    : new PreparationCompletion();
                                LastCompletion = comp;
                                if (_onCompleted != null) _onCompleted(comp);
                                string statusText = comp.InvalidGameDir
                                    ? Ui("ui.prep.invalid_game_dir")
                                    : (!string.IsNullOrEmpty(comp.Message) ? comp.Message : Ui("ui.home.status.ready"));
                                if (_autoCloseOnSuccess && !comp.InvalidGameDir)
                                {
                                    if (_onStatus != null) _onStatus(statusText);
                                    Close();
                                    if (_onSuccess != null) _onSuccess();
                                }
                                else if (!string.IsNullOrEmpty(comp.Message) || comp.InvalidGameDir)
                                {
                                    _stepLbl.Text = Ui("ui.prep.complete");
                                    _msgLbl.Text = statusText;
                                    _btnHide.Visible = false;
                                    _btnCancel.Text = Ui("ui.prep.close");
                                    _btnCancel.Enabled = true;
                                    if (!Visible) Show();
                                    if (_onStatus != null) _onStatus(statusText);
                                    if (!comp.InvalidGameDir && _onSuccess != null) _onSuccess();
                                }
                                else
                                {
                                    if (_onStatus != null) _onStatus(statusText);
                                    Close();
                                    if (_onSuccess != null) _onSuccess();
                                }
                            }
                            else if (res.Canceled)
                            {
                                if (_onStatus != null) _onStatus(Ui("ui.prep.canceled"));
                                Close();
                            }
                            else
                            {
                                _stepLbl.Text = Ui("ui.prep.failed");
                                _msgLbl.Text = res.ErrorMessage;
                                _btnHide.Visible = false;
                                UpdateExportBounds(pad, by);
                                _btnExport.Visible = true;
                                _btnCancel.Text = Ui("ui.prep.close");
                                _btnCancel.Enabled = true;
                                if (!Visible) Show();
                            }
                        }));
                    }
                    catch { }
                }) { IsBackground = true };
                worker.Start();
            };
        }
    }
}
