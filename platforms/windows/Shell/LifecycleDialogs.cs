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
            string whatsNew = ui != null && ui.ContainsKey("ui.update.whats_new") ? ui["ui.update.whats_new"] : "What's New";
            string openLabel = !string.IsNullOrEmpty(actionLabel)
                ? actionLabel
                : (ui != null && ui.ContainsKey("ui.update.open_release") ? ui["ui.update.open_release"] : "Open Release Page");
            string closeLabel = ui != null && ui.ContainsKey("ui.prep.close") ? ui["ui.prep.close"] : "Close";

            Text = whatsNew + " (" + update.Tag + ")";
            BackColor = Theme.Window;
            Font = Theme.Body;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;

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
            var notes = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Text = (update.Notes ?? "").Replace("\n", "\r\n"),
                BackColor = Theme.Card,
                ForeColor = Theme.Text,
                Font = Theme.Body,
                Bounds = new Rectangle(pad, title.Bottom + Theme.S(10), ClientSize.Width - pad * 2, Math.Max(Theme.S(100), ClientSize.Height - title.Bottom - Theme.S(76))),
            };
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
            Controls.Add(notes);
            Controls.Add(btnOpen);
            Controls.Add(btnClose);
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
        bool _finished;

        string Ui(string key, string fallback)
        {
            string v;
            return _ui != null && _ui.TryGetValue(key, out v) && !string.IsNullOrEmpty(v) ? v : fallback;
        }

        public PrepProgressDialog(
            PreparationCoordinator coord,
            GameAdapterRunner runner,
            string dataDir,
            IDictionary<string, object> settings,
            IList<string> secrets,
            Dictionary<string, string> ui,
            Action<string> onStatus)
        {
            _coord = coord;
            _dataDir = dataDir;
            _secrets = secrets;
            _ui = ui;
            _onStatus = onStatus;

            Text = Ui("ui.prep.title", "First-Run Preparation");
            BackColor = Theme.Window;
            Font = Theme.Body;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;

            int maxW = Math.Max(340, Screen.PrimaryScreen != null ? Screen.PrimaryScreen.WorkingArea.Width - 80 : 460);
            ClientSize = new Size(Math.Min(Theme.S(460), maxW), Theme.S(196));

            int pad = Theme.S(16);
            int w = ClientSize.Width - pad * 2;
            _stepLbl = new InkLabel
            {
                Text = Ui("ui.prep.starting", "Preparing game files..."),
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
                Text = "",
                Font = Theme.Caption,
                Ink = Ink.Secondary,
                AutoSize = false,
                Bounds = new Rectangle(pad, _bar.Bottom + Theme.S(10), w, Theme.S(40)),
            };

            _btnCancel = new FluentButton { Text = Ui("ui.prep.cancel", "Cancel"), Accent = true };
            _btnCancel.Width = _btnCancel.IdealWidth(84);
            _btnCancel.Click += (s, e) => { if (_finished) Close(); else _coord.Cancel(); };

            _btnHide = new FluentButton { Text = Ui("ui.prep.hide", "Hide") };
            _btnHide.Width = _btnHide.IdealWidth(76);
            _btnHide.Click += (s, e) => Hide();

            _btnExport = new FluentButton { Text = Ui("ui.prep.export_log", "Export Failure Log"), Visible = false };
            _btnExport.Width = _btnExport.IdealWidth(136);
            _btnExport.Click += (s, e) =>
            {
                string outPath = Path.Combine(_dataDir, "prepare-failure.log");
                _coord.ExportFailureLog(outPath, _secrets);
                if (_onStatus != null) _onStatus(Ui("ui.prep.export_log", "Export Failure Log") + ": prepare-failure.log");
            };

            int by = ClientSize.Height - pad - Theme.S(32);
            _btnCancel.SetBounds(ClientSize.Width - pad - _btnCancel.Width, by, _btnCancel.Width, Theme.S(32));
            _btnHide.SetBounds(_btnCancel.Left - Theme.S(8) - _btnHide.Width, by, _btnHide.Width, Theme.S(32));
            _btnExport.SetBounds(pad, by, Math.Min(_btnExport.Width, Math.Max(Theme.S(80), _btnHide.Left - pad - Theme.S(8))), Theme.S(32));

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
                    var res = _coord.Run(runner, settings, null, _secrets, null, (frac, msg, step) =>
                    {
                        if (IsDisposed || !IsHandleCreated) return;
                        try
                        {
                            BeginInvoke((Action)(() =>
                            {
                                int pct = Math.Max(0, Math.Min(100, (int)Math.Round(frac * 100.0)));
                                _bar.Value = pct;
                                if (!string.IsNullOrEmpty(step)) _stepLbl.Text = step;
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
                            if (res.Ok)
                            {
                                _bar.Value = 100;
                                if (_onStatus != null) _onStatus(Ui("ui.home.status.ready", "Ready to launch"));
                                Close();
                            }
                            else if (res.Canceled)
                            {
                                if (_onStatus != null) _onStatus(Ui("ui.prep.canceled", "Preparation canceled"));
                                Close();
                            }
                            else
                            {
                                _stepLbl.Text = Ui("ui.prep.failed", "Preparation failed");
                                _msgLbl.Text = res.ErrorMessage;
                                _btnExport.Visible = true;
                                _btnCancel.Text = Ui("ui.prep.close", "Close");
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
