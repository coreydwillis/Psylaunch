// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Psylaunch
{
    public sealed class ModConflictSummary
    {
        public string ModId { get; set; }
        public List<string> ConflictFiles { get; set; }
        public Dictionary<string, string> OverriddenBy { get; set; }
        public int WinningCount { get; set; }
        public int OverriddenCount { get; set; }

        public ModConflictSummary()
        {
            ModId = "";
            ConflictFiles = new List<string>();
            OverriddenBy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public sealed class ModPackageInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Version { get; set; }
        public string Author { get; set; }
        public string Description { get; set; }
        public string ThumbnailPath { get; set; }
        public List<string> RelFiles { get; set; }
        public bool Enabled { get; set; }

        public ModPackageInfo()
        {
            Id = "";
            Name = "";
            Version = "";
            Author = "";
            Description = "";
            RelFiles = new List<string>();
            Enabled = true;
        }
    }

    public sealed class ModImportResult
    {
        public ModPackageInfo Mod { get; set; }
        public int FileCount { get; set; }
        public long TotalBytes { get; set; }
    }

    public sealed class ModSuspensionResult
    {
        public int SuspendedCount { get; set; }
        public int RestoredCount { get; set; }
        public List<string> ControlIds { get; set; }
        public List<string> ModIds { get; set; }

        public ModSuspensionResult()
        {
            ControlIds = new List<string>();
            ModIds = new List<string>();
        }
    }

    public sealed class StagedAddonEntry
    {
        public string RelPath { get; set; }
        public bool ExistedBefore { get; set; }
        public string OriginalSha256 { get; set; }
        public string InstalledSha256 { get; set; }
        public long Size { get; set; }

        public StagedAddonEntry()
        {
            RelPath = "";
            OriginalSha256 = "";
            InstalledSha256 = "";
        }
    }

    public sealed class StagedAddonRecord
    {
        public string Id { get; set; }
        public string Version { get; set; }
        public string InstalledAtUtc { get; set; }
        public int FileCount { get; set; }
        public long TotalBytes { get; set; }
        public List<StagedAddonEntry> Entries { get; set; }

        public StagedAddonRecord()
        {
            Id = "";
            Version = "";
            InstalledAtUtc = "";
            Entries = new List<StagedAddonEntry>();
        }
    }

    public sealed class AddonInstallResult
    {
        public string Id { get; set; }
        public int FileCount { get; set; }
        public long TotalBytes { get; set; }
        public int RecoveredCount { get; set; }

        public AddonInstallResult()
        {
            Id = "";
        }
    }

    public static class StagedAddonInstaller
    {
        internal static readonly Regex IdRegex = new Regex(@"^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled);
        static readonly Regex DriveRegex = new Regex(@"^[A-Za-z]:", RegexOptions.Compiled);
        static readonly Regex Sha256Regex = new Regex(@"^[0-9a-f]{64}$", RegexOptions.Compiled);
        static readonly HashSet<string> ReservedDeviceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        internal static string ValidateId(string rawId, string label)
        {
            string aid = (rawId ?? "").Trim();
            if (aid.IndexOf("..", StringComparison.Ordinal) >= 0 || !IdRegex.IsMatch(aid))
                throw new ManifestException("Invalid " + label + " id: " + rawId);
            return aid;
        }

        public static bool IsUnsafeRelativePath(string rel)
        {
            if (string.IsNullOrEmpty(rel) || rel.IndexOf('\0') >= 0) return true;
            string norm = rel.Replace('\\', '/');
            if (norm.StartsWith("/", StringComparison.Ordinal) || DriveRegex.IsMatch(norm)) return true;
            string[] parts = norm.Split('/');
            for (int i = 0; i < parts.Length; i++)
            {
                string seg = parts[i];
                if (seg.Length == 0 || seg == "." || seg == "..") return true;
                if (seg.IndexOf(':') >= 0) return true;
                int dot = seg.IndexOf('.');
                string stem = (dot >= 0 ? seg.Substring(0, dot) : seg).Trim();
                if (ReservedDeviceNames.Contains(stem)) return true;
                if (seg.EndsWith(" ", StringComparison.Ordinal) || seg.EndsWith(".", StringComparison.Ordinal)) return true;
            }
            return false;
        }

        internal static string NormalizeRelSlashes(string rel)
        {
            string[] raw = rel.Replace('\\', '/').Split('/');
            var parts = new List<string>(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                if (raw[i].Length > 0 && raw[i] != ".") parts.Add(raw[i]);
            }
            return string.Join("/", parts.ToArray());
        }

        internal static bool IsReparseOrUnreadable(string path)
        {
            try
            {
                return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return true; }
        }

        internal static string EnsureNoReparseChain(string rootDir, string candidate, bool allowRootEqual)
        {
            string root = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string cand = Path.GetFullPath(candidate);
            if (IsReparseOrUnreadable(root))
                throw new ManifestException("Refusing reparse point directory: " + Path.GetFileName(root));
            string candTrim = cand.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(candTrim, root, StringComparison.OrdinalIgnoreCase))
            {
                if (!allowRootEqual) throw new ManifestException("Path must reference a child inside root directory.");
                return root;
            }
            string prefix = root + Path.DirectorySeparatorChar;
            if (!cand.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new ManifestException("Path escapes root directory: " + Path.GetFileName(cand));
            string rel = cand.Substring(prefix.Length);
            string cur = root;
            string[] parts = rel.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                cur = Path.Combine(cur, parts[i]);
                if (IsReparseOrUnreadable(cur))
                    throw new ManifestException("Refusing reparse point path: " + parts[i]);
            }
            return Path.GetFullPath(cur);
        }

        internal static string Sha256File(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
            {
                byte[] hash = sha.ComputeHash(fs);
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        internal static void AtomicWriteBytes(string target, byte[] data)
        {
            string dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = Path.Combine(dir ?? ".", "." + Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
            try
            {
                File.WriteAllBytes(tmp, data);
                if (File.Exists(target)) File.Replace(tmp, target, null, true);
                else File.Move(tmp, target);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
        }

        internal static void AtomicWriteJson(string target, IDictionary<string, object> obj)
        {
            string text = MiniJson.Write(obj, true) + "\n";
            AtomicWriteBytes(target, Encoding.UTF8.GetBytes(text));
        }

        internal static void AtomicCopyFile(string src, string dest)
        {
            string dir = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = Path.Combine(dir ?? ".", "." + Path.GetFileName(dest) + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
            try
            {
                File.Copy(src, tmp, true);
                if (File.Exists(dest)) File.Replace(tmp, dest, null, true);
                else File.Move(tmp, dest);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
        }

        internal static long RequiredDiskBytes(long totalBytes)
        {
            long clamped = totalBytes < 0 ? 0L : totalBytes;
            if (clamped > long.MaxValue / 22L) return long.MaxValue;
            long req = (clamped * 22L + 9L) / 10L;
            return req < 1L ? 1L : req;
        }

        internal static long FreeDiskBytes(string path)
        {
            string probe = Path.GetFullPath(path);
            while (!Directory.Exists(probe) && !File.Exists(probe))
            {
                string parent = Path.GetDirectoryName(probe);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, probe, StringComparison.OrdinalIgnoreCase)) break;
                probe = parent;
            }
            string root = Path.GetPathRoot(probe);
            if (string.IsNullOrEmpty(root)) return long.MaxValue;
            try
            {
                var di = new DriveInfo(root);
                return di.AvailableFreeSpace;
            }
            catch
            {
                return long.MaxValue;
            }
        }

        internal static string FormatBytes(long numBytes)
        {
            double val = numBytes < 0 ? 0.0 : numBytes;
            string[] units = { "B", "KB", "MB", "GB" };
            for (int i = 0; i < units.Length; i++)
            {
                if (val < 1024.0 || i == units.Length - 1)
                    return i == 0
                        ? ((long)val).ToString(CultureInfo.InvariantCulture) + " B"
                        : val.ToString("0.0", CultureInfo.InvariantCulture) + " " + units[i];
                val /= 1024.0;
            }
            return numBytes.ToString(CultureInfo.InvariantCulture) + " B";
        }

        static void PruneEmptyParents(string startDir, string stopRoot)
        {
            string root = Path.GetFullPath(stopRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string cur = Path.GetFullPath(startDir);
            while (true)
            {
                string curTrim = cur.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (string.Equals(curTrim, root, StringComparison.OrdinalIgnoreCase)) break;
                if (!cur.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) break;
                if (IsReparseOrUnreadable(cur)) break;
                try
                {
                    if (Directory.GetFileSystemEntries(cur).Length == 0) Directory.Delete(cur, false);
                    else break;
                }
                catch
                {
                    break;
                }
                string parent = Path.GetDirectoryName(cur);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, cur, StringComparison.OrdinalIgnoreCase)) break;
                cur = parent;
            }
        }

        public static string AddonsRoot(string dataDir)
        {
            string dd = Path.GetFullPath(dataDir);
            if (IsReparseOrUnreadable(dd)) throw new ManifestException("Refusing reparse point data directory.");
            string root = Path.Combine(dd, "addons");
            if (IsReparseOrUnreadable(root)) throw new ManifestException("Refusing reparse point addons directory.");
            return root;
        }

        static string JournalPath(string dataDir)
        {
            return Path.Combine(AddonsRoot(dataDir), "journal.json");
        }

        static string InstalledRoot(string dataDir)
        {
            string inst = Path.Combine(AddonsRoot(dataDir), "installed");
            if (IsReparseOrUnreadable(inst)) throw new ManifestException("Refusing reparse point addons/installed directory.");
            return inst;
        }

        static StagedAddonEntry ParseEntry(IDictionary<string, object> d)
        {
            if (d == null) return null;
            object relO, exO, oShaO, iShaO, szO;
            if (!d.TryGetValue("relPath", out relO) || !(relO is string)) return null;
            if (!d.TryGetValue("existedBefore", out exO) || !(exO is bool)) return null;
            if (!d.TryGetValue("originalSha256", out oShaO) || !(oShaO is string)) return null;
            if (!d.TryGetValue("installedSha256", out iShaO) || !(iShaO is string)) return null;
            if (!d.TryGetValue("size", out szO) || !MiniJson.IsNumber(szO)) return null;
            string rel = (string)relO;
            bool existed = (bool)exO;
            string origSha = ((string)oShaO).ToLowerInvariant();
            string instSha = ((string)iShaO).ToLowerInvariant();
            long size = Convert.ToInt64(szO, CultureInfo.InvariantCulture);
            if (size < 0 || IsUnsafeRelativePath(rel)) return null;
            if (existed && !Sha256Regex.IsMatch(origSha)) return null;
            if (!Sha256Regex.IsMatch(instSha)) return null;
            return new StagedAddonEntry
            {
                RelPath = NormalizeRelSlashes(rel),
                ExistedBefore = existed,
                OriginalSha256 = origSha,
                InstalledSha256 = instSha,
                Size = size,
            };
        }

        static StagedAddonRecord ParseRecord(IDictionary<string, object> doc, string expectedId, bool strict)
        {
            object idO, verO, atO, entriesO, fcO, tbO;
            if (doc == null || !doc.TryGetValue("id", out idO) || !(idO is string)) return null;
            string aid = (string)idO;
            if (aid.IndexOf("..", StringComparison.Ordinal) >= 0 || !IdRegex.IsMatch(aid)) return null;
            if (expectedId != null && !string.Equals(aid, expectedId, StringComparison.Ordinal)) return null;
            if (!doc.TryGetValue("entries", out entriesO)) return null;
            var rawList = entriesO as IList<object>;
            if (rawList == null) return null;
            var entries = new List<StagedAddonEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < rawList.Count; i++)
            {
                var parsed = ParseEntry(rawList[i] as IDictionary<string, object>);
                if (parsed == null)
                {
                    if (strict) return null;
                    continue;
                }
                if (!seen.Add(parsed.RelPath))
                {
                    if (strict) return null;
                    continue;
                }
                entries.Add(parsed);
            }
            int fileCount;
            if (doc.TryGetValue("fileCount", out fcO) && MiniJson.IsNumber(fcO))
                fileCount = Convert.ToInt32(fcO, CultureInfo.InvariantCulture);
            else if (strict)
                return null;
            else
                fileCount = entries.Count;
            if (strict && fileCount != entries.Count) return null;
            long totalBytes = 0;
            if (doc.TryGetValue("totalBytes", out tbO) && MiniJson.IsNumber(tbO))
                totalBytes = Math.Max(0L, Convert.ToInt64(tbO, CultureInfo.InvariantCulture));
            else
                for (int i = 0; i < entries.Count; i++) totalBytes += entries[i].Size;
            return new StagedAddonRecord
            {
                Id = aid,
                Version = doc.TryGetValue("version", out verO) && verO is string ? (string)verO : "",
                InstalledAtUtc = doc.TryGetValue("installedAtUtc", out atO) && atO is string ? (string)atO : "",
                FileCount = fileCount,
                TotalBytes = totalBytes,
                Entries = entries,
            };
        }

        public static List<StagedAddonRecord> ListInstalledAddons(string dataDir)
        {
            var found = new List<StagedAddonRecord>();
            string inst = InstalledRoot(dataDir);
            if (!Directory.Exists(inst))
            {
                if (File.Exists(inst) || IsReparseOrUnreadable(inst))
                    throw new ManifestException("Installed add-on directory is invalid, a reparse point, or unreadable.");
                return found;
            }
            string[] dirs;
            try { dirs = Directory.GetDirectories(inst); }
            catch (Exception ex) { throw new ManifestException("Failed to read installed add-on directory: " + ex.Message); }
            Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < dirs.Length; i++)
            {
                string child = dirs[i];
                string name = Path.GetFileName(child);
                if (name.StartsWith(".", StringComparison.Ordinal) || IsReparseOrUnreadable(child)) continue;
                if (name.IndexOf("..", StringComparison.Ordinal) >= 0 || !IdRegex.IsMatch(name)) continue;
                string meta = Path.Combine(child, "manifest.json");
                if (IsReparseOrUnreadable(meta) || !File.Exists(meta))
                    throw new ManifestException("Missing or invalid add-on manifest for '" + name + "'.");
                IDictionary<string, object> doc;
                try
                {
                    doc = MiniJson.Parse(File.ReadAllText(meta, Encoding.UTF8)) as IDictionary<string, object>;
                }
                catch (Exception ex)
                {
                    throw new ManifestException("Corrupt add-on manifest for '" + name + "': " + ex.Message);
                }
                var rec = ParseRecord(doc, name, true);
                if (rec == null)
                    throw new ManifestException("Corrupt or incomplete add-on manifest for '" + name + "'.");
                found.Add(rec);
            }
            return found;
        }

        static int RestoreEntries(IList<StagedAddonEntry> entries, string backupDir, string gameDir, bool verifyInstalled = false)
        {
            string gd = Path.GetFullPath(gameDir);
            if (IsReparseOrUnreadable(gd) || !Directory.Exists(gd))
                throw new ManifestException("Game directory is invalid or a reparse point.");
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (IsUnsafeRelativePath(entry.RelPath))
                    throw new ManifestException("Unsafe add-on entry path: " + entry.RelPath);
                if (entry.ExistedBefore)
                {
                    string bak = Path.Combine(backupDir, entry.RelPath.Replace('/', Path.DirectorySeparatorChar));
                    EnsureNoReparseChain(backupDir, bak, false);
                    if (!File.Exists(bak))
                        throw new ManifestException("Missing add-on backup file: " + entry.RelPath);
                    if (!string.Equals(Sha256File(bak), entry.OriginalSha256, StringComparison.Ordinal))
                        throw new ManifestException("Add-on backup checksum mismatch: " + entry.RelPath);
                }
                if (verifyInstalled)
                {
                    string dest = Path.Combine(gd, entry.RelPath.Replace('/', Path.DirectorySeparatorChar));
                    EnsureNoReparseChain(gd, dest, false);
                    if (entry.ExistedBefore)
                    {
                        if (!File.Exists(dest))
                            throw new ManifestException("Add-on destination file was modified externally: " + entry.RelPath);
                        string curSha = Sha256File(dest);
                        if (!string.Equals(curSha, entry.InstalledSha256, StringComparison.Ordinal) &&
                            !string.Equals(curSha, entry.OriginalSha256, StringComparison.Ordinal))
                            throw new ManifestException("Add-on destination file was modified externally: " + entry.RelPath);
                    }
                    else if (File.Exists(dest) || Directory.Exists(dest))
                    {
                        if (Directory.Exists(dest) || !string.Equals(Sha256File(dest), entry.InstalledSha256, StringComparison.Ordinal))
                            throw new ManifestException("Add-on destination file was modified externally: " + entry.RelPath);
                    }
                }
            }
            int restored = 0;
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                var entry = entries[i];
                string dest = Path.Combine(gd, entry.RelPath.Replace('/', Path.DirectorySeparatorChar));
                EnsureNoReparseChain(gd, dest, false);
                if (entry.ExistedBefore)
                {
                    string bak = Path.Combine(backupDir, entry.RelPath.Replace('/', Path.DirectorySeparatorChar));
                    AtomicCopyFile(bak, dest);
                    restored++;
                }
                else if (File.Exists(dest) || Directory.Exists(dest))
                {
                    if (Directory.Exists(dest))
                        throw new ManifestException("Refusing to delete directory during add-on restore: " + entry.RelPath);
                    File.Delete(dest);
                    PruneEmptyParents(Path.GetDirectoryName(dest), gd);
                    restored++;
                }
            }
            return restored;
        }

        public static AddonInstallResult RecoverInterruptedAddon(string dataDir, string gameDir)
        {
            string jpath = JournalPath(dataDir);
            if (!File.Exists(jpath))
            {
                if (IsReparseOrUnreadable(jpath)) throw new ManifestException("Refusing reparse point add-on journal.");
                return null;
            }
            if (IsReparseOrUnreadable(jpath)) throw new ManifestException("Refusing reparse point add-on journal.");
            IDictionary<string, object> doc;
            try
            {
                doc = MiniJson.Parse(File.ReadAllText(jpath, Encoding.UTF8)) as IDictionary<string, object>;
            }
            catch (Exception ex)
            {
                throw new ManifestException("Corrupt add-on journal.json: " + ex.Message);
            }
            var rec = ParseRecord(doc, null, true);
            if (rec == null) throw new ManifestException("Invalid add-on journal record.");
            string addonDir = Path.Combine(InstalledRoot(dataDir), rec.Id);
            EnsureNoReparseChain(AddonsRoot(dataDir), addonDir, false);
            object phaseObj;
            string phase = doc.TryGetValue("phase", out phaseObj) ? phaseObj as string : null;
            if (string.Equals(phase, "committed", StringComparison.Ordinal))
            {
                if (File.Exists(jpath)) File.Delete(jpath);
                return new AddonInstallResult
                {
                    Id = rec.Id,
                    FileCount = rec.FileCount,
                    TotalBytes = rec.TotalBytes,
                    RecoveredCount = 0,
                };
            }
            if (string.Equals(phase, "installing", StringComparison.Ordinal))
            {
                string meta = Path.Combine(addonDir, "manifest.json");
                if (File.Exists(meta) || Directory.Exists(meta) || IsReparseOrUnreadable(meta))
                {
                    if (IsReparseOrUnreadable(meta) || !File.Exists(meta))
                        throw new ManifestException("Refusing reparse point or invalid add-on manifest during recovery.");
                    IDictionary<string, object> mdoc;
                    try { mdoc = MiniJson.Parse(File.ReadAllText(meta, Encoding.UTF8)) as IDictionary<string, object>; }
                    catch (Exception ex) { throw new ManifestException("Corrupt add-on manifest during recovery for '" + rec.Id + "': " + ex.Message); }
                    if (ParseRecord(mdoc, rec.Id, true) == null)
                        throw new ManifestException("Corrupt or incomplete add-on manifest during recovery for '" + rec.Id + "'.");
                    if (File.Exists(jpath)) File.Delete(jpath);
                    return new AddonInstallResult
                    {
                        Id = rec.Id,
                        FileCount = rec.FileCount,
                        TotalBytes = rec.TotalBytes,
                        RecoveredCount = 0,
                    };
                }
            }
            bool skipRestore = string.Equals(phase, "restored", StringComparison.Ordinal) || string.Equals(phase, "preparing", StringComparison.Ordinal);
            int restored = 0;
            if (!skipRestore)
            {
                restored = RestoreEntries(
                    rec.Entries,
                    Path.Combine(addonDir, "backups"),
                    gameDir,
                    string.Equals(phase, "removing", StringComparison.Ordinal));
                doc["phase"] = "restored";
                AtomicWriteJson(jpath, doc);
            }
            if (Directory.Exists(addonDir) && !IsReparseOrUnreadable(addonDir)) Directory.Delete(addonDir, true);
            if (File.Exists(jpath)) File.Delete(jpath);
            return new AddonInstallResult
            {
                Id = rec.Id,
                FileCount = rec.FileCount,
                TotalBytes = rec.TotalBytes,
                RecoveredCount = restored,
            };
        }

        static void CollectFilesStrict(string rootDir, string curDir, List<KeyValuePair<string, string>> outFiles, HashSet<string> seenLow)
        {
            string[] dirs = Directory.GetDirectories(curDir);
            Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < dirs.Length; i++)
            {
                if (IsReparseOrUnreadable(dirs[i]))
                    throw new ManifestException("Refusing reparse point inside add-on source: " + Path.GetFileName(dirs[i]));
                CollectFilesStrict(rootDir, dirs[i], outFiles, seenLow);
            }
            string[] files = Directory.GetFiles(curDir);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            string rootPrefix = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            for (int i = 0; i < files.Length; i++)
            {
                string fp = files[i];
                if (IsReparseOrUnreadable(fp))
                    throw new ManifestException("Refusing reparse point inside add-on source: " + Path.GetFileName(fp));
                string rel = NormalizeRelSlashes(Path.GetFullPath(fp).Substring(rootPrefix.Length));
                if (IsUnsafeRelativePath(rel))
                    throw new ManifestException("Unsafe add-on source path: " + rel);
                if (!seenLow.Add(rel))
                    throw new ManifestException("Duplicate add-on file path (case-insensitive): " + rel);
                outFiles.Add(new KeyValuePair<string, string>(rel, fp));
            }
        }

        public static AddonInstallResult InstallStagedAddon(
            string addonId,
            string version,
            string sourceDir,
            string gameDir,
            string dataDir,
            bool allowConflict = false,
            long? availableBytesOverride = null)
        {
            string aid = ValidateId(addonId, "add-on");
            string jpath = JournalPath(dataDir);
            if (File.Exists(jpath) || IsReparseOrUnreadable(jpath))
                throw new ManifestException("An interrupted add-on transaction must be recovered first.");
            string gd = Path.GetFullPath(gameDir);
            string src = Path.GetFullPath(sourceDir);
            if (IsReparseOrUnreadable(gd) || !Directory.Exists(gd))
                throw new ManifestException("Game directory is invalid or a reparse point.");
            if (IsReparseOrUnreadable(src) || !Directory.Exists(src))
                throw new ManifestException("Add-on source directory is invalid or a reparse point.");
            string instRoot = InstalledRoot(dataDir);
            string addonDir = Path.Combine(instRoot, aid);
            if (Directory.Exists(addonDir) || File.Exists(addonDir) || IsReparseOrUnreadable(addonDir))
                throw new ManifestException("Add-on '" + aid + "' is already installed.");

            var payload = new List<KeyValuePair<string, string>>();
            CollectFilesStrict(src, src, payload, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            if (payload.Count == 0)
                throw new ManifestException("Add-on source directory contains no files.");

            if (!allowConflict)
            {
                var claims = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var existing = ListInstalledAddons(dataDir);
                for (int i = 0; i < existing.Count; i++)
                {
                    var rec = existing[i];
                    for (int j = 0; j < rec.Entries.Count; j++)
                        claims[rec.Entries[j].RelPath] = rec.Id;
                }
                for (int i = 0; i < payload.Count; i++)
                {
                    string other;
                    if (claims.TryGetValue(payload[i].Key, out other))
                        throw new ManifestException("Add-on " + aid + " conflicts with installed add-on " + other + " on " + payload[i].Key + ".");
                }
            }

            long payloadBytes = 0;
            long backupBytes = 0;
            var entries = new List<StagedAddonEntry>(payload.Count);
            for (int i = 0; i < payload.Count; i++)
            {
                string rel = payload[i].Key;
                string srcFile = payload[i].Value;
                string dest = Path.Combine(gd, rel.Replace('/', Path.DirectorySeparatorChar));
                EnsureNoReparseChain(gd, dest, false);
                long sz = new FileInfo(srcFile).Length;
                payloadBytes += sz;
                bool existed = File.Exists(dest);
                if (Directory.Exists(dest))
                    throw new ManifestException("Cannot overwrite directory with add-on file: " + rel);
                string origSha = "";
                if (existed)
                {
                    backupBytes += new FileInfo(dest).Length;
                    origSha = Sha256File(dest);
                }
                entries.Add(new StagedAddonEntry
                {
                    RelPath = rel,
                    ExistedBefore = existed,
                    OriginalSha256 = origSha,
                    InstalledSha256 = Sha256File(srcFile),
                    Size = sz,
                });
            }

            long reqBytes = RequiredDiskBytes(payloadBytes + backupBytes);
            long avail = availableBytesOverride.HasValue
                ? availableBytesOverride.Value
                : Math.Min(FreeDiskBytes(dataDir), FreeDiskBytes(gd));
            if (avail < reqBytes)
                throw new ManifestException("Not enough disk space to install add-on (" + FormatBytes(reqBytes) + " needed, " + FormatBytes(avail) + " available).");

            var serializedEntries = new List<object>(entries.Count);
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                serializedEntries.Add(new Dictionary<string, object>
                {
                    { "relPath", e.RelPath },
                    { "existedBefore", e.ExistedBefore },
                    { "originalSha256", e.OriginalSha256 },
                    { "installedSha256", e.InstalledSha256 },
                    { "size", e.Size },
                });
            }
            var doc = new Dictionary<string, object>
            {
                { "id", aid },
                { "version", version ?? "" },
                { "installedAtUtc", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) },
                { "phase", "preparing" },
                { "fileCount", entries.Count },
                { "totalBytes", payloadBytes },
                { "entries", serializedEntries },
            };
            AtomicWriteJson(jpath, doc);
            string backupDir = Path.Combine(addonDir, "backups");
            try
            {
                Directory.CreateDirectory(backupDir);
                for (int i = 0; i < entries.Count; i++)
                {
                    var e = entries[i];
                    if (!e.ExistedBefore) continue;
                    string srcOrig = Path.Combine(gd, e.RelPath.Replace('/', Path.DirectorySeparatorChar));
                    string bak = Path.Combine(backupDir, e.RelPath.Replace('/', Path.DirectorySeparatorChar));
                    EnsureNoReparseChain(backupDir, bak, false);
                    AtomicCopyFile(srcOrig, bak);
                    if (!string.Equals(Sha256File(bak), e.OriginalSha256, StringComparison.Ordinal))
                        throw new ManifestException("Backup checksum verification failed for " + e.RelPath + ".");
                }
                doc["phase"] = "installing";
                AtomicWriteJson(jpath, doc);
            }
            catch
            {
                try { if (Directory.Exists(addonDir)) Directory.Delete(addonDir, true); } catch { }
                if (!Directory.Exists(addonDir) && !IsReparseOrUnreadable(addonDir))
                {
                    try { if (File.Exists(jpath)) File.Delete(jpath); } catch { }
                }
                throw;
            }

            bool committed = false;
            try
            {
                for (int i = 0; i < payload.Count; i++)
                {
                    string rel = payload[i].Key;
                    string srcFile = payload[i].Value;
                    string dest = Path.Combine(gd, rel.Replace('/', Path.DirectorySeparatorChar));
                    EnsureNoReparseChain(gd, dest, false);
                    AtomicCopyFile(srcFile, dest);
                    if (!string.Equals(Sha256File(dest), entries[i].InstalledSha256, StringComparison.Ordinal))
                        throw new ManifestException("Installed checksum verification failed for " + rel + ".");
                }
                var manifestDoc = new Dictionary<string, object>(doc);
                manifestDoc.Remove("phase");
                AtomicWriteJson(Path.Combine(addonDir, "manifest.json"), manifestDoc);
                committed = true;
                doc["phase"] = "committed";
                AtomicWriteJson(jpath, doc);
                if (File.Exists(jpath)) File.Delete(jpath);
            }
            catch
            {
                if (!committed)
                {
                    try
                    {
                        RestoreEntries(entries, backupDir, gd);
                        doc["phase"] = "restored";
                        AtomicWriteJson(jpath, doc);
                        if (Directory.Exists(addonDir) && !IsReparseOrUnreadable(addonDir)) Directory.Delete(addonDir, true);
                        if (File.Exists(jpath)) File.Delete(jpath);
                    }
                    catch { }
                }
                throw;
            }
            return new AddonInstallResult { Id = aid, FileCount = entries.Count, TotalBytes = payloadBytes };
        }

        public static AddonInstallResult RemoveStagedAddon(string addonId, string gameDir, string dataDir)
        {
            string aid = ValidateId(addonId, "add-on");
            string jpath = JournalPath(dataDir);
            if (File.Exists(jpath) || IsReparseOrUnreadable(jpath))
                throw new ManifestException("An interrupted add-on transaction must be recovered first.");
            string addonDir = Path.Combine(InstalledRoot(dataDir), aid);
            EnsureNoReparseChain(AddonsRoot(dataDir), addonDir, false);
            string meta = Path.Combine(addonDir, "manifest.json");
            if (!File.Exists(meta) || IsReparseOrUnreadable(meta))
                throw new ManifestException("Add-on '" + aid + "' is not installed.");
            IDictionary<string, object> doc;
            try { doc = MiniJson.Parse(File.ReadAllText(meta, Encoding.UTF8)) as IDictionary<string, object>; }
            catch (Exception ex) { throw new ManifestException("Corrupt add-on manifest for '" + aid + "': " + ex.Message); }
            var rec = ParseRecord(doc, aid, true);
            if (rec == null) throw new ManifestException("Corrupt or incomplete add-on manifest for '" + aid + "'.");

            var myPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < rec.Entries.Count; i++) myPaths.Add(rec.Entries[i].RelPath);
            var all = ListInstalledAddons(dataDir);
            for (int i = 0; i < all.Count; i++)
            {
                if (string.Equals(all[i].Id, aid, StringComparison.Ordinal)) continue;
                for (int j = 0; j < all[i].Entries.Count; j++)
                {
                    if (myPaths.Contains(all[i].Entries[j].RelPath))
                        throw new ManifestException("Add-on " + aid + " conflicts with installed add-on " + all[i].Id + " on " + all[i].Entries[j].RelPath + ".");
                }
            }

            doc["phase"] = "removing";
            AtomicWriteJson(jpath, doc);
            int restored = RestoreEntries(rec.Entries, Path.Combine(addonDir, "backups"), gameDir, true);
            doc["phase"] = "restored";
            AtomicWriteJson(jpath, doc);
            Directory.Delete(addonDir, true);
            if (File.Exists(jpath)) File.Delete(jpath);
            return new AddonInstallResult
            {
                Id = rec.Id,
                FileCount = rec.FileCount,
                TotalBytes = rec.TotalBytes,
                RecoveredCount = restored,
            };
        }
    }

    public static class ModManager
    {
        const long DefaultMaxModZipBytes = 512L * 1024 * 1024;
        const long MinMaxModZipBytes = 1024L * 1024;
        const long MaxMaxModZipBytes = 2L * 1024 * 1024 * 1024;
        const long MaxMetadataBytes = 1024L * 1024;
        static readonly string[] DefaultThumbnails = { "thumbnail.png", "preview.png", "icon.png" };
        static readonly HashSet<string> ImageExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".webp" };
        static readonly HashSet<string> IgnoredFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "mod.json", ".ds_store", "thumbs.db" };

        sealed class BoundedReadStream : Stream
        {
            readonly Stream _inner;
            readonly long _total;
            long _remaining;

            public BoundedReadStream(Stream inner, long length)
            {
                _inner = inner;
                _total = length;
                _remaining = length;
            }

            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { return _total; } }
            public override long Position
            {
                get { return _total - _remaining; }
                set { throw new NotSupportedException(); }
            }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_remaining <= 0) return 0;
                int toRead = (int)Math.Min(count, _remaining);
                int n = _inner.Read(buffer, offset, toRead);
                if (n <= 0) throw new ManifestException("Truncated zip entry payload.");
                _remaining -= n;
                return n;
            }
        }

        static IDictionary<string, object> ModsCap(ResolvedManifest manifest)
        {
            object raw;
            if (manifest != null && manifest.Capabilities != null && manifest.Capabilities.TryGetValue("mods", out raw))
                return raw as IDictionary<string, object>;
            return null;
        }

        public static long MaxModZipBytes(ResolvedManifest manifest)
        {
            var cap = ModsCap(manifest);
            object raw;
            if (cap != null && cap.TryGetValue("maxZipBytes", out raw) && MiniJson.IsNumber(raw))
            {
                long v = Convert.ToInt64(raw, CultureInfo.InvariantCulture);
                if (v < MinMaxModZipBytes) return MinMaxModZipBytes;
                if (v > MaxMaxModZipBytes) return MaxMaxModZipBytes;
                return v;
            }
            return DefaultMaxModZipBytes;
        }

        public static string ModsRoot(string gameDir, ResolvedManifest manifest)
        {
            string gd = Path.GetFullPath(gameDir);
            if (StagedAddonInstaller.IsReparseOrUnreadable(gd))
                throw new ManifestException("Refusing reparse point game directory.");
            var cap = ModsCap(manifest);
            object rawDir;
            string rel = cap != null && cap.TryGetValue("modsDir", out rawDir) && rawDir is string && !string.IsNullOrWhiteSpace((string)rawDir)
                ? ((string)rawDir).Trim() : "mods";
            if (StagedAddonInstaller.IsUnsafeRelativePath(rel))
                throw new ManifestException("Unsafe capabilities.mods.modsDir: " + rel);
            string cand = Path.Combine(gd, StagedAddonInstaller.NormalizeRelSlashes(rel).Replace('/', Path.DirectorySeparatorChar));
            return StagedAddonInstaller.EnsureNoReparseChain(gd, cand, false);
        }

        static void CollectModFiles(string modRoot, string curDir, List<string> outFiles)
        {
            string[] dirs = Directory.GetDirectories(curDir);
            Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < dirs.Length; i++)
            {
                if (StagedAddonInstaller.IsReparseOrUnreadable(dirs[i])) continue;
                CollectModFiles(modRoot, dirs[i], outFiles);
            }
            string[] files = Directory.GetFiles(curDir);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            string rootPrefix = Path.GetFullPath(modRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            for (int i = 0; i < files.Length; i++)
            {
                if (StagedAddonInstaller.IsReparseOrUnreadable(files[i])) continue;
                string rel = StagedAddonInstaller.NormalizeRelSlashes(Path.GetFullPath(files[i]).Substring(rootPrefix.Length));
                string fname = Path.GetFileName(files[i]);
                if (IgnoredFiles.Contains(rel) || IgnoredFiles.Contains(fname)) continue;
                outFiles.Add(rel);
            }
        }

        static ModPackageInfo LoadSingleMod(string modDir, string modId)
        {
            var info = new ModPackageInfo { Id = modId, Name = modId, Enabled = true };
            string thumbRel = null;
            string metaPath = Path.Combine(modDir, "mod.json");
            if (File.Exists(metaPath) || StagedAddonInstaller.IsReparseOrUnreadable(metaPath))
            {
                if (StagedAddonInstaller.IsReparseOrUnreadable(metaPath))
                    throw new ManifestException("Refusing reparse point mod.json in " + modId);
                if (new FileInfo(metaPath).Length <= MaxMetadataBytes)
                {
                    try
                    {
                        var raw = MiniJson.Parse(File.ReadAllText(metaPath, Encoding.UTF8)) as IDictionary<string, object>;
                        if (raw != null)
                        {
                            object v;
                            if (raw.TryGetValue("name", out v) && v is string && !string.IsNullOrWhiteSpace((string)v)) info.Name = ((string)v).Trim();
                            if (raw.TryGetValue("version", out v) && v is string) info.Version = ((string)v).Trim();
                            if (raw.TryGetValue("author", out v) && v is string) info.Author = ((string)v).Trim();
                            if (raw.TryGetValue("description", out v) && v is string) info.Description = ((string)v).Trim();
                            if (raw.TryGetValue("thumbnail", out v) && v is string && !string.IsNullOrWhiteSpace((string)v)) thumbRel = ((string)v).Trim();
                        }
                    }
                    catch { }
                }
            }
            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(thumbRel) && !StagedAddonInstaller.IsUnsafeRelativePath(thumbRel))
                candidates.Add(StagedAddonInstaller.NormalizeRelSlashes(thumbRel));
            candidates.AddRange(DefaultThumbnails);
            for (int i = 0; i < candidates.Count; i++)
            {
                string ext = Path.GetExtension(candidates[i]);
                if (!ImageExts.Contains(ext)) continue;
                try
                {
                    string p = Path.Combine(modDir, candidates[i].Replace('/', Path.DirectorySeparatorChar));
                    p = StagedAddonInstaller.EnsureNoReparseChain(modDir, p, false);
                    if (File.Exists(p)) { info.ThumbnailPath = p; break; }
                }
                catch { }
            }
            CollectModFiles(modDir, modDir, info.RelFiles);
            info.RelFiles.Sort(StringComparer.OrdinalIgnoreCase);
            return info;
        }

        public static List<ModPackageInfo> DiscoverMods(string gameDir, ResolvedManifest manifest)
        {
            var found = new List<ModPackageInfo>();
            string root = ModsRoot(gameDir, manifest);
            if (!Directory.Exists(root)) return found;
            if (StagedAddonInstaller.IsReparseOrUnreadable(root))
                throw new ManifestException("Mods directory is not a valid regular directory.");
            string[] dirs;
            try { dirs = Directory.GetDirectories(root); }
            catch { return found; }
            Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < dirs.Length; i++)
            {
                string child = dirs[i];
                string name = Path.GetFileName(child);
                if (name.StartsWith(".", StringComparison.Ordinal) || StagedAddonInstaller.IsReparseOrUnreadable(child)) continue;
                if (name.IndexOf("..", StringComparison.Ordinal) >= 0 || !StagedAddonInstaller.IdRegex.IsMatch(name)) continue;
                try { found.Add(LoadSingleMod(child, name)); }
                catch { }
            }
            return found;
        }

        public static Dictionary<string, ModConflictSummary> ComputeModConflicts(IList<ModPackageInfo> modsInLoadOrder)
        {
            var claims = new Dictionary<string, List<KeyValuePair<string, string>>>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < modsInLoadOrder.Count; i++)
            {
                var mod = modsInLoadOrder[i];
                if (!mod.Enabled) continue;
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int j = 0; j < mod.RelFiles.Count; j++)
                {
                    string norm = StagedAddonInstaller.NormalizeRelSlashes(mod.RelFiles[j]);
                    if (norm.Length == 0 || !seen.Add(norm)) continue;
                    List<KeyValuePair<string, string>> list;
                    if (!claims.TryGetValue(norm, out list))
                    {
                        list = new List<KeyValuePair<string, string>>();
                        claims[norm] = list;
                    }
                    list.Add(new KeyValuePair<string, string>(mod.Id, norm));
                }
            }
            var conflictFiles = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var overriddenBy = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            var winCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < modsInLoadOrder.Count; i++)
            {
                string id = modsInLoadOrder[i].Id;
                conflictFiles[id] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                overriddenBy[id] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                winCounts[id] = 0;
            }
            foreach (var kv in claims)
            {
                var list = kv.Value;
                if (list.Count < 2) continue;
                string winnerId = list[0].Key;
                string winnerRel = list[0].Value;
                conflictFiles[winnerId].Add(winnerRel);
                winCounts[winnerId] = winCounts[winnerId] + 1;
                for (int k = 1; k < list.Count; k++)
                {
                    string loserId = list[k].Key;
                    string loserRel = list[k].Value;
                    conflictFiles[loserId].Add(loserRel);
                    overriddenBy[loserId][loserRel] = winnerId;
                }
            }
            var result = new Dictionary<string, ModConflictSummary>(StringComparer.Ordinal);
            for (int i = 0; i < modsInLoadOrder.Count; i++)
            {
                string id = modsInLoadOrder[i].Id;
                var cf = new List<string>(conflictFiles[id]);
                cf.Sort(StringComparer.OrdinalIgnoreCase);
                result[id] = new ModConflictSummary
                {
                    ModId = id,
                    ConflictFiles = cf,
                    OverriddenBy = overriddenBy[id],
                    WinningCount = winCounts[id],
                    OverriddenCount = overriddenBy[id].Count,
                };
            }
            return result;
        }

        static ushort ReadU16LE(byte[] buf, int offset)
        {
            return (ushort)(buf[offset] | (buf[offset + 1] << 8));
        }

        static uint ReadU32LE(byte[] buf, int offset)
        {
            return (uint)(buf[offset] | (buf[offset + 1] << 8) | (buf[offset + 2] << 16) | (buf[offset + 3] << 24));
        }

        sealed class ZipMemberInfo
        {
            public string RawRel;
            public string OutRel;
            public ushort Method;
            public uint CompSize;
            public uint UncompSize;
            public uint LocalOffset;
        }

        static string SanitizeModIdFromFileName(string zipPath)
        {
            string stem = Path.GetFileNameWithoutExtension(zipPath) ?? "";
            string cleaned = Regex.Replace(stem, @"[^A-Za-z0-9_-]+", "-").Trim('-', '_');
            if (cleaned.Length > 64) cleaned = cleaned.Substring(0, 64);
            if (cleaned.Length == 0 || cleaned.IndexOf("..", StringComparison.Ordinal) >= 0 || !StagedAddonInstaller.IdRegex.IsMatch(cleaned))
                return "mod";
            return cleaned;
        }

        public static ModImportResult ImportModZip(
            string zipPath,
            string gameDir,
            ResolvedManifest manifest,
            string modId = null,
            long? availableBytesOverride = null)
        {
            if (string.IsNullOrEmpty(zipPath)) throw new ManifestException("Mod archive path is required.");
            var cap = ModsCap(manifest);
            object allowObj;
            if (!(cap != null && cap.TryGetValue("allowZipImport", out allowObj) && allowObj is bool && (bool)allowObj))
                throw new ManifestException("Mod zip import is disabled in manifest.");
            string zfull = Path.GetFullPath(zipPath);
            if (StagedAddonInstaller.IsReparseOrUnreadable(zfull) || !File.Exists(zfull))
                throw new ManifestException("Mod archive does not exist or is a reparse point.");
            string root = ModsRoot(gameDir, manifest);
            long maxBytes = MaxModZipBytes(manifest);
            string explicitId = modId != null ? StagedAddonInstaller.ValidateId(modId, "mod") : null;

            var members = new List<ZipMemberInfo>();
            long rawTotal = 0;
            using (var fs = new FileStream(zfull, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                long len = fs.Length;
                if (len < 22) throw new ManifestException("Invalid zip archive (too small).");
                int tailSize = (int)Math.Min(len, 65557L);
                byte[] tail = new byte[tailSize];
                fs.Seek(len - tailSize, SeekOrigin.Begin);
                int tailRead = 0;
                while (tailRead < tailSize)
                {
                    int n = fs.Read(tail, tailRead, tailSize - tailRead);
                    if (n <= 0) break;
                    tailRead += n;
                }
                int eocdPos = -1;
                for (int i = tailRead - 22; i >= 0; i--)
                {
                    if (tail[i] == 0x50 && tail[i + 1] == 0x4b && tail[i + 2] == 0x05 && tail[i + 3] == 0x06)
                    {
                        eocdPos = i;
                        break;
                    }
                }
                if (eocdPos < 0) throw new ManifestException("Invalid zip archive (missing end of central directory).");
                ushort totalEntries = ReadU16LE(tail, eocdPos + 10);
                uint cdSize = ReadU32LE(tail, eocdPos + 12);
                uint cdOffset = ReadU32LE(tail, eocdPos + 16);
                if (cdOffset == 0xffffffffu || cdSize == 0xffffffffu || totalEntries == 0xffff)
                    throw new ManifestException("ZIP64 archives are not supported.");
                if ((long)cdOffset + (long)cdSize > len)
                    throw new ManifestException("Invalid zip central directory bounds.");
                byte[] cd = new byte[cdSize];
                fs.Seek(cdOffset, SeekOrigin.Begin);
                int cdRead = 0;
                while (cdRead < cd.Length)
                {
                    int n = fs.Read(cd, cdRead, cd.Length - cdRead);
                    if (n <= 0) throw new ManifestException("Truncated zip central directory.");
                    cdRead += n;
                }
                var seenRaw = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int pos = 0;
                for (int idx = 0; idx < totalEntries; idx++)
                {
                    if (pos + 46 > cd.Length || ReadU32LE(cd, pos) != 0x02014b50u)
                        throw new ManifestException("Corrupt zip central directory entry.");
                    ushort flags = ReadU16LE(cd, pos + 8);
                    ushort method = ReadU16LE(cd, pos + 10);
                    uint compSize = ReadU32LE(cd, pos + 20);
                    uint uncompSize = ReadU32LE(cd, pos + 24);
                    ushort nameLen = ReadU16LE(cd, pos + 28);
                    ushort extraLen = ReadU16LE(cd, pos + 30);
                    ushort commentLen = ReadU16LE(cd, pos + 32);
                    uint extAttr = ReadU32LE(cd, pos + 38);
                    uint localOffset = ReadU32LE(cd, pos + 42);
                    if (compSize == 0xffffffffu || uncompSize == 0xffffffffu || localOffset == 0xffffffffu)
                        throw new ManifestException("ZIP64 archives are not supported.");
                    int end = pos + 46 + nameLen + extraLen + commentLen;
                    if (end > cd.Length) throw new ManifestException("Truncated zip central directory metadata.");
                    int extraStart = pos + 46 + nameLen;
                    int extraEnd = extraStart + extraLen;
                    int epos = extraStart;
                    while (epos + 4 <= extraEnd)
                    {
                        ushort hdrId = ReadU16LE(cd, epos);
                        ushort dataSz = ReadU16LE(cd, epos + 2);
                        if (epos + 4 + dataSz > extraEnd) break;
                        if (hdrId == 0x0001)
                            throw new ManifestException("ZIP64 archives are not supported.");
                        epos += 4 + dataSz;
                    }
                    bool utf8 = (flags & 0x0800) != 0;
                    string name = (utf8 ? Encoding.UTF8 : Encoding.ASCII).GetString(cd, pos + 46, nameLen).Replace('\\', '/');
                    pos = end;
                    if ((flags & 0x0001) != 0) throw new ManifestException("Encrypted zip entries are not supported: " + name);
                    if (((extAttr >> 16) & 0xF000u) == 0xA000u) throw new ManifestException("Symlink zip entries are not allowed: " + name);
                    if (string.IsNullOrEmpty(name)) continue;
                    bool isDir = name.EndsWith("/", StringComparison.Ordinal);
                    string trimmed = isDir ? name.TrimEnd('/') : name;
                    if (string.IsNullOrEmpty(trimmed)) continue;
                    if (StagedAddonInstaller.IsUnsafeRelativePath(trimmed))
                        throw new ManifestException("Unsafe archive entry path rejected: " + name);
                    string norm = StagedAddonInstaller.NormalizeRelSlashes(trimmed);
                    if (isDir) continue;
                    if (method != 0 && method != 8)
                        throw new ManifestException("Unsupported zip compression method (" + method + ") for " + norm);
                    if (!seenRaw.Add(norm))
                        throw new ManifestException("Duplicate zip entry path rejected: " + norm);
                    rawTotal += uncompSize;
                    if (rawTotal > maxBytes)
                        throw new ManifestException("Mod archive exceeds maximum extracted size (" + StagedAddonInstaller.FormatBytes(maxBytes) + ").");
                    members.Add(new ZipMemberInfo
                    {
                        RawRel = norm,
                        OutRel = norm,
                        Method = method,
                        CompSize = compSize,
                        UncompSize = uncompSize,
                        LocalOffset = localOffset,
                    });
                }
                if (members.Count == 0) throw new ManifestException("Mod archive contains no files.");

                var topSegs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool hasRootFile = false;
                for (int i = 0; i < members.Count; i++)
                {
                    int slash = members[i].RawRel.IndexOf('/');
                    if (slash < 0) hasRootFile = true;
                    else topSegs.Add(members[i].RawRel.Substring(0, slash));
                }
                string stripPrefix = (topSegs.Count == 1 && !hasRootFile)
                    ? members[0].RawRel.Substring(0, members[0].RawRel.IndexOf('/') + 1) : "";
                var seenMapped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < members.Count; i++)
                {
                    string outRel = stripPrefix.Length > 0 ? members[i].RawRel.Substring(stripPrefix.Length) : members[i].RawRel;
                    if (StagedAddonInstaller.IsUnsafeRelativePath(outRel))
                        throw new ManifestException("Unsafe normalized entry path rejected: " + outRel);
                    if (!seenMapped.Add(outRel))
                        throw new ManifestException("Duplicate normalized entry path rejected: " + outRel);
                    members[i].OutRel = outRel;
                }

                long reqBytes = StagedAddonInstaller.RequiredDiskBytes(rawTotal);
                long avail = availableBytesOverride.HasValue ? availableBytesOverride.Value : StagedAddonInstaller.FreeDiskBytes(root);
                if (avail < reqBytes)
                    throw new ManifestException("Not enough disk space to import mod (" + StagedAddonInstaller.FormatBytes(reqBytes) + " needed, " + StagedAddonInstaller.FormatBytes(avail) + " available).");

                Directory.CreateDirectory(root);
                string staging = Path.Combine(root, ".import-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(staging);
                long extractedTotal = 0;
                string targetId = explicitId;
                string targetDir;
                try
                {
                    byte[] buf = new byte[65536];
                    for (int i = 0; i < members.Count; i++)
                    {
                        var m = members[i];
                        string dest = Path.Combine(staging, m.OutRel.Replace('/', Path.DirectorySeparatorChar));
                        dest = StagedAddonInstaller.EnsureNoReparseChain(staging, dest, false);
                        string parent = Path.GetDirectoryName(dest);
                        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

                        fs.Seek(m.LocalOffset, SeekOrigin.Begin);
                        byte[] lh = new byte[30];
                        int lhRead = 0;
                        while (lhRead < 30)
                        {
                            int n = fs.Read(lh, lhRead, 30 - lhRead);
                            if (n <= 0) throw new ManifestException("Truncated zip local header.");
                            lhRead += n;
                        }
                        if (ReadU32LE(lh, 0) != 0x04034b50u) throw new ManifestException("Corrupt zip local header for " + m.OutRel);
                        if ((ReadU16LE(lh, 6) & 0x0001) != 0) throw new ManifestException("Encrypted zip entries are not supported: " + m.OutRel);
                        long dataPos = (long)m.LocalOffset + 30L + ReadU16LE(lh, 26) + ReadU16LE(lh, 28);
                        if (dataPos + m.CompSize > len) throw new ManifestException("Zip entry exceeds archive bounds: " + m.OutRel);
                        fs.Seek(dataPos, SeekOrigin.Begin);
                        long entryWritten = 0;
                        using (var outFs = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            if (m.Method == 0)
                            {
                                long rem = m.CompSize;
                                while (rem > 0)
                                {
                                    int want = (int)Math.Min(buf.Length, rem);
                                    int n = fs.Read(buf, 0, want);
                                    if (n <= 0) throw new ManifestException("Truncated zip entry payload: " + m.OutRel);
                                    rem -= n;
                                    entryWritten += n;
                                    extractedTotal += n;
                                    if (extractedTotal > maxBytes)
                                        throw new ManifestException("Mod archive exceeds maximum extracted size (" + StagedAddonInstaller.FormatBytes(maxBytes) + ").");
                                    outFs.Write(buf, 0, n);
                                }
                            }
                            else
                            {
                                using (var bounded = new BoundedReadStream(fs, m.CompSize))
                                using (var ds = new DeflateStream(bounded, CompressionMode.Decompress, true))
                                {
                                    int n;
                                    while ((n = ds.Read(buf, 0, buf.Length)) > 0)
                                    {
                                        entryWritten += n;
                                        extractedTotal += n;
                                        if (extractedTotal > maxBytes)
                                            throw new ManifestException("Mod archive exceeds maximum extracted size (" + StagedAddonInstaller.FormatBytes(maxBytes) + ").");
                                        outFs.Write(buf, 0, n);
                                    }
                                }
                            }
                        }
                        if (entryWritten != m.UncompSize)
                            throw new ManifestException("Zip entry size mismatch: " + m.OutRel);
                    }

                    if (targetId == null)
                    {
                        string metaFile = Path.Combine(staging, "mod.json");
                        if (File.Exists(metaFile) && !StagedAddonInstaller.IsReparseOrUnreadable(metaFile) && new FileInfo(metaFile).Length <= MaxMetadataBytes)
                        {
                            try
                            {
                                var mdoc = MiniJson.Parse(File.ReadAllText(metaFile, Encoding.UTF8)) as IDictionary<string, object>;
                                object rawId;
                                if (mdoc != null && mdoc.TryGetValue("id", out rawId) && rawId is string)
                                {
                                    string cand = ((string)rawId).Trim();
                                    if (cand.IndexOf("..", StringComparison.Ordinal) < 0 && StagedAddonInstaller.IdRegex.IsMatch(cand))
                                        targetId = cand;
                                }
                            }
                            catch { }
                        }
                    }
                    if (targetId == null) targetId = SanitizeModIdFromFileName(zfull);

                    targetDir = Path.Combine(root, targetId);
                    if (Directory.Exists(targetDir) || File.Exists(targetDir) || StagedAddonInstaller.IsReparseOrUnreadable(targetDir))
                        throw new ManifestException("Mod '" + targetId + "' is already installed.");
                    targetDir = StagedAddonInstaller.EnsureNoReparseChain(root, targetDir, false);
                    Directory.Move(staging, targetDir);
                }
                catch
                {
                    try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
                    throw;
                }
                return new ModImportResult
                {
                    Mod = LoadSingleMod(targetDir, targetId),
                    FileCount = members.Count,
                    TotalBytes = extractedTotal,
                };
            }
        }

        public static List<object> MergeDiscoveredMods(IList<object> currentItems, IList<ModPackageInfo> discovered)
        {
            var byId = new Dictionary<string, ModPackageInfo>(StringComparer.Ordinal);
            for (int i = 0; i < discovered.Count; i++) byId[discovered[i].Id] = discovered[i];
            var result = new List<object>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (currentItems != null)
            {
                for (int i = 0; i < currentItems.Count; i++)
                {
                    var entry = currentItems[i];
                    var dict = entry as IDictionary<string, object>;
                    if (dict != null)
                    {
                        var clone = (Dictionary<string, object>)MiniJson.DeepClone(dict);
                        object idO;
                        string eid = clone.TryGetValue("id", out idO) && idO is string ? (string)idO : "";
                        ModPackageInfo meta;
                        if (eid.Length > 0 && byId.TryGetValue(eid, out meta))
                        {
                            seen.Add(eid);
                            if (!clone.ContainsKey("name")) clone["name"] = meta.Name;
                            ApplyMeta(clone, meta);
                        }
                        result.Add(clone);
                    }
                    else if (entry is string)
                    {
                        string strId = (string)entry;
                        ModPackageInfo meta;
                        if (byId.TryGetValue(strId, out meta))
                        {
                            seen.Add(meta.Id);
                            var d = new Dictionary<string, object> { { "id", meta.Id }, { "name", meta.Name }, { "enabled", true } };
                            ApplyMeta(d, meta);
                            result.Add(d);
                        }
                        else
                        {
                            result.Add(new Dictionary<string, object> { { "id", strId }, { "name", strId }, { "enabled", true } });
                        }
                    }
                }
            }
            for (int i = 0; i < discovered.Count; i++)
            {
                var meta = discovered[i];
                if (seen.Contains(meta.Id)) continue;
                var d = new Dictionary<string, object> { { "id", meta.Id }, { "name", meta.Name }, { "enabled", meta.Enabled } };
                ApplyMeta(d, meta);
                result.Add(d);
            }
            return result;
        }

        static void ApplyMeta(Dictionary<string, object> d, ModPackageInfo meta)
        {
            if (!string.IsNullOrEmpty(meta.Version)) d["version"] = meta.Version;
            if (!string.IsNullOrEmpty(meta.Author)) d["author"] = meta.Author;
            if (!string.IsNullOrEmpty(meta.Description)) d["description"] = meta.Description;
            if (!string.IsNullOrEmpty(meta.ThumbnailPath)) d["thumbnailPath"] = meta.ThumbnailPath;
            var fl = new List<object>(meta.RelFiles.Count);
            for (int i = 0; i < meta.RelFiles.Count; i++) fl.Add(meta.RelFiles[i]);
            d["files"] = fl;
        }

        public static string MpSuspensionPath(string dataDir)
        {
            string dd = Path.GetFullPath(dataDir);
            if (StagedAddonInstaller.IsReparseOrUnreadable(dd))
                throw new ManifestException("Refusing reparse point data directory.");
            return Path.Combine(dd, "mp-mod-suspension.json");
        }

        static List<string> ModListControlIds(ResolvedManifest manifest)
        {
            var ids = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (manifest == null || manifest.Tabs == null) return ids;
            for (int t = 0; t < manifest.Tabs.Count; t++)
            {
                var tab = manifest.Tabs[t];
                for (int s = 0; s < tab.Sections.Count; s++)
                {
                    var sec = tab.Sections[s];
                    for (int c = 0; c < sec.Controls.Count; c++)
                    {
                        var ctrl = sec.Controls[c];
                        if (ctrl.Type != "ordered_list" || seen.Contains(ctrl.Id)) continue;
                        string bindKey = "";
                        if (ctrl.Bind != null)
                        {
                            object kO;
                            if (ctrl.Bind.TryGetValue("key", out kO) && kO is string) bindKey = (string)kO;
                            else if (ctrl.Bind.TryGetValue("settingKey", out kO) && kO is string) bindKey = (string)kO;
                        }
                        if (tab.Id == "mods" || ctrl.Id.StartsWith("mods", StringComparison.Ordinal) || bindKey.StartsWith("mods.", StringComparison.Ordinal) || ctrl.DetailsPane || ctrl.ShowConflicts || ctrl.AllowZipDrop)
                        {
                            seen.Add(ctrl.Id);
                            ids.Add(ctrl.Id);
                        }
                    }
                }
            }
            return ids;
        }

        static string EntryKey(object entry, int idx)
        {
            var d = entry as IDictionary<string, object>;
            if (d != null)
            {
                object idO;
                if (d.TryGetValue("id", out idO) && idO is string && ((string)idO).Length > 0)
                    return (string)idO;
            }
            return "__index__:" + idx.ToString(CultureInfo.InvariantCulture);
        }

        public static ModSuspensionResult SuspendModsForMp(RuntimeSession session)
        {
            var cap = ModsCap(session.Manifest);
            object suspObj;
            if (!(cap != null && cap.TryGetValue("suspendInMultiplayer", out suspObj) && suspObj is bool && (bool)suspObj))
                return new ModSuspensionResult();
            string stateFile = MpSuspensionPath(session.DataDir);
            if (StagedAddonInstaller.IsReparseOrUnreadable(stateFile))
                throw new ManifestException("Refusing reparse point mp-mod-suspension.json.");
            if (File.Exists(stateFile)) return new ModSuspensionResult();

            var savedControls = new Dictionary<string, object>(StringComparer.Ordinal);
            var originals = new Dictionary<string, List<object>>(StringComparer.Ordinal);
            var suspendedIds = new List<string>();
            var cids = ModListControlIds(session.Manifest);
            for (int i = 0; i < cids.Count; i++)
            {
                string cid = cids[i];
                var list = session.GetValue(cid) as IList<object>;
                if (list == null) continue;
                var enabledKeys = new List<object>();
                for (int idx = 0; idx < list.Count; idx++)
                {
                    var d = list[idx] as IDictionary<string, object>;
                    object enO;
                    if (d != null && (!d.TryGetValue("enabled", out enO) || !(enO is bool) || (bool)enO))
                    {
                        string ek = EntryKey(d, idx);
                        enabledKeys.Add(ek);
                        suspendedIds.Add(ek);
                    }
                }
                if (enabledKeys.Count > 0)
                {
                    savedControls[cid] = enabledKeys;
                    originals[cid] = (List<object>)MiniJson.DeepClone(list);
                }
            }
            if (savedControls.Count == 0) return new ModSuspensionResult();

            var payload = new Dictionary<string, object>
            {
                { "version", 1 },
                { "createdAtUtc", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) },
                { "controls", savedControls },
            };
            StagedAddonInstaller.AtomicWriteJson(stateFile, payload);
            var attempted = new List<string>();
            try
            {
                foreach (var kv in originals)
                {
                    var updated = new List<object>(kv.Value.Count);
                    for (int i = 0; i < kv.Value.Count; i++)
                    {
                        var d = kv.Value[i] as IDictionary<string, object>;
                        object enO;
                        if (d != null && (!d.TryGetValue("enabled", out enO) || !(enO is bool) || (bool)enO))
                        {
                            var clone = (Dictionary<string, object>)MiniJson.DeepClone(d);
                            clone["enabled"] = false;
                            updated.Add(clone);
                        }
                        else
                        {
                            updated.Add(kv.Value[i]);
                        }
                    }
                    attempted.Add(kv.Key);
                    session.SetValue(kv.Key, updated, true);
                }
            }
            catch
            {
                bool rollbackOk = true;
                for (int i = 0; i < attempted.Count; i++)
                {
                    try { session.SetValue(attempted[i], originals[attempted[i]], true); }
                    catch { rollbackOk = false; }
                }
                if (rollbackOk)
                {
                    try { if (File.Exists(stateFile)) File.Delete(stateFile); } catch { }
                }
                throw;
            }
            var res = new ModSuspensionResult
            {
                SuspendedCount = suspendedIds.Count,
                ControlIds = new List<string>(savedControls.Keys),
                ModIds = suspendedIds,
            };
            res.ControlIds.Sort(StringComparer.Ordinal);
            return res;
        }

        public static ModSuspensionResult RestoreSuspendedMods(RuntimeSession session, bool isGameRunning = false)
        {
            if (isGameRunning) return new ModSuspensionResult();
            string stateFile = MpSuspensionPath(session.DataDir);
            if (!File.Exists(stateFile))
            {
                if (StagedAddonInstaller.IsReparseOrUnreadable(stateFile))
                    throw new ManifestException("Refusing reparse point mp-mod-suspension.json.");
                return new ModSuspensionResult();
            }
            if (StagedAddonInstaller.IsReparseOrUnreadable(stateFile))
                throw new ManifestException("Refusing reparse point mp-mod-suspension.json.");
            IDictionary<string, object> doc;
            try { doc = MiniJson.Parse(File.ReadAllText(stateFile, Encoding.UTF8)) as IDictionary<string, object>; }
            catch (Exception ex) { throw new ManifestException("Corrupt mp-mod-suspension.json: " + ex.Message); }
            object verO, ctrlsO;
            if (doc == null || !doc.TryGetValue("version", out verO) || !MiniJson.IsNumber(verO) || Convert.ToInt32(verO, CultureInfo.InvariantCulture) != 1)
                throw new ManifestException("Invalid mp-mod-suspension.json format.");
            if (!doc.TryGetValue("controls", out ctrlsO) || !(ctrlsO is IDictionary<string, object>))
                throw new ManifestException("Invalid mp-mod-suspension.json format.");
            var ctrls = (IDictionary<string, object>)ctrlsO;
            var pendingUpdates = new List<KeyValuePair<string, List<object>>>();
            var restoredIds = new List<string>();
            var touched = new List<string>();
            foreach (var kv in ctrls)
            {
                var rawKeys = kv.Value as IList<object>;
                if (rawKeys == null) throw new ManifestException("Invalid control entry in mp-mod-suspension.json.");
                var want = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < rawKeys.Count; i++)
                {
                    if (!(rawKeys[i] is string)) throw new ManifestException("Invalid control entry in mp-mod-suspension.json.");
                    want.Add((string)rawKeys[i]);
                }
                if (want.Count == 0) continue;
                var cur = session.GetValue(kv.Key) as IList<object>;
                if (cur == null)
                    throw new ManifestException("Cannot restore suspended mods: control '" + kv.Key + "' is missing or invalid.");
                var updated = new List<object>(cur.Count);
                var foundKeys = new HashSet<string>(StringComparer.Ordinal);
                for (int idx = 0; idx < cur.Count; idx++)
                {
                    var d = cur[idx] as IDictionary<string, object>;
                    string ek = EntryKey(cur[idx], idx);
                    if (d != null && want.Contains(ek))
                    {
                        var clone = (Dictionary<string, object>)MiniJson.DeepClone(d);
                        clone["enabled"] = true;
                        updated.Add(clone);
                        restoredIds.Add(ek);
                        foundKeys.Add(ek);
                    }
                    else
                    {
                        updated.Add(cur[idx]);
                    }
                }
                if (foundKeys.Count != want.Count)
                    throw new ManifestException("Cannot restore suspended mods: missing recorded mod entries in '" + kv.Key + "'.");
                pendingUpdates.Add(new KeyValuePair<string, List<object>>(kv.Key, updated));
            }
            for (int i = 0; i < pendingUpdates.Count; i++)
            {
                session.SetValue(pendingUpdates[i].Key, pendingUpdates[i].Value, true);
                touched.Add(pendingUpdates[i].Key);
            }
            if (File.Exists(stateFile)) File.Delete(stateFile);
            return new ModSuspensionResult
            {
                RestoredCount = restoredIds.Count,
                ControlIds = touched,
                ModIds = restoredIds,
            };
        }

        public static bool IsMultiplayerLaunchMode(string launchMode)
        {
            return string.Equals(launchMode, "multiplayer_host", StringComparison.Ordinal)
                || string.Equals(launchMode, "multiplayer_join", StringComparison.Ordinal);
        }

        public static bool IsSafeModThumbnail(string path, string gameDir, ResolvedManifest manifest)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(gameDir)) return false;
            try
            {
                string ext = Path.GetExtension(path);
                if (!ImageExts.Contains(ext)) return false;
                string root = ModsRoot(gameDir, manifest);
                if (!Directory.Exists(root)) return false;
                string full = StagedAddonInstaller.EnsureNoReparseChain(root, path, false);
                return File.Exists(full);
            }
            catch
            {
                return false;
            }
        }
    }
}
