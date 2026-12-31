using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace PuddingIngest.Core
{
    public static class TranscoderBridge
    {
        public static string ResolveTranscoderExePath(string configuredPath)
        {
            if (!string.IsNullOrWhiteSpace(configuredPath))
            {
                string trimmedCfg = configuredPath.Trim().Trim('"', '\'');
                if (!trimmedCfg.StartsWith("\\\\", StringComparison.Ordinal) &&
                    string.Equals(Path.GetExtension(trimmedCfg), ".exe", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        string fullCfg = Path.GetFullPath(trimmedCfg);
                        if (File.Exists(fullCfg))
                            return fullCfg;
                    }
                    catch { }
                }
            }

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string[] candidates = new string[]
            {
                Path.Combine(baseDir, "NXTranscode.exe"),
                Path.Combine(baseDir, "transcoder", "bin", "Release", "NXTranscode.exe"),
                Path.Combine(baseDir, "NRAW批量转码器.exe")
            };

            foreach (string c in candidates)
            {
                try
                {
                    string full = Path.GetFullPath(c);
                    if (File.Exists(full)) return full;
                }
                catch { }
            }
            return null;
        }

        public static string ResolveDefaultProResOutputDir(string projectMainDir, string customOverride)
        {
            if (!string.IsNullOrWhiteSpace(customOverride))
            {
                string cleanCustom = FolderNaming.NormalizeUserDirectoryInput(customOverride);
                if (!FolderNaming.IsValidAbsoluteDirectoryInput(cleanCustom))
                    return "";
                try { return Path.GetFullPath(cleanCustom); }
                catch { return ""; }
            }
            string cleanMain = FolderNaming.NormalizeUserDirectoryInput(projectMainDir);
            if (!FolderNaming.IsValidAbsoluteDirectoryInput(cleanMain))
                return "";
            try { return Path.Combine(Path.GetFullPath(cleanMain), "ProRes"); }
            catch { return ""; }
        }

        /// <summary>
        /// Scans an archived project directory for video RAW (.NEV / .R3D) folders or files
        /// suitable for passing to NX Transcode without exceeding command-line length limits.
        /// </summary>
        public static List<string> FindProjectVideoRawSources(string projectMainDir, out int rawFileCount)
        {
            List<string> sources = new List<string>();
            rawFileCount = 0;
            if (string.IsNullOrWhiteSpace(projectMainDir) || !Directory.Exists(projectMainDir))
                return sources;

            try
            {
                string nevDir = Path.Combine(projectMainDir, "NEV");
                if (Directory.Exists(nevDir))
                {
                    int nevCount = CountMatchingFilesSafe(nevDir, "*.nev");
                    if (nevCount > 0)
                    {
                        sources.Add(nevDir);
                        rawFileCount += nevCount;
                    }
                }

                string r3dDir = Path.Combine(projectMainDir, "R3D");
                if (Directory.Exists(r3dDir))
                {
                    int r3dCount = CountMatchingFilesSafe(r3dDir, "*.r3d");
                    if (r3dCount > 0)
                    {
                        sources.Add(r3dDir);
                        rawFileCount += r3dCount;
                    }
                }

                if (sources.Count == 0)
                {
                    // Also check 1-level-deep date-split subfolders (e.g. 2026-11-23\NEV\, 2026-11-24\R3D\)
                    foreach (string subDir in Directory.GetDirectories(projectMainDir))
                    {
                        string subNev = Path.Combine(subDir, "NEV");
                        if (Directory.Exists(subNev))
                        {
                            int cnt = CountMatchingFilesSafe(subNev, "*.nev");
                            if (cnt > 0)
                            {
                                sources.Add(subNev);
                                rawFileCount += cnt;
                            }
                        }
                        string subR3d = Path.Combine(subDir, "R3D");
                        if (Directory.Exists(subR3d))
                        {
                            int cnt = CountMatchingFilesSafe(subR3d, "*.r3d");
                            if (cnt > 0)
                            {
                                sources.Add(subR3d);
                                rawFileCount += cnt;
                            }
                        }
                    }
                }

                if (sources.Count == 0)
                {
                    foreach (string f in Directory.GetFiles(projectMainDir))
                    {
                        string ext = Path.GetExtension(f);
                        if (string.Equals(ext, ".nev", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(ext, ".r3d", StringComparison.OrdinalIgnoreCase))
                        {
                            sources.Add(f);
                            rawFileCount++;
                        }
                    }
                }
            }
            catch { }

            return sources;
        }

        private static int CountMatchingFilesSafe(string dir, string pattern)
        {
            int count = 0;
            try
            {
                foreach (string f in Directory.EnumerateFiles(dir, pattern, SearchOption.AllDirectories))
                {
                    if (!string.IsNullOrEmpty(f))
                        count++;
                }
            }
            catch { }
            return count;
        }

        public static bool SendToTranscoder(
            string configuredExePath,
            IList<string> inputPaths,
            string proResOutputDir,
            bool autoStart,
            out string errorMessage)
        {
            errorMessage = "";
            string exePath = ResolveTranscoderExePath(configuredExePath);
            if (string.IsNullOrEmpty(exePath))
            {
                errorMessage = "未找到 NXTranscode.exe，请确认它位于 Pudding.exe 同目录或在设置中手动指定路径。";
                return false;
            }

            List<string> args = new List<string>();
            if (!string.IsNullOrWhiteSpace(proResOutputDir))
            {
                args.Add("--out");
                args.Add(proResOutputDir);
            }
            if (autoStart)
                args.Add("--auto-start");

            if (inputPaths != null)
            {
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string p in inputPaths)
                {
                    if (string.IsNullOrWhiteSpace(p)) continue;
                    string norm = p.Trim();
                    try { norm = Path.GetFullPath(norm); } catch { continue; }
                    if ((File.Exists(norm) || Directory.Exists(norm)) && seen.Add(norm))
                        args.Add(norm);
                }
            }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = exePath;
                psi.Arguments = BuildQuotedArgs(args);
                psi.WorkingDirectory = Path.GetDirectoryName(exePath) ?? "";
                psi.UseShellExecute = false;
                Process.Start(psi);
                return true;
            }
            catch (Exception ex)
            {
                errorMessage = "启动 NX Transcode 失败：" + ex.Message;
                return false;
            }
        }

        public static string BuildQuotedArgs(IList<string> args)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < args.Count; i++)
            {
                if (i > 0) sb.Append(' ');
                string a = args[i] ?? "";
                bool isFlag = a.StartsWith("--", StringComparison.Ordinal);
                if (isFlag && a.IndexOfAny(new char[] { ' ', '\t', '"' }) < 0)
                {
                    sb.Append(a);
                    continue;
                }

                // Standard Windows CommandLineToArgvW quoting:
                // double backslashes immediately preceding '"' or closing '"'.
                sb.Append('"');
                int bsCount = 0;
                for (int j = 0; j < a.Length; j++)
                {
                    char c = a[j];
                    if (c == '\\')
                    {
                        bsCount++;
                    }
                    else if (c == '"')
                    {
                        for (int k = 0; k < bsCount * 2 + 1; k++)
                            sb.Append('\\');
                        sb.Append('"');
                        bsCount = 0;
                    }
                    else
                    {
                        for (int k = 0; k < bsCount; k++)
                            sb.Append('\\');
                        bsCount = 0;
                        sb.Append(c);
                    }
                }
                for (int k = 0; k < bsCount * 2; k++)
                    sb.Append('\\');
                sb.Append('"');
            }
            return sb.ToString();
        }
    }
}
