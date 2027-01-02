// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Psylaunch.Shell;

namespace Psylaunch.Setup
{
    static class SetupProgram
    {
        const string ConfigResource = "setup-config.json";

        [STAThread]
        static int Main(string[] args)
        {
            SetupConfig cfg = null;
            SetupCliArgs cli = SetupCliArgs.Parse(args);
            try
            {
                cfg = LoadEmbeddedConfig();
                return Run(cfg, args, cli);
            }
            catch (Exception ex)
            {
                if (!cli.Silent)
                {
                    string title = cfg != null ? cfg.FormatString("ui.setup.window_title") : "Setup";
                    MessageBox.Show(null, ex.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                return 1;
            }
            finally
            {
                if (cfg != null && cli.FromTemp)
                    RemoveTemporaryCopy(cfg);
            }
        }

        static SetupConfig LoadEmbeddedConfig()
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream s = asm.GetManifestResourceStream(ConfigResource))
            {
                if (s == null)
                    throw new InvalidDataException("Embedded setup-config.json resource is missing.");
                using (var reader = new StreamReader(s, Encoding.UTF8))
                    return SetupConfig.FromJson(reader.ReadToEnd());
            }
        }

        static void RemoveTemporaryCopy(SetupConfig cfg)
        {
            try
            {
                string folder = Path.GetDirectoryName(Application.ExecutablePath);
                if (string.IsNullOrEmpty(folder)) return;
                string leaf = Path.GetFileName(folder);
                if (!leaf.StartsWith(cfg.TempFolderPrefix, StringComparison.OrdinalIgnoreCase))
                    return;
                var psi = new ProcessStartInfo(
                    WindowsFiles.SystemFile("cmd.exe"),
                    "/v:off /c ping 127.0.0.1 -n 3 >nul & del \"%SETUP_TMP%\\%SETUP_EXE%\" & rmdir \"%SETUP_TMP%\"")
                {
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    UseShellExecute = false,
                    WorkingDirectory = Environment.SystemDirectory,
                };
                psi.EnvironmentVariables["SETUP_TMP"] = folder;
                psi.EnvironmentVariables["SETUP_EXE"] = cfg.TempUninstallExe;
                using (Process.Start(psi)) { }
            }
            catch (Exception) { }
        }

        static int Run(SetupConfig cfg, string[] args, SetupCliArgs cli)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            if (!string.IsNullOrEmpty(cli.Theme))
                Theme.SetThemeOverride(cli.Theme);
            if (!string.IsNullOrEmpty(cfg.AccentColor))
                Theme.SetAccentOverride(cfg.AccentColor);

            string dir = !string.IsNullOrEmpty(cli.TargetDir)
                ? cli.TargetDir
                : (SetupInstaller.FindExistingInstallDir(cfg) ?? cfg.DefaultInstallDir);

            if (cli.WaitPid > 0)
                WaitFor(cli.WaitPid);

            // When uninstalling from inside the install folder, copy self to temp and relaunch.
            string exeDir = Path.GetFullPath(Path.GetDirectoryName(Application.ExecutablePath) ?? "").TrimEnd('\\');
            string targetDir = Path.GetFullPath(dir).TrimEnd('\\');
            if (cli.Uninstall && !cli.FromTemp && string.Equals(exeDir, targetDir, StringComparison.OrdinalIgnoreCase))
            {
                string tmpDir = Path.Combine(Path.GetTempPath(), cfg.TempFolderPrefix + Guid.NewGuid().ToString("N"));
                string tmpExe = Path.Combine(tmpDir, cfg.TempUninstallExe);
                Directory.CreateDirectory(tmpDir);
                File.Copy(Application.ExecutablePath, tmpExe);
                var forwarded = new List<string>();
                for (int i = 0; i < args.Length; i++) forwarded.Add(Quote(args[i]));
                forwarded.Add("/fromtemp");
                forwarded.Add("/dir=\"" + targetDir + "\"");
                Process.Start(new ProcessStartInfo(tmpExe, string.Join(" ", forwarded.ToArray())) { UseShellExecute = false });
                return 0;
            }

            if (cli.Silent && (cli.Install || cli.Uninstall))
            {
                if (!SetupInstaller.CanWrite(dir) && !SetupInstaller.IsElevated())
                    return TryRunElevated(args, true);
                string logPath = Path.Combine(Path.GetTempPath(), Path.ChangeExtension(cfg.SetupFileName, ".log"));
                using (var w = new StreamWriter(logPath, false, new UTF8Encoding(true)))
                {
                    try
                    {
                        var inst = new SetupInstaller(cfg, line => { w.WriteLine(line); w.Flush(); });
                        if (cli.Install)
                        {
                            inst.Install(dir, ResolveOptions(cfg, cli, dir));
                            if (cli.OpenAfter)
                                LaunchInstalled(cfg, dir);
                        }
                        else
                        {
                            inst.Uninstall(dir);
                        }
                        return 0;
                    }
                    catch (Exception ex)
                    {
                        w.WriteLine("!! " + ex);
                        return 1;
                    }
                }
            }

