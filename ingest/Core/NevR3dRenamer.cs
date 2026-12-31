using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace PuddingIngest.Core
{
    public class RenameItem : INotifyPropertyChanged
    {
        private BitmapSource _thumbnailImage;

        public event PropertyChangedEventHandler PropertyChanged;

        private void OnPropertyChanged(string propName)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null)
                handler(this, new PropertyChangedEventArgs(propName));
        }

        public string SrcPath { get; set; }
        public string DstPath { get; set; }
        public string RelDir { get; set; }
        public string SrcName { get; set; }
        public string DstName { get; set; }
        public long SizeBytes { get; set; }
        public string Status { get; set; } // READY, CONFLICT, SKIPPED, SUCCESS, ERROR
        public string Message { get; set; }

        internal bool ThumbnailAttempted { get; set; }

        public BitmapSource ThumbnailImage
        {
            get { return _thumbnailImage; }
            set
            {
                if (!ReferenceEquals(_thumbnailImage, value))
                {
                    _thumbnailImage = value;
                    OnPropertyChanged("ThumbnailImage");
                    OnPropertyChanged("HasThumbnail");
                }
            }
        }

        public bool HasThumbnail
        {
            get { return _thumbnailImage != null; }
        }

        public string ExtBadge
        {
            get
            {
                string ext = Path.GetExtension(SrcName ?? SrcPath ?? "") ?? "";
                string clean = ext.TrimStart('.').ToUpperInvariant();
                return string.IsNullOrEmpty(clean) ? "RAW" : clean;
            }
        }

        public string FormattedSize
        {
            get { return FormatUtilities.FormatBytes(SizeBytes); }
        }
    }

    [DataContract]
    public class RenameHistoryOp
    {
        [DataMember(Name = "src")] public string Src { get; set; }
        [DataMember(Name = "dst")] public string Dst { get; set; }
        [DataMember(Name = "original_src_name")] public string OriginalSrcName { get; set; }
        [DataMember(Name = "original_dst_name")] public string OriginalDstName { get; set; }
    }

    [DataContract]
    public class RenameHistoryBatch
    {
        [DataMember(Name = "timestamp")] public string Timestamp { get; set; }
        [DataMember(Name = "operations")] public List<RenameHistoryOp> Operations { get; set; }
    }

    public class NevR3dRenamer
    {
        private readonly string _historyFile;

        public NevR3dRenamer(string customHistoryFile)
        {
            if (!string.IsNullOrEmpty(customHistoryFile))
            {
                _historyFile = customHistoryFile;
            }
            else
            {
                string dir = SettingsStore.GetSettingsDirectory();
                _historyFile = Path.Combine(dir, "rename_history.json");
            }
        }

        public static string NormalizeExtension(string ext)
        {
            if (string.IsNullOrWhiteSpace(ext)) return "";
            string e = ext.Trim();
            if (!e.StartsWith(".")) e = "." + e;
            return e;
        }

        public static List<string> CleanTargetPaths(IEnumerable<string> rawInputs)
        {
            List<string> tokens = new List<string>();
            if (rawInputs == null) return tokens;

            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Regex splitLines = new Regex(@"[\r\n\|]+");

            foreach (string raw in rawInputs)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string[] lines = splitLines.Split(raw);
                foreach (string line in lines)
                {
                    string cleaned = line.Trim().Trim('"', '\'').Trim();
                    if (string.IsNullOrEmpty(cleaned)) continue;
                    string key = cleaned;
                    try { if (File.Exists(cleaned) || Directory.Exists(cleaned)) key = Path.GetFullPath(cleaned); } catch { }
                    if (seen.Add(key))
                        tokens.Add(key);
                }
            }
            return tokens;
        }

        public List<RenameItem> Scan(IEnumerable<string> targets, string sourceExt, string targetExt, bool recursive)
        {
            string srcExtLower = NormalizeExtension(sourceExt).ToLowerInvariant();
            if (string.IsNullOrEmpty(srcExtLower) || srcExtLower == ".") srcExtLower = ".nev";
            string dstExt = NormalizeExtension(targetExt);
            if (string.IsNullOrEmpty(dstExt) || dstExt == ".") dstExt = ".R3D";

            List<RenameItem> items = new List<RenameItem>();
            HashSet<string> seenSrc = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string p in CleanTargetPaths(targets))
            {
                if (File.Exists(p))
                {
                    ProcessFile(p, Path.GetDirectoryName(p), srcExtLower, dstExt, seenSrc, items);
                }
                else if (Directory.Exists(p))
                {
                    Stack<string> pendingDirs = new Stack<string>();
                    pendingDirs.Push(p);
                    while (pendingDirs.Count > 0)
                    {
                        string curDir = pendingDirs.Pop();
                        bool isRootDir = string.Equals(curDir, p, StringComparison.OrdinalIgnoreCase);
                        if (!isRootDir)
                        {
                            try
                            {
                                if ((File.GetAttributes(curDir) & FileAttributes.ReparsePoint) != 0)
                                    continue;
                            }
                            catch { }
                        }

                        try
                        {
                            foreach (string f in Directory.GetFiles(curDir))
                            {
                                try
                                {
                                    if ((File.GetAttributes(f) & FileAttributes.ReparsePoint) != 0)
                                        continue;
                                }
                                catch { }
                                ProcessFile(f, p, srcExtLower, dstExt, seenSrc, items);
                            }
                        }
                        catch { }

                        if (recursive)
                        {
                            try
                            {
                                foreach (string sub in Directory.GetDirectories(curDir))
                                {
                                    string dName = Path.GetFileName(sub);
                                    if (string.IsNullOrEmpty(dName)) continue;
                                    if (string.Equals(dName, "$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase) ||
                                        string.Equals(dName, "System Volume Information", StringComparison.OrdinalIgnoreCase))
                                        continue;
                                    pendingDirs.Push(sub);
                                }
                            }
                            catch { }
                        }
                    }
                }
            }

            items.Sort(delegate(RenameItem a, RenameItem b)
            {
                return string.Compare(a.SrcPath, b.SrcPath, StringComparison.OrdinalIgnoreCase);
            });
            return items;
        }

        private static void ProcessFile(
            string filePath,
            string baseDir,
            string srcExtLower,
            string dstExt,
            HashSet<string> seenSrc,
            List<RenameItem> items)
        {
            string fullSrc;
            try { fullSrc = Path.GetFullPath(filePath); }
            catch { fullSrc = filePath; }

            if (!seenSrc.Add(fullSrc)) return;
            string ext = Path.GetExtension(fullSrc);
            if (!string.Equals(ext, srcExtLower, StringComparison.OrdinalIgnoreCase)) return;

            string srcName = Path.GetFileName(fullSrc);
            string stem = Path.GetFileNameWithoutExtension(fullSrc);
            string dstName = stem + dstExt;
            string parentDir = Path.GetDirectoryName(fullSrc) ?? "";
            string dstPath = Path.Combine(parentDir, dstName);

            long sizeBytes = 0;
            try { sizeBytes = new FileInfo(fullSrc).Length; } catch { }

            string relDir = parentDir;
            if (!string.IsNullOrEmpty(baseDir))
            {
                string normBase = baseDir.TrimEnd('\\', '/');
                if (string.Equals(parentDir.TrimEnd('\\', '/'), normBase, StringComparison.OrdinalIgnoreCase))
                    relDir = Path.GetFileName(normBase);
                else if (parentDir.StartsWith(normBase + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    relDir = parentDir.Substring(normBase.Length + 1);
            }

            string status;
            string msg;
            if (string.Equals(dstPath, fullSrc, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(srcName, dstName, StringComparison.Ordinal))
            {
                status = "SKIPPED";
                msg = "源文件与目标文件完全相同";
            }
            else if (!string.Equals(dstPath, fullSrc, StringComparison.OrdinalIgnoreCase) && File.Exists(dstPath))
            {
                status = "CONFLICT";
                msg = "目标文件已存在，为防覆盖已标记为冲突跳过";
            }
            else
            {
                status = "READY";
                msg = "准备就绪";
            }

            items.Add(new RenameItem
            {
                SrcPath = fullSrc,
                DstPath = dstPath,
                RelDir = string.IsNullOrEmpty(relDir) ? "." : relDir,
                SrcName = srcName,
                DstName = dstName,
                SizeBytes = sizeBytes,
                Status = status,
                Message = msg
            });
        }

        public void ExecuteRename(IList<RenameItem> items, bool dryRun, out int successCount, out int skippedCount, out int failedCount)
        {
            successCount = 0;
            skippedCount = 0;
            failedCount = 0;
            List<RenameHistoryOp> ops = new List<RenameHistoryOp>();
            try
            {
                foreach (RenameItem item in items)
                {
                    if (item.Status != "READY")
                    {
                        skippedCount++;
                        continue;
                    }

                    if (dryRun)
                    {
                        item.Status = "SUCCESS (DRY-RUN)";
                        item.Message = "模拟测试成功 (未做实际改动)";
                        successCount++;
                        continue;
                    }

                    bool sameIgnoreCase = string.Equals(item.SrcPath, item.DstPath, StringComparison.OrdinalIgnoreCase);
                    if (!sameIgnoreCase && File.Exists(item.DstPath))
                    {
                        item.Status = "CONFLICT";
                        item.Message = "重命名时目标文件已存在，跳过防止覆盖";
                        skippedCount++;
                        continue;
                    }

                    try
                    {
                        File.Move(item.SrcPath, item.DstPath);
                        item.Status = "SUCCESS";
                        item.Message = "重命名成功";
                        successCount++;
                        ops.Add(new RenameHistoryOp
                        {
                            Src = item.SrcPath,
                            Dst = item.DstPath,
                            OriginalSrcName = item.SrcName,
                            OriginalDstName = item.DstName
                        });
                    }
                    catch (Exception ex)
                    {
                        item.Status = "ERROR";
                        item.Message = "重命名失败: " + ex.Message;
                        failedCount++;
                    }
                }
            }
            finally
            {
                if (!dryRun && ops.Count > 0)
                    SaveHistoryRecord(ops);
            }
        }

        private static bool IsSafeUndoOperation(RenameHistoryOp op)
        {
            if (op == null || string.IsNullOrWhiteSpace(op.Src) || string.IsNullOrWhiteSpace(op.Dst))
                return false;
            try
            {
                string srcFull = Path.GetFullPath(op.Src.Trim());
                string dstFull = Path.GetFullPath(op.Dst.Trim());
                string srcDir = (Path.GetDirectoryName(srcFull) ?? "").TrimEnd('\\', '/');
                string dstDir = (Path.GetDirectoryName(dstFull) ?? "").TrimEnd('\\', '/');
                if (!string.Equals(srcDir, dstDir, StringComparison.OrdinalIgnoreCase))
                    return false;
                string srcStem = Path.GetFileNameWithoutExtension(srcFull);
                string dstStem = Path.GetFileNameWithoutExtension(dstFull);
                if (!string.Equals(srcStem, dstStem, StringComparison.OrdinalIgnoreCase))
                    return false;
                string srcExt = Path.GetExtension(srcFull) ?? "";
                string dstExt = Path.GetExtension(dstFull) ?? "";
                bool srcValid = string.Equals(srcExt, ".nev", StringComparison.OrdinalIgnoreCase) || string.Equals(srcExt, ".r3d", StringComparison.OrdinalIgnoreCase);
                bool dstValid = string.Equals(dstExt, ".nev", StringComparison.OrdinalIgnoreCase) || string.Equals(dstExt, ".r3d", StringComparison.OrdinalIgnoreCase);
                return srcValid && dstValid;
            }
            catch
            {
                return false;
            }
        }

        public bool PeekLastBatchSummary(out string timestamp, out string sampleDir, out int opCount)
        {
            timestamp = "";
            sampleDir = "";
            opCount = 0;
            List<RenameHistoryBatch> history = LoadHistory();
            if (history.Count == 0) return false;
            RenameHistoryBatch last = history[history.Count - 1];
            timestamp = last.Timestamp ?? "";
            opCount = last.Operations != null ? last.Operations.Count : 0;
            if (opCount > 0 && last.Operations[0] != null && !string.IsNullOrEmpty(last.Operations[0].Dst))
            {
                try { sampleDir = Path.GetDirectoryName(last.Operations[0].Dst) ?? ""; } catch { sampleDir = ""; }
            }
            return true;
        }

        public int UndoLastBatch(out int failedCount, out string message)
        {
            failedCount = 0;
            int successCount = 0;
            bool ioFailed;
            List<RenameHistoryBatch> history = LoadHistory(out ioFailed);
            if (ioFailed)
            {
                message = "重命名历史文件正被占用，暂时无法执行撤销。";
                return 0;
            }
            if (history.Count == 0)
            {
                message = "没有可撤销的重命名历史记录";
                return 0;
            }

            RenameHistoryBatch last = history[history.Count - 1];
            history.RemoveAt(history.Count - 1);
            if (last.Operations == null || last.Operations.Count == 0)
            {
                SaveHistoryList(history);
                message = "上一批次中没有包含操作记录";
                return 0;
            }

            List<RenameHistoryOp> failedOps = new List<RenameHistoryOp>();
            for (int i = last.Operations.Count - 1; i >= 0; i--)
            {
                RenameHistoryOp op = last.Operations[i];
                if (!IsSafeUndoOperation(op))
                {
                    failedCount++;
                    failedOps.Add(op);
                    continue;
                }
                if (!File.Exists(op.Dst))
                {
                    failedCount++;
                    failedOps.Add(op);
                    continue;
                }
                bool conflict = !string.Equals(op.Src, op.Dst, StringComparison.OrdinalIgnoreCase) && File.Exists(op.Src);
                if (conflict)
                {
                    failedCount++;
                    failedOps.Add(op);
                    continue;
                }
                try
                {
                    File.Move(op.Dst, op.Src);
                    successCount++;
                }
                catch
                {
                    failedCount++;
                    failedOps.Add(op);
                }
            }

            if (failedOps.Count > 0)
            {
                failedOps.Reverse();
                last.Operations = failedOps;
                history.Add(last);
            }
            SaveHistoryList(history);

            message = string.Format("撤销完成：成功恢复 {0} 个文件", successCount);
            if (failedCount > 0)
                message += string.Format("，失败 {0} 个（已保留记录）", failedCount);
            return successCount;
        }

        public bool HasUndoHistory()
        {
            return LoadHistory().Count > 0;
        }

        private void SaveHistoryRecord(List<RenameHistoryOp> ops)
        {
            bool ioFailed;
            List<RenameHistoryBatch> history = LoadHistory(out ioFailed);
            if (ioFailed) return;
            history.Add(new RenameHistoryBatch
            {
                Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Operations = ops
            });
            SaveHistoryList(history);
        }

        private List<RenameHistoryBatch> LoadHistory()
        {
            bool ioFailed;
            return LoadHistory(out ioFailed);
        }

        private List<RenameHistoryBatch> LoadHistory(out bool ioFailed)
        {
            List<RenameHistoryBatch> loaded = AtomicFileStore.ReadAndParseSafe<List<RenameHistoryBatch>>(_historyFile, delegate(byte[] raw)
            {
                using (MemoryStream ms = new MemoryStream(raw))
                {
                    DataContractJsonSerializer ser = new DataContractJsonSerializer(typeof(List<RenameHistoryBatch>));
                    return ser.ReadObject(ms) as List<RenameHistoryBatch>;
                }
            }, out ioFailed);
            return loaded ?? new List<RenameHistoryBatch>();
        }

        private void SaveHistoryList(List<RenameHistoryBatch> history)
        {
            try
            {
                using (MemoryStream ms = new MemoryStream())
                {
                    DataContractJsonSerializer ser = new DataContractJsonSerializer(typeof(List<RenameHistoryBatch>));
                    ser.WriteObject(ms, history);
                    AtomicFileStore.WriteBytesAtomic(_historyFile, ms.ToArray());
                }
            }
            catch { }
        }
    }
}
