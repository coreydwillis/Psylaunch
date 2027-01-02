// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;
using Psylaunch.Shell;

namespace Psylaunch.Setup
{
    sealed class SetupCheckBox : CheckBox
    {
        bool _hover;

        public SetupCheckBox()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            Font = Theme.Body;
            Height = Theme.S(26);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            int box = Theme.S(18);
            int by = (Height - box) / 2;
            var rect = new RectangleF(0, by, box, box);
            Color fill = Checked
                ? (_hover ? Theme.AccentHover : Theme.Accent)
                : (_hover ? Theme.ControlHover : Theme.Control);
            Color? stroke = Checked ? (Color?)null : Theme.StrongStroke;
            Theme.DrawSurface(e.Graphics, rect, Theme.ControlRadius, fill, stroke);
            if (Checked)
            {
                SmoothingMode sm = e.Graphics.SmoothingMode;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var pen = new Pen(Theme.OnAccent, Math.Max(1.6f, 1.8f * Theme.Scale)))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    e.Graphics.DrawLines(pen, new[]
                    {
                        new PointF(box * 0.24f, by + box * 0.52f),
                        new PointF(box * 0.44f, by + box * 0.72f),
                        new PointF(box * 0.78f, by + box * 0.30f),
                    });
                }
                e.Graphics.SmoothingMode = sm;
            }
            var textRect = new Rectangle(box + Theme.S(10), 0, Math.Max(10, Width - box - Theme.S(10)), Height);
            TextRenderer.DrawText(
                e.Graphics,
                Text,
                Font,
                textRect,
                Enabled ? Theme.Text : Theme.TextDisabled,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    sealed class SetupForm : Form
    {
        readonly SetupConfig _cfg;
        readonly FluentTextBox _pathBox;
        readonly InfoBar _statusBar;
        readonly SetupCheckBox _chkDesktop;
        readonly SetupCheckBox _chkStart;
        readonly Panel _logCard;
        readonly TextBox _logBox;
        readonly FluentButton _btnInstall;
        readonly FluentButton _btnUninstall;
        readonly FluentButton _btnClose;
        readonly FluentButton _btnLaunch;
        readonly Panel _optionsCard;
        readonly Panel _bottomBar;
        readonly InkLabel _optionsHead;
        readonly InkLabel _noteLbl;
        readonly Icon _appIcon;

        public SetupForm(SetupConfig cfg, string initialDir)
        {
            _cfg = cfg;
            string windowTitle = _cfg.FormatString("ui.setup.window_title");
            Text = windowTitle;
            try
            {
                _appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (_appIcon != null) Icon = _appIcon;
            }
            catch (Exception) { }

            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Window;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;

            int w = Theme.S(680);
            int h = Theme.S(560);
            int m = Theme.S(20);
            ClientSize = new Size(w, h);

            var hero = new Panel { Bounds = new Rectangle(m, m, w - 2 * m, Theme.S(88)) };
            Color heroStart = Theme.TryParseHex(_cfg.HeroStart) ?? Theme.Hex(0x1b2838);
            Color heroEnd = Theme.TryParseHex(_cfg.HeroEnd) ?? Theme.Hex(0x0f172a);
            string heroSub = _cfg.FormatString("ui.setup.subtitle");
            hero.Paint += (s, e) =>
            {
                var rect = hero.ClientRectangle;
                using (GraphicsPath gp = Theme.Round(rect, Theme.OverlayRadius))
                using (var br = new LinearGradientBrush(rect, heroStart, heroEnd, 20f))
                {
                    SmoothingMode sm = e.Graphics.SmoothingMode;
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    e.Graphics.FillPath(br, gp);
                    e.Graphics.SmoothingMode = sm;
                }
                int tx = Theme.S(20);
                if (_appIcon != null)
                {
                    int iconSize = Theme.S(48);
                    e.Graphics.DrawIcon(_appIcon, new Rectangle(tx, (rect.Height - iconSize) / 2, iconSize, iconSize));
                    tx += iconSize + Theme.S(16);
                }
                int tw = Math.Max(40, rect.Width - tx - Theme.S(16));
                int ty = Theme.S(16);
                if (!string.IsNullOrEmpty(_cfg.Eyebrow))
                {
                    TextRenderer.DrawText(e.Graphics, _cfg.Eyebrow, Theme.Caption, new Rectangle(tx, ty, tw, Theme.S(16)), Color.FromArgb(200, 248, 250, 252), TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                    ty += Theme.S(16);
                }
                TextRenderer.DrawText(e.Graphics, _cfg.AppName, Theme.Title, new Rectangle(tx, ty, tw, Theme.S(30)), Color.White, TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                ty += Theme.S(30);
                TextRenderer.DrawText(e.Graphics, heroSub, Theme.Body, new Rectangle(tx, ty, tw, Theme.S(20)), Color.FromArgb(220, 248, 250, 252), TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            };
            Controls.Add(hero);

            int y = hero.Bottom + Theme.S(18);
            string folderLabelText = _cfg.FormatString("ui.setup.install_folder");
            var folderLbl = new InkLabel
            {
                Text = folderLabelText,
                Font = Theme.BodyStrong,
                Ink = Ink.Primary,
                AutoSize = false,
                Bounds = new Rectangle(m, y, w - 2 * m, Theme.S(22)),
            };
            Controls.Add(folderLbl);

            string browseText = _cfg.FormatString("ui.setup.browse");
            var btnBrowse = new FluentButton { Text = browseText, Height = Theme.S(32) };
            btnBrowse.Width = btnBrowse.IdealWidth(104);
            btnBrowse.Location = new Point(w - m - btnBrowse.Width, y + Theme.S(24));
            btnBrowse.Click += (s, e) => Browse();
            Controls.Add(btnBrowse);

            _pathBox = new FluentTextBox
            {
                Font = Theme.Body,
                Text = string.IsNullOrEmpty(initialDir) ? _cfg.DefaultInstallDir : initialDir,
                AccessibleName = folderLabelText,
                Bounds = new Rectangle(m, y + Theme.S(24), btnBrowse.Left - Theme.S(8) - m, Theme.S(32)),
            };
            _pathBox.TextChanged += (s, e) => Revalidate();
            Controls.Add(_pathBox);

            _statusBar = new InfoBar
            {
                Bounds = new Rectangle(m, _pathBox.Bottom + Theme.S(12), w - 2 * m, Theme.S(52)),
            };
            Controls.Add(_statusBar);

            y = _statusBar.Bottom + Theme.S(16);
            string optTitle = _cfg.FormatString("ui.setup.options");
            _optionsHead = new InkLabel
            {
                Text = optTitle,
                Font = Theme.BodyStrong,
                Ink = Ink.Primary,
                AutoSize = false,
                Bounds = new Rectangle(m, y, w - 2 * m, Theme.S(22)),
            };
            Controls.Add(_optionsHead);

            _optionsCard = new Panel
            {
                BackColor = Theme.Window,
                Bounds = new Rectangle(m, _optionsHead.Bottom + Theme.S(6), w - 2 * m, Theme.S(80)),
            };
            _optionsCard.Paint += (s, e) => Theme.DrawSurface(e.Graphics, _optionsCard.ClientRectangle, Theme.OverlayRadius, Theme.Card, Theme.CardStroke);

            string uninstallText = _cfg.FormatString("ui.setup.uninstall");
            _btnUninstall = new FluentButton { Text = uninstallText, Height = Theme.S(32) };
            _btnUninstall.Width = _btnUninstall.IdealWidth(110);
            _btnUninstall.Location = new Point(_optionsCard.Width - Theme.S(14) - _btnUninstall.Width, Theme.S(14));
            _btnUninstall.Click += (s, e) => RunUninstall();
            _optionsCard.Controls.Add(_btnUninstall);

            int chkWidth = Math.Max(Theme.S(140), _btnUninstall.Left - Theme.S(28));
            _chkDesktop = new SetupCheckBox
            {
                Text = _cfg.FormatString("ui.setup.desktop_shortcut"),
                Checked = true,
                Bounds = new Rectangle(Theme.S(14), Theme.S(12), chkWidth, Theme.S(26)),
            };
            _chkStart = new SetupCheckBox
            {
                Text = _cfg.FormatString("ui.setup.start_menu_shortcut"),
                Checked = true,
                Bounds = new Rectangle(Theme.S(14), Theme.S(42), chkWidth, Theme.S(26)),
            };
            _optionsCard.Controls.Add(_chkDesktop);
            _optionsCard.Controls.Add(_chkStart);
            Controls.Add(_optionsCard);

            _noteLbl = new InkLabel
            {
                Text = _cfg.FormatString("ui.setup.note"),
                Font = Theme.Caption,
                Ink = Ink.Secondary,
                AutoSize = false,
                Bounds = new Rectangle(m, _optionsCard.Bottom + Theme.S(12), w - 2 * m, Theme.S(22)),
            };
            Controls.Add(_noteLbl);

            _bottomBar = new Panel { Bounds = new Rectangle(0, h - Theme.S(64), w, Theme.S(64)), BackColor = Theme.Window };
            _bottomBar.Paint += (s, e) =>
            {
                using (var pen = new Pen(Theme.Divider))
                    e.Graphics.DrawLine(pen, 0, 0, _bottomBar.Width, 0);
            };

            string closeText = _cfg.FormatString("ui.setup.close");
            string installText = _cfg.FormatString("ui.setup.install");
            string launchText = _cfg.FormatString("ui.setup.launch");
            _btnClose = new FluentButton { Text = closeText, Height = Theme.S(32) };
            _btnClose.Width = _btnClose.IdealWidth(104);
            _btnClose.Location = new Point(w - m - _btnClose.Width, Theme.S(16));
            _btnClose.Click += (s, e) => Close();

            _btnLaunch = new FluentButton { Text = launchText, Accent = true, Height = Theme.S(32), Visible = false };
            _btnLaunch.Width = _btnLaunch.IdealWidth(124);

            _btnInstall = new FluentButton { Text = installText, Accent = true, Height = Theme.S(32) };
            _btnInstall.Width = Math.Max(_btnInstall.IdealWidth(124), _btnLaunch.Width);
            _btnInstall.Location = new Point(_btnClose.Left - Theme.S(8) - _btnInstall.Width, Theme.S(16));
            _btnInstall.Click += (s, e) => RunInstall();
            _btnLaunch.Bounds = _btnInstall.Bounds;
            _btnLaunch.Click += (s, e) =>
            {
                LaunchInstalledApp();
                Close();
            };

            _bottomBar.Controls.Add(_btnClose);
            _bottomBar.Controls.Add(_btnInstall);
            _bottomBar.Controls.Add(_btnLaunch);
            Controls.Add(_bottomBar);

            int logTop = _noteLbl.Bottom + Theme.S(6);
            int logH = Math.Max(Theme.S(60), _bottomBar.Top - Theme.S(12) - logTop);
            _logCard = new Panel
            {
                BackColor = Theme.Window,
                Bounds = new Rectangle(m, logTop, w - 2 * m, logH),
            };
            _logCard.Paint += (s, e) => Theme.DrawSurface(e.Graphics, _logCard.ClientRectangle, Theme.ControlRadius, Theme.InputActive, Theme.ControlStroke);
            _logBox = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Theme.InputActive,
                ForeColor = Theme.Text,
                Font = Theme.Mono,
                Bounds = new Rectangle(Theme.S(8), Theme.S(6), _logCard.Width - Theme.S(16), _logCard.Height - Theme.S(12)),
            };
            _logCard.Controls.Add(_logBox);
            Controls.Add(_logCard);

            Revalidate();
            ActiveControl = _btnInstall;
        }

        string Dir
        {
            get { return (_pathBox.Text ?? "").Trim().Trim('"'); }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.StyleFrame(this);
            Theme.StyleScrollbars(_logBox);
        }

        void Browse()
        {
            string selected = FolderPicker.Pick(this, _cfg.FormatString("ui.setup.browse_prompt"), Dir, true);
            if (!string.IsNullOrEmpty(selected))
                _pathBox.Text = selected;
        }

        void Revalidate()
        {
            bool valid = !string.IsNullOrWhiteSpace(Dir) && Path.IsPathRooted(Dir);
            if (!valid)
            {
                _statusBar.Message = _cfg.FormatString("ui.setup.invalid_path");
                _btnInstall.Enabled = false;
                _btnUninstall.Visible = false;
            }
            else
            {
                bool installed = SetupInstaller.IsInstalled(_cfg, Dir);
                bool needsAdmin = !SetupInstaller.CanWrite(Dir);
                string msg = _cfg.FormatString(installed ? "ui.setup.ready_update" : "ui.setup.ready_install");
                if (needsAdmin)
                    msg += "\n" + _cfg.FormatString("ui.setup.needs_admin");
                _statusBar.Message = msg;
                _btnInstall.Enabled = true;
                _btnInstall.Text = _cfg.FormatString(installed ? "ui.setup.update" : "ui.setup.install");
                _btnUninstall.Visible = installed;
            }
            _statusBar.Invalidate();
        }

        void Log(string line)
        {
            _logBox.AppendText((line ?? "") + Environment.NewLine);
        }

        InstallOptions CurrentOptions()
        {
            return new InstallOptions
            {
                DesktopShortcut = _chkDesktop.Checked,
                StartMenuShortcut = _chkStart.Checked,
            };
        }

        void RunInstall()
        {
            if (!EnsureWritable("/install")) return;
            InstallOptions opts = CurrentOptions();
            if (RunWork(() => new SetupInstaller(_cfg, Log).Install(Dir, opts)))
            {
                _btnInstall.Visible = false;
                _btnUninstall.Visible = false;
                _btnLaunch.Visible = true;
                string okBody = _cfg.FormatString("ui.setup.installed_ok");
                MessageBox.Show(this, okBody, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        void RunUninstall()
        {
            string confirmBody = _cfg.FormatString("ui.setup.uninstall_confirm");
            if (MessageBox.Show(this, confirmBody, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            if (!EnsureWritable("/uninstall")) return;
            if (RunWork(() => new SetupInstaller(_cfg, Log).Uninstall(Dir)))
            {
                string doneBody = _cfg.FormatString("ui.setup.uninstalled_ok");
                MessageBox.Show(this, doneBody, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                Revalidate();
            }
        }

        void LaunchInstalledApp()
        {
            string exePath = Path.Combine(Dir, _cfg.ExeName);
            if (!File.Exists(exePath)) return;
            try
            {
                if (SetupInstaller.IsElevated())
                {
                    using (Process.Start(new ProcessStartInfo(WindowsFiles.Explorer, "\"" + exePath + "\"") { UseShellExecute = false })) { }
                }
                else
                {
                    using (Process.Start(new ProcessStartInfo(exePath) { WorkingDirectory = Dir, UseShellExecute = false })) { }
                }
            }
            catch (Exception) { }
        }

        bool RunWork(Action work)
        {
            Cursor = Cursors.WaitCursor;
            try
            {
                work();
                return true;
            }
            catch (Exception ex)
            {
                Log("!! " + ex.Message);
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        bool EnsureWritable(string verb)
        {
            if (SetupInstaller.CanWrite(Dir)) return true;
            if (SetupInstaller.IsElevated())
            {
                string err = _cfg.FormatString("ui.setup.cannot_write", new KeyValuePair<string, string>("path", Dir));
                MessageBox.Show(this, err, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            string args = verb + " /dir=\"" + Dir + "\"" + (verb == "/install" ? SetupProgram.OptionArgs(CurrentOptions()) : "");
            try
            {
                Process.Start(new ProcessStartInfo(Application.ExecutablePath, args) { Verb = "runas", UseShellExecute = true });
                Close();
            }
            catch (Exception) { }
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _appIcon != null)
                _appIcon.Dispose();
            base.Dispose(disposing);
        }
    }
}
