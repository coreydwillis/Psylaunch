// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Psylaunch
{
    public sealed class SnapshotEntry
    {
        public string TargetId { get; set; }
        public string Base { get; set; }
        public string TargetPath { get; set; }
        public string RelPath { get; set; }
        public long Size { get; set; }
        public string Sha256 { get; set; }
        public bool IsFile { get; set; }
    }

    public sealed class SnapshotInfo
    {
        public string Id { get; set; }
        public string CreatedAtUtc { get; set; }
        public string ProductId { get; set; }
        public string ProductVersion { get; set; }
        public string Label { get; set; }
        public int FileCount { get; set; }
        public long TotalBytes { get; set; }
        public List<SnapshotEntry> Entries { get; set; }

        public SnapshotInfo()
        {
            Id = "";
            CreatedAtUtc = "";
            ProductId = "";
            ProductVersion = "";
            Label = "";
            Entries = new List<SnapshotEntry>();
        }
    }

    public static class SnapshotManager
    {
        static readonly Regex IdRegex = new Regex(@"^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled);
        static readonly Regex DriveRegex = new Regex(@"^[A-Za-z]:", RegexOptions.Compiled);

        static bool IsUnsafeRel(string rel)
        {
            if (string.IsNullOrEmpty(rel) || rel.IndexOf('\0') >= 0) return true;
            string norm = rel.Replace('\\', '/');
            if (norm.StartsWith("/", StringComparison.Ordinal) || DriveRegex.IsMatch(norm)) return true;
            foreach (string seg in norm.Split('/'))
                if (seg == "..") return true;
            return false;
        }

        static string ValidateSnapshotId(string raw)
        {
            string sid = (raw ?? "").Trim();
            if (sid.IndexOf("..", StringComparison.Ordinal) >= 0 || !IdRegex.IsMatch(sid))
                throw new ManifestException("Invalid snapshot id: " + raw);
            return sid;
        }

        static string Sha256File(string path)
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

        static bool HasReparseAncestor(string rootDir, string candidate)
        {
            string root = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string cur = Path.GetFullPath(candidate);
            while (true)
            {
                try
                {
                    if ((File.GetAttributes(cur) & FileAttributes.ReparsePoint) != 0) return true;
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
                catch (IOException) { return true; }
                catch (UnauthorizedAccessException) { return true; }
                string curTrim = cur.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (string.Equals(curTrim, root, StringComparison.OrdinalIgnoreCase)) break;
                string parent = Path.GetDirectoryName(cur);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, cur, StringComparison.OrdinalIgnoreCase)) break;
                cur = parent;
            }
            return false;
        }

        public static string SnapshotsRoot(string dataDir)
        {
            return Path.Combine(Path.GetFullPath(dataDir), "snapshots");
        }

        static bool IsReparsePoint(string path)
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

        static SnapshotInfo ParseDoc(IDictionary<string, object> doc, bool strict = false)
        {
            object idObj;
            if (doc == null || !doc.TryGetValue("id", out idObj) || !(idObj is string)) return null;
            string sid = (string)idObj;
            if (!IdRegex.IsMatch(sid)) return null;
            var info = new SnapshotInfo { Id = sid };
            object v;
            if (doc.TryGetValue("createdAtUtc", out v) && v is string) info.CreatedAtUtc = (string)v;
            if (doc.TryGetValue("productId", out v) && v is string) info.ProductId = (string)v;
            if (doc.TryGetValue("productVersion", out v) && v is string) info.ProductVersion = (string)v;
            if (doc.TryGetValue("label", out v) && v is string) info.Label = (string)v;
            if (doc.TryGetValue("entries", out v))
            {
                var rawList = v as IList<object>;
                if (rawList == null) return null;
                foreach (var item in rawList)
                {
                    var d = item as IDictionary<string, object>;
                    if (d == null)
                    {
                        if (strict) return null;
                        continue;
                    }
                    object tidO, bO, tpO, rpO, shO, szO, isFileO;
                    string tid = d.TryGetValue("targetId", out tidO) && tidO is string ? (string)tidO : "";
                    string b = d.TryGetValue("base", out bO) && bO is string ? (string)bO : "";
                    string tp = d.TryGetValue("targetPath", out tpO) && tpO is string ? (string)tpO : "";
                    string rp = d.TryGetValue("relPath", out rpO) && rpO is string ? (string)rpO : "";
                    string sh = d.TryGetValue("sha256", out shO) && shO is string ? ((string)shO).ToLowerInvariant() : "";
                    if (tid.Length == 0 || !IdRegex.IsMatch(tid) || b.Length == 0 || tp.Length == 0 || rp.Length == 0 || sh.Length == 0)
                    {
                        if (strict) return null;
                        continue;
                    }
                    long sz = d.TryGetValue("size", out szO) && MiniJson.IsNumber(szO) ? Convert.ToInt64(szO, CultureInfo.InvariantCulture) : 0L;
                    bool isFile = d.TryGetValue("isFile", out isFileO) && isFileO is bool && (bool)isFileO;
                    info.Entries.Add(new SnapshotEntry { TargetId = tid, Base = b, TargetPath = tp, RelPath = rp, Size = sz, Sha256 = sh, IsFile = isFile });
                }
            }
            else if (strict)
            {
                return null;
            }
            info.FileCount = doc.TryGetValue("fileCount", out v) && MiniJson.IsNumber(v) ? Convert.ToInt32(v, CultureInfo.InvariantCulture) : info.Entries.Count;
            if (strict && info.FileCount != info.Entries.Count) return null;
            info.TotalBytes = doc.TryGetValue("totalBytes", out v) && MiniJson.IsNumber(v) ? Convert.ToInt64(v, CultureInfo.InvariantCulture) : 0L;
            return info;
        }

        public static List<SnapshotInfo> ListSnapshots(string dataDir)
        {
            var found = new List<SnapshotInfo>();
            string root = SnapshotsRoot(dataDir);
            if (IsReparsePoint(root) || !Directory.Exists(root)) return found;
            string[] dirs;
            try { dirs = Directory.GetDirectories(root); }
            catch { return found; }
            foreach (string child in dirs)
            {
                string name = Path.GetFileName(child);
                if (name.StartsWith(".", StringComparison.Ordinal)) continue;
                try
                {
                    if (IsReparsePoint(child)) continue;
                    string meta = Path.Combine(child, "snapshot.json");
                    if (!File.Exists(meta) || IsReparsePoint(meta)) continue;
                    var doc = MiniJson.Parse(File.ReadAllText(meta, Encoding.UTF8)) as IDictionary<string, object>;
                    var info = ParseDoc(doc);
                    if (info != null && string.Equals(info.Id, name, StringComparison.Ordinal))
                        found.Add(info);
                }
                catch { }
            }
            found.Sort((a, b) =>
            {
                int cmp = string.Compare(b.CreatedAtUtc, a.CreatedAtUtc, StringComparison.Ordinal);
                return cmp != 0 ? cmp : string.Compare(b.Id, a.Id, StringComparison.Ordinal);
            });
            return found;
        }

        public static SnapshotInfo CreateSnapshot(
            ResolvedManifest manifest,
            string dataDir,
            Func<string, string> resolveBase,
            string label = "")
        {
            object capObj;
            var cap = manifest.Capabilities != null && manifest.Capabilities.TryGetValue("snapshots", out capObj)
                ? capObj as IDictionary<string, object> : null;
            object enabledObj, maxObj, incObj, targetsObj;
            if (!(cap != null && cap.TryGetValue("enabled", out enabledObj) && enabledObj is bool && (bool)enabledObj))
                throw new ManifestException("Snapshots capability is not enabled.");
            int maxSnaps = cap.TryGetValue("maxSnapshots", out maxObj) && MiniJson.IsNumber(maxObj)
                ? Math.Max(1, Convert.ToInt32(maxObj, CultureInfo.InvariantCulture)) : 10;
            bool includeSettings = !(cap.TryGetValue("includeLauncherSettings", out incObj) && incObj is bool && !(bool)incObj);

            string root = SnapshotsRoot(dataDir);
            if (IsReparsePoint(root))
                throw new ManifestException("Refusing to write to reparse snapshots directory");
            Directory.CreateDirectory(root);
            DateTime now = DateTime.UtcNow;
            string snapId = now.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string staging = Path.Combine(root, ".staging-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            string filesDir = Path.Combine(staging, "files");
            Directory.CreateDirectory(filesDir);
            var entries = new List<SnapshotEntry>();

            Action<string, string, string, string, string, string, bool> captureFile = (tid, bName, tPath, bRoot, srcFile, relPosix, isFile) =>
            {
                if (!IdRegex.IsMatch(tid))
                    throw new ManifestException("Unsafe snapshot target id: " + tid);
                if (HasReparseAncestor(bRoot, srcFile))
                    throw new ManifestException("Refusing to snapshot reparse point: " + Path.GetFileName(srcFile));
                if (IsUnsafeRel(relPosix))
                    throw new ManifestException("Unsafe snapshot relative path: " + relPosix);
                string dest = Path.Combine(filesDir, tid, relPosix.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Copy(srcFile, dest, true);
                long sz = new FileInfo(dest).Length;
                string digest = Sha256File(dest);
                entries.Add(new SnapshotEntry { TargetId = tid, Base = bName, TargetPath = tPath, RelPath = relPosix, Size = sz, Sha256 = digest, IsFile = isFile });
            };

            try
            {
                if (includeSettings)
                {
                    string dd = resolveBase("data_dir");
                    object sfObj;
                    string storeRel = manifest.SettingsSchema != null && manifest.SettingsSchema.TryGetValue("storeFile", out sfObj) && sfObj is string
                        ? (string)sfObj : "settings.json";
                    foreach (string relName in new[] { storeRel, "registry-store.json" })
                    {
                        if (IsUnsafeRel(relName)) continue;
                        string src = ManifestLoader.ResolveSafePath(dd, relName, "snapshots.launcherSettings");
                        if (File.Exists(src))
                            captureFile("_launcher", "data_dir", relName.Replace('\\', '/'), dd, src, relName.Replace('\\', '/'), true);
                    }
                }

                if (cap != null && cap.TryGetValue("targets", out targetsObj) && targetsObj is IList<object>)
                {
                    foreach (var tObj in (IList<object>)targetsObj)
                    {
                        var tgt = tObj as IDictionary<string, object>;
                        if (tgt == null) continue;
                        object idO, bO, pO, optO;
                        string tid = tgt.TryGetValue("id", out idO) && idO is string ? ((string)idO).Trim() : "";
                        string bName = tgt.TryGetValue("base", out bO) && bO is string ? ((string)bO).Trim() : "";
                        string tPath = tgt.TryGetValue("path", out pO) && pO is string ? ((string)pO).Trim() : "";
                        bool optional = !(tgt.TryGetValue("optional", out optO) && optO is bool && !(bool)optO);
                        if (tid.Length == 0 || bName.Length == 0 || tPath.Length == 0 || IsUnsafeRel(tPath)) continue;
                        if (!IdRegex.IsMatch(tid))
                            throw new ManifestException("Unsafe snapshot target id: " + tid);
                        string bRoot = resolveBase(bName);
                        string resolved = ManifestLoader.ResolveSafePath(bRoot, tPath, "snapshots.targets." + tid);
                        bool existsFile = File.Exists(resolved);
                        bool existsDir = Directory.Exists(resolved);
                        if (!existsFile && !existsDir)
                        {
                            if (optional) continue;
                            throw new FileNotFoundException("Required snapshot target missing: " + tid + " (" + tPath + ")");
                        }
                        if (HasReparseAncestor(bRoot, resolved))
                            throw new ManifestException("Refusing to snapshot reparse target: " + tid);
                        string normTPath = tPath.Replace('\\', '/');
                        if (existsFile)
                        {
                            captureFile(tid, bName, normTPath, bRoot, resolved, Path.GetFileName(resolved), true);
                        }
                        else
                        {
                            string rNorm = Path.GetFullPath(resolved).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                            string rPrefix = rNorm + Path.DirectorySeparatorChar;
                            var stack = new Stack<string>();
                            stack.Push(rNorm);
                            var fileList = new List<string>();
                            while (stack.Count > 0)
                            {
                                string cur = stack.Pop();
                                foreach (string sub in Directory.GetDirectories(cur))
                                {
                                    if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0)
                                        throw new ManifestException("Refusing to snapshot reparse directory: " + Path.GetFileName(sub));
                                    stack.Push(sub);
                                }
                                fileList.AddRange(Directory.GetFiles(cur));
                            }
                            fileList.Sort(StringComparer.Ordinal);
                            foreach (string f in fileList)
                            {
                                string fFull = Path.GetFullPath(f);
                                string rel = fFull.StartsWith(rPrefix, StringComparison.OrdinalIgnoreCase)
                                    ? fFull.Substring(rPrefix.Length).Replace('\\', '/')
                                    : Path.GetFileName(f);
                                captureFile(tid, bName, normTPath, bRoot, f, rel, false);
                            }
                        }
                    }
                }

                long totalBytes = 0;
                var entryObjs = new List<object>();
                foreach (var e in entries)
                {
                    totalBytes += e.Size;
                    entryObjs.Add(new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        { "targetId", e.TargetId },
                        { "base", e.Base },
                        { "targetPath", e.TargetPath },
                        { "relPath", e.RelPath },
                        { "size", e.Size },
                        { "sha256", e.Sha256 },
                        { "isFile", e.IsFile },
                    });
                }
                object pidObj;
                string pid = manifest.Product != null && manifest.Product.TryGetValue("id", out pidObj) && pidObj is string ? (string)pidObj : "";
                string safeLabel = label ?? "";
                if (safeLabel.Length > 120) safeLabel = safeLabel.Substring(0, 120);
                var doc = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "schemaVersion", 1L },
                    { "id", snapId },
                    { "createdAtUtc", now.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) },
                    { "productId", pid },
                    { "productVersion", manifest.ProductVersion ?? "" },
                    { "label", safeLabel },
                    { "fileCount", (long)entries.Count },
                    { "totalBytes", totalBytes },
                    { "entries", entryObjs },
                };
                File.WriteAllText(Path.Combine(staging, "snapshot.json"), MiniJson.Write(doc, true) + "\n", new UTF8Encoding(false));
                string finalDir = Path.Combine(root, snapId);
                Directory.Move(staging, finalDir);

                var allSnaps = ListSnapshots(dataDir);
                for (int i = maxSnaps; i < allSnaps.Count; i++)
                {
                    string oldDir = Path.Combine(root, allSnaps[i].Id);
                    try { if (Directory.Exists(oldDir)) Directory.Delete(oldDir, true); } catch { }
                }
                return ParseDoc(doc);
            }
            finally
            {
                if (Directory.Exists(staging))
                {
                    try { Directory.Delete(staging, true); } catch { }
                }
            }
        }

        public static SnapshotInfo RestoreSnapshot(
            string dataDir,
            string snapshotId,
            Func<string, string> resolveBase)
        {
            string sid = ValidateSnapshotId(snapshotId);
            string root = SnapshotsRoot(dataDir);
            if (IsReparsePoint(root))
                throw new ManifestException("Refusing to restore from reparse snapshots directory");
            string snapDir = Path.Combine(root, sid);
            if (!Directory.Exists(snapDir) || (File.GetAttributes(snapDir) & FileAttributes.ReparsePoint) != 0)
                throw new FileNotFoundException("Snapshot not found: " + sid);
            string meta = Path.Combine(snapDir, "snapshot.json");
            if (!File.Exists(meta) || (File.GetAttributes(meta) & FileAttributes.ReparsePoint) != 0)
                throw new ManifestException("Snapshot metadata missing: " + sid);
            var raw = MiniJson.Parse(File.ReadAllText(meta, Encoding.UTF8)) as IDictionary<string, object>;
            var info = ParseDoc(raw, true);
            if (info == null) throw new ManifestException("Invalid snapshot metadata: " + sid);

            string rawFilesDir = Path.GetFullPath(Path.Combine(snapDir, "files"));
            if ((Directory.Exists(rawFilesDir) || File.Exists(rawFilesDir)) && (File.GetAttributes(rawFilesDir) & FileAttributes.ReparsePoint) != 0)
                throw new ManifestException("Refusing to restore from reparse snapshot files directory: " + sid);
            if (info.Entries.Count > 0 && !Directory.Exists(rawFilesDir))
                throw new ManifestException("Snapshot files directory missing: " + sid);
            string filesRoot = rawFilesDir;
            if (!filesRoot.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                filesRoot += Path.DirectorySeparatorChar;
            var planned = new List<KeyValuePair<string, string>>();
            foreach (var entry in info.Entries)
            {
                if (IsUnsafeRel(entry.TargetId) || IsUnsafeRel(entry.TargetPath) || IsUnsafeRel(entry.RelPath))
                    throw new ManifestException("Unsafe path in snapshot " + sid);
                string src = Path.GetFullPath(Path.Combine(filesRoot, entry.TargetId, entry.RelPath.Replace('/', Path.DirectorySeparatorChar)));
                if (!src.StartsWith(filesRoot, StringComparison.OrdinalIgnoreCase) || HasReparseAncestor(rawFilesDir, src) || !File.Exists(src))
                    throw new ManifestException("Missing or unsafe snapshot file: " + entry.TargetId + "/" + entry.RelPath);
                if (!string.Equals(Sha256File(src), entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new ManifestException("Snapshot checksum mismatch: " + entry.TargetId + "/" + entry.RelPath);

                string bRoot = resolveBase(entry.Base);
                string dest;
                if (entry.TargetId == "_launcher")
                    dest = ManifestLoader.ResolveSafePath(bRoot, entry.RelPath, "snapshot.restore");
                else if (entry.IsFile)
                    dest = ManifestLoader.ResolveSafePath(bRoot, entry.TargetPath, "snapshot.restore");
                else
                {
                    string targetRoot = ManifestLoader.ResolveSafePath(bRoot, entry.TargetPath, "snapshot.restore");
                    dest = ManifestLoader.ResolveSafePath(targetRoot, entry.RelPath, "snapshot.restore");
                }
                if (HasReparseAncestor(bRoot, dest))
                    throw new ManifestException("Refusing to restore over reparse path: " + dest);
                planned.Add(new KeyValuePair<string, string>(src, dest));
            }

            string rollbackDir = Path.Combine(root, ".rollback-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(rollbackDir);
            var backups = new List<KeyValuePair<string, string>>();
            try
            {
                for (int i = 0; i < planned.Count; i++)
                {
                    string dest = planned[i].Value;
                    if (File.Exists(dest))
                    {
                        string bp = Path.Combine(rollbackDir, i.ToString(CultureInfo.InvariantCulture));
                        File.Copy(dest, bp, true);
                        backups.Add(new KeyValuePair<string, string>(dest, bp));
                    }
                    else
                    {
                        backups.Add(new KeyValuePair<string, string>(dest, null));
                    }
                }
                foreach (var pair in planned)
                {
                    string dir = Path.GetDirectoryName(pair.Value);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    string tmp = pair.Value + ".restore-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".tmp";
                    try
                    {
                        File.Copy(pair.Key, tmp, true);
                        if (File.Exists(pair.Value)) File.Delete(pair.Value);
                        File.Move(tmp, pair.Value);
                    }
                    finally
                    {
                        try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                    }
                }
            }
            catch
            {
                for (int i = backups.Count - 1; i >= 0; i--)
                {
                    var bk = backups[i];
                    try
                    {
                        if (!string.IsNullOrEmpty(bk.Value) && File.Exists(bk.Value))
                        {
                            string d = Path.GetDirectoryName(bk.Key);
                            if (!string.IsNullOrEmpty(d)) Directory.CreateDirectory(d);
                            File.Copy(bk.Value, bk.Key, true);
                        }
                        else if (string.IsNullOrEmpty(bk.Value) && File.Exists(bk.Key))
                        {
                            File.Delete(bk.Key);
                        }
                    }
                    catch { }
                }
                throw;
            }
            finally
            {
                try { if (Directory.Exists(rollbackDir)) Directory.Delete(rollbackDir, true); } catch { }
            }
            return info;
        }

        public static bool DeleteSnapshot(string dataDir, string snapshotId)
        {
            string sid = ValidateSnapshotId(snapshotId);
            string root = SnapshotsRoot(dataDir);
            if (IsReparsePoint(root))
                throw new ManifestException("Refusing to delete from reparse snapshots directory");
            string target = Path.Combine(root, sid);
            if (!Directory.Exists(target) || IsReparsePoint(target))
                return false;
            Directory.Delete(target, true);
            return true;
        }
    }
}