            string title = cfg.FormatString("ui.setup.window_title");
            if (cli.Uninstall)
            {
                string confirmBody = cfg.FormatString("ui.setup.uninstall_confirm");
                if (MessageBox.Show(null, confirmBody, title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    return 0;
                if (!SetupInstaller.CanWrite(dir) && !SetupInstaller.IsElevated())
                    return TryRunElevated(args, false);
                try
                {
                    new SetupInstaller(cfg, null).Uninstall(dir);
                    string doneBody = cfg.FormatString("ui.setup.uninstalled_ok");
                    MessageBox.Show(null, doneBody, title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }
                catch (Exception ex)
                {
                    MessageBox.Show(null, ex.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 1;
                }
            }

            if (cli.Install && !SetupInstaller.CanWrite(dir) && !SetupInstaller.IsElevated())
                return TryRunElevated(args, false);

            using (var form = new SetupForm(cfg, dir))
            {
                if (cli.Install)
                    form.Shown += (s, e) => form.BeginInvoke((Action)(() => AutoInstall(cfg, form, dir, cli)));

                if (!string.IsNullOrEmpty(cli.SnapshotDir))
                {
                    form.TopMost = true;
                    form.Shown += (s, e) =>
                    {
                        for (int n = 0; n < 10; n++)
                        {
                            Application.DoEvents();
                            Thread.Sleep(50);
                        }
                        Directory.CreateDirectory(cli.SnapshotDir);
                        using (var bmp = new Bitmap(form.Width, form.Height))
                        {
                            form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                            string name = "setup-" + (Theme.Dark ? "dark" : "light") + ".png";
                            bmp.Save(Path.Combine(cli.SnapshotDir, name), ImageFormat.Png);
                        }
                        form.Close();
                    };
                }

                Application.Run(form);
            }
            return 0;
        }

        static void AutoInstall(SetupConfig cfg, SetupForm form, string dir, SetupCliArgs cli)
        {
            try
            {
                new SetupInstaller(cfg, null).Install(dir, ResolveOptions(cfg, cli, dir));
                if (cli.OpenAfter)
                {
                    LaunchInstalled(cfg, dir);
                }
                else
                {
                    string okBody = cfg.FormatString("ui.setup.installed_ok");
                    MessageBox.Show(form, okBody, form.Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(form, ex.Message, form.Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            form.Close();
        }

        static void LaunchInstalled(SetupConfig cfg, string dir)
        {
            string exePath = Path.Combine(dir, cfg.ExeName);
            if (!File.Exists(exePath)) return;
            try
            {
                if (SetupInstaller.IsElevated())
                {
                    using (Process.Start(new ProcessStartInfo(WindowsFiles.Explorer, "\"" + exePath + "\"") { UseShellExecute = false })) { }
                }
                else
                {
                    using (Process.Start(new ProcessStartInfo(exePath) { WorkingDirectory = dir, UseShellExecute = false })) { }
                }
            }
            catch (Exception) { }
        }

        static int TryRunElevated(string[] args, bool waitForExit)
        {
            var quoted = new List<string>();
            for (int i = 0; i < args.Length; i++) quoted.Add(Quote(args[i]));
            try
            {
                using (Process proc = Process.Start(new ProcessStartInfo(Application.ExecutablePath, string.Join(" ", quoted.ToArray()))
                {
                    Verb = "runas",
                    UseShellExecute = true,
                }))
                {
                    if (proc == null) return 1;
                    if (waitForExit)
                    {
                        proc.WaitForExit();
                        return proc.ExitCode;
                    }
                    return 0;
                }
            }
            catch (Win32Exception) { return 1; }
        }

        static void WaitFor(int pid)
        {
            try
            {
                using (Process p = Process.GetProcessById(pid))
                    p.WaitForExit(60000);
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        }

        static InstallOptions ResolveOptions(SetupConfig cfg, SetupCliArgs cli, string dir)
        {
            bool update = false;
            bool desktop = true;
            bool startMenu = true;
            try
            {
                update = SetupInstaller.IsInstalled(cfg, dir);
                if (update)
                    SetupInstaller.ShortcutsNow(cfg, dir, out desktop, out startMenu);
            }
            catch (Exception) { }
            bool keep = update && cli.KeepShortcuts;
            return new InstallOptions
            {
                DesktopShortcut = !cli.NoDesktop && (!keep || desktop),
                StartMenuShortcut = !cli.NoStartMenu && (!keep || startMenu),
            };
        }

        public static string OptionArgs(InstallOptions opts)
        {
            return (opts.DesktopShortcut ? "" : " /nodesktop") + (opts.StartMenuShortcut ? "" : " /nostartmenu");
        }

        static string Quote(string a)
        {
            if (string.IsNullOrEmpty(a)) return "\"\"";
            if (a.IndexOf(' ') < 0 && a.IndexOf('"') < 0) return a;
            return "\"" + a.Replace("\"", "\\\"") + (a.EndsWith("\\", StringComparison.Ordinal) ? "\\" : "") + "\"";
        }
    }
}
