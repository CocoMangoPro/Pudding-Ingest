using System;
using System.Collections.Generic;
using System.IO;

namespace PuddingIngest.Core
{
    public sealed class PuddingCleanupTarget
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
        public string DirectoryPath { get; set; }
        public bool Exists { get; set; }
        public int FileCount { get; set; }
        public long TotalBytes { get; set; }
        public bool DefaultChecked { get; set; }

        public string FormattedStats
        {
            get
            {
                if (!Exists) return "已清空 / 不存在";
                if (FileCount == 0) return "空文件夹 · 0 B";
                return string.Format("{0} 个文件 · {1}", FileCount, FormatUtilities.FormatBytes(TotalBytes));
            }
        }
    }

    public sealed class PuddingCleanupResult
    {
        public int DeletedDirectories { get; set; }
        public int DeletedFiles { get; set; }
        public long FreedBytes { get; set; }
        public List<string> FailedPaths { get; set; }
        public List<string> Errors { get; set; }

        public PuddingCleanupResult()
        {
            FailedPaths = new List<string>();
            Errors = new List<string>();
        }

        public bool AllSucceeded
        {
            get { return FailedPaths == null || FailedPaths.Count == 0; }
        }
    }

    /// <summary>
    /// Strict allowlist-based cleanup helper for the Pudding Uninstall Assistant.
    /// Only canonical Pudding-owned runtime directories (%AppData%\Pudding, %LocalAppData%\Pudding,
    /// %Temp%\Pudding) may ever be deleted; drive roots, parent system folders, user media folders,
    /// UNC paths, traversal segments, and reparse points are never traversed or removed outside bounds.
    /// </summary>
    public static class PuddingCleanupHelper
    {
        public static string NormalizeDirectoryPath(string rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) return "";
            string trimmed = rawPath.Trim().Trim('"');
            if (trimmed.Length == 0) return "";
            if (trimmed.StartsWith("\\\\", StringComparison.Ordinal)) return "";
            if (trimmed.IndexOf("..", StringComparison.Ordinal) >= 0) return "";
            try
            {
                string full = Path.GetFullPath(trimmed);
                string root = Path.GetPathRoot(full) ?? "";
                if (string.IsNullOrEmpty(root)) return "";
                string norm = full.TrimEnd('\\', '/');
                if (string.Equals(norm, root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                    return "";
                return norm;
            }
            catch
            {
                return "";
            }
        }

        public static string GetDefaultLocalCacheRootDirectory()
        {
            try
            {
                string thumbDir = IngestThumbnailService.GetThumbCacheDirectory();
                if (!string.IsNullOrEmpty(thumbDir))
                {
                    string normThumb = thumbDir.TrimEnd('\\', '/');
                    string leaf = Path.GetFileName(normThumb) ?? "";
                    if (string.Equals(leaf, "ThumbCache", StringComparison.OrdinalIgnoreCase))
                    {
                        string parent = Path.GetDirectoryName(normThumb);
                        if (!string.IsNullOrEmpty(parent))
                            return parent;
                    }
                    return normThumb;
                }
            }
            catch { }

            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(local))
                return Path.Combine(local, SettingsStore.SettingsFolderName);
            return "";
        }

        public static string GetDefaultTempRootDirectory()
        {
            try
            {
                string tmp = Path.GetTempPath();
                if (!string.IsNullOrWhiteSpace(tmp))
                    return Path.Combine(tmp, SettingsStore.SettingsFolderName);
            }
            catch { }
            return "";
        }

        public static List<PuddingCleanupTarget> InspectDefaultTargets()
        {
            return InspectTargets(
                SettingsStore.GetSettingsDirectory(),
                GetDefaultLocalCacheRootDirectory(),
                GetDefaultTempRootDirectory(),
                false);
        }

        public static List<PuddingCleanupTarget> InspectTargets(
            string appDataPuddingDir,
            string localCachePuddingDir,
            string tempPuddingDir,
            bool includeMissingTemp)
        {
            List<PuddingCleanupTarget> list = new List<PuddingCleanupTarget>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string normApp = NormalizeDirectoryPath(appDataPuddingDir);
            if (!string.IsNullOrEmpty(normApp) && seen.Add(normApp))
            {
                list.Add(BuildTarget(
                    "appdata",
                    "配置、历史与日志",
                    "软件设置、常用收藏与最近目录、传输历史记录、改名撤销记录及崩溃日志",
                    normApp));
            }

            string normLocal = NormalizeDirectoryPath(localCachePuddingDir);
            if (!string.IsNullOrEmpty(normLocal) && seen.Add(normLocal))
            {
                list.Add(BuildTarget(
                    "local_cache",
                    "本地缩略图缓存",
                    "用于加速大图与列表预览的本地磁盘缩略图缓存",
                    normLocal));
            }

            string normTemp = NormalizeDirectoryPath(tempPuddingDir);
            if (!string.IsNullOrEmpty(normTemp) && seen.Add(normTemp))
            {
                PuddingCleanupTarget tmpTarget = BuildTarget(
                    "temp_cache",
                    "临时缓存目录",
                    "备用临时缩略图与运行缓存目录",
                    normTemp);
                if (tmpTarget.Exists || includeMissingTemp)
                    list.Add(tmpTarget);
            }

            return list;
        }

        private static PuddingCleanupTarget BuildTarget(string id, string title, string description, string normPath)
        {
            bool exists = false;
            int files = 0;
            long bytes = 0;
            try
            {
                exists = Directory.Exists(normPath);
                if (exists)
                    InspectDirectoryStats(normPath, out files, out bytes);
            }
            catch { }

            return new PuddingCleanupTarget
            {
                Id = id,
                Title = title,
                Description = description,
                DirectoryPath = normPath,
                Exists = exists,
                FileCount = files,
                TotalBytes = bytes,
                DefaultChecked = exists
            };
        }

        public static void InspectDirectoryStats(string dirPath, out int fileCount, out long totalBytes)
        {
            fileCount = 0;
            totalBytes = 0;
            if (string.IsNullOrWhiteSpace(dirPath) || !Directory.Exists(dirPath)) return;

            Stack<string> stack = new Stack<string>();
            stack.Push(dirPath);
            int visitedDirs = 0;
            const int maxDirs = 4096;
            const int maxFiles = 200000;

            while (stack.Count > 0 && visitedDirs < maxDirs && fileCount < maxFiles)
            {
                string cur = stack.Pop();
                visitedDirs++;

                try
                {
                    FileAttributes dirAttrs = File.GetAttributes(cur);
                    if ((dirAttrs & FileAttributes.ReparsePoint) != 0)
                        continue;
                }
                catch
                {
                    continue;
                }

                try
                {
                    foreach (string file in Directory.EnumerateFiles(cur))
                    {
                        if (fileCount >= maxFiles) break;
                        try
                        {
                            FileInfo fi = new FileInfo(file);
                            fileCount++;
                            if (fi.Exists && fi.Length > 0)
                                totalBytes += fi.Length;
                        }
                        catch { }
                    }
                }
                catch { }

                try
                {
                    foreach (string sub in Directory.EnumerateDirectories(cur))
                    {
                        try
                        {
                            FileAttributes subAttrs = File.GetAttributes(sub);
                            if ((subAttrs & FileAttributes.ReparsePoint) == 0)
                                stack.Push(sub);
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }

        public static bool IsAllowedPuddingDirectory(string candidatePath, IList<string> allowedRoots)
        {
            if (allowedRoots == null || allowedRoots.Count == 0) return false;
            string normCand = NormalizeDirectoryPath(candidatePath);
            if (string.IsNullOrEmpty(normCand)) return false;

            string leaf = "";
            try { leaf = Path.GetFileName(normCand) ?? ""; } catch { }
            if (!string.Equals(leaf, SettingsStore.SettingsFolderName, StringComparison.OrdinalIgnoreCase))
                return false;

            for (int i = 0; i < allowedRoots.Count; i++)
            {
                string normAllow = NormalizeDirectoryPath(allowedRoots[i]);
                if (!string.IsNullOrEmpty(normAllow) &&
                    string.Equals(normCand, normAllow, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        public static PuddingCleanupResult DeleteAllowedDirectories(IList<string> selectedPaths, IList<string> allowedRoots)
        {
            PuddingCleanupResult res = new PuddingCleanupResult();
            if (selectedPaths == null || selectedPaths.Count == 0) return res;

            HashSet<string> processed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < selectedPaths.Count; i++)
            {
                string raw = selectedPaths[i];
                if (string.IsNullOrWhiteSpace(raw)) continue;

                if (!IsAllowedPuddingDirectory(raw, allowedRoots))
                {
                    res.FailedPaths.Add(raw);
                    res.Errors.Add("安全校验拦截：路径不在 Pudding 允许清理的目录白名单内 (" + raw + ")");
                    continue;
                }

                string norm = NormalizeDirectoryPath(raw);
                if (!processed.Add(norm)) continue;
                if (!Directory.Exists(norm)) continue;

                int filesDeleted = 0;
                long bytesFreed = 0;
                string err;
                if (TryDeleteDirectoryTreeNoFollow(norm, ref filesDeleted, ref bytesFreed, out err))
                {
                    res.DeletedDirectories++;
                    res.DeletedFiles += filesDeleted;
                    res.FreedBytes += bytesFreed;
                }
                else
                {
                    res.DeletedFiles += filesDeleted;
                    res.FreedBytes += bytesFreed;
                    res.FailedPaths.Add(norm);
                    res.Errors.Add(string.IsNullOrEmpty(err) ? ("无法完全删除目录: " + norm) : err);
                }
            }

            return res;
        }

        private static bool TryDeleteDirectoryTreeNoFollow(string dirPath, ref int filesDeleted, ref long bytesFreed, out string error)
        {
            error = "";
            try
            {
                if (!Directory.Exists(dirPath)) return true;

                FileAttributes rootAttrs = File.GetAttributes(dirPath);
                if ((rootAttrs & FileAttributes.ReparsePoint) != 0)
                {
                    Directory.Delete(dirPath, false);
                    return true;
                }

                string firstErr = "";
                string[] files = new string[0];
                try { files = Directory.GetFiles(dirPath); }
                catch (Exception ex) { firstErr = ex.Message; }

                for (int i = 0; i < files.Length; i++)
                {
                    string f = files[i];
                    long len = 0;
                    try
                    {
                        FileInfo fi = new FileInfo(f);
                        if (fi.Exists) len = fi.Length;
                    }
                    catch { }

                    if (TryDeleteSingleFileWithRetry(f, out error))
                    {
                        filesDeleted++;
                        if (len > 0) bytesFreed += len;
                    }
                    else if (string.IsNullOrEmpty(firstErr))
                    {
                        firstErr = error;
                    }
                }

                string[] subDirs = new string[0];
                try { subDirs = Directory.GetDirectories(dirPath); }
                catch (Exception ex) { if (string.IsNullOrEmpty(firstErr)) firstErr = ex.Message; }

                for (int i = 0; i < subDirs.Length; i++)
                {
                    string subErr;
                    if (!TryDeleteDirectoryTreeNoFollow(subDirs[i], ref filesDeleted, ref bytesFreed, out subErr))
                    {
                        if (string.IsNullOrEmpty(firstErr)) firstErr = subErr;
                    }
                }

                try
                {
                    if ((rootAttrs & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(dirPath, rootAttrs & ~FileAttributes.ReadOnly);
                }
                catch { }

                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        if (!Directory.Exists(dirPath)) return string.IsNullOrEmpty(firstErr);
                        Directory.Delete(dirPath, false);
                        return string.IsNullOrEmpty(firstErr);
                    }
                    catch (Exception ex)
                    {
                        if (attempt == 0)
                        {
                            System.Threading.Thread.Sleep(45);
                            continue;
                        }
                        error = string.IsNullOrEmpty(firstErr) ? ex.Message : firstErr;
                        return false;
                    }
                }

                error = firstErr;
                return string.IsNullOrEmpty(firstErr);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static bool TryDeleteSingleFileWithRetry(string filePath, out string error)
        {
            error = "";
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    if (!File.Exists(filePath)) return true;
                    FileAttributes attrs = File.GetAttributes(filePath);
                    if ((attrs & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System)) != 0)
                        File.SetAttributes(filePath, FileAttributes.Normal);
                    File.Delete(filePath);
                    return true;
                }
                catch (Exception ex)
                {
                    if (attempt == 0)
                    {
                        System.Threading.Thread.Sleep(45);
                        continue;
                    }
                    error = Path.GetFileName(filePath) + ": " + ex.Message;
                    return false;
                }
            }
            return false;
        }
    }
}
