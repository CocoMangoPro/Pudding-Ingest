using System;
using System.IO;
using System.Text;
using System.Threading;

namespace PuddingIngest.Core
{
    public static class AtomicFileStore
    {
        private const int MutexTimeoutMs = 5000;

        private static string ComputePathMutexName(string fullPath)
        {
            string norm = (fullPath ?? "").Trim().ToLowerInvariant();
            byte[] bytes = Encoding.UTF8.GetBytes(norm);
            ulong h = 14695981039346656037UL;
            for (int i = 0; i < bytes.Length; i++)
            {
                h ^= bytes[i];
                h *= 1099511628211UL;
            }
            return "Local\\Pudding_FileLock_" + h.ToString("x16");
        }

        private static Mutex AcquirePathMutex(string fullPath, out bool acquired)
        {
            acquired = false;
            Mutex m = null;
            try
            {
                string name = ComputePathMutexName(fullPath);
                m = new Mutex(false, name);
                try
                {
                    acquired = m.WaitOne(MutexTimeoutMs);
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }
            }
            catch
            {
                if (m != null)
                {
                    try { m.Dispose(); } catch { }
                    m = null;
                }
            }
            return m;
        }

        private static void ReleasePathMutex(Mutex m, bool acquired)
        {
            if (m == null) return;
            if (acquired)
            {
                try { m.ReleaseMutex(); } catch { }
            }
            try { m.Dispose(); } catch { }
        }

        public static bool WriteBytesAtomic(string path, byte[] data)
        {
            if (string.IsNullOrWhiteSpace(path) || data == null) return false;
            string fullPath;
            try { fullPath = Path.GetFullPath(path.Trim()); }
            catch { return false; }

            bool acquired;
            Mutex m = AcquirePathMutex(fullPath, out acquired);
            if (m != null && !acquired)
            {
                ReleasePathMutex(m, false);
                return false;
            }

            string tmpPath = fullPath + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            string bakPath = fullPath + ".bak";
            try
            {
                string dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                using (FileStream fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough))
                {
                    fs.Write(data, 0, data.Length);
                    fs.Flush(true);
                }

                if (File.Exists(fullPath))
                {
                    try
                    {
                        File.Replace(tmpPath, fullPath, bakPath, true);
                        return true;
                    }
                    catch
                    {
                        bool movedOldToBak = false;
                        try
                        {
                            if (File.Exists(bakPath))
                                File.Delete(bakPath);
                            File.Move(fullPath, bakPath);
                            movedOldToBak = true;
                            File.Move(tmpPath, fullPath);
                            return true;
                        }
                        catch
                        {
                            if (movedOldToBak && !File.Exists(fullPath) && File.Exists(bakPath))
                            {
                                try { File.Move(bakPath, fullPath); } catch { }
                            }
                            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                            return false;
                        }
                    }
                }
                else
                {
                    File.Move(tmpPath, fullPath);
                    return true;
                }
            }
            catch
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                return false;
            }
            finally
            {
                ReleasePathMutex(m, acquired);
            }
        }

        private static byte[] ReadFileWithRetry(string filePath, out bool ioFailed)
        {
            ioFailed = false;
            if (!File.Exists(filePath)) return null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    return File.ReadAllBytes(filePath);
                }
                catch (IOException)
                {
                    if (attempt == 2) ioFailed = true;
                    else Thread.Sleep(100);
                }
                catch
                {
                    ioFailed = true;
                    break;
                }
            }
            return null;
        }

        public static byte[] ReadBytesSafe(string path, out bool ioFailed)
        {
            ioFailed = false;
            if (string.IsNullOrWhiteSpace(path)) return null;
            string fullPath;
            try { fullPath = Path.GetFullPath(path.Trim()); }
            catch { return null; }

            bool acquired;
            Mutex m = AcquirePathMutex(fullPath, out acquired);
            if (m != null && !acquired)
            {
                ReleasePathMutex(m, false);
                ioFailed = true;
                return null;
            }
            try
            {
                bool primaryIoErr;
                byte[] primary = ReadFileWithRetry(fullPath, out primaryIoErr);
                if (primary != null)
                    return primary;

                ioFailed = primaryIoErr;
                string bakPath = fullPath + ".bak";
                bool bakIoErr;
                byte[] bakData = ReadFileWithRetry(bakPath, out bakIoErr);
                if (bakData != null)
                {
                    ioFailed = false;
                    return bakData;
                }
                if (bakIoErr)
                    ioFailed = true;
                return null;
            }
            finally
            {
                ReleasePathMutex(m, acquired);
            }
        }

        public static T ReadAndParseSafe<T>(string path, Func<byte[], T> parser, out bool ioFailed) where T : class
        {
            ioFailed = false;
            if (string.IsNullOrWhiteSpace(path) || parser == null) return null;
            string fullPath;
            try { fullPath = Path.GetFullPath(path.Trim()); }
            catch { return null; }

            bool acquired;
            Mutex m = AcquirePathMutex(fullPath, out acquired);
            if (m != null && !acquired)
            {
                ReleasePathMutex(m, false);
                ioFailed = true;
                return null;
            }
            try
            {
                bool primaryIoErr;
                byte[] primary = ReadFileWithRetry(fullPath, out primaryIoErr);
                if (primary != null)
                {
                    if (primary.Length > 0)
                    {
                        try
                        {
                            T parsed = parser(primary);
                            if (parsed != null)
                                return parsed;
                        }
                        catch { }
                    }
                    // Primary existed and was readable, yet empty or corrupt -> quarantine and try .bak
                    QuarantineCorruptFile(fullPath);
                }
                else
                {
                    ioFailed = primaryIoErr;
                }

                string bakPath = fullPath + ".bak";
                bool bakIoErr;
                byte[] bakData = ReadFileWithRetry(bakPath, out bakIoErr);
                if (bakData != null && bakData.Length > 0)
                {
                    try
                    {
                        T parsedBak = parser(bakData);
                        if (parsedBak != null)
                        {
                            ioFailed = false;
                            return parsedBak;
                        }
                    }
                    catch { }
                }
                else if (bakIoErr)
                {
                    ioFailed = true;
                }
                return null;
            }
            finally
            {
                ReleasePathMutex(m, acquired);
            }
        }

        public static void QuarantineCorruptFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                string fullPath = Path.GetFullPath(path.Trim());
                if (!File.Exists(fullPath)) return;
                string stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss");
                string dest = fullPath + ".corrupt." + stamp;
                if (!File.Exists(dest))
                    File.Copy(fullPath, dest, false);
            }
            catch { }
        }
    }
}
