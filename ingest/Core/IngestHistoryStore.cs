using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace PuddingIngest.Core
{
    public enum CardMatchKind
    {
        None = 0,
        Exact = 1,
        AppendNewFiles = 2,
        Partial = 3
    }

    public enum ArchiveTargetAvailability
    {
        Unknown = 0,
        VerifiedPresent = 1,
        TargetDiskOffline = 2,
        DeletedOrEmpty = 3
    }

    public sealed class TransferHistoryMetadata
    {
        public string SourceDir { get; set; }
        public int SuccessCount { get; set; }
        public int SkippedCount { get; set; }
        public int ProtectedKeptCount { get; set; }
        public int ErrorCount { get; set; }
        public int SecondaryErrorCount { get; set; }
        public long BytesProcessed { get; set; }
        public double ElapsedSeconds { get; set; }
        public bool WasAborted { get; set; }
        public bool IsRetryBatch { get; set; }
        public int VideoRawCount { get; set; }
        public int PixelShiftCount { get; set; }
        public string PixelShiftTargetDir { get; set; }
        public string PixelShiftSampleFile { get; set; }
        public string ReportPath { get; set; }
        public string SecondaryReportPath { get; set; }
        public long ArchivedAtUtcTicksOverride { get; set; }
    }

    [DataContract]
    public sealed class CardArchiveRecord
    {
        [DataMember] public string RecordId { get; set; }
        [DataMember] public string CardFingerprint { get; set; }
        [DataMember] public long ArchivedAtUtcTicks { get; set; }
        [DataMember] public string SourceDir { get; set; }
        [DataMember] public string TargetProjectDir { get; set; }
        [DataMember] public string TargetSecondaryDir { get; set; }
        [DataMember] public string Mode { get; set; }
        [DataMember] public int FileCount { get; set; }
        [DataMember] public long TotalBytes { get; set; }
        [DataMember] public int SuccessCount { get; set; }
        [DataMember] public int SkippedCount { get; set; }
        [DataMember] public int ProtectedKeptCount { get; set; }
        [DataMember] public int ErrorCount { get; set; }
        [DataMember] public int SecondaryErrorCount { get; set; }
        [DataMember] public double ElapsedSeconds { get; set; }
        [DataMember] public bool WasAborted { get; set; }
        [DataMember] public bool IsRetryBatch { get; set; }
        [DataMember] public int VideoRawCount { get; set; }
        [DataMember] public int PixelShiftCount { get; set; }
        [DataMember] public string PixelShiftTargetDir { get; set; }
        [DataMember] public string PixelShiftSampleFile { get; set; }
        [DataMember] public string ReportPath { get; set; }
        [DataMember] public string SecondaryReportPath { get; set; }
        [DataMember] public bool EligibleForCardMatch { get; set; }
        [DataMember] public List<ulong> ItemHashes { get; set; }
        [DataMember] public int HashVersion { get; set; }

        public CardArchiveRecord()
        {
            EligibleForCardMatch = true;
        }

        [OnDeserializing]
        private void OnDeserializingDefaults(StreamingContext ctx)
        {
            // Legacy JSON entries without EligibleForCardMatch were only written on fully succeeded batches.
            EligibleForCardMatch = true;
        }

        public DateTime ArchivedAtLocal
        {
            get
            {
                return ArchivedAtUtcTicks > 0
                    ? new DateTime(ArchivedAtUtcTicks, DateTimeKind.Utc).ToLocalTime()
                    : DateTime.MinValue;
            }
        }

        public bool IsCutMode
        {
            get { return string.Equals(Mode, "cut", StringComparison.OrdinalIgnoreCase); }
        }

        public bool HasSecondary
        {
            get { return !string.IsNullOrWhiteSpace(TargetSecondaryDir); }
        }

        public bool HasAnyError
        {
            get { return ErrorCount > 0 || SecondaryErrorCount > 0; }
        }

        public string ResultStatusCode
        {
            get
            {
                if (WasAborted) return "aborted";
                if (HasAnyError) return "error";
                return "success";
            }
        }
    }

    [DataContract]
    public sealed class IngestHistoryDatabase
    {
        [DataMember] public List<CardArchiveRecord> Records { get; set; }

        public IngestHistoryDatabase()
        {
            Records = new List<CardArchiveRecord>();
        }
    }

    public sealed class CardHistoryMatch
    {
        public CardMatchKind MatchKind { get; set; }
        public CardArchiveRecord Record { get; set; }
        public int MatchedCount { get; set; }
        public int NewFileCount { get; set; }
        public int TotalCurrentCount { get; set; }
        public List<MediaItem> NewItems { get; set; }
        public ArchiveTargetAvailability TargetAvailability { get; set; }
        public List<string> SkippedDeletedTargetDirs { get; set; }

        public CardHistoryMatch()
        {
            NewItems = new List<MediaItem>();
            SkippedDeletedTargetDirs = new List<string>();
        }
    }

    public enum CardEjectArchiveState
    {
        Unscanned = 0,
        NotCopied = 1,
        Partial = 2,
        Archived = 3,
        Error = 4
    }

    public sealed class CardEjectStatusInfo
    {
        public CardEjectArchiveState State { get; set; }
        public string BadgeText { get; set; }
        public string DetailText { get; set; }
        public bool IsCurrentlyLoaded { get; set; }
        public string TargetProjectDir { get; set; }
    }

    public static class CardEjectStatusResolver
    {
        public static CardEjectStatusInfo Resolve(
            bool isLoaded,
            int loadedVisibleItemCount,
            CardEjectStatusInfo sessionStatus,
            CardHistoryMatch historyMatch)
        {
            if (sessionStatus != null)
            {
                return new CardEjectStatusInfo
                {
                    State = sessionStatus.State,
                    BadgeText = sessionStatus.BadgeText ?? "",
                    DetailText = sessionStatus.DetailText ?? "",
                    IsCurrentlyLoaded = isLoaded,
                    TargetProjectDir = sessionStatus.TargetProjectDir ?? ""
                };
            }

            if (isLoaded)
            {
                if (historyMatch != null &&
                    historyMatch.Record != null &&
                    historyMatch.MatchKind != CardMatchKind.None &&
                    historyMatch.TargetAvailability != ArchiveTargetAvailability.DeletedOrEmpty)
                {
                    string targetDir = historyMatch.Record.TargetProjectDir ?? "";
                    if (historyMatch.TargetAvailability == ArchiveTargetAvailability.TargetDiskOffline)
                    {
                        string offlineDetail;
                        if (historyMatch.MatchKind == CardMatchKind.Exact)
                            offlineDetail = string.Format("曾归档 {0} 项 · 原目标盘未连接，请确认备份仍在", historyMatch.TotalCurrentCount);
                        else if (historyMatch.MatchKind == CardMatchKind.AppendNewFiles)
                            offlineDetail = string.Format("曾归档 {0} 项（原盘离线）· 另有 {1} 项未拷", historyMatch.MatchedCount, historyMatch.NewFileCount);
                        else
                            offlineDetail = string.Format("曾归档 {0}/{1} 项 · 原目标盘未连接", historyMatch.MatchedCount, historyMatch.TotalCurrentCount);

                        return new CardEjectStatusInfo
                        {
                            State = CardEjectArchiveState.Partial,
                            BadgeText = "原盘离线",
                            DetailText = offlineDetail,
                            IsCurrentlyLoaded = true,
                            TargetProjectDir = targetDir
                        };
                    }

                    if (historyMatch.MatchKind == CardMatchKind.Exact)
                    {
                        return new CardEjectStatusInfo
                        {
                            State = CardEjectArchiveState.Archived,
                            BadgeText = "已拷完",
                            DetailText = string.Format("历史已完整归档 ({0} 项)", historyMatch.TotalCurrentCount),
                            IsCurrentlyLoaded = true,
                            TargetProjectDir = targetDir
                        };
                    }
                    if (historyMatch.MatchKind == CardMatchKind.AppendNewFiles)
                    {
                        return new CardEjectStatusInfo
                        {
                            State = CardEjectArchiveState.Partial,
                            BadgeText = string.Format("有新增 {0}", historyMatch.NewFileCount),
                            DetailText = string.Format("已归档 {0} 项 · 另有 {1} 项未拷", historyMatch.MatchedCount, historyMatch.NewFileCount),
                            IsCurrentlyLoaded = true,
                            TargetProjectDir = targetDir
                        };
                    }
                    return new CardEjectStatusInfo
                    {
                        State = CardEjectArchiveState.Partial,
                        BadgeText = "部分已拷",
                        DetailText = string.Format("历史已归档 {0}/{1} 项", historyMatch.MatchedCount, historyMatch.TotalCurrentCount),
                        IsCurrentlyLoaded = true,
                        TargetProjectDir = targetDir
                    };
                }

                if (loadedVisibleItemCount <= 0)
                {
                    return new CardEjectStatusInfo
                    {
                        State = CardEjectArchiveState.Unscanned,
                        BadgeText = "无素材",
                        DetailText = "当前已加载 · 未发现待拷素材",
                        IsCurrentlyLoaded = true
                    };
                }

                return new CardEjectStatusInfo
                {
                    State = CardEjectArchiveState.NotCopied,
                    BadgeText = "未拷贝",
                    DetailText = string.Format("当前已加载 {0} 项 · 尚未归档", loadedVisibleItemCount),
                    IsCurrentlyLoaded = true
                };
            }

            return new CardEjectStatusInfo
            {
                State = CardEjectArchiveState.Unscanned,
                BadgeText = "未扫描",
                DetailText = "尚未加载扫描 · 点击可直接安全弹出",
                IsCurrentlyLoaded = false
            };
        }
    }

    public static class IngestHistoryStore
    {
        private const int CurrentHashVersion = 2;
        private const int MaxStoredRecords = 200;
        private const int MaxItemHashesPerRecord = 25000;
        private static readonly object HistoryIoLock = new object();

        public static string GetHistoryFilePath()
        {
            return Path.Combine(SettingsStore.GetSettingsDirectory(), "ingest_history.json");
        }

        private static long GetStableTimestampSeconds(MediaItem it)
        {
            if (it == null) return 0;
            if (!double.IsNaN(it.ModifiedUnixSeconds) && !double.IsInfinity(it.ModifiedUnixSeconds) && it.ModifiedUnixSeconds > 0.5)
                return (long)Math.Round(it.ModifiedUnixSeconds);
            DateTime dt = it.ModifiedTime > DateTime.MinValue ? it.ModifiedTime : it.ShootTime;
            if (dt > new DateTime(1971, 1, 1))
            {
                DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                return (long)Math.Round((dt.ToUniversalTime() - epoch).TotalSeconds);
            }
            return 0;
        }

        private static string BuildItemSignatureKey(MediaItem it, int hashVersion)
        {
            string fname = it.FileName ?? Path.GetFileName(it.SourcePath) ?? "";
            if (hashVersion >= 2)
                return string.Format("{0}|{1}|{2}", fname.ToUpperInvariant(), it.SizeBytes, GetStableTimestampSeconds(it));
            return string.Format("{0}|{1}", fname.ToUpperInvariant(), it.SizeBytes);
        }

        private static List<MediaItem> SelectSignatureScope(IList<MediaItem> items)
        {
            List<MediaItem> scope = new List<MediaItem>();
            if (items == null || items.Count == 0) return scope;
            foreach (MediaItem it in items)
            {
                if (it != null && !string.Equals(it.Category, MediaCategories.Other, StringComparison.Ordinal))
                    scope.Add(it);
            }
            if (scope.Count == 0)
            {
                foreach (MediaItem it in items)
                {
                    if (it != null) scope.Add(it);
                }
            }
            return scope;
        }

        public static void ComputeCardSignature(
            IList<MediaItem> items,
            out string fingerprint,
            out List<ulong> itemHashes,
            out int fileCount,
            out long totalBytes)
        {
            ComputeCardSignatureInternal(items, CurrentHashVersion, out fingerprint, out itemHashes, out fileCount, out totalBytes);
        }

        private static void ComputeCardSignatureInternal(
            IList<MediaItem> items,
            int hashVersion,
            out string fingerprint,
            out List<ulong> itemHashes,
            out int fileCount,
            out long totalBytes)
        {
            fingerprint = "";
            itemHashes = new List<ulong>();
            fileCount = 0;
            totalBytes = 0;
            List<MediaItem> scope = SelectSignatureScope(items);
            if (scope.Count == 0) return;

            List<string> keys = new List<string>(scope.Count);
            HashSet<ulong> uniqueHashes = new HashSet<ulong>();
            foreach (MediaItem it in scope)
            {
                string key = BuildItemSignatureKey(it, hashVersion);
                keys.Add(key);
                totalBytes += Math.Max(0, it.SizeBytes);
                fileCount++;
                ulong h = ComputeFnv1a64(key);
                if (uniqueHashes.Add(h) && itemHashes.Count < MaxItemHashesPerRecord)
                    itemHashes.Add(h);
            }

            keys.Sort(StringComparer.Ordinal);
            using (SHA256 sha = SHA256.Create())
            {
                string prefix = hashVersion >= 2 ? "NXC2" : "NXC1";
                byte[] header = Encoding.UTF8.GetBytes(string.Format("{0}:{1}:{2}\n", prefix, fileCount, totalBytes));
                sha.TransformBlock(header, 0, header.Length, null, 0);
                foreach (string k in keys)
                {
                    byte[] line = Encoding.UTF8.GetBytes(k + "\n");
                    sha.TransformBlock(line, 0, line.Length, null, 0);
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                StringBuilder hex = new StringBuilder(sha.Hash.Length * 2);
                for (int i = 0; i < sha.Hash.Length; i++)
                    hex.Append(sha.Hash[i].ToString("x2"));
                fingerprint = hex.ToString();
            }
        }

        public static bool RecordBatchArchive(
            IList<MediaItem> archivedItems,
            string targetProjectDir,
            string targetSecondaryDir,
            string mode)
        {
            string ignoredError;
            return RecordBatchArchiveToFile(GetHistoryFilePath(), archivedItems, targetProjectDir, targetSecondaryDir, mode, null, out ignoredError);
        }

        public static bool RecordBatchArchive(
            IList<MediaItem> archivedItems,
            string targetProjectDir,
            string targetSecondaryDir,
            string mode,
            TransferHistoryMetadata meta)
        {
            string ignoredError;
            return RecordBatchArchiveToFile(GetHistoryFilePath(), archivedItems, targetProjectDir, targetSecondaryDir, mode, meta, out ignoredError);
        }

        public static bool RecordBatchArchive(
            IList<MediaItem> archivedItems,
            string targetProjectDir,
            string targetSecondaryDir,
            string mode,
            TransferHistoryMetadata meta,
            out string errorMessage)
        {
            return RecordBatchArchiveToFile(GetHistoryFilePath(), archivedItems, targetProjectDir, targetSecondaryDir, mode, meta, out errorMessage);
        }

        public static bool RecordBatchArchiveToFile(
            string path,
            IList<MediaItem> archivedItems,
            string targetProjectDir,
            string targetSecondaryDir,
            string mode)
        {
            string ignoredError;
            return RecordBatchArchiveToFile(path, archivedItems, targetProjectDir, targetSecondaryDir, mode, null, out ignoredError);
        }

        public static bool RecordBatchArchiveToFile(
            string path,
            IList<MediaItem> archivedItems,
            string targetProjectDir,
            string targetSecondaryDir,
            string mode,
            TransferHistoryMetadata meta)
        {
            string ignoredError;
            return RecordBatchArchiveToFile(path, archivedItems, targetProjectDir, targetSecondaryDir, mode, meta, out ignoredError);
        }

        public static bool RecordBatchArchiveToFile(
            string path,
            IList<MediaItem> archivedItems,
            string targetProjectDir,
            string targetSecondaryDir,
            string mode,
            TransferHistoryMetadata meta,
            out string errorMessage)
        {
            errorMessage = "";
            if (string.IsNullOrEmpty(path) || string.IsNullOrWhiteSpace(targetProjectDir))
            {
                errorMessage = "历史记录路径或归档目录为空";
                return false;
            }

            bool hasItems = archivedItems != null && archivedItems.Count > 0;
            bool eligible = meta == null
                ? hasItems
                : (!meta.WasAborted && meta.ErrorCount == 0 && meta.SecondaryErrorCount == 0 && (meta.SuccessCount + meta.SkippedCount) > 0 && hasItems);

            string fp = "";
            List<ulong> hashes = null;
            int cnt = 0;
            long bytes = 0;
            if (hasItems)
            {
                ComputeCardSignatureInternal(archivedItems, CurrentHashVersion, out fp, out hashes, out cnt, out bytes);
            }

            if (meta != null)
            {
                if (cnt <= 0)
                    cnt = Math.Max(0, meta.SuccessCount + meta.SkippedCount + meta.ErrorCount);
                if (meta.BytesProcessed > 0)
                    bytes = meta.BytesProcessed;
            }
            if (cnt <= 0 && meta == null) return true;

            CardArchiveRecord rec = new CardArchiveRecord
            {
                RecordId = Guid.NewGuid().ToString("N"),
                CardFingerprint = eligible ? fp : "",
                ArchivedAtUtcTicks = (meta != null && meta.ArchivedAtUtcTicksOverride > 0)
                    ? meta.ArchivedAtUtcTicksOverride
                    : DateTime.UtcNow.Ticks,
                SourceDir = meta != null ? (meta.SourceDir ?? "") : "",
                TargetProjectDir = targetProjectDir,
                TargetSecondaryDir = targetSecondaryDir ?? "",
                Mode = string.IsNullOrEmpty(mode) ? "copy" : mode,
                FileCount = cnt,
                TotalBytes = bytes,
                SuccessCount = meta != null ? meta.SuccessCount : cnt,
                SkippedCount = meta != null ? meta.SkippedCount : 0,
                ProtectedKeptCount = meta != null ? meta.ProtectedKeptCount : 0,
                ErrorCount = meta != null ? meta.ErrorCount : 0,
                SecondaryErrorCount = meta != null ? meta.SecondaryErrorCount : 0,
                ElapsedSeconds = meta != null ? meta.ElapsedSeconds : 0.0,
                WasAborted = meta != null && meta.WasAborted,
                IsRetryBatch = meta != null && meta.IsRetryBatch,
                VideoRawCount = meta != null ? Math.Max(0, meta.VideoRawCount) : 0,
                PixelShiftCount = meta != null ? Math.Max(0, meta.PixelShiftCount) : 0,
                PixelShiftTargetDir = meta != null ? (meta.PixelShiftTargetDir ?? "") : "",
                PixelShiftSampleFile = meta != null ? (meta.PixelShiftSampleFile ?? "") : "",
                ReportPath = meta != null ? (meta.ReportPath ?? "") : "",
                SecondaryReportPath = meta != null ? (meta.SecondaryReportPath ?? "") : "",
                EligibleForCardMatch = eligible,
                ItemHashes = eligible ? hashes : null,
                HashVersion = CurrentHashVersion
            };

            lock (HistoryIoLock)
            {
                bool ioFailed;
                IngestHistoryDatabase db = LoadDatabase(path, out ioFailed);
                if (ioFailed)
                {
                    errorMessage = "历史记录文件当前被占用或无法读取，为防止覆盖既有记录已中止写入";
                    return false;
                }
                List<CardArchiveRecord> list = new List<CardArchiveRecord>();
                list.Add(rec);
                if (db.Records != null)
                {
                    foreach (CardArchiveRecord existing in db.Records)
                    {
                        if (existing != null)
                            list.Add(existing);
                    }
                }

                if (list.Count > MaxStoredRecords)
                    list.RemoveRange(MaxStoredRecords, list.Count - MaxStoredRecords);

                db.Records = list;
                return SaveDatabase(db, path, out errorMessage);
            }
        }

        public static List<CardArchiveRecord> LoadAllRecords()
        {
            return LoadAllRecordsFromFile(GetHistoryFilePath());
        }

        public static List<CardArchiveRecord> LoadAllRecordsFromFile(string path)
        {
            List<CardArchiveRecord> copy = new List<CardArchiveRecord>();
            if (string.IsNullOrEmpty(path)) return copy;
            lock (HistoryIoLock)
            {
                IngestHistoryDatabase db = LoadDatabase(path);
                if (db.Records != null)
                {
                    foreach (CardArchiveRecord r in db.Records)
                    {
                        if (r != null) copy.Add(r);
                    }
                }
            }
            copy.Sort(delegate(CardArchiveRecord a, CardArchiveRecord b)
            {
                return b.ArchivedAtUtcTicks.CompareTo(a.ArchivedAtUtcTicks);
            });
            return copy;
        }

        public static bool DeleteRecord(CardArchiveRecord target)
        {
            if (target == null) return false;
            return DeleteRecordFromFile(GetHistoryFilePath(), target.RecordId, target.ArchivedAtUtcTicks, target.CardFingerprint);
        }

        public static bool DeleteRecordFromFile(string path, string recordId, long archivedAtUtcTicks, string cardFingerprint)
        {
            if (string.IsNullOrEmpty(path)) return false;
            lock (HistoryIoLock)
            {
                bool ioFailed;
                IngestHistoryDatabase db = LoadDatabase(path, out ioFailed);
                if (ioFailed || db.Records == null || db.Records.Count == 0) return false;

                int removed = 0;
                List<CardArchiveRecord> kept = new List<CardArchiveRecord>(db.Records.Count);
                foreach (CardArchiveRecord r in db.Records)
                {
                    if (r == null) continue;
                    bool match = false;
                    if (!string.IsNullOrEmpty(recordId) && !string.IsNullOrEmpty(r.RecordId))
                    {
                        match = string.Equals(r.RecordId, recordId, StringComparison.OrdinalIgnoreCase);
                    }
                    else if (archivedAtUtcTicks > 0)
                    {
                        match = r.ArchivedAtUtcTicks == archivedAtUtcTicks
                            && string.Equals(r.CardFingerprint ?? "", cardFingerprint ?? "", StringComparison.OrdinalIgnoreCase);
                    }

                    if (match && removed == 0)
                        removed++;
                    else
                        kept.Add(r);
                }

                if (removed == 0) return false;
                db.Records = kept;
                string saveErr;
                return SaveDatabase(db, path, out saveErr);
            }
        }

        public static int DeleteRecordsFromFile(string path, IList<CardArchiveRecord> targets)
        {
            if (string.IsNullOrEmpty(path) || targets == null || targets.Count == 0) return 0;

            HashSet<string> targetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> targetFallbackKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < targets.Count; i++)
            {
                CardArchiveRecord t = targets[i];
                if (t == null) continue;
                if (!string.IsNullOrEmpty(t.RecordId))
                    targetIds.Add(t.RecordId);
                else if (t.ArchivedAtUtcTicks > 0)
                    targetFallbackKeys.Add(t.ArchivedAtUtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + (t.CardFingerprint ?? ""));
            }
            if (targetIds.Count == 0 && targetFallbackKeys.Count == 0) return 0;

            lock (HistoryIoLock)
            {
                IngestHistoryDatabase db = LoadDatabase(path);
                if (db.Records == null || db.Records.Count == 0) return 0;

                int removed = 0;
                List<CardArchiveRecord> kept = new List<CardArchiveRecord>(db.Records.Count);
                foreach (CardArchiveRecord r in db.Records)
                {
                    if (r == null) continue;
                    bool match = false;
                    if (!string.IsNullOrEmpty(r.RecordId) && targetIds.Contains(r.RecordId))
                    {
                        match = true;
                    }
                    else if (r.ArchivedAtUtcTicks > 0 && targetFallbackKeys.Count > 0)
                    {
                        string fk = r.ArchivedAtUtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + (r.CardFingerprint ?? "");
                        if (targetFallbackKeys.Contains(fk))
                            match = true;
                    }

                    if (match)
                        removed++;
                    else
                        kept.Add(r);
                }

                if (removed == 0) return 0;
                db.Records = kept;
                string saveErr;
                return SaveDatabase(db, path, out saveErr) ? removed : 0;
            }
        }

        public static int ClearAllRecords()
        {
            return ClearAllRecordsInFile(GetHistoryFilePath());
        }

        public static int ClearAllRecordsInFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return 0;
            lock (HistoryIoLock)
            {
                bool ioFailed;
                IngestHistoryDatabase db = LoadDatabase(path, out ioFailed);
                if (ioFailed) return 0;
                int count = db.Records != null ? db.Records.Count : 0;
                db.Records = new List<CardArchiveRecord>();
                string saveErr;
                return SaveDatabase(db, path, out saveErr) ? count : 0;
            }
        }

        public static ArchiveTargetAvailability EvaluateTargetPathAvailability(string dirPath)
        {
            return EvaluateTargetPathAvailability(dirPath, null);
        }

        public static ArchiveTargetAvailability EvaluateTargetPathAvailability(string dirPath, HistoryPathProbeSession probeSession)
        {
            if (string.IsNullOrWhiteSpace(dirPath))
                return ArchiveTargetAvailability.Unknown;

            HistoryPathProbeSession session = probeSession ?? new HistoryPathProbeSession();
            if (!session.IsRootReachable(dirPath))
                return ArchiveTargetAvailability.TargetDiskOffline;

            try
            {
                if (!Directory.Exists(dirPath))
                    return ArchiveTargetAvailability.DeletedOrEmpty;
            }
            catch
            {
                return ArchiveTargetAvailability.TargetDiskOffline;
            }

            return HasAnyArchivedContent(dirPath)
                ? ArchiveTargetAvailability.VerifiedPresent
                : ArchiveTargetAvailability.DeletedOrEmpty;
        }

        private static bool IsNonContentArtifactFile(string filePath)
        {
            string name = Path.GetFileName(filePath);
            if (string.IsNullOrEmpty(name)) return true;
            if (SafeCopier.IsTempArtifactFileName(name))
                return true;
            if (name.StartsWith("Pudding_校验清单", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Pudding_体检报告", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Pudding_Manifest", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("NXIngest_校验清单", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("NXIngest_Manifest", StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(name, "Thumbs.db", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "desktop.ini", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, ".DS_Store", StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        internal static bool HasAnyArchivedContent(string rootDir)
        {
            return HasAnyArchivedContent(rootDir, CancellationToken.None);
        }

        internal static bool HasAnyArchivedContent(string rootDir, CancellationToken cancelToken)
        {
            return CountArchivedContentUpTo(rootDir, 1, cancelToken) >= 1;
        }

        internal static int CountArchivedContentUpTo(string rootDir, int stopAtCount, CancellationToken cancelToken)
        {
            if (string.IsNullOrWhiteSpace(rootDir) || stopAtCount <= 0) return 0;
            const int MaxDirsToInspect = 4096;
            const long MaxProbeElapsedMs = 300;
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            int visited = 0;
            int found = 0;
            Stack<string> pending = new Stack<string>();
            pending.Push(rootDir);
            while (pending.Count > 0 && visited < MaxDirsToInspect && sw.ElapsedMilliseconds < MaxProbeElapsedMs)
            {
                if (cancelToken.IsCancellationRequested) return found;
                string cur = pending.Pop();
                visited++;
                try
                {
                    foreach (string file in Directory.EnumerateFiles(cur))
                    {
                        if (cancelToken.IsCancellationRequested || sw.ElapsedMilliseconds >= MaxProbeElapsedMs) return found;
                        if (!IsNonContentArtifactFile(file))
                        {
                            found++;
                            if (found >= stopAtCount)
                                return found;
                        }
                    }
                }
                catch { }

                try
                {
                    foreach (string sub in Directory.EnumerateDirectories(cur))
                    {
                        if (cancelToken.IsCancellationRequested || sw.ElapsedMilliseconds >= MaxProbeElapsedMs) return found;
                        if (SafeCopier.IsSkippableSystemDirectoryName(sub))
                            continue;
                        try
                        {
                            if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0)
                                continue;
                        }
                        catch { }
                        pending.Push(sub);
                    }
                }
                catch { }
            }
            return found;
        }

        private static bool IsBetterPartialCandidate(CardHistoryMatch cand, CardHistoryMatch currentBest)
        {
            if (currentBest == null) return true;
            bool candVerified = cand.TargetAvailability == ArchiveTargetAvailability.VerifiedPresent;
            bool bestVerified = currentBest.TargetAvailability == ArchiveTargetAvailability.VerifiedPresent;
            if (candVerified != bestVerified)
                return candVerified;
            return cand.MatchedCount > currentBest.MatchedCount;
        }

        private static void RecordSkippedDeletedDir(List<string> skippedList, HashSet<string> skippedSet, string targetDir)
        {
            if (string.IsNullOrWhiteSpace(targetDir)) return;
            string trimmed = targetDir.Trim();
            if (skippedSet.Add(trimmed))
                skippedList.Add(trimmed);
        }

        public static CardHistoryMatch MatchCard(IList<MediaItem> currentItems)
        {
            return MatchCardFromFile(GetHistoryFilePath(), currentItems, true);
        }

        public static CardHistoryMatch MatchCardFromFile(string path, IList<MediaItem> currentItems)
        {
            return MatchCardFromFile(path, currentItems, true);
        }

        public static CardHistoryMatch MatchCardFromFile(string path, IList<MediaItem> currentItems, bool verifyTargetOnDisk)
        {
            CardHistoryMatch none = new CardHistoryMatch { MatchKind = CardMatchKind.None };
            if (string.IsNullOrEmpty(path) || currentItems == null || currentItems.Count == 0)
                return none;

            List<MediaItem> scope = SelectSignatureScope(currentItems);
            if (scope.Count == 0)
                return none;

            string curFpV2;
            List<ulong> curHashesV2;
            int curCount;
            long curBytes;
            ComputeCardSignatureInternal(currentItems, CurrentHashVersion, out curFpV2, out curHashesV2, out curCount, out curBytes);
            if (string.IsNullOrEmpty(curFpV2) || curCount <= 0)
                return none;

            IngestHistoryDatabase db;
            lock (HistoryIoLock)
            {
                db = LoadDatabase(path);
            }
            if (db.Records == null || db.Records.Count == 0)
                return none;

            string curFpLegacy = null;
            HashSet<ulong> curSetV2 = new HashSet<ulong>(curHashesV2);
            HashSet<ulong> curSetLegacy = null;
            CardHistoryMatch bestOfflineExact = null;
            CardHistoryMatch bestPartial = null;
            HistoryPathProbeSession probeSession = verifyTargetOnDisk ? new HistoryPathProbeSession() : null;
            List<string> skippedDeletedDirs = new List<string>();
            HashSet<string> skippedDeletedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (CardArchiveRecord rec in db.Records)
            {
                if (rec == null || !rec.EligibleForCardMatch || rec.WasAborted || rec.ErrorCount > 0 || rec.SecondaryErrorCount > 0)
                    continue;
                int recVer = rec.HashVersion >= 2 ? 2 : 1;
                string activeFp = curFpV2;
                HashSet<ulong> activeCurSet = curSetV2;
                if (recVer < 2)
                {
                    if (curSetLegacy == null)
                    {
                        List<ulong> legacyHashes;
                        int dummyCnt;
                        long dummyBytes;
                        ComputeCardSignatureInternal(currentItems, 1, out curFpLegacy, out legacyHashes, out dummyCnt, out dummyBytes);
                        curSetLegacy = new HashSet<ulong>(legacyHashes);
                    }
                    activeFp = curFpLegacy;
                    activeCurSet = curSetLegacy;
                }

                if (!string.IsNullOrEmpty(rec.CardFingerprint) &&
                    string.Equals(rec.CardFingerprint, activeFp, StringComparison.OrdinalIgnoreCase))
                {
                    ArchiveTargetAvailability exactAvail = verifyTargetOnDisk
                        ? EvaluateTargetPathAvailability(rec.TargetProjectDir, probeSession)
                        : ArchiveTargetAvailability.Unknown;
                    if (verifyTargetOnDisk && exactAvail == ArchiveTargetAvailability.DeletedOrEmpty)
                    {
                        RecordSkippedDeletedDir(skippedDeletedDirs, skippedDeletedSet, rec.TargetProjectDir);
                        continue;
                    }

                    CardHistoryMatch exactMatch = new CardHistoryMatch
                    {
                        MatchKind = CardMatchKind.Exact,
                        Record = rec,
                        MatchedCount = curCount,
                        NewFileCount = 0,
                        TotalCurrentCount = curCount,
                        TargetAvailability = exactAvail,
                        SkippedDeletedTargetDirs = skippedDeletedDirs
                    };
                    if (!verifyTargetOnDisk || exactAvail != ArchiveTargetAvailability.TargetDiskOffline)
                        return exactMatch;

                    if (bestOfflineExact == null)
                        bestOfflineExact = exactMatch;
                    continue;
                }

                if (rec.ItemHashes == null || rec.ItemHashes.Count == 0)
                    continue;

                int overlap = 0;
                for (int i = 0; i < rec.ItemHashes.Count; i++)
                {
                    if (activeCurSet.Contains(rec.ItemHashes[i]))
                        overlap++;
                }
                if (overlap == 0) continue;

                bool isAppend = (overlap == rec.ItemHashes.Count && activeCurSet.Count > rec.ItemHashes.Count);
                bool isPartial = !isAppend && (overlap >= 3 && (overlap * 100 >= activeCurSet.Count * 50 || overlap * 100 >= rec.ItemHashes.Count * 50));
                if (!isAppend && !isPartial) continue;

                ArchiveTargetAvailability avail = verifyTargetOnDisk
                    ? EvaluateTargetPathAvailability(rec.TargetProjectDir, probeSession)
                    : ArchiveTargetAvailability.Unknown;
                if (verifyTargetOnDisk && avail == ArchiveTargetAvailability.DeletedOrEmpty)
                {
                    RecordSkippedDeletedDir(skippedDeletedDirs, skippedDeletedSet, rec.TargetProjectDir);
                    continue;
                }

                if (isAppend)
                {
                    List<MediaItem> newItems = CollectUnmatchedItems(scope, rec.ItemHashes, recVer);
                    CardHistoryMatch cand = new CardHistoryMatch
                    {
                        MatchKind = CardMatchKind.AppendNewFiles,
                        Record = rec,
                        MatchedCount = overlap,
                        NewFileCount = newItems.Count > 0 ? newItems.Count : (activeCurSet.Count - overlap),
                        TotalCurrentCount = curCount,
                        NewItems = newItems,
                        TargetAvailability = avail
                    };
                    if (IsBetterPartialCandidate(cand, bestPartial))
                        bestPartial = cand;
                }
                else
                {
                    List<MediaItem> newItems = CollectUnmatchedItems(scope, rec.ItemHashes, recVer);
                    CardHistoryMatch cand = new CardHistoryMatch
                    {
                        MatchKind = CardMatchKind.Partial,
                        Record = rec,
                        MatchedCount = overlap,
                        NewFileCount = newItems.Count,
                        TotalCurrentCount = curCount,
                        NewItems = newItems,
                        TargetAvailability = avail
                    };
                    if (IsBetterPartialCandidate(cand, bestPartial))
                        bestPartial = cand;
                }
            }

            CardHistoryMatch finalResult = bestOfflineExact ?? bestPartial ?? none;
            finalResult.SkippedDeletedTargetDirs = skippedDeletedDirs;
            return finalResult;
        }

        private static List<MediaItem> CollectUnmatchedItems(List<MediaItem> scope, List<ulong> archivedHashes, int hashVersion)
        {
            List<MediaItem> result = new List<MediaItem>();
            HashSet<ulong> recSet = new HashSet<ulong>(archivedHashes);
            foreach (MediaItem it in scope)
            {
                ulong h = ComputeFnv1a64(BuildItemSignatureKey(it, hashVersion));
                if (!recSet.Contains(h))
                    result.Add(it);
            }
            return result;
        }

        private static IngestHistoryDatabase LoadDatabase(string path)
        {
            bool ioFailed;
            return LoadDatabase(path, out ioFailed);
        }

        private static IngestHistoryDatabase LoadDatabase(string path, out bool ioFailed)
        {
            IngestHistoryDatabase db = AtomicFileStore.ReadAndParseSafe<IngestHistoryDatabase>(path, delegate(byte[] raw)
            {
                using (MemoryStream ms = new MemoryStream(raw))
                {
                    DataContractJsonSerializer ser = new DataContractJsonSerializer(typeof(IngestHistoryDatabase));
                    return ser.ReadObject(ms) as IngestHistoryDatabase;
                }
            }, out ioFailed);
            if (db != null)
            {
                if (db.Records == null) db.Records = new List<CardArchiveRecord>();
                return db;
            }
            return new IngestHistoryDatabase();
        }

        private static bool SaveDatabase(IngestHistoryDatabase db, string path, out string errorMessage)
        {
            errorMessage = "";
            try
            {
                using (MemoryStream ms = new MemoryStream())
                {
                    DataContractJsonSerializer ser = new DataContractJsonSerializer(typeof(IngestHistoryDatabase));
                    ser.WriteObject(ms, db);
                    if (AtomicFileStore.WriteBytesAtomic(path, ms.ToArray()))
                        return true;
                    errorMessage = "原子写入历史文件失败（可能被其他程序占用、无权限或所在磁盘已满）";
                    return false;
                }
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message ?? "序列化或写入历史记录失败";
                return false;
            }
        }

        private static ulong ComputeFnv1a64(string text)
        {
            ulong hash = 14695981039346656037UL;
            byte[] bytes = Encoding.UTF8.GetBytes(text ?? "");
            for (int i = 0; i < bytes.Length; i++)
            {
                hash ^= bytes[i];
                hash *= 1099511628211UL;
            }
            return hash;
        }

        public static string NormalizeDirPathForCompare(string dirPath)
        {
            if (string.IsNullOrWhiteSpace(dirPath)) return "";
            try
            {
                string trimmed = dirPath.Trim().Replace('/', '\\');
                if (trimmed.Length == 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':')
                    trimmed = trimmed + "\\";
                string full = Path.GetFullPath(trimmed);
                if (full.Length > 3)
                    full = full.TrimEnd('\\');
                return full;
            }
            catch
            {
                return dirPath.Trim().TrimEnd('\\', '/');
            }
        }

        public static string FormatRelativeArchiveTime(DateTime archivedUtc, DateTime nowUtc)
        {
            if (archivedUtc == DateTime.MinValue)
                return "此前";
            DateTime aUtc = archivedUtc.Kind == DateTimeKind.Utc ? archivedUtc : archivedUtc.ToUniversalTime();
            DateTime nUtc = nowUtc.Kind == DateTimeKind.Utc ? nowUtc : nowUtc.ToUniversalTime();
            TimeSpan span = nUtc - aUtc;
            if (span.TotalSeconds < 0)
                span = TimeSpan.Zero;

            DateTime localArchived = aUtc.ToLocalTime();
            if (span.TotalSeconds < 60.0)
            {
                int secs = Math.Max(1, (int)Math.Floor(span.TotalSeconds));
                return string.Format("{0} 秒前（{1}）", secs, localArchived.ToString("HH:mm:ss"));
            }
            if (span.TotalMinutes < 60.0)
            {
                int mins = (int)Math.Floor(span.TotalMinutes);
                int remSecs = span.Seconds;
                if (remSecs > 0)
                    return string.Format("{0} 分 {1} 秒前（{2}）", mins, remSecs, localArchived.ToString("HH:mm:ss"));
                return string.Format("{0} 分钟前（{1}）", mins, localArchived.ToString("HH:mm:ss"));
            }
            if (span.TotalHours < 24.0)
            {
                int hrs = (int)Math.Floor(span.TotalHours);
                int remMins = span.Minutes;
                if (remMins > 0)
                    return string.Format("{0} 小时 {1} 分钟前（{2}）", hrs, remMins, localArchived.ToString("HH:mm"));
                return string.Format("{0} 小时前（{1}）", hrs, localArchived.ToString("HH:mm"));
            }
            int days = (int)Math.Floor(span.TotalDays);
            return string.Format("{0} 天前（{1}）", days, localArchived.ToString("yyyy-MM-dd HH:mm"));
        }

        public static SessionArchiveSnapshot BuildSessionArchiveSnapshot(
            IList<MediaItem> archivedItems,
            string targetProjectDir,
            string secondaryProjectDir,
            DateTime archivedAtUtc)
        {
            return BuildSessionArchiveSnapshot(archivedItems, targetProjectDir, secondaryProjectDir, archivedAtUtc, "copy", "strict", "", null);
        }

        public static SessionArchiveSnapshot BuildSessionArchiveSnapshot(
            IList<MediaItem> archivedItems,
            string targetProjectDir,
            string secondaryProjectDir,
            DateTime archivedAtUtc,
            string mode,
            string writeVerifyMode,
            string sourcePathsKey,
            SessionArchiveSnapshot previousSnapshotToMerge)
        {
            string normMode = string.Equals(mode, "cut", StringComparison.OrdinalIgnoreCase) ? "cut" : "copy";
            string normVerify = IngestSettings.NormalizeWriteVerifyMode(writeVerifyMode);
            string normSrcKey = sourcePathsKey ?? "";

            SessionArchiveSnapshot snap = new SessionArchiveSnapshot();
            snap.ArchivedAtUtc = archivedAtUtc.Kind == DateTimeKind.Utc ? archivedAtUtc : archivedAtUtc.ToUniversalTime();
            snap.TargetProjectDir = targetProjectDir ?? "";
            snap.SecondaryProjectDir = secondaryProjectDir ?? "";
            snap.Mode = normMode;
            snap.WriteVerifyMode = normVerify;
            snap.SourcePathsKey = normSrcKey;

            // Union previously completed hashes when incrementally finishing remaining subsets into the exact same destination & mode
            if (previousSnapshotToMerge != null &&
                previousSnapshotToMerge.ItemSignatureHashes != null &&
                previousSnapshotToMerge.ItemSignatureHashes.Count > 0 &&
                string.Equals(NormalizeDirPathForCompare(previousSnapshotToMerge.TargetProjectDir), NormalizeDirPathForCompare(targetProjectDir), StringComparison.OrdinalIgnoreCase) &&
                string.Equals(NormalizeDirPathForCompare(previousSnapshotToMerge.SecondaryProjectDir), NormalizeDirPathForCompare(secondaryProjectDir), StringComparison.OrdinalIgnoreCase) &&
                string.Equals(previousSnapshotToMerge.Mode ?? "copy", normMode, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(IngestSettings.NormalizeWriteVerifyMode(previousSnapshotToMerge.WriteVerifyMode), normVerify, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(previousSnapshotToMerge.SourcePathsKey ?? "", normSrcKey, StringComparison.OrdinalIgnoreCase))
            {
                foreach (ulong prevHash in previousSnapshotToMerge.ItemSignatureHashes)
                    snap.ItemSignatureHashes.Add(prevHash);
            }

            if (archivedItems != null)
            {
                for (int i = 0; i < archivedItems.Count; i++)
                {
                    MediaItem it = archivedItems[i];
                    if (it == null) continue;
                    snap.ItemSignatureHashes.Add(ComputeFnv1a64(BuildItemSignatureKey(it, CurrentHashVersion)));
                }
            }
            return snap;
        }

        public static StartButtonCompletedState EvaluateStartButtonCompletedState(
            SessionArchiveSnapshot snapshot,
            IList<MediaItem> selectedItems,
            string activeSourcePathsKey,
            string currentTargetProjectDir,
            string currentSecondaryDir,
            bool secEnabled,
            bool isCutMode,
            string currentWriteVerifyMode,
            string verifiedTargetDir,
            DuplicateFilePolicy duplicatePolicy)
        {
            StartButtonCompletedState notDone = new StartButtonCompletedState { IsCompleted = false };
            if (snapshot == null || snapshot.ArchivedAtUtc <= DateTime.MinValue ||
                snapshot.ItemSignatureHashes == null || snapshot.ItemSignatureHashes.Count == 0)
                return notDone;
            if (selectedItems == null || selectedItems.Count == 0 || string.IsNullOrWhiteSpace(currentTargetProjectDir))
                return notDone;
            if (duplicatePolicy == DuplicateFilePolicy.OverwriteVerified || duplicatePolicy == DuplicateFilePolicy.AlwaysRename)
                return notDone;

            string normCurTarget = NormalizeDirPathForCompare(currentTargetProjectDir);
            string normSnapTarget = NormalizeDirPathForCompare(snapshot.TargetProjectDir);
            if (string.IsNullOrEmpty(normCurTarget) || !string.Equals(normCurTarget, normSnapTarget, StringComparison.OrdinalIgnoreCase))
                return notDone;

            if (!string.IsNullOrEmpty(snapshot.SourcePathsKey) &&
                !string.Equals(snapshot.SourcePathsKey, activeSourcePathsKey ?? "", StringComparison.OrdinalIgnoreCase))
                return notDone;

            if (secEnabled)
            {
                string normCurSec = NormalizeDirPathForCompare(currentSecondaryDir);
                string normSnapSec = NormalizeDirPathForCompare(snapshot.SecondaryProjectDir);
                if (string.IsNullOrEmpty(normCurSec) || !string.Equals(normCurSec, normSnapSec, StringComparison.OrdinalIgnoreCase))
                    return notDone;
            }

            bool snapIsCut = string.Equals(snapshot.Mode, "cut", StringComparison.OrdinalIgnoreCase);
            if (isCutMode != snapIsCut)
                return notDone;

            string snapVerify = IngestSettings.NormalizeWriteVerifyMode(snapshot.WriteVerifyMode);
            string curVerify = IngestSettings.NormalizeWriteVerifyMode(currentWriteVerifyMode);
            if (!string.Equals(snapVerify, curVerify, StringComparison.OrdinalIgnoreCase))
                return notDone;

            bool hasVerifyForTarget = !string.IsNullOrWhiteSpace(verifiedTargetDir) &&
                string.Equals(NormalizeDirPathForCompare(verifiedTargetDir), normCurTarget, StringComparison.OrdinalIgnoreCase);

            int validCount = 0;
            for (int i = 0; i < selectedItems.Count; i++)
            {
                MediaItem it = selectedItems[i];
                if (it == null) continue;
                validCount++;
                if (hasVerifyForTarget && it.HasTargetVerifyState &&
                    (it.TargetVerifyState == TargetVerifyState.Missing || it.TargetVerifyState == TargetVerifyState.Conflict))
                    return notDone;
                ulong sig = ComputeFnv1a64(BuildItemSignatureKey(it, CurrentHashVersion));
                if (!snapshot.ItemSignatureHashes.Contains(sig))
                    return notDone;
            }
            if (validCount == 0)
                return notDone;

            bool isFast = string.Equals(snapVerify, "buffered", StringComparison.OrdinalIgnoreCase);
            string label = snapIsCut
                ? (isFast ? "高速剪切完成" : "安全剪切完成")
                : (isFast ? "高速归档完成" : "安全归档完成");
            string modeDesc = snapIsCut
                ? (isFast ? "高速模式 · 剪切" : "安全模式 · 剪切")
                : (isFast ? "高速模式 · 复制" : "安全模式 · 复制");
            string localTime = snapshot.ArchivedAtUtc.ToLocalTime().ToString("HH:mm:ss");
            return new StartButtonCompletedState
            {
                IsCompleted = true,
                ButtonLabel = label,
                ToolTipText = string.Format("当前所选 {0} 项已于 {1} 在「{2}」下完成归档。\n源卡与目标目录均未变动；点击可核对目标目录或重新归档。",
                    validCount, localTime, modeDesc)
            };
        }

        public static DuplicateArchivePromptInfo EvaluateDuplicateArchiveGuard(
            IList<MediaItem> selectedItems,
            string targetProjectDir,
            string secondaryProjectDir,
            bool secEnabled,
            bool isRetryBatch,
            SessionArchiveSnapshot sessionSnapshot,
            string historyFilePath,
            DateTime nowUtc,
            bool verifyTargetOnDisk)
        {
            return EvaluateDuplicateArchiveGuard(
                selectedItems, targetProjectDir, secondaryProjectDir, secEnabled, isRetryBatch,
                sessionSnapshot, historyFilePath, nowUtc, verifyTargetOnDisk,
                null, DuplicateFilePolicy.SkipIdenticalRenameConflict);
        }

        private const long DuplicateByteThresholdFloorBytes = 500L * 1024L * 1024L; // 500 MB

        internal static bool IsSignificantDuplicateOverlap(int matchedCount, int totalCount, long matchedBytes, long totalBytes)
        {
            if (matchedCount <= 0 || totalCount <= 0)
                return false;
            if (matchedCount >= totalCount)
                return true;
            if ((long)matchedCount * 100L >= (long)totalCount * 50L)
                return true;
            if (totalBytes > 0 && matchedBytes >= DuplicateByteThresholdFloorBytes &&
                matchedBytes * 100L >= totalBytes * 50L)
                return true;
            return false;
        }

        public static DuplicateArchivePromptInfo EvaluateDuplicateArchiveGuard(
            IList<MediaItem> selectedItems,
            string targetProjectDir,
            string secondaryProjectDir,
            bool secEnabled,
            bool isRetryBatch,
            SessionArchiveSnapshot sessionSnapshot,
            string historyFilePath,
            DateTime nowUtc,
            bool verifyTargetOnDisk,
            string verifiedTargetDir,
            DuplicateFilePolicy duplicatePolicy)
        {
            DuplicateArchivePromptInfo noPrompt = new DuplicateArchivePromptInfo { ShouldPrompt = false };
            if (isRetryBatch || selectedItems == null || selectedItems.Count == 0 || string.IsNullOrWhiteSpace(targetProjectDir))
                return noPrompt;
            if (duplicatePolicy == DuplicateFilePolicy.OverwriteVerified || duplicatePolicy == DuplicateFilePolicy.AlwaysRename)
                return noPrompt;

            string normTarget = NormalizeDirPathForCompare(targetProjectDir);
            if (string.IsNullOrEmpty(normTarget))
                return noPrompt;
            string normSec = secEnabled ? NormalizeDirPathForCompare(secondaryProjectDir) : "";

            List<MediaItem> validSelected = new List<MediaItem>(selectedItems.Count);
            long totalSelectedBytes = 0;
            for (int i = 0; i < selectedItems.Count; i++)
            {
                MediaItem it = selectedItems[i];
                if (it == null) continue;
                validSelected.Add(it);
                long eff = it.EffectiveTotalBytes;
                if (eff > 0) totalSelectedBytes += eff;
            }
            if (validSelected.Count == 0)
                return noPrompt;

            // Layer 1: Fresh real-disk target verification against this exact destination
            bool hasFreshVerifyForTarget = !string.IsNullOrWhiteSpace(verifiedTargetDir) &&
                string.Equals(NormalizeDirPathForCompare(verifiedTargetDir), normTarget, StringComparison.OrdinalIgnoreCase);
            if (hasFreshVerifyForTarget)
            {
                int verifiedCount = 0;
                int verMatched = 0;
                int verMissing = 0;
                int verConflict = 0;
                long verMatchedBytes = 0;
                bool allMatchedDeep = true;
                for (int i = 0; i < validSelected.Count; i++)
                {
                    MediaItem it = validSelected[i];
                    if (!it.HasTargetVerifyState) continue;
                    verifiedCount++;
                    if (it.TargetVerifyState == TargetVerifyState.Matched)
                    {
                        verMatched++;
                        long eff = it.EffectiveTotalBytes;
                        if (eff > 0) verMatchedBytes += eff;
                        if (!it.IsTargetVerifyDeep) allMatchedDeep = false;
                    }
                    else if (it.TargetVerifyState == TargetVerifyState.Missing)
                    {
                        verMissing++;
                    }
                    else if (it.TargetVerifyState == TargetVerifyState.Conflict)
                    {
                        verConflict++;
                    }
                }

                if (verMatched > 0 && IsSignificantDuplicateOverlap(verMatched, validSelected.Count, verMatchedBytes, totalSelectedBytes))
                {
                    bool fullyVerifiedSelection = (verifiedCount == validSelected.Count);
                    DateTime metaUtc = DateTime.MinValue;
                    string metaSecDir = "";
                    if (sessionSnapshot != null &&
                        sessionSnapshot.ArchivedAtUtc > DateTime.MinValue &&
                        string.Equals(NormalizeDirPathForCompare(sessionSnapshot.TargetProjectDir), normTarget, StringComparison.OrdinalIgnoreCase))
                    {
                        metaUtc = sessionSnapshot.ArchivedAtUtc;
                        metaSecDir = sessionSnapshot.SecondaryProjectDir ?? "";
                    }
                    else
                    {
                        string hPath = string.IsNullOrEmpty(historyFilePath) ? GetHistoryFilePath() : historyFilePath;
                        IngestHistoryDatabase hDb = LoadDatabase(hPath);
                        if (hDb != null && hDb.Records != null)
                        {
                            for (int r = 0; r < hDb.Records.Count; r++)
                            {
                                CardArchiveRecord rec = hDb.Records[r];
                                if (rec == null || !rec.EligibleForCardMatch || rec.WasAborted || rec.HasAnyError)
                                    continue;
                                if (!string.Equals(NormalizeDirPathForCompare(rec.TargetProjectDir), normTarget, StringComparison.OrdinalIgnoreCase))
                                    continue;
                                if (rec.ArchivedAtUtcTicks > 0)
                                    metaUtc = new DateTime(rec.ArchivedAtUtcTicks, DateTimeKind.Utc);
                                metaSecDir = rec.TargetSecondaryDir ?? "";
                                break;
                            }
                        }
                    }

                    bool needsSecBackfill = secEnabled && !string.IsNullOrEmpty(normSec) &&
                        !string.Equals(NormalizeDirPathForCompare(metaSecDir), normSec, StringComparison.OrdinalIgnoreCase);
                    return new DuplicateArchivePromptInfo
                    {
                        ShouldPrompt = true,
                        ArchivedAtUtc = metaUtc,
                        ArchivedTargetDir = targetProjectDir,
                        ArchivedSecondaryDir = metaSecDir,
                        MatchedSelectedCount = verMatched,
                        TotalSelectedCount = validSelected.Count,
                        MatchedSelectedBytes = verMatchedBytes,
                        TotalSelectedBytes = totalSelectedBytes,
                        IsExactFullMatch = (verMatched == validSelected.Count),
                        NeedsSecondaryBackfill = needsSecBackfill,
                        RelativeTimeText = metaUtc > DateTime.MinValue
                            ? FormatRelativeArchiveTime(metaUtc, nowUtc)
                            : "本次实盘核对已确认",
                        AlreadyVerifiedCurrentTarget = fullyVerifiedSelection,
                        WasDeepVerified = fullyVerifiedSelection && allMatchedDeep && verMatched > 0,
                        VerifiedMissingCount = verMissing,
                        VerifiedConflictCount = verConflict
                    };
                }

                // Nearly all selected items were freshly verified and confirmed mostly uncopied -> trust real disk and allow copy
                if (verifiedCount > 0 && verifiedCount * 100 >= validSelected.Count * 80)
                    return noPrompt;
            }

            ArchiveTargetAvailability targetAvail = ArchiveTargetAvailability.Unknown;
            if (verifyTargetOnDisk)
            {
                targetAvail = EvaluateTargetPathAvailability(targetProjectDir);
                if (targetAvail == ArchiveTargetAvailability.DeletedOrEmpty)
                    return noPrompt;
            }

            List<ulong> selV2HashList = new List<ulong>(validSelected.Count);
            for (int i = 0; i < validSelected.Count; i++)
                selV2HashList.Add(ComputeFnv1a64(BuildItemSignatureKey(validSelected[i], CurrentHashVersion)));

            // Layer 2: Aggregate session snapshot + all eligible persistent history records targeting this exact directory
            HashSet<ulong> unionV2 = new HashSet<ulong>();
            HashSet<ulong> unionV1 = new HashSet<ulong>();
            HashSet<ulong> secBackedV2 = new HashSet<ulong>();
            HashSet<ulong> secBackedV1 = new HashSet<ulong>();
            DateTime latestMatchedUtc = DateTime.MinValue;
            string latestSecDir = "";

            if (sessionSnapshot != null &&
                sessionSnapshot.ArchivedAtUtc > DateTime.MinValue &&
                sessionSnapshot.ItemSignatureHashes != null &&
                sessionSnapshot.ItemSignatureHashes.Count > 0 &&
                string.Equals(NormalizeDirPathForCompare(sessionSnapshot.TargetProjectDir), normTarget, StringComparison.OrdinalIgnoreCase))
            {
                bool snapSecMatches = !string.IsNullOrEmpty(normSec) &&
                    string.Equals(NormalizeDirPathForCompare(sessionSnapshot.SecondaryProjectDir), normSec, StringComparison.OrdinalIgnoreCase);
                foreach (ulong h in sessionSnapshot.ItemSignatureHashes)
                {
                    unionV2.Add(h);
                    if (snapSecMatches) secBackedV2.Add(h);
                }
                latestMatchedUtc = sessionSnapshot.ArchivedAtUtc;
                latestSecDir = sessionSnapshot.SecondaryProjectDir ?? "";
            }

            string histPath = string.IsNullOrEmpty(historyFilePath) ? GetHistoryFilePath() : historyFilePath;
            IngestHistoryDatabase db = LoadDatabase(histPath);
            if (db != null && db.Records != null && db.Records.Count > 0)
            {
                for (int r = 0; r < db.Records.Count; r++)
                {
                    CardArchiveRecord rec = db.Records[r];
                    if (rec == null || !rec.EligibleForCardMatch || rec.WasAborted || rec.HasAnyError)
                        continue;
                    if (!string.Equals(NormalizeDirPathForCompare(rec.TargetProjectDir), normTarget, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (rec.ItemHashes == null || rec.ItemHashes.Count == 0)
                        continue;

                    int recVer = rec.HashVersion >= 2 ? 2 : 1;
                    bool recSecMatches = !string.IsNullOrEmpty(normSec) &&
                        string.Equals(NormalizeDirPathForCompare(rec.TargetSecondaryDir), normSec, StringComparison.OrdinalIgnoreCase);
                    if (recVer == 2)
                    {
                        for (int i = 0; i < rec.ItemHashes.Count; i++)
                        {
                            ulong h = rec.ItemHashes[i];
                            unionV2.Add(h);
                            if (recSecMatches) secBackedV2.Add(h);
                        }
                    }
                    else
                    {
                        for (int i = 0; i < rec.ItemHashes.Count; i++)
                        {
                            ulong h = rec.ItemHashes[i];
                            unionV1.Add(h);
                            if (recSecMatches) secBackedV1.Add(h);
                        }
                    }

                    DateTime recUtc = rec.ArchivedAtUtcTicks > 0
                        ? new DateTime(rec.ArchivedAtUtcTicks, DateTimeKind.Utc)
                        : DateTime.MinValue;
                    if (latestMatchedUtc == DateTime.MinValue || (recUtc > latestMatchedUtc && recUtc <= nowUtc.AddSeconds(5)))
                    {
                        latestMatchedUtc = recUtc;
                        latestSecDir = rec.TargetSecondaryDir ?? "";
                    }
                }
            }

            if (unionV2.Count == 0 && unionV1.Count == 0)
                return noPrompt;

            List<ulong> selV1HashList = null;
            if (unionV1.Count > 0)
            {
                selV1HashList = new List<ulong>(validSelected.Count);
                for (int i = 0; i < validSelected.Count; i++)
                    selV1HashList.Add(ComputeFnv1a64(BuildItemSignatureKey(validSelected[i], 1)));
            }

            int matchedCount = 0;
            long matchedBytes = 0;
            int matchedBackedUpToSec = 0;
            for (int i = 0; i < validSelected.Count; i++)
            {
                bool hitV2 = unionV2.Count > 0 && unionV2.Contains(selV2HashList[i]);
                bool hitV1 = !hitV2 && selV1HashList != null && unionV1.Contains(selV1HashList[i]);
                if (!hitV2 && !hitV1) continue;

                matchedCount++;
                long eff = validSelected[i].EffectiveTotalBytes;
                if (eff > 0) matchedBytes += eff;
                if (secEnabled && !string.IsNullOrEmpty(normSec))
                {
                    if ((hitV2 && secBackedV2.Contains(selV2HashList[i])) ||
                        (hitV1 && selV1HashList != null && secBackedV1.Contains(selV1HashList[i])))
                        matchedBackedUpToSec++;
                }
            }

            if (!IsSignificantDuplicateOverlap(matchedCount, validSelected.Count, matchedBytes, totalSelectedBytes))
                return noPrompt;

            // Early-stop file-count floor guard so partially deleted target dirs never trigger false "complete archive" prompts
            if (verifyTargetOnDisk && targetAvail == ArchiveTargetAvailability.VerifiedPresent)
            {
                int minOnDiskFiles = Math.Max(1, (matchedCount * 80 + 99) / 100);
                int onDiskCount = CountArchivedContentUpTo(targetProjectDir, minOnDiskFiles, CancellationToken.None);
                if (onDiskCount < minOnDiskFiles)
                    return noPrompt;
            }

            bool needsSec = secEnabled && !string.IsNullOrEmpty(normSec) && matchedBackedUpToSec < matchedCount;
            return new DuplicateArchivePromptInfo
            {
                ShouldPrompt = true,
                ArchivedAtUtc = latestMatchedUtc,
                ArchivedTargetDir = targetProjectDir,
                ArchivedSecondaryDir = latestSecDir,
                MatchedSelectedCount = matchedCount,
                TotalSelectedCount = validSelected.Count,
                MatchedSelectedBytes = matchedBytes,
                TotalSelectedBytes = totalSelectedBytes,
                IsExactFullMatch = (matchedCount == validSelected.Count),
                NeedsSecondaryBackfill = needsSec,
                RelativeTimeText = FormatRelativeArchiveTime(latestMatchedUtc, nowUtc)
            };
        }
    }

    public sealed class SessionArchiveSnapshot
    {
        public DateTime ArchivedAtUtc { get; set; }
        public string TargetProjectDir { get; set; }
        public string SecondaryProjectDir { get; set; }
        public string Mode { get; set; }
        public string WriteVerifyMode { get; set; }
        public string SourcePathsKey { get; set; }
        public HashSet<ulong> ItemSignatureHashes { get; set; }

        public SessionArchiveSnapshot()
        {
            Mode = "copy";
            WriteVerifyMode = "strict";
            SourcePathsKey = "";
            ItemSignatureHashes = new HashSet<ulong>();
        }
    }

    public sealed class StartButtonCompletedState
    {
        public bool IsCompleted { get; set; }
        public string ButtonLabel { get; set; }
        public string ToolTipText { get; set; }
    }

    public sealed class DuplicateArchivePromptInfo
    {
        public bool ShouldPrompt { get; set; }
        public DateTime ArchivedAtUtc { get; set; }
        public string ArchivedTargetDir { get; set; }
        public string ArchivedSecondaryDir { get; set; }
        public int MatchedSelectedCount { get; set; }
        public int TotalSelectedCount { get; set; }
        public long MatchedSelectedBytes { get; set; }
        public long TotalSelectedBytes { get; set; }
        public bool IsExactFullMatch { get; set; }
        public bool NeedsSecondaryBackfill { get; set; }
        public string RelativeTimeText { get; set; }
        public bool AlreadyVerifiedCurrentTarget { get; set; }
        public bool WasDeepVerified { get; set; }
        public bool IsOnDiskPreMatch { get; set; }
        public int VerifiedMissingCount { get; set; }
        public int VerifiedConflictCount { get; set; }
    }

    public sealed class HistoryRecordProbeResult
    {
        public bool TargetRootReachable { get; set; }
        public bool TargetDirExists { get; set; }
        public bool TargetDirHasContent { get; set; }
        public ArchiveTargetAvailability TargetAvailability { get; set; }
        public bool SecondaryRootReachable { get; set; }
        public bool SecondaryDirExists { get; set; }
        public bool ReportFileExists { get; set; }
        public int OnDiskVideoRawCount { get; set; }
        public List<string> TranscodeInputPaths { get; set; }
        public int OnDiskPixelShiftCount { get; set; }
        public string PixelShiftLaunchTarget { get; set; }

        public HistoryRecordProbeResult()
        {
            TargetAvailability = ArchiveTargetAvailability.Unknown;
            TranscodeInputPaths = new List<string>();
            PixelShiftLaunchTarget = "";
        }
    }

    public sealed class HistoryPathProbeSession
    {
        private readonly object _rootLock = new object();
        private readonly Dictionary<string, bool> _rootReachableCache =
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        public int CachedRootCount
        {
            get { lock (_rootLock) { return _rootReachableCache.Count; } }
        }

        public static string ExtractVolumeOrShareRoot(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            string trimmed = path.Trim();
            try
            {
                if (trimmed.StartsWith("\\\\", StringComparison.Ordinal))
                {
                    // UNC share root: \\server\share
                    int serverEnd = trimmed.IndexOf('\\', 2);
                    if (serverEnd < 0) return trimmed;
                    int shareEnd = trimmed.IndexOf('\\', serverEnd + 1);
                    return shareEnd > 0 ? trimmed.Substring(0, shareEnd) : trimmed;
                }
                if (trimmed.Length >= 2 && trimmed[1] == ':')
                {
                    return char.ToUpperInvariant(trimmed[0]) + ":\\";
                }
                string root = Path.GetPathRoot(trimmed);
                return root ?? "";
            }
            catch
            {
                return "";
            }
        }

        public bool IsRootReachable(string path)
        {
            string root = ExtractVolumeOrShareRoot(path);
            if (string.IsNullOrEmpty(root))
                return true;

            bool cached;
            lock (_rootLock)
            {
                if (_rootReachableCache.TryGetValue(root, out cached))
                    return cached;
            }

            bool reachable = false;
            try
            {
                reachable = Directory.Exists(root);
            }
            catch
            {
                reachable = false;
            }

            lock (_rootLock)
            {
                _rootReachableCache[root] = reachable;
            }
            return reachable;
        }

        public HistoryRecordProbeResult ProbeRecord(
            CardArchiveRecord rec,
            bool probeTranscoderRaw,
            CancellationToken cancelToken)
        {
            return ProbeRecord(rec, probeTranscoderRaw, true, cancelToken);
        }

        public HistoryRecordProbeResult ProbeRecord(
            CardArchiveRecord rec,
            bool probeTranscoderRaw,
            bool probePixelShift,
            CancellationToken cancelToken)
        {
            HistoryRecordProbeResult result = new HistoryRecordProbeResult();
            if (rec == null || cancelToken.IsCancellationRequested)
                return result;

            string targetDir = rec.TargetProjectDir ?? "";
            if (!string.IsNullOrWhiteSpace(targetDir))
            {
                bool rootReachable = IsRootReachable(targetDir);
                result.TargetRootReachable = rootReachable;
                if (!rootReachable)
                {
                    result.TargetDirExists = false;
                    result.TargetDirHasContent = false;
                    result.TargetAvailability = ArchiveTargetAvailability.TargetDiskOffline;
                }
                else
                {
                    try { result.TargetDirExists = Directory.Exists(targetDir); } catch { result.TargetDirExists = false; }
                    if (result.TargetDirExists)
                    {
                        result.TargetDirHasContent = IngestHistoryStore.HasAnyArchivedContent(targetDir, cancelToken);
                        if (cancelToken.IsCancellationRequested) return result;
                        result.TargetAvailability = result.TargetDirHasContent
                            ? ArchiveTargetAvailability.VerifiedPresent
                            : ArchiveTargetAvailability.DeletedOrEmpty;
                    }
                    else
                    {
                        result.TargetDirHasContent = false;
                        result.TargetAvailability = ArchiveTargetAvailability.DeletedOrEmpty;
                    }
                }
            }
            if (cancelToken.IsCancellationRequested) return result;

            string secDir = rec.TargetSecondaryDir ?? "";
            if (!string.IsNullOrWhiteSpace(secDir))
            {
                bool secRootReachable = IsRootReachable(secDir);
                result.SecondaryRootReachable = secRootReachable;
                if (secRootReachable)
                {
                    try { result.SecondaryDirExists = Directory.Exists(secDir); } catch { result.SecondaryDirExists = false; }
                }
            }
            if (cancelToken.IsCancellationRequested) return result;

            string reportPath = rec.ReportPath ?? "";
            if (!string.IsNullOrWhiteSpace(reportPath) && IsRootReachable(reportPath))
            {
                try { result.ReportFileExists = File.Exists(reportPath); } catch { result.ReportFileExists = false; }
            }
            if (cancelToken.IsCancellationRequested) return result;

            if (probeTranscoderRaw && result.TargetDirExists)
            {
                try
                {
                    int rawCount;
                    List<string> sources = TranscoderBridge.FindProjectVideoRawSources(targetDir, out rawCount);
                    result.OnDiskVideoRawCount = rawCount;
                    result.TranscodeInputPaths = sources ?? new List<string>();
                }
                catch
                {
                    result.OnDiskVideoRawCount = 0;
                    result.TranscodeInputPaths = new List<string>();
                }
            }

            if (probePixelShift && result.TargetDirExists)
            {
                try
                {
                    int psCount;
                    string psTarget;
                    if (NxStudioBridge.FindProjectPixelShiftTarget(
                        targetDir,
                        rec.PixelShiftTargetDir,
                        rec.PixelShiftSampleFile,
                        rec.PixelShiftCount,
                        out psCount,
                        out psTarget))
                    {
                        result.OnDiskPixelShiftCount = psCount;
                        result.PixelShiftLaunchTarget = psTarget ?? "";
                    }
                }
                catch
                {
                    result.OnDiskPixelShiftCount = 0;
                    result.PixelShiftLaunchTarget = "";
                }
            }

            return result;
        }
    }

    public sealed class HistoryHeatmapDayCell
    {
        public DateTime Date { get; set; }
        public int Column { get; set; }
        public int Row { get; set; }
        public bool IsInRange { get; set; }
        public int BatchCount { get; set; }
        public long TotalBytes { get; set; }
        public int FileCount { get; set; }
        public int Level { get; set; }
    }

    public sealed class HistoryHeatmapSummary
    {
        public DateTime StartDate { get; set; }
        public DateTime EndDate { get; set; }
        public int WeekColumns { get; set; }
        public int ActiveDayCount { get; set; }
        public int TotalBatchCount { get; set; }
        public long TotalBytes { get; set; }
        public DateTime? PeakDate { get; set; }
        public long PeakDayBytes { get; set; }
        public int PeakDayBatches { get; set; }
        public List<HistoryHeatmapDayCell> Cells { get; set; }
        public List<KeyValuePair<int, string>> MonthLabels { get; set; }

        public HistoryHeatmapSummary()
        {
            Cells = new List<HistoryHeatmapDayCell>();
            MonthLabels = new List<KeyValuePair<int, string>>();
        }
    }

    public static class HistoryHeatmapBuilder
    {
        private const long GiB = 1024L * 1024L * 1024L;

        private sealed class DayBucket
        {
            public int BatchCount;
            public long TotalBytes;
            public int FileCount;
        }

        public static List<int> GetAvailableYears(IList<CardArchiveRecord> records)
        {
            HashSet<int> years = new HashSet<int>();
            if (records != null)
            {
                for (int i = 0; i < records.Count; i++)
                {
                    CardArchiveRecord rec = records[i];
                    if (rec == null) continue;
                    DateTime dt = rec.ArchivedAtLocal;
                    if (dt > DateTime.MinValue && dt.Year >= 2000 && dt.Year <= 2100)
                        years.Add(dt.Year);
                }
            }
            List<int> sorted = new List<int>(years);
            sorted.Sort();
            sorted.Reverse();
            return sorted;
        }

        public static HistoryHeatmapSummary Build(
            IList<CardArchiveRecord> records,
            int? calendarYear,
            DateTime referenceTodayLocal)
        {
            DateTime today = referenceTodayLocal.Date;
            DateTime startDate;
            DateTime endDate;
            DateTime gridStart;
            DateTime gridEnd;

            if (calendarYear.HasValue)
            {
                startDate = new DateTime(calendarYear.Value, 1, 1);
                endDate = new DateTime(calendarYear.Value, 12, 31);
                gridStart = startDate.AddDays(-GetMondayRowIndex(startDate.DayOfWeek));
                gridEnd = endDate.AddDays(6 - GetMondayRowIndex(endDate.DayOfWeek));
            }
            else
            {
                endDate = today;
                gridEnd = endDate.AddDays(6 - GetMondayRowIndex(endDate.DayOfWeek));
                gridStart = gridEnd.AddDays(-(53 * 7 - 1));
                startDate = gridStart;
            }

            int totalGridDays = (int)(gridEnd - gridStart).TotalDays + 1;
            int weekColumns = Math.Max(1, totalGridDays / 7);

            Dictionary<DateTime, DayBucket> byDay = new Dictionary<DateTime, DayBucket>();
            if (records != null)
            {
                for (int i = 0; i < records.Count; i++)
                {
                    CardArchiveRecord rec = records[i];
                    if (rec == null) continue;
                    DateTime localDt = rec.ArchivedAtLocal;
                    if (localDt <= DateTime.MinValue) continue;
                    DateTime d = localDt.Date;
                    if (d < startDate || d > endDate) continue;

                    DayBucket bucket;
                    if (!byDay.TryGetValue(d, out bucket))
                    {
                        bucket = new DayBucket();
                        byDay[d] = bucket;
                    }
                    bucket.BatchCount++;
                    bucket.TotalBytes += Math.Max(0L, rec.TotalBytes);
                    int files = rec.SuccessCount > 0 ? rec.SuccessCount : Math.Max(0, rec.FileCount);
                    bucket.FileCount += files;
                }
            }

            long minPosBytes = long.MaxValue;
            long maxPosBytes = 0;
            int positiveDayCount = 0;
            DateTime? peakDate = null;
            long peakDayBytes = 0;
            int peakDayBatches = 0;
            long sumBytes = 0;
            int sumBatches = 0;

            foreach (KeyValuePair<DateTime, DayBucket> kv in byDay)
            {
                DayBucket b = kv.Value;
                sumBatches += b.BatchCount;
                sumBytes += b.TotalBytes;
                if (b.TotalBytes > 0)
                {
                    positiveDayCount++;
                    if (b.TotalBytes < minPosBytes) minPosBytes = b.TotalBytes;
                    if (b.TotalBytes > maxPosBytes) maxPosBytes = b.TotalBytes;
                }
                if (!peakDate.HasValue
                    || b.TotalBytes > peakDayBytes
                    || (b.TotalBytes == peakDayBytes && b.BatchCount > peakDayBatches)
                    || (b.TotalBytes == peakDayBytes && b.BatchCount == peakDayBatches && kv.Key > peakDate.Value))
                {
                    peakDate = kv.Key;
                    peakDayBytes = b.TotalBytes;
                    peakDayBatches = b.BatchCount;
                }
            }

            HistoryHeatmapSummary summary = new HistoryHeatmapSummary();
            summary.StartDate = startDate;
            summary.EndDate = endDate;
            summary.WeekColumns = weekColumns;
            summary.ActiveDayCount = byDay.Count;
            summary.TotalBatchCount = sumBatches;
            summary.TotalBytes = sumBytes;
            summary.PeakDate = peakDate;
            summary.PeakDayBytes = peakDayBytes;
            summary.PeakDayBatches = peakDayBatches;

            int lastLabelCol = -10;
            DateTime col0FirstInRange = DateTime.MinValue;
            for (int col = 0; col < weekColumns; col++)
            {
                DateTime colFirstMonthStart = DateTime.MinValue;
                DateTime colFirstInRange = DateTime.MinValue;

                for (int row = 0; row < 7; row++)
                {
                    DateTime d = gridStart.AddDays(col * 7 + row);
                    bool inRange = (d >= startDate && d <= endDate);
                    if (inRange)
                    {
                        if (colFirstInRange == DateTime.MinValue) colFirstInRange = d;
                        if (d.Day == 1 && colFirstMonthStart == DateTime.MinValue) colFirstMonthStart = d;
                    }

                    DayBucket bucket = null;
                    if (inRange)
                        byDay.TryGetValue(d, out bucket);

                    int batches = bucket != null ? bucket.BatchCount : 0;
                    long bytes = bucket != null ? bucket.TotalBytes : 0L;
                    int files = bucket != null ? bucket.FileCount : 0;
                    int level = inRange
                        ? ComputeIntensityLevel(batches, bytes, minPosBytes, maxPosBytes, positiveDayCount)
                        : 0;

                    summary.Cells.Add(new HistoryHeatmapDayCell
                    {
                        Date = d,
                        Column = col,
                        Row = row,
                        IsInRange = inRange,
                        BatchCount = batches,
                        TotalBytes = bytes,
                        FileCount = files,
                        Level = level
                    });
                }

                if (col == 0)
                    col0FirstInRange = colFirstInRange;

                if (colFirstMonthStart != DateTime.MinValue && col - lastLabelCol >= 3)
                {
                    summary.MonthLabels.Add(new KeyValuePair<int, string>(col, colFirstMonthStart.Month + "月"));
                    lastLabelCol = col;
                }
            }

            if (col0FirstInRange != DateTime.MinValue &&
                (summary.MonthLabels.Count == 0 || summary.MonthLabels[0].Key >= 3))
            {
                summary.MonthLabels.Insert(0, new KeyValuePair<int, string>(0, col0FirstInRange.Month + "月"));
            }

            return summary;
        }

        public static int ComputeIntensityLevel(
            int batchCount,
            long totalBytes,
            long minPositiveBytes,
            long maxPositiveBytes,
            int positiveDayCount)
        {
            if (batchCount <= 0) return 0;
            if (totalBytes <= 0) return 1;

            bool useAbsoluteFallback = positiveDayCount <= 1
                || minPositiveBytes <= 0
                || maxPositiveBytes <= minPositiveBytes
                || ((double)maxPositiveBytes / (double)minPositiveBytes) < 1.5;

            if (useAbsoluteFallback)
            {
                if (totalBytes >= 100L * GiB) return 4;
                if (totalBytes >= 25L * GiB) return 3;
                if (totalBytes >= 5L * GiB) return 2;
                return 1;
            }

            double logMin = Math.Log((double)minPositiveBytes);
            double logMax = Math.Log((double)maxPositiveBytes);
            double denom = logMax - logMin;
            if (denom <= 1e-9) return 2;

            double ratio = (Math.Log((double)totalBytes) - logMin) / denom;
            if (ratio <= 0.25) return 1;
            if (ratio <= 0.52) return 2;
            if (ratio <= 0.78) return 3;
            return 4;
        }

        private static int GetMondayRowIndex(DayOfWeek dow)
        {
            return ((int)dow + 6) % 7;
        }
    }
}
