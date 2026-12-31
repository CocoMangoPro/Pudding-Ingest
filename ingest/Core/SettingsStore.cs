using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PuddingIngest.Core
{
    public static class SettingsStore
    {
        public const string SettingsAppDataEnvVar = "PUDDING_SETTINGS_APPDATA";
        public const string SettingsFolderName = "Pudding";

        private sealed class PendingSettingsWrite
        {
            public string Path;
            public byte[] Bytes;
            public long Generation;
        }

        private static readonly object AsyncSaveLock = new object();
        private static readonly Dictionary<string, PendingSettingsWrite> PendingWrites =
            new Dictionary<string, PendingSettingsWrite>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, object> FileWriteLocks =
            new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        private static long _globalWriteGen = 0;

        private static object GetFileWriteLock(string path)
        {
            string key = string.IsNullOrEmpty(path) ? "" : path.Trim();
            lock (AsyncSaveLock)
            {
                object gate;
                if (!FileWriteLocks.TryGetValue(key, out gate))
                {
                    gate = new object();
                    FileWriteLocks[key] = gate;
                }
                return gate;
            }
        }

        private static byte[] SerializeToBytes(IngestSettings settings)
        {
            if (settings == null) return null;
            using (MemoryStream ms = new MemoryStream())
            {
                DataContractJsonSerializer ser = new DataContractJsonSerializer(typeof(IngestSettings));
                ser.WriteObject(ms, settings);
                return ms.ToArray();
            }
        }

        private static bool IsValidLocalOverrideRoot(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string s = raw.Trim();
            if (s.StartsWith("\\\\", StringComparison.Ordinal)) return false;
            if (s.IndexOf("..", StringComparison.Ordinal) >= 0) return false;
            return FolderNaming.IsValidAbsoluteDirectoryInput(s);
        }

        /// <summary>
        /// Explicit one-way migration helper for callers that intentionally import legacy NXIngest settings.
        /// Default Pudding startup stays strictly isolated under %AppData%\Pudding and never reads %AppData%\NXIngest.
        /// </summary>
        public static void MigrateLegacyDirectoryIfNeeded(string legacyDir, string newDir)
        {
            if (string.IsNullOrWhiteSpace(legacyDir) || string.IsNullOrWhiteSpace(newDir)) return;
            try
            {
                string fullLegacy = Path.GetFullPath(legacyDir.Trim());
                string fullNew = Path.GetFullPath(newDir.Trim());
                if (string.Equals(fullLegacy, fullNew, StringComparison.OrdinalIgnoreCase)) return;
                if (!Directory.Exists(fullLegacy)) return;

                string[] files = new string[] { "settings.json", "ingest_history.json", "rename_history.json" };
                foreach (string fileName in files)
                {
                    string src = Path.Combine(fullLegacy, fileName);
                    string dst = Path.Combine(fullNew, fileName);
                    if (File.Exists(src) && !File.Exists(dst))
                    {
                        bool ioErr;
                        byte[] data = AtomicFileStore.ReadBytesSafe(src, out ioErr);
                        if (data != null && data.Length > 0)
                            AtomicFileStore.WriteBytesAtomic(dst, data);
                    }
                }
            }
            catch { }
        }

        public static string GetSettingsDirectory()
        {
            string overrideRoot = Environment.GetEnvironmentVariable(SettingsAppDataEnvVar);
            if (IsValidLocalOverrideRoot(overrideRoot))
                return Path.Combine(Path.GetFullPath(overrideRoot.Trim()), SettingsFolderName);

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, SettingsFolderName);
        }

        public static string GetSettingsFilePath()
        {
            return Path.Combine(GetSettingsDirectory(), "settings.json");
        }

        public static IngestSettings Load()
        {
            return LoadFromFile(GetSettingsFilePath());
        }

        public static IngestSettings LoadFromFile(string path)
        {
            if (string.IsNullOrEmpty(path))
                return IngestSettings.CreateDefault();

            bool ioFailed;
            IngestSettings loaded = AtomicFileStore.ReadAndParseSafe<IngestSettings>(path, delegate(byte[] raw)
            {
                using (MemoryStream ms = new MemoryStream(raw))
                {
                    DataContractJsonSerializer ser = new DataContractJsonSerializer(typeof(IngestSettings));
                    return ser.ReadObject(ms) as IngestSettings;
                }
            }, out ioFailed);

            if (loaded != null)
            {
                loaded.ThemeMode = IngestSettings.NormalizeThemeMode(loaded.ThemeMode);
                loaded.ThemeAccentId = IngestSettings.NormalizeThemeAccentId(loaded.ThemeAccentId);
                loaded.CustomAccentHex = IngestSettings.NormalizeCustomAccentHex(loaded.CustomAccentHex);
                loaded.ThemeBackgroundId = IngestSettings.NormalizeThemeBackgroundId(loaded.ThemeBackgroundId);
                loaded.CustomBackgroundHex = IngestSettings.NormalizeCustomBackgroundHex(loaded.CustomBackgroundHex);
                if (!string.Equals(loaded.ThemeBackgroundId, "custom", StringComparison.OrdinalIgnoreCase))
                    loaded.DarkTheme = IngestSettings.ResolveEffectiveDarkTheme(loaded.ThemeMode, Win11Backdrop.IsSystemDarkTheme());
                loaded.UiFontScale = IngestSettings.NormalizeFontScale(loaded.UiFontScale);
                loaded.DateFormatStyle = FolderNaming.NormalizeStyle(loaded.DateFormatStyle);
                if (loaded.Mode != "copy" && loaded.Mode != "cut")
                    loaded.Mode = "copy";
                loaded.InspectorViewMode = IngestSettings.NormalizeViewMode(loaded.InspectorViewMode);
                loaded.WriteVerifyMode = IngestSettings.NormalizeWriteVerifyMode(loaded.WriteVerifyMode);
                bool needSave = false;
                if (loaded.SettingsVersion < 2)
                {
                    loaded.PreventSystemSleep = true;
                    needSave = true;
                }
                if (loaded.SettingsVersion < 3)
                {
                    loaded.ExportMhlCsv = true;
                    if (string.IsNullOrEmpty(loaded.WriteVerifyMode))
                        loaded.WriteVerifyMode = "strict";
                    loaded.SettingsVersion = 3;
                    needSave = true;
                }
                if (needSave)
                    SaveToFile(loaded, path);
                return loaded;
            }
            return IngestSettings.CreateDefault();
        }

        public static void Save(IngestSettings settings)
        {
            SaveToFile(settings, GetSettingsFilePath());
        }

        public static void SaveToFile(IngestSettings settings, string path)
        {
            if (settings == null || string.IsNullOrEmpty(path)) return;
            try
            {
                byte[] bytes = SerializeToBytes(settings);
                if (bytes == null) return;
                string key = path.Trim();
                lock (AsyncSaveLock)
                {
                    _globalWriteGen++;
                    PendingWrites.Remove(key);
                }
                object fileGate = GetFileWriteLock(key);
                lock (fileGate)
                {
                    AtomicFileStore.WriteBytesAtomic(key, bytes);
                }
            }
            catch { }
        }

        /// <summary>
        /// Snapshots settings to JSON bytes on the caller thread (&lt;0.2 ms, thread-safe) and coalesces
        /// the physical disk flush onto a background worker so high-frequency UI switches never stall.
        /// </summary>
        public static void SaveAsyncCoalesced(IngestSettings settings)
        {
            SaveToFileAsyncCoalesced(settings, GetSettingsFilePath(), 180);
        }

        public static void SaveToFileAsyncCoalesced(IngestSettings settings, string path, int delayMs)
        {
            if (settings == null || string.IsNullOrEmpty(path)) return;
            byte[] bytes;
            try
            {
                bytes = SerializeToBytes(settings);
            }
            catch
            {
                return;
            }
            if (bytes == null) return;

            string key = path.Trim();
            long myGen;
            lock (AsyncSaveLock)
            {
                myGen = ++_globalWriteGen;
                PendingWrites[key] = new PendingSettingsWrite
                {
                    Path = key,
                    Bytes = bytes,
                    Generation = myGen
                };
            }

            int waitMs = delayMs > 0 ? delayMs : 0;
            Task.Run(delegate
            {
                try
                {
                    if (waitMs > 0)
                        Thread.Sleep(waitMs);

                    byte[] toWrite = null;
                    lock (AsyncSaveLock)
                    {
                        PendingSettingsWrite pending;
                        if (PendingWrites.TryGetValue(key, out pending) && pending.Generation == myGen)
                        {
                            toWrite = pending.Bytes;
                            PendingWrites.Remove(key);
                        }
                    }

                    if (toWrite != null)
                    {
                        object fileGate = GetFileWriteLock(key);
                        lock (fileGate)
                        {
                            // Re-check that a newer synchronous/async write did not supersede us while waiting on fileGate
                            bool superseded = false;
                            lock (AsyncSaveLock)
                            {
                                PendingSettingsWrite newer;
                                if (PendingWrites.TryGetValue(key, out newer) && newer.Generation > myGen)
                                    superseded = true;
                            }
                            if (!superseded)
                                AtomicFileStore.WriteBytesAtomic(key, toWrite);
                        }
                    }
                }
                catch { }
            });
        }

        public static void FlushPendingSaves()
        {
            List<PendingSettingsWrite> toFlush = null;
            lock (AsyncSaveLock)
            {
                if (PendingWrites.Count == 0) return;
                toFlush = new List<PendingSettingsWrite>(PendingWrites.Values);
                PendingWrites.Clear();
            }

            for (int i = 0; i < toFlush.Count; i++)
            {
                PendingSettingsWrite item = toFlush[i];
                if (item == null || string.IsNullOrEmpty(item.Path) || item.Bytes == null) continue;
                try
                {
                    object fileGate = GetFileWriteLock(item.Path);
                    lock (fileGate)
                    {
                        AtomicFileStore.WriteBytesAtomic(item.Path, item.Bytes);
                    }
                }
                catch { }
            }
        }

        public static void FlushPendingSavesForFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            string key = path.Trim();
            PendingSettingsWrite item = null;
            lock (AsyncSaveLock)
            {
                if (PendingWrites.TryGetValue(key, out item))
                    PendingWrites.Remove(key);
            }
            if (item == null || item.Bytes == null) return;
            try
            {
                object fileGate = GetFileWriteLock(key);
                lock (fileGate)
                {
                    AtomicFileStore.WriteBytesAtomic(key, item.Bytes);
                }
            }
            catch { }
        }
    }
}
