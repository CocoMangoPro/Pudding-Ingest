using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace PuddingIngest.Core
{
    /// <summary>
    /// Opt-in bridge for Nikon NX Studio integration (Pixel Shift merge handoff).
    /// Strictly requires the user to configure NxStudioExePath in Toolbox before
    /// any "Open in NX Studio" actions are surfaced.
    /// </summary>
    public static class NxStudioBridge
    {
        /// <summary>
        /// Resolves ONLY a user-configured local NXStudio.exe path.
        /// Returns null when the user has not configured a path or the file is invalid/missing.
        /// </summary>
        public static string ResolveConfiguredExePath(string configuredPath)
        {
            if (string.IsNullOrWhiteSpace(configuredPath))
                return null;

            string trimmed = configuredPath.Trim().Trim('"', '\'');
            if (string.IsNullOrEmpty(trimmed) ||
                trimmed.StartsWith("\\\\", StringComparison.Ordinal) ||
                !string.Equals(Path.GetExtension(trimmed), ".exe", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            try
            {
                string full = Path.GetFullPath(trimmed);
                if (File.Exists(full))
                    return full;
            }
            catch { }

            return null;
        }

        /// <summary>
        /// Helper used ONLY inside the Toolbox linkage panel to offer a one-click auto-fill
        /// when Nikon NX Studio is already installed on this machine. Never activates linkage automatically.
        /// </summary>
        public static string DetectInstalledExePath()
        {
            // 1. Registered shell open command: HKCR\Applications\NXStudio.exe\shell\open\command
            string fromReg = TryReadExeFromRegistryCommand(Registry.ClassesRoot, @"Applications\NXStudio.exe\shell\open\command");
            if (!string.IsNullOrEmpty(fromReg))
                return fromReg;

            // 2. App Paths registration (64-bit & 32-bit)
            string fromAppPath = TryReadExeFromAppPaths(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\NXStudio.exe");
            if (!string.IsNullOrEmpty(fromAppPath))
                return fromAppPath;

            // 3. Standard Nikon install locations
            List<string> candidates = new List<string>();
            string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrEmpty(progFiles))
                candidates.Add(Path.Combine(progFiles, Path.Combine("Nikon", Path.Combine("NXStudio", "NXStudio.exe"))));

            string progFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            if (!string.IsNullOrEmpty(progFilesX86))
                candidates.Add(Path.Combine(progFilesX86, Path.Combine("Nikon", Path.Combine("NXStudio", "NXStudio.exe"))));

            for (int i = 0; i < candidates.Count; i++)
            {
                string resolved = ResolveConfiguredExePath(candidates[i]);
                if (!string.IsNullOrEmpty(resolved))
                    return resolved;
            }
            return null;
        }

        private static string TryReadExeFromRegistryCommand(RegistryKey root, string subKeyPath)
        {
            if (root == null || string.IsNullOrEmpty(subKeyPath)) return null;
            try
            {
                using (RegistryKey key = root.OpenSubKey(subKeyPath))
                {
                    if (key == null) return null;
                    string raw = key.GetValue("") as string;
                    string extracted = ExtractExePathFromCommandLine(raw);
                    return ResolveConfiguredExePath(extracted);
                }
            }
            catch
            {
                return null;
            }
        }

        private static string TryReadExeFromAppPaths(RegistryKey root, string subKeyPath)
        {
            if (root == null || string.IsNullOrEmpty(subKeyPath)) return null;
            try
            {
                using (RegistryKey key = root.OpenSubKey(subKeyPath))
                {
                    if (key == null) return null;
                    string raw = key.GetValue("") as string;
                    return ResolveConfiguredExePath(raw);
                }
            }
            catch
            {
                return null;
            }
        }

        public static string ExtractExePathFromCommandLine(string commandLine)
        {
            if (string.IsNullOrWhiteSpace(commandLine)) return "";
            string s = commandLine.Trim();
            if (s.StartsWith("\"", StringComparison.Ordinal))
            {
                int endQuote = s.IndexOf('"', 1);
                if (endQuote > 1)
                    return s.Substring(1, endQuote - 1).Trim();
            }
            int exeIdx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeIdx > 0)
                return s.Substring(0, exeIdx + 4).Trim().Trim('"');
            return "";
        }

        /// <summary>
        /// Computes the cleanest summary directory containing a set of archived Pixel Shift NEFs
        /// (single group directory if all files share one folder, or their common ancestor directory).
        /// </summary>
        public static string ComputePixelShiftArchiveDir(IList<string> pixelShiftFilePaths)
        {
            if (pixelShiftFilePaths == null || pixelShiftFilePaths.Count == 0)
                return "";

            List<string> dirs = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < pixelShiftFilePaths.Count; i++)
            {
                string p = pixelShiftFilePaths[i];
                if (string.IsNullOrWhiteSpace(p)) continue;
                try
                {
                    string d = Path.GetDirectoryName(Path.GetFullPath(p.Trim()));
                    if (!string.IsNullOrEmpty(d))
                    {
                        string norm = d.TrimEnd('\\', '/');
                        if (seen.Add(norm))
                            dirs.Add(norm);
                    }
                }
                catch { }
            }

            if (dirs.Count == 0) return "";
            if (dirs.Count == 1) return dirs[0];

            // Find deepest common directory across multiple Pixel Shift sequence folders (e.g. ...\NEF\PixelShift)
            string[] firstSegs = dirs[0].Split(new char[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            int commonLen = firstSegs.Length;
            for (int i = 1; i < dirs.Count; i++)
            {
                string[] segs = dirs[i].Split(new char[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
                int limit = Math.Min(commonLen, segs.Length);
                int match = 0;
                while (match < limit && string.Equals(firstSegs[match], segs[match], StringComparison.OrdinalIgnoreCase))
                    match++;
                commonLen = match;
                if (commonLen <= 0) break;
            }

            if (commonLen <= 0) return dirs[0];
            string joined = string.Join("\\", firstSegs, 0, commonLen);
            if (joined.Length == 2 && joined[1] == ':')
                joined = joined + "\\";
            return joined;
        }

        /// <summary>
        /// Picks the deterministic first existing Pixel Shift .NEF file to hand to NXStudio.exe "%1"
        /// (falling back to an existing directory when no .NEF file is directly enumerable).
        /// </summary>
        public static string ResolvePixelShiftLaunchTarget(IList<string> pixelShiftFilePaths, string fallbackDir)
        {
            if (pixelShiftFilePaths != null && pixelShiftFilePaths.Count > 0)
            {
                List<string> sorted = new List<string>(pixelShiftFilePaths.Count);
                for (int i = 0; i < pixelShiftFilePaths.Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(pixelShiftFilePaths[i]))
                        sorted.Add(pixelShiftFilePaths[i].Trim());
                }
                sorted.Sort(StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < sorted.Count; i++)
                {
                    try
                    {
                        if (File.Exists(sorted[i]))
                            return Path.GetFullPath(sorted[i]);
                    }
                    catch { }
                }
            }

            return FindFirstPixelShiftTargetInPath(fallbackDir);
        }

        /// <summary>
        /// Inspects a history record's archived target paths to verify whether Pixel Shift files
        /// remain available on disk and resolves the best target file/directory to open in NX Studio.
        /// Also detects legacy NEF\PixelShift folders on disk even for older history records.
        /// </summary>
        public static bool FindProjectPixelShiftTarget(
            string projectMainDir,
            string recordedPixelShiftDir,
            string recordedSampleFile,
            int recordedCount,
            out int detectedCount,
            out string launchTarget)
        {
            detectedCount = Math.Max(0, recordedCount);
            launchTarget = "";

            // 1. Exact recorded sample file still exists on disk
            if (!string.IsNullOrWhiteSpace(recordedSampleFile))
            {
                try
                {
                    if (File.Exists(recordedSampleFile))
                    {
                        launchTarget = Path.GetFullPath(recordedSampleFile);
                        if (detectedCount <= 0) detectedCount = 1;
                        return true;
                    }
                }
                catch { }
            }

            // 2. Recorded PixelShift target directory still exists and contains NEF files
            if (!string.IsNullOrWhiteSpace(recordedPixelShiftDir))
            {
                try
                {
                    if (Directory.Exists(recordedPixelShiftDir))
                    {
                        int nefCount;
                        string firstNef = FindFirstNefInDirectory(recordedPixelShiftDir, out nefCount);
                        if (!string.IsNullOrEmpty(firstNef))
                        {
                            launchTarget = firstNef;
                            if (detectedCount <= 0) detectedCount = nefCount;
                            return true;
                        }
                    }
                }
                catch { }
            }

            // 3. Probe standard NEF\PixelShift folder (and 1-level-deep date/camera subfolders) for legacy records
            if (!string.IsNullOrWhiteSpace(projectMainDir))
            {
                try
                {
                    if (Directory.Exists(projectMainDir))
                    {
                        string directPs = Path.Combine(Path.Combine(projectMainDir, "NEF"), "PixelShift");
                        if (Directory.Exists(directPs))
                        {
                            int nefCount;
                            string firstNef = FindFirstNefInDirectory(directPs, out nefCount);
                            if (!string.IsNullOrEmpty(firstNef))
                            {
                                launchTarget = firstNef;
                                detectedCount = Math.Max(detectedCount, nefCount);
                                return true;
                            }
                        }

                        foreach (string subDir in Directory.GetDirectories(projectMainDir))
                        {
                            string nestedPs = Path.Combine(Path.Combine(subDir, "NEF"), "PixelShift");
                            if (Directory.Exists(nestedPs))
                            {
                                int nefCount;
                                string firstNef = FindFirstNefInDirectory(nestedPs, out nefCount);
                                if (!string.IsNullOrEmpty(firstNef))
                                {
                                    launchTarget = firstNef;
                                    detectedCount = Math.Max(detectedCount, nefCount);
                                    return true;
                                }
                            }
                        }

                        // If recordedCount > 0 (e.g. flat ungrouped NEF\ archive whose sample file moved), check NEF\
                        if (recordedCount > 0)
                        {
                            string flatNef = Path.Combine(projectMainDir, "NEF");
                            if (Directory.Exists(flatNef))
                            {
                                int nefCount;
                                string firstNef = FindFirstNefInDirectory(flatNef, out nefCount);
                                if (!string.IsNullOrEmpty(firstNef))
                                {
                                    launchTarget = firstNef;
                                    return true;
                                }
                            }
                        }
                    }
                }
                catch { }
            }

            return false;
        }

        private static string FindFirstPixelShiftTargetInPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                string trimmed = path.Trim();
                if (File.Exists(trimmed))
                    return Path.GetFullPath(trimmed);
                if (Directory.Exists(trimmed))
                {
                    int unusedCount;
                    string firstNef = FindFirstNefInDirectory(trimmed, out unusedCount);
                    if (!string.IsNullOrEmpty(firstNef))
                        return firstNef;
                    return Path.GetFullPath(trimmed);
                }
            }
            catch { }
            return "";
        }

        private static string FindFirstNefInDirectory(string dir, out int nefCount)
        {
            nefCount = 0;
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                return "";

            string best = null;
            try
            {
                foreach (string f in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories))
                {
                    string ext = Path.GetExtension(f);
                    if (string.Equals(ext, ".nef", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(ext, ".nefx", StringComparison.OrdinalIgnoreCase))
                    {
                        nefCount++;
                        if (best == null || StringComparer.OrdinalIgnoreCase.Compare(f, best) < 0)
                            best = f;
                    }
                }
            }
            catch { }
            return best ?? "";
        }

        /// <summary>
        /// Launches the user-configured NXStudio.exe pointing at the specified file or folder
        /// (or launches NX Studio directly when targetPath is empty and allowNoTarget is true).
        /// </summary>
        public static bool LaunchInNxStudio(
            string configuredExePath,
            string targetPath,
            bool allowNoTarget,
            out string errorMessage)
        {
            errorMessage = "";
            string exePath = ResolveConfiguredExePath(configuredExePath);
            if (string.IsNullOrEmpty(exePath))
            {
                errorMessage = "尚未在工具箱中关联有效的 NXStudio.exe 路径。";
                return false;
            }

            string argLine = "";
            if (!string.IsNullOrWhiteSpace(targetPath))
            {
                string fullTarget;
                try
                {
                    fullTarget = Path.GetFullPath(targetPath.Trim());
                }
                catch
                {
                    errorMessage = "目标路径格式无效：" + targetPath;
                    return false;
                }

                if (!File.Exists(fullTarget) && !Directory.Exists(fullTarget))
                {
                    errorMessage = "目标素材或目录已不存在（磁盘可能未连接或已被移动）：\n" + fullTarget;
                    return false;
                }

                argLine = TranscoderBridge.BuildQuotedArgs(new string[] { fullTarget });
            }
            else if (!allowNoTarget)
            {
                errorMessage = "未找到可打开的像素变化拍摄素材。";
                return false;
            }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = exePath;
                psi.Arguments = argLine;
                psi.WorkingDirectory = Path.GetDirectoryName(exePath) ?? "";
                psi.UseShellExecute = false;
                Process.Start(psi);
                return true;
            }
            catch (Exception ex)
            {
                errorMessage = "无法启动 Nikon NX Studio：" + ex.Message;
                return false;
            }
        }
    }
}
