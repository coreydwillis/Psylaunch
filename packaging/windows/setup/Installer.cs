// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

// Windows DLLs come from System32, never from the directory this binary runs from (e.g. Downloads).
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace Psylaunch.Setup
{
    public sealed class InstallOptions
    {
        public bool DesktopShortcut = true;
        public bool StartMenuShortcut = true;
    }

    static class WindowsFiles
    {
        public static string Explorer
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"); }
        }

        public static string SystemFile(string name)
        {
            return Path.Combine(Environment.SystemDirectory, name);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern bool DeleteFile(string path);

        public static void Unblock(string path)
        {
            try { DeleteFile(path + ":Zone.Identifier"); }
            catch (Exception) { }
        }
    }

    sealed class FolderLock : IDisposable
    {
        const uint ListDirectory = 0x1;
        const uint ReadAttributes = 0x80;
        const uint ShareReadWrite = 0x3; // no FILE_SHARE_DELETE so parent folders cannot be swapped
        const uint OpenExisting = 3;
        const uint BackupSemantics = 0x02000000;
        const uint OpenReparsePoint = 0x00200000;
        const int FileAttributeTagInfo = 9;
        const int FileNotFound = 2;
        const int PathNotFound = 3;
        const int AccessDenied = 5;
        const uint NameSurrogate = 0x20000000; // symlinks and junctions

        [StructLayout(LayoutKind.Sequential)]
        struct AttributeTag
        {
            public uint Attributes;
            public uint Tag;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(
            string name,
            uint access,
            uint share,
            IntPtr security,
            uint disposition,
            uint flags,
            IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandleEx(
            SafeFileHandle file,
            int infoClass,
            out AttributeTag info,
            uint size);

        readonly List<KeyValuePair<string, SafeFileHandle>> _held = new List<KeyValuePair<string, SafeFileHandle>>();

        public FolderLock(string folder)
        {
            try
            {
                foreach (string part in Chain(folder))
                {
                    SafeFileHandle handle = Open(part);
                    if (handle == null)
                    {
                        Directory.CreateDirectory(part);
                        handle = Open(part);
                        if (handle == null)
                            throw new DirectoryNotFoundException("Could not create " + part);
                    }
                    _held.Add(new KeyValuePair<string, SafeFileHandle>(part, handle));
                    RejectLink(part, handle);
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Verify()
        {
            for (int i = 0; i < _held.Count; i++)
                RejectLink(_held[i].Key, _held[i].Value);
        }

        public void Dispose()
        {
            for (int i = _held.Count - 1; i >= 0; i--)
                _held[i].Value.Dispose();
            _held.Clear();
        }

        public static void RejectLinks(string path)
        {
            foreach (string part in Chain(path))
            {
                using (SafeFileHandle handle = Open(part))
                {
                    if (handle == null) return;
                    RejectLink(part, handle);
                }
            }
        }

        static IEnumerable<string> Chain(string path)
        {
            var parts = new Stack<string>();
            for (string p = Path.GetFullPath(path).TrimEnd('\\'); !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
                parts.Push(p.EndsWith(":", StringComparison.Ordinal) ? p + "\\" : p);
            return parts;
        }

        static SafeFileHandle Open(string path)
        {
            foreach (uint access in new[] { ListDirectory | ReadAttributes, ReadAttributes })
            {
                SafeFileHandle handle = CreateFile(
                    path,
                    access,
                    ShareReadWrite,
                    IntPtr.Zero,
                    OpenExisting,
                    BackupSemantics | OpenReparsePoint,
                    IntPtr.Zero);
                if (!handle.IsInvalid) return handle;
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                if (error == FileNotFound || error == PathNotFound) return null;
                if (error != AccessDenied || access == ReadAttributes)
                    throw new IOException("Could not check " + path, new Win32Exception(error));
            }
            return null;
        }

        static void RejectLink(string path, SafeFileHandle handle)
        {
            AttributeTag info;
            if (!GetFileInformationByHandleEx(handle, FileAttributeTagInfo, out info, (uint)Marshal.SizeOf(typeof(AttributeTag))))
                throw new IOException("Could not check " + path, new Win32Exception(Marshal.GetLastWin32Error()));
            if ((info.Attributes & (uint)FileAttributes.ReparsePoint) != 0 && (info.Tag & NameSurrogate) != 0)
                throw new InvalidDataException("The install path goes through a symbolic link or junction: " + path);
        }
    }

    static class FileUtil
    {
        public static void WriteAtomic(string path, byte[] data)
        {
            string full = Path.GetFullPath(path);
            using (var folders = new FolderLock(Path.GetDirectoryName(full)))
            {
                string tmp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
                var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                try
                {
                    using (stream)
                    {
                        folders.Verify();
                        stream.Write(data, 0, data.Length);
                    }
                    FolderLock.RejectLinks(full);
                    if (File.Exists(full))
                    {
                        File.SetAttributes(full, FileAttributes.Normal);
                        File.Replace(tmp, full, null);
                    }
                    else
                    {
                        File.Move(tmp, full);
                    }
                }
                finally
                {
                    if (File.Exists(tmp))
                    {
                        try { File.Delete(tmp); }
                        catch (Exception) { }
                    }
                }
            }
        }
    }

    static class Shortcut
    {
        static void SetProp(object target, string name, object value)
        {
            target.GetType().InvokeMember(name, BindingFlags.SetProperty, null, target, new[] { value });
        }

        static object GetProp(object target, string name)
        {
            return target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, null);
        }

        public static void Create(string lnk, string target, string workDir, string icon, string description, string arguments)
        {
            string parent = Path.GetDirectoryName(lnk);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null)
                throw new InvalidOperationException("WScript.Shell COM component is unavailable.");
            object shell = Activator.CreateInstance(shellType);
            object sc = null;
            try
            {
                sc = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                SetProp(sc, "TargetPath", target);
                SetProp(sc, "Arguments", arguments ?? "");
                SetProp(sc, "WorkingDirectory", workDir);
                SetProp(sc, "IconLocation", icon + ",0");
                SetProp(sc, "Description", description ?? "");
                sc.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
            }
            finally
            {
                if (sc != null) Marshal.FinalReleaseComObject(sc);
                Marshal.FinalReleaseComObject(shell);
            }
        }

        public static string Target(string lnk)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return "";
            object shell = Activator.CreateInstance(shellType);
            object sc = null;
            try
            {
                sc = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                object target = GetProp(sc, "TargetPath");
                return target as string ?? "";
            }
            finally
            {
                if (sc != null) Marshal.FinalReleaseComObject(sc);
                Marshal.FinalReleaseComObject(shell);
            }
        }
    }

    static class PayloadExtractor
    {
        const int ChunkBytes = 65536;

        sealed class ZipItem
        {
            public string EntryName;
            public string TargetPath;
            public ushort Method;
            public uint CompSize;
            public uint UncompSize;
            public uint LocalOffset;
        }

        static ushort ReadU16LE(byte[] buf, int offset)
        {
            return (ushort)(buf[offset] | (buf[offset + 1] << 8));
        }

        static uint ReadU32LE(byte[] buf, int offset)
        {
            return (uint)(buf[offset] | (buf[offset + 1] << 8) | (buf[offset + 2] << 16) | (buf[offset + 3] << 24));
        }

        static void ReadExact(Stream stream, byte[] buf, int count, string errMessage)
        {
            int offset = 0;
            while (offset < count)
            {
                int n = stream.Read(buf, offset, count - offset);
                if (n <= 0) throw new InvalidDataException(errMessage);
                offset += n;
            }
        }

        public static List<string> ExtractFromStream(
            Stream zipStream,
            string destDir,
            Action<string> log,
            long maxExtractedBytes = 512L * 1024 * 1024)
        {
            if (zipStream == null)
                throw new InvalidOperationException("Embedded payload is missing from this setup executable.");
            string fullRoot = Path.GetFullPath(destDir);
            string rootPrefix = fullRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

            Stream seekable = zipStream;
            MemoryStream bufferCopy = null;
            if (!zipStream.CanSeek)
            {
                bufferCopy = new MemoryStream();
                zipStream.CopyTo(bufferCopy);
                bufferCopy.Position = 0;
                seekable = bufferCopy;
            }

            try
            {
                long len = seekable.Length;
                if (len < 22)
                    throw new InvalidDataException("Invalid installer payload archive.");
                int tailSize = (int)Math.Min(len, 65557L);
                byte[] tail = new byte[tailSize];
                seekable.Seek(len - tailSize, SeekOrigin.Begin);
                ReadExact(seekable, tail, tailSize, "Truncated installer payload archive.");

                int eocdPos = -1;
                for (int i = tailSize - 22; i >= 0; i--)
                {
                    if (tail[i] == 0x50 && tail[i + 1] == 0x4b && tail[i + 2] == 0x05 && tail[i + 3] == 0x06)
                    {
                        eocdPos = i;
                        break;
                    }
                }
                if (eocdPos < 0)
                    throw new InvalidDataException("Invalid installer payload (missing central directory).");

                ushort totalEntries = ReadU16LE(tail, eocdPos + 10);
                uint cdSize = ReadU32LE(tail, eocdPos + 12);
                uint cdOffset = ReadU32LE(tail, eocdPos + 16);
                if (cdOffset == 0xffffffffu || cdSize == 0xffffffffu || totalEntries == 0xffff)
                    throw new InvalidDataException("ZIP64 payloads are not supported.");
                if ((long)cdOffset + (long)cdSize > len)
                    throw new InvalidDataException("Invalid payload central directory bounds.");

                byte[] cd = new byte[cdSize];
                seekable.Seek(cdOffset, SeekOrigin.Begin);
                ReadExact(seekable, cd, cd.Length, "Truncated payload central directory.");

                var items = new List<ZipItem>();
                var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                long headerTotal = 0;
                int pos = 0;
                for (int idx = 0; idx < totalEntries; idx++)
                {
                    if (pos + 46 > cd.Length || ReadU32LE(cd, pos) != 0x02014b50u)
                        throw new InvalidDataException("Corrupt payload central directory entry.");
                    ushort flags = ReadU16LE(cd, pos + 8);
                    ushort method = ReadU16LE(cd, pos + 10);
                    uint compSize = ReadU32LE(cd, pos + 20);
                    uint uncompSize = ReadU32LE(cd, pos + 24);
                    ushort nameLen = ReadU16LE(cd, pos + 28);
                    ushort extraLen = ReadU16LE(cd, pos + 30);
                    ushort commentLen = ReadU16LE(cd, pos + 32);
                    uint localOffset = ReadU32LE(cd, pos + 42);
                    int entryEnd = pos + 46 + nameLen + extraLen + commentLen;
                    if (entryEnd > cd.Length)
                        throw new InvalidDataException("Truncated payload entry metadata.");

                    bool utf8 = (flags & 0x0800) != 0;
                    string rawName = (utf8 ? Encoding.UTF8 : Encoding.ASCII).GetString(cd, pos + 46, nameLen).Replace('\\', '/');
                    pos = entryEnd;

                    if (string.IsNullOrEmpty(rawName) || rawName.EndsWith("/", StringComparison.Ordinal))
                        continue;

                    string target = SetupConfig.ValidatePayloadEntryPath(fullRoot, rawName);
                    FolderLock.RejectLinks(target);
                    if (!seenTargets.Add(target))
                        throw new InvalidDataException("The installer payload contains duplicate files.");
                    if (method != 0 && method != 8)
                        throw new InvalidDataException("Unsupported payload compression method for " + rawName);
                    if (headerTotal + uncompSize > maxExtractedBytes)
                        throw new InvalidDataException("Installer payload exceeds maximum extracted size.");
                    headerTotal += uncompSize;

                    items.Add(new ZipItem
                    {
                        EntryName = rawName,
                        TargetPath = target,
                        Method = method,
                        CompSize = compSize,
                        UncompSize = uncompSize,
                        LocalOffset = localOffset,
                    });
                }

                var installed = new List<string>(items.Count);
                long extractedTotal = 0;
                byte[] lh = new byte[30];
                byte[] chunk = new byte[ChunkBytes];
                for (int i = 0; i < items.Count; i++)
                {
                    ZipItem item = items[i];
                    seekable.Seek(item.LocalOffset, SeekOrigin.Begin);
                    ReadExact(seekable, lh, 30, "Truncated payload local header.");
                    if (ReadU32LE(lh, 0) != 0x04034b50u)
                        throw new InvalidDataException("Corrupt payload local header for " + item.EntryName);
                    ushort lhNameLen = ReadU16LE(lh, 26);
                    ushort lhExtraLen = ReadU16LE(lh, 28);
                    long dataPos = (long)item.LocalOffset + 30L + lhNameLen + lhExtraLen;
                    if (dataPos + item.CompSize > len)
                        throw new InvalidDataException("Payload entry exceeds archive bounds: " + item.EntryName);

                    seekable.Seek(dataPos, SeekOrigin.Begin);
                    byte[] compData = new byte[item.CompSize];
                    ReadExact(seekable, compData, compData.Length, "Truncated payload entry data: " + item.EntryName);

                    byte[] payloadBytes;
                    if (item.Method == 0)
                    {
                        payloadBytes = compData;
                        extractedTotal += payloadBytes.Length;
                        if (extractedTotal > maxExtractedBytes)
                            throw new InvalidDataException("Installer payload exceeds maximum extracted size.");
                    }
                    else
                    {
                        using (var compMs = new MemoryStream(compData))
                        using (var ds = new DeflateStream(compMs, CompressionMode.Decompress))
                        using (var outMs = new MemoryStream())
                        {
                            int n;
                            while ((n = ds.Read(chunk, 0, chunk.Length)) > 0)
                            {
                                extractedTotal += n;
                                if (extractedTotal > maxExtractedBytes)
                                    throw new InvalidDataException("Installer payload exceeds maximum extracted size.");
                                outMs.Write(chunk, 0, n);
                            }
                            payloadBytes = outMs.ToArray();
                        }
                    }

                    if (payloadBytes.Length != item.UncompSize)
                        throw new InvalidDataException("Payload entry uncompressed size mismatch: " + item.EntryName);

                    FileUtil.WriteAtomic(item.TargetPath, payloadBytes);
                    WindowsFiles.Unblock(item.TargetPath);
                    string rel = item.TargetPath.Substring(rootPrefix.Length);
                    installed.Add(rel);
                    if (log != null) log("  + " + rel);
                }
                return installed;
            }
            finally
            {
                if (bufferCopy != null) bufferCopy.Dispose();
            }
        }
    }

    sealed class SetupInstaller
    {
        const string PayloadResource = "payload.zip";

        readonly SetupConfig _cfg;
        readonly Action<string> _log;

        public SetupInstaller(SetupConfig cfg, Action<string> log)
        {
            _cfg = cfg;
            _log = log;
        }

        public static string FindExistingInstallDir(SetupConfig cfg)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(cfg.UninstallRegistryKey))
                {
                    string loc = k == null ? null : k.GetValue("InstallLocation") as string;
                    if (!string.IsNullOrEmpty(loc) && Directory.Exists(loc))
                        return loc;
                }
            }
            catch (Exception) { }
            return null;
        }

        public static bool IsInstalled(SetupConfig cfg, string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return false;
            return File.Exists(Path.Combine(dir, cfg.ExeName));
        }

        public static bool IsAppRunning(SetupConfig cfg, string dir)
        {
            int selfPid = Process.GetCurrentProcess().Id;
            var candidateSet = new HashSet<string>(cfg.ProcessNames, StringComparer.OrdinalIgnoreCase);
            foreach (Process p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == selfPid) continue;
                    if (!candidateSet.Contains(p.ProcessName) && string.IsNullOrEmpty(dir))
                        continue;
                    string path = null;
                    try { path = p.MainModule != null ? p.MainModule.FileName : null; }
                    catch (Exception) { }
                    if (!string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(dir) && IsInside(path, dir))
                        return true;
                }
                catch (Exception) { }
                finally { p.Dispose(); }
            }
            return false;
        }

        public void Install(string dir, InstallOptions opts)
        {
            if (string.IsNullOrWhiteSpace(dir))
                throw new InvalidOperationException(_cfg.FormatString("ui.setup.invalid_path"));
            dir = Path.GetFullPath(dir);
            if (IsAppRunning(_cfg, dir))
                throw new InvalidOperationException(_cfg.FormatString("ui.setup.app_running"));

            bool update = IsInstalled(_cfg, dir);
            Log((update ? "Updating " : "Installing ") + _cfg.AppName + " v" + _cfg.Version + " in " + dir);
            string setupCopy = SetupConfig.ValidatePayloadEntryPath(dir, _cfg.SetupFileName);
            string manifestPath = SetupConfig.ValidatePayloadEntryPath(dir, _cfg.ManifestFileName);
            using (new FolderLock(dir)) { }

            List<string> installedFiles;
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream stream = asm.GetManifestResourceStream(PayloadResource))
            {
                installedFiles = PayloadExtractor.ExtractFromStream(stream, dir, _log);
            }

            string self = asm.Location;
            if (!string.IsNullOrEmpty(self) &&
                File.Exists(self) &&
                !string.Equals(Path.GetFullPath(self), Path.GetFullPath(setupCopy), StringComparison.OrdinalIgnoreCase))
            {
                FileUtil.WriteAtomic(setupCopy, File.ReadAllBytes(self));
            }
            WindowsFiles.Unblock(setupCopy);
            installedFiles.Add(_cfg.SetupFileName);

            List<string> prevLines = ReadManifestLines(manifestPath);
            List<string> dropped = SetupConfig.ComputeDroppedFiles(prevLines, installedFiles);
            for (int i = 0; i < dropped.Count; i++)
                DeleteInstalled(dir, dropped[i]);
            if (dropped.Count > 0)
                RemoveEmptyDirs(dir);

            var distinct = installedFiles.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            FileUtil.WriteAtomic(manifestPath, Encoding.UTF8.GetBytes(string.Join("\r\n", distinct.ToArray()) + "\r\n"));

            string appExe = Path.Combine(dir, _cfg.ExeName);
            string startDir = StartMenuDir();
            string startLink = Path.Combine(startDir, _cfg.ShortcutFileName);
            string uninstallLink = Path.Combine(startDir, _cfg.UninstallShortcutFileName);
            string desktopLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), _cfg.ShortcutFileName);

            if (opts.StartMenuShortcut)
            {
                Shortcut.Create(startLink, appExe, dir, appExe, _cfg.AppName, "");
                Shortcut.Create(uninstallLink, setupCopy, dir, appExe, _cfg.FormatString("ui.setup.uninstall") + " " + _cfg.AppName, "/uninstall");
                Log("Created Start Menu shortcuts.");
            }
            else
            {
                DeleteShortcut(startLink, dir);
                DeleteShortcut(uninstallLink, dir);
            }

            if (opts.DesktopShortcut)
            {
                Shortcut.Create(desktopLink, appExe, dir, appExe, _cfg.AppName, "");
                Log("Created Desktop shortcut.");
            }
            else
            {
                DeleteShortcut(desktopLink, dir);
            }

            RegisterUninstall(dir, distinct);
            RegisterUriSchemes(appExe);
            Log("Done.");
        }

        public void Uninstall(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir))
                throw new InvalidOperationException(_cfg.FormatString("ui.setup.invalid_path"));
            dir = Path.GetFullPath(dir);
            FolderLock.RejectLinks(dir);
            if (IsAppRunning(_cfg, dir))
                throw new InvalidOperationException(_cfg.FormatString("ui.setup.app_running"));

            Log("Removing " + _cfg.AppName + " from " + dir);
            string startDir = StartMenuDir();
            DeleteShortcut(Path.Combine(startDir, _cfg.ShortcutFileName), dir);
            DeleteShortcut(Path.Combine(startDir, _cfg.UninstallShortcutFileName), dir);
            DeleteShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), _cfg.ShortcutFileName), dir);

            if (Directory.Exists(dir))
            {
                using (var rootLock = new FolderLock(dir))
                {
                    var toRemove = new HashSet<string>(ReadManifestLines(Path.Combine(dir, _cfg.ManifestFileName)), StringComparer.OrdinalIgnoreCase);
                    toRemove.Add(_cfg.ExeName);
                    toRemove.Add(_cfg.SetupFileName);
                    toRemove.Add(_cfg.ManifestFileName);
                    foreach (string rel in toRemove)
                        DeleteInstalled(dir, rel);

                    rootLock.Verify();
                    RemoveEmptyDirs(dir);
                }
                FolderLock.RejectLinks(dir);
                if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                {
                    try { Directory.Delete(dir); }
                    catch (Exception) { }
                }
            }

            if (RegisteredFor(_cfg.UninstallRegistryKey, dir))
                Registry.CurrentUser.DeleteSubKeyTree(_cfg.UninstallRegistryKey, false);
            for (int i = 0; i < _cfg.UriSchemes.Count; i++)
                RemoveUriScheme(@"Software\Classes\" + _cfg.UriSchemes[i], dir);
            Log("Done.");
        }

        void Log(string line)
        {
            if (_log != null) _log(line);
        }

        static List<string> ReadManifestLines(string path)
        {
            var lines = new List<string>();
            if (!File.Exists(path)) return lines;
            foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
            {
                string trimmed = raw.Trim();
                if (trimmed.Length > 0) lines.Add(trimmed);
            }
            return lines;
        }

        void DeleteInstalled(string dir, string rel)
        {
            string target;
            try { target = SetupConfig.ValidatePayloadEntryPath(dir, rel); }
            catch (Exception) { return; }
            if (!File.Exists(target)) return;
            try
            {
                using (new FolderLock(Path.GetDirectoryName(target)))
                {
                    File.SetAttributes(target, FileAttributes.Normal);
                    File.Delete(target);
                }
                Log("  - " + rel);
            }
            catch (Exception ex)
            {
                Log("  ! " + rel + ": " + ex.Message);
            }
        }

        static void RemoveEmptyDirs(string root)
        {
            if (!Directory.Exists(root)) return;
            foreach (string sub in Directory.GetDirectories(root))
            {
                if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0)
                    continue;
                RemoveEmptyDirs(sub);
                if (!Directory.EnumerateFileSystemEntries(sub).Any())
                {
                    try { Directory.Delete(sub); }
                    catch (Exception) { }
                }
            }
        }

        public static void ShortcutsNow(SetupConfig cfg, string dir, out bool desktop, out bool startMenu)
        {
            string desk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), cfg.ShortcutFileName);
            string start = Path.Combine(StartMenuDir(), cfg.ShortcutFileName);
            desktop = File.Exists(desk) && IsInside(Shortcut.Target(desk), dir);
            startMenu = File.Exists(start) && IsInside(Shortcut.Target(start), dir);
        }

        static string StartMenuDir()
        {
            return Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        }

        void RegisterUninstall(string dir, List<string> files)
        {
            long bytes = 0;
            for (int i = 0; i < files.Count; i++)
            {
                string p = Path.Combine(dir, files[i]);
                if (File.Exists(p)) bytes += new FileInfo(p).Length;
            }
            int kb = Math.Max(512, (int)(bytes / 1024));
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(_cfg.UninstallRegistryKey))
            {
                if (k == null) return;
                string setupCopy = Path.Combine(dir, _cfg.SetupFileName);
                k.SetValue("DisplayName", _cfg.AppName);
                k.SetValue("DisplayVersion", _cfg.Version);
                k.SetValue("Publisher", string.IsNullOrEmpty(_cfg.Publisher) ? _cfg.AppName : _cfg.Publisher);
                if (!string.IsNullOrEmpty(_cfg.RepositoryUrl))
                    k.SetValue("URLInfoAbout", _cfg.RepositoryUrl);
                k.SetValue("InstallLocation", dir);
                k.SetValue("DisplayIcon", Path.Combine(dir, _cfg.ExeName));
                k.SetValue("UninstallString", "\"" + setupCopy + "\" /uninstall /dir=\"" + dir + "\"");
                k.SetValue("QuietUninstallString", "\"" + setupCopy + "\" /uninstall /silent /dir=\"" + dir + "\"");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                k.SetValue("EstimatedSize", kb, RegistryValueKind.DWord);
            }
        }

        void RegisterUriSchemes(string appExe)
        {
            for (int i = 0; i < _cfg.UriSchemes.Count; i++)
            {
                string scheme = _cfg.UriSchemes[i];
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + scheme))
                    {
                        if (k == null) continue;
                        k.SetValue("", "URL:" + _cfg.AppName + " Protocol");
                        k.SetValue("URL Protocol", "");
                        using (RegistryKey icon = k.CreateSubKey("DefaultIcon"))
                            if (icon != null) icon.SetValue("", "\"" + appExe + "\",0");
                        using (RegistryKey cmd = k.CreateSubKey(@"shell\open\command"))
                            if (cmd != null) cmd.SetValue("", "\"" + appExe + "\" \"%1\"");
                    }
                }
                catch (Exception) { }
            }
        }

        static void RemoveUriScheme(string key, string dir)
        {
            try
            {
                string command;
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(key + @"\shell\open\command"))
                    command = k == null ? null : k.GetValue("") as string;
                if (string.IsNullOrEmpty(command)) return;
                string exe = command.TrimStart('"');
                int end = exe.IndexOf('"');
                if (end > 0) exe = exe.Substring(0, end);
                if (IsInside(exe, dir))
                    Registry.CurrentUser.DeleteSubKeyTree(key, false);
            }
            catch (Exception) { }
        }

        static void DeleteShortcut(string lnk, string dir)
        {
            try
            {
                if (File.Exists(lnk) && IsInside(Shortcut.Target(lnk), dir))
                {
                    File.SetAttributes(lnk, FileAttributes.Normal);
                    File.Delete(lnk);
                }
            }
            catch (Exception) { }
        }

        static bool RegisteredFor(string key, string dir)
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(key))
                return k != null && IsInside(k.GetValue("InstallLocation") as string, dir);
        }

        static bool IsInside(string path, string dir)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(dir)) return false;
            try
            {
                string root = Path.GetFullPath(dir).TrimEnd('\\') + '\\';
                string full = Path.GetFullPath(path).TrimEnd('\\') + '\\';
                return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static bool CanWrite(string dir)
        {
            try
            {
                string target = Path.GetFullPath(dir);
                string existing = target;
                while (!Directory.Exists(existing))
                {
                    string parent = Path.GetDirectoryName(existing);
                    if (string.IsNullOrEmpty(parent) || parent == existing)
                        return false;
                    existing = parent;
                }
                string probe = Path.Combine(existing, "_psylaunch_write_test_" + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(probe, "x");
                File.Delete(probe);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static bool IsElevated()
        {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }
}
