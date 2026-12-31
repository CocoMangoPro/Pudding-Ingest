using System;
using System.IO;
using System.Text.RegularExpressions;

namespace PuddingIngest.Core
{
    public static class FolderNaming
    {
        private static readonly Regex IllegalCharsRegex = new Regex(@"[\\/:*?""<>|]", RegexOptions.Compiled);
        private static readonly Regex MultiUnderscoreRegex = new Regex(@"_+", RegexOptions.Compiled);
        private static readonly System.Collections.Generic.HashSet<string> WindowsReservedDeviceNames =
            new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "CON", "PRN", "AUX", "NUL",
                "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
            };

        private static string StripControlChars(string input)
        {
            if (string.IsNullOrEmpty(input)) return "";
            System.Text.StringBuilder sb = new System.Text.StringBuilder(input.Length);
            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                if (c < 0x20 || c == 0x7F)
                    continue;
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static bool IsReservedWindowsDeviceStem(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            int dot = name.IndexOf('.');
            string stem = (dot >= 0 ? name.Substring(0, dot) : name).Trim();
            return WindowsReservedDeviceNames.Contains(stem);
        }

        public static string SanitizeFolderName(string name, string replacement)
        {
            if (string.IsNullOrEmpty(name)) return "";
            string repl = replacement ?? "_";
            string noCtrl = StripControlChars(name).Trim();
            if (string.IsNullOrEmpty(noCtrl)) return "";
            string cleaned = IllegalCharsRegex.Replace(noCtrl, repl);
            cleaned = MultiUnderscoreRegex.Replace(cleaned, "_");
            cleaned = cleaned.Trim(' ', '.', '_');
            if (string.IsNullOrEmpty(cleaned)) return "";
            if (IsReservedWindowsDeviceStem(cleaned))
                cleaned = "_" + cleaned;
            if (cleaned.Length > 80)
                cleaned = cleaned.Substring(0, 80).TrimEnd(' ', '.', '_');
            return cleaned;
        }

        public static string SanitizePathSegment(string segment, string fallback, int maxLen)
        {
            string fb = string.IsNullOrEmpty(fallback) ? "_" : fallback;
            if (string.IsNullOrWhiteSpace(segment)) return fb;
            string noCtrl = StripControlChars(segment).Trim();
            string cleaned = IllegalCharsRegex.Replace(noCtrl, "_").Trim(' ', '.');
            if (string.IsNullOrEmpty(cleaned) || cleaned == "." || cleaned == "..")
                return fb;
            if (IsReservedWindowsDeviceStem(cleaned))
                cleaned = "_" + cleaned;
            int limit = maxLen > 0 ? maxLen : 180;
            if (cleaned.Length > limit)
            {
                string ext = "";
                try { ext = Path.GetExtension(cleaned) ?? ""; } catch { ext = ""; }
                if (!string.IsNullOrEmpty(ext) && ext.Length < limit - 4)
                {
                    string stem = cleaned.Substring(0, limit - ext.Length).TrimEnd(' ', '.');
                    cleaned = (string.IsNullOrEmpty(stem) ? "file" : stem) + ext;
                }
                else
                {
                    cleaned = cleaned.Substring(0, limit).TrimEnd(' ', '.');
                }
            }
            return string.IsNullOrEmpty(cleaned) ? fb : cleaned;
        }

        public static string NormalizeUserDirectoryInput(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = StripControlChars(raw).Trim().Trim('"', '\'').Trim();
            if (s.Length == 2 && char.IsLetter(s[0]) && s[1] == ':')
                s = s + "\\";
            return s;
        }

        public static bool IsValidAbsoluteDirectoryInput(string raw)
        {
            string norm = NormalizeUserDirectoryInput(raw);
            if (string.IsNullOrEmpty(norm)) return false;
            try
            {
                char[] invalid = Path.GetInvalidPathChars();
                if (norm.IndexOfAny(invalid) >= 0) return false;
                if (norm.IndexOfAny(new char[] { '*', '?', '<', '>', '|', '"' }) >= 0) return false;
                int colonIdx = norm.IndexOf(':');
                if (colonIdx >= 0)
                {
                    if (colonIdx != 1 || !char.IsLetter(norm[0])) return false;
                    if (norm.IndexOf(':', 2) >= 0) return false;
                }
                if (!Path.IsPathRooted(norm)) return false;
                bool isDriveRooted = norm.Length >= 3 && char.IsLetter(norm[0]) && norm[1] == ':' && (norm[2] == '\\' || norm[2] == '/');
                bool isUnc = norm.StartsWith("\\\\", StringComparison.Ordinal) && norm.Length > 4;
                if (!isDriveRooted && !isUnc) return false;
                Path.GetFullPath(norm);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static readonly DateTime PreviewSampleDate = new DateTime(2026, 6, 6);

        public static void ParseStyle(string style, out string dateSep, out bool padDigits, out bool joinWithSpace)
        {
            bool ignoredShowYear;
            ParseStyle(style, out dateSep, out padDigits, out joinWithSpace, out ignoredShowYear);
        }

        public static void ParseStyle(string style, out string dateSep, out bool padDigits, out bool joinWithSpace, out bool showYear)
        {
            dateSep = "dash";
            padDigits = true;
            joinWithSpace = false;
            showYear = true;
            if (string.IsNullOrWhiteSpace(style)) return;

            string s = style.Trim().ToLowerInvariant();
            if (s == "dash_pad") { dateSep = "dash"; padDigits = true; joinWithSpace = false; showYear = true; return; }
            if (s == "dot_short") { dateSep = "dot"; padDigits = false; joinWithSpace = true; showYear = true; return; }
            if (s == "dot_pad") { dateSep = "dot"; padDigits = true; joinWithSpace = false; showYear = true; return; }
            if (s == "compact") { dateSep = "none"; padDigits = true; joinWithSpace = false; showYear = true; return; }

            string[] parts = s.Split('_');
            if (parts.Length >= 1)
            {
                if (parts[0] == "dot") dateSep = "dot";
                else if (parts[0] == "none" || parts[0] == "compact") dateSep = "none";
                else dateSep = "dash";
            }
            if (parts.Length >= 2)
            {
                padDigits = (parts[1] != "short");
            }
            if (parts.Length >= 3)
            {
                joinWithSpace = (parts[2] == "space");
            }
            for (int i = 3; i < parts.Length; i++)
            {
                if (parts[i] == "noyear")
                {
                    showYear = false;
                    break;
                }
            }
            if (dateSep == "none")
                padDigits = true;
        }

        public static string ComposeStyle(string dateSep, bool padDigits, bool joinWithSpace)
        {
            return ComposeStyle(dateSep, padDigits, joinWithSpace, true);
        }

        public static string ComposeStyle(string dateSep, bool padDigits, bool joinWithSpace, bool showYear)
        {
            string sep = "dash";
            if (string.Equals(dateSep, "dot", StringComparison.OrdinalIgnoreCase)) sep = "dot";
            else if (string.Equals(dateSep, "none", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(dateSep, "compact", StringComparison.OrdinalIgnoreCase)) sep = "none";

            bool pad = (sep == "none") ? true : padDigits;

            if (showYear)
            {
                if (sep == "dash" && pad && !joinWithSpace) return "dash_pad";
                if (sep == "dot" && !pad && joinWithSpace) return "dot_short";
                if (sep == "dot" && pad && !joinWithSpace) return "dot_pad";
                if (sep == "none" && pad && !joinWithSpace) return "compact";
                return sep + "_" + (pad ? "pad" : "short") + "_" + (joinWithSpace ? "space" : "under");
            }

            return sep + "_" + (pad ? "pad" : "short") + "_" + (joinWithSpace ? "space" : "under") + "_noyear";
        }

        public static string NormalizeStyle(string style)
        {
            string sep;
            bool pad;
            bool space;
            bool showYear;
            ParseStyle(style, out sep, out pad, out space, out showYear);
            return ComposeStyle(sep, pad, space, showYear);
        }

        public static string FormatDateStr(DateTime shootDate, string style)
        {
            string dateSep;
            bool padDigits;
            bool joinWithSpace;
            bool showYear;
            ParseStyle(style, out dateSep, out padDigits, out joinWithSpace, out showYear);

            if (dateSep == "none")
            {
                return showYear
                    ? string.Format("{0:D4}{1:D2}{2:D2}", shootDate.Year, shootDate.Month, shootDate.Day)
                    : string.Format("{0:D2}{1:D2}", shootDate.Month, shootDate.Day);
            }

            string sepChar = (dateSep == "dot") ? "." : "-";
            if (showYear)
            {
                if (padDigits)
                    return string.Format("{0:D4}{3}{1:D2}{3}{2:D2}", shootDate.Year, shootDate.Month, shootDate.Day, sepChar);
                return string.Format("{0:D4}{3}{1}{3}{2}", shootDate.Year, shootDate.Month, shootDate.Day, sepChar);
            }

            if (padDigits)
                return string.Format("{0:D2}{2}{1:D2}", shootDate.Month, shootDate.Day, sepChar);
            return string.Format("{0}{2}{1}", shootDate.Month, shootDate.Day, sepChar);
        }

        public static string BuildMainFolderName(DateTime? shootDate, string location, string style)
        {
            DateTime dt = shootDate.HasValue ? shootDate.Value : DateTime.Today;
            string dateSep;
            bool padDigits;
            bool joinWithSpace;
            ParseStyle(style, out dateSep, out padDigits, out joinWithSpace);

            string dateStr = FormatDateStr(dt, style);
            string cleanLoc = SanitizeFolderName(location, "_");

            if (!string.IsNullOrEmpty(cleanLoc))
            {
                return dateStr + (joinWithSpace ? " " : "_") + cleanLoc;
            }
            return dateStr;
        }

        public static string BuildStylePreview(string style)
        {
            return BuildStylePreview(style, null);
        }

        public static string BuildStylePreview(string style, DateTime? sampleDate)
        {
            DateTime dt = sampleDate.HasValue ? sampleDate.Value : PreviewSampleDate;
            return BuildMainFolderName(dt, "项目名称", style);
        }

        public static string ResolveArchiveMainDir(
            string targetDir,
            bool isDirectMode,
            DateTime? shootDate,
            string location,
            string style)
        {
            string trimmed = NormalizeUserDirectoryInput(targetDir);
            if (string.IsNullOrEmpty(trimmed) || !IsValidAbsoluteDirectoryInput(trimmed))
                return "";

            string resolvedRoot;
            try
            {
                resolvedRoot = Path.GetFullPath(trimmed);
            }
            catch
            {
                return "";
            }

            if (isDirectMode)
            {
                string rootPart = "";
                try { rootPart = Path.GetPathRoot(resolvedRoot) ?? ""; } catch { }
                if (!string.IsNullOrEmpty(rootPart) && string.Equals(resolvedRoot, rootPart, StringComparison.OrdinalIgnoreCase))
                    return resolvedRoot;
                return resolvedRoot.TrimEnd('\\', '/');
            }

            string mainFolder = BuildMainFolderName(shootDate, location, style);
            try
            {
                return Path.Combine(resolvedRoot, mainFolder);
            }
            catch
            {
                return "";
            }
        }

        public static bool IsVolumeOrShareRoot(string dirPath)
        {
            if (string.IsNullOrWhiteSpace(dirPath)) return false;
            string trimmed = dirPath.Trim();
            if (trimmed.Length == 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':')
                return true;
            if (trimmed.Length == 3 && char.IsLetter(trimmed[0]) && trimmed[1] == ':' && (trimmed[2] == '\\' || trimmed[2] == '/'))
                return true;
            try
            {
                string full = Path.GetFullPath(trimmed);
                string root = Path.GetPathRoot(full) ?? "";
                if (string.IsNullOrEmpty(root)) return false;
                return string.Equals(
                    full.TrimEnd('\\', '/'),
                    root.TrimEnd('\\', '/'),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static string ResolveUniquePath(string basePath)
        {
            if (string.IsNullOrEmpty(basePath)) return "";
            if (!Directory.Exists(basePath) && !File.Exists(basePath))
                return basePath;

            int counter = 1;
            while (true)
            {
                string candidate = string.Format("{0}_{1:D2}", basePath, counter);
                if (!Directory.Exists(candidate) && !File.Exists(candidate))
                    return candidate;
                counter++;
            }
        }
    }
}
