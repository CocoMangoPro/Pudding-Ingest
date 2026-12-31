using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace PuddingIngest.Core
{
    public static class LutPresetIds
    {
        public const string Off = "off";
        public const string Auto = "auto";
        public const string NikonNLog = "preset:nlog";
        public const string RedLog3G10 = "preset:log3g10";
        public const string HlgBt2100 = "preset:hlg";
        public const string SonySLog3 = "preset:slog3";
        public const string CanonCLog3 = "preset:clog3";
        public const string FilePrefix = "file:";
    }

    public sealed class LutChoiceItem
    {
        public string Id { get; set; }
        public string DisplayName { get; set; }
        public string FilePath { get; set; }
        public bool IsCustomFile { get; set; }

        public LutChoiceItem()
        {
            Id = LutPresetIds.Off;
            DisplayName = "";
            FilePath = "";
        }

        public override string ToString()
        {
            return DisplayName ?? "";
        }
    }

    public sealed class Lut3DData
    {
        public const int GridSize = 33;
        public string Id { get; set; }
        public string Title { get; set; }
        public int Size { get; set; }
        public float[] RgbTable { get; set; }

        public Lut3DData()
        {
            Id = "";
            Title = "";
            Size = GridSize;
            RgbTable = new float[GridSize * GridSize * GridSize * 3];
        }

        public void Evaluate(double r, double g, double b, out double outR, out double outG, out double outB)
        {
            int n = Size > 1 ? Size : GridSize;
            double rc = Clamp01(r) * (n - 1);
            double gc = Clamp01(g) * (n - 1);
            double bc = Clamp01(b) * (n - 1);

            int r0 = (int)Math.Floor(rc);
            int g0 = (int)Math.Floor(gc);
            int b0 = (int)Math.Floor(bc);
            int r1 = r0 + 1 < n ? r0 + 1 : n - 1;
            int g1 = g0 + 1 < n ? g0 + 1 : n - 1;
            int b1 = b0 + 1 < n ? b0 + 1 : n - 1;

            double fr = rc - r0;
            double fg = gc - g0;
            double fb = bc - b0;

            outR = TrilinearChannel(n, r0, r1, g0, g1, b0, b1, fr, fg, fb, 0);
            outG = TrilinearChannel(n, r0, r1, g0, g1, b0, b1, fr, fg, fb, 1);
            outB = TrilinearChannel(n, r0, r1, g0, g1, b0, b1, fr, fg, fb, 2);
        }

        private double TrilinearChannel(
            int n, int r0, int r1, int g0, int g1, int b0, int b1,
            double fr, double fg, double fb, int ch)
        {
            float c000 = RgbTable[((b0 * n + g0) * n + r0) * 3 + ch];
            float c100 = RgbTable[((b0 * n + g0) * n + r1) * 3 + ch];
            float c010 = RgbTable[((b0 * n + g1) * n + r0) * 3 + ch];
            float c110 = RgbTable[((b0 * n + g1) * n + r1) * 3 + ch];
            float c001 = RgbTable[((b1 * n + g0) * n + r0) * 3 + ch];
            float c101 = RgbTable[((b1 * n + g0) * n + r1) * 3 + ch];
            float c011 = RgbTable[((b1 * n + g1) * n + r0) * 3 + ch];
            float c111 = RgbTable[((b1 * n + g1) * n + r1) * 3 + ch];

            double c00 = c000 + (c100 - c000) * fr;
            double c10 = c010 + (c110 - c010) * fr;
            double c01 = c001 + (c101 - c001) * fr;
            double c11 = c011 + (c111 - c011) * fr;
            double c0 = c00 + (c10 - c00) * fg;
            double c1 = c01 + (c11 - c01) * fg;
            return Clamp01(c0 + (c1 - c0) * fb);
        }

        internal static double Clamp01(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return 0.0;
            if (v < 0.0) return 0.0;
            if (v > 1.0) return 1.0;
            return v;
        }
    }

    public static class Lut3DService
    {
        private const long MaxCubeFileBytes = 32L * 1024L * 1024L;
        private static readonly object CacheLock = new object();
        private static readonly Dictionary<string, Lut3DData> PresetCache =
            new Dictionary<string, Lut3DData>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, CachedFileLut> FileCache =
            new Dictionary<string, CachedFileLut>(StringComparer.OrdinalIgnoreCase);

        private sealed class CachedFileLut
        {
            public DateTime LastWriteUtc;
            public long FileLength;
            public Lut3DData Data;
        }

        public static List<LutChoiceItem> BuildChoiceList(IList<string> customLutPaths)
        {
            List<LutChoiceItem> list = new List<LutChoiceItem>
            {
                new LutChoiceItem { Id = LutPresetIds.Off, DisplayName = "关闭（原始画面）" },
                new LutChoiceItem { Id = LutPresetIds.Auto, DisplayName = "自动识别（Log / HLG）" },
                new LutChoiceItem { Id = LutPresetIds.NikonNLog, DisplayName = "Nikon N-Log → Rec.709" },
                new LutChoiceItem { Id = LutPresetIds.RedLog3G10, DisplayName = "RED Log3G10 → Rec.709" },
                new LutChoiceItem { Id = LutPresetIds.HlgBt2100, DisplayName = "HLG (BT.2100) → Rec.709" },
                new LutChoiceItem { Id = LutPresetIds.SonySLog3, DisplayName = "Sony S-Log3 → Rec.709" },
                new LutChoiceItem { Id = LutPresetIds.CanonCLog3, DisplayName = "Canon Log 3 → Rec.709" }
            };

            if (customLutPaths != null)
            {
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < customLutPaths.Count; i++)
                {
                    string p = (customLutPaths[i] ?? "").Trim();
                    if (string.IsNullOrEmpty(p) || !seen.Add(p)) continue;
                    string name = "";
                    try { name = Path.GetFileNameWithoutExtension(p) ?? ""; } catch { }
                    if (string.IsNullOrEmpty(name)) name = p;
                    list.Add(new LutChoiceItem
                    {
                        Id = LutPresetIds.FilePrefix + p,
                        DisplayName = name + " (.cube)",
                        FilePath = p,
                        IsCustomFile = true
                    });
                }
            }

            return list;
        }

        public static string GetPresetShortLabel(string lutId)
        {
            if (string.IsNullOrEmpty(lutId) || string.Equals(lutId, LutPresetIds.Off, StringComparison.OrdinalIgnoreCase))
                return "关闭";
            if (string.Equals(lutId, LutPresetIds.Auto, StringComparison.OrdinalIgnoreCase))
                return "自动";
            if (string.Equals(lutId, LutPresetIds.NikonNLog, StringComparison.OrdinalIgnoreCase))
                return "N-Log";
            if (string.Equals(lutId, LutPresetIds.RedLog3G10, StringComparison.OrdinalIgnoreCase))
                return "Log3G10";
            if (string.Equals(lutId, LutPresetIds.HlgBt2100, StringComparison.OrdinalIgnoreCase))
                return "HLG";
            if (string.Equals(lutId, LutPresetIds.SonySLog3, StringComparison.OrdinalIgnoreCase))
                return "S-Log3";
            if (string.Equals(lutId, LutPresetIds.CanonCLog3, StringComparison.OrdinalIgnoreCase))
                return "C-Log3";
            if (lutId.StartsWith(LutPresetIds.FilePrefix, StringComparison.OrdinalIgnoreCase))
            {
                string path = lutId.Substring(LutPresetIds.FilePrefix.Length);
                string fn = "";
                try { fn = Path.GetFileNameWithoutExtension(path) ?? ""; } catch { }
                return string.IsNullOrEmpty(fn) ? "自定义 LUT" : fn;
            }
            return "LUT";
        }

        public static string ResolveAutoPresetId(MediaItem item)
        {
            if (item == null || !item.IsVideoCategory)
                return LutPresetIds.Off;
            return ResolveAutoPresetIdFromProfile(item.ColorProfileLabel);
        }

        public static string ResolveAutoPresetIdFromProfile(string colorProfileLabel)
        {
            if (string.IsNullOrWhiteSpace(colorProfileLabel))
                return LutPresetIds.Off;
            string up = colorProfileLabel.Trim().ToUpperInvariant();
            if (up.Contains("N-LOG") || up.Contains("NLOG"))
                return LutPresetIds.NikonNLog;
            if (up.Contains("LOG3G10") || up.Contains("RWGLOG"))
                return LutPresetIds.RedLog3G10;
            if (up.Contains("HLG"))
                return LutPresetIds.HlgBt2100;
            if (up.Contains("S-LOG3") || up.Contains("SLOG3"))
                return LutPresetIds.SonySLog3;
            if (up.Contains("C-LOG") || up.Contains("CLOG") || up.Contains("CANON LOG"))
                return LutPresetIds.CanonCLog3;
            return LutPresetIds.Off;
        }

        public static string ResolveEffectiveLutId(string selectedId, MediaItem item)
        {
            if (string.IsNullOrEmpty(selectedId) || string.Equals(selectedId, LutPresetIds.Off, StringComparison.OrdinalIgnoreCase))
                return LutPresetIds.Off;
            if (string.Equals(selectedId, LutPresetIds.Auto, StringComparison.OrdinalIgnoreCase))
                return ResolveAutoPresetId(item);
            return selectedId;
        }

        public static Lut3DData GetLut(string effectiveLutId, out string error)
        {
            error = "";
            if (string.IsNullOrEmpty(effectiveLutId) || string.Equals(effectiveLutId, LutPresetIds.Off, StringComparison.OrdinalIgnoreCase))
                return null;

            if (effectiveLutId.StartsWith(LutPresetIds.FilePrefix, StringComparison.OrdinalIgnoreCase))
            {
                string filePath = effectiveLutId.Substring(LutPresetIds.FilePrefix.Length).Trim();
                return LoadCubeFile(filePath, out error);
            }

            lock (CacheLock)
            {
                Lut3DData cached;
                if (PresetCache.TryGetValue(effectiveLutId, out cached))
                    return cached;
            }

            Lut3DData built = BuildPresetLut(effectiveLutId);
            if (built == null)
            {
                error = "未识别的内置 LUT 预设";
                return null;
            }

            lock (CacheLock)
            {
                PresetCache[effectiveLutId] = built;
            }
            return built;
        }

        public static Lut3DData BuildIdentityLut()
        {
            return GenerateAnalyticalLut("preset:identity", "Identity", delegate(double r, double g, double b, out double oR, out double oG, out double oB)
            {
                oR = r; oG = g; oB = b;
            });
        }

        private delegate void ColorTransformFunc(double r, double g, double b, out double oR, out double oG, out double oB);

        private static Lut3DData BuildPresetLut(string presetId)
        {
            if (string.Equals(presetId, LutPresetIds.NikonNLog, StringComparison.OrdinalIgnoreCase))
                return GenerateAnalyticalLut(LutPresetIds.NikonNLog, "Nikon N-Log → Rec.709", TransformNikonNLogToRec709);
            if (string.Equals(presetId, LutPresetIds.RedLog3G10, StringComparison.OrdinalIgnoreCase))
                return GenerateAnalyticalLut(LutPresetIds.RedLog3G10, "RED Log3G10 → Rec.709", TransformRedLog3G10ToRec709);
            if (string.Equals(presetId, LutPresetIds.HlgBt2100, StringComparison.OrdinalIgnoreCase))
                return GenerateAnalyticalLut(LutPresetIds.HlgBt2100, "HLG (BT.2100) → Rec.709", TransformHlgToRec709);
            if (string.Equals(presetId, LutPresetIds.SonySLog3, StringComparison.OrdinalIgnoreCase))
                return GenerateAnalyticalLut(LutPresetIds.SonySLog3, "Sony S-Log3 → Rec.709", TransformSonySLog3ToRec709);
            if (string.Equals(presetId, LutPresetIds.CanonCLog3, StringComparison.OrdinalIgnoreCase))
                return GenerateAnalyticalLut(LutPresetIds.CanonCLog3, "Canon Log 3 → Rec.709", TransformCanonCLog3ToRec709);
            return null;
        }

        private static Lut3DData GenerateAnalyticalLut(string id, string title, ColorTransformFunc fn)
        {
            const int n = Lut3DData.GridSize;
            Lut3DData lut = new Lut3DData
            {
                Id = id,
                Title = title,
                Size = n,
                RgbTable = new float[n * n * n * 3]
            };

            double inv = 1.0 / (n - 1);
            int idx = 0;
            for (int b = 0; b < n; b++)
            {
                double bv = b * inv;
                for (int g = 0; g < n; g++)
                {
                    double gv = g * inv;
                    for (int r = 0; r < n; r++)
                    {
                        double rv = r * inv;
                        double oR, oG, oB;
                        fn(rv, gv, bv, out oR, out oG, out oB);
                        lut.RgbTable[idx++] = (float)Lut3DData.Clamp01(oR);
                        lut.RgbTable[idx++] = (float)Lut3DData.Clamp01(oG);
                        lut.RgbTable[idx++] = (float)Lut3DData.Clamp01(oB);
                    }
                }
            }
            return lut;
        }

        // Official Nikon N-Log Specification (BT.2020 gamut) -> Filmic Neutral Rec.709
        public static void TransformNikonNLogToRec709(double r, double g, double b, out double oR, out double oG, out double oB)
        {
            double lr = NLogToLinear(r);
            double lg = NLogToLinear(g);
            double lb = NLogToLinear(b);
            // BT.2020 -> BT.709 (D65 exact)
            double r709 = 1.660491 * lr - 0.587641 * lg - 0.072850 * lb;
            double g709 = -0.124550 * lr + 1.132900 * lg - 0.008349 * lb;
            double b709 = -0.018151 * lr - 0.100579 * lg + 1.118730 * lb;
            ApplyNeutralFilmicRec709(r709, g709, b709, out oR, out oG, out oB);
        }

        private static double NLogToLinear(double y)
        {
            const double cut = 452.0 / 1023.0;
            if (y < cut)
            {
                double t = y * (1023.0 / 650.0);
                double lin = t * t * t - 0.0075;
                return lin > 0.0 ? lin : 0.0;
            }
            return Math.Exp((y * 1023.0 - 619.0) / 150.0);
        }

        // Official RED Log3G10 (REDWideGamutRGB) -> Filmic Neutral Rec.709
        public static void TransformRedLog3G10ToRec709(double r, double g, double b, out double oR, out double oG, out double oB)
        {
            double lr = Log3G10ToLinear(r);
            double lg = Log3G10ToLinear(g);
            double lb = Log3G10ToLinear(b);
            // REDWideGamutRGB -> BT.709 (D65 exact)
            double r709 = 1.622719 * lr - 0.440892 * lg - 0.181827 * lb;
            double g709 = -0.056893 * lr + 1.158367 * lg - 0.101474 * lb;
            double b709 = 0.002979 * lr - 0.068104 * lg + 1.065125 * lb;
            ApplyNeutralFilmicRec709(r709, g709, b709, out oR, out oG, out oB);
        }

        private static double Log3G10ToLinear(double y)
        {
            const double a = 0.224282;
            const double b = 155.975327;
            const double c = 0.01;
            const double g = 15.1927;
            double lin = y < 0.0 ? (y / g - c) : ((Math.Pow(10.0, y / a) - 1.0) / b - c);
            return lin > 0.0 ? lin : 0.0;
        }

        // Official ITU-R BT.2100 HLG (BT.2020 gamut) -> Rec.709
        public static void TransformHlgToRec709(double r, double g, double b, out double oR, out double oG, out double oB)
        {
            double sr = HlgInverseOetf(r);
            double sg = HlgInverseOetf(g);
            double sb = HlgInverseOetf(b);
            // BT.2100 HLG OOTF (system gamma 1.2)
            double ys = 0.2627 * sr + 0.6780 * sg + 0.0593 * sb;
            double ootfGain = ys > 1e-6 ? Math.Pow(ys, 0.2) : 0.0;
            double lr = sr * ootfGain;
            double lg = sg * ootfGain;
            double lb = sb * ootfGain;

            // BT.2020 -> BT.709
            double r709 = 1.660491 * lr - 0.587641 * lg - 0.072850 * lb;
            double g709 = -0.124550 * lr + 1.132900 * lg - 0.008349 * lb;
            double b709 = -0.018151 * lr - 0.100579 * lg + 1.118730 * lb;
            SoftGamutClampRec709(ref r709, ref g709, ref b709);

            // Gentle SDR shoulder above 0.8 linear (HLG reference white = 0.75 signal -> ~0.31 linear)
            double y709 = 0.2126 * r709 + 0.7152 * g709 + 0.0722 * b709;
            if (y709 > 1e-6)
            {
                double scaledY = y709 * 1.35;
                double mappedY = scaledY / (1.0 + scaledY * 0.35);
                double ratio = mappedY / y709;
                r709 *= ratio;
                g709 *= ratio;
                b709 *= ratio;
            }
            oR = LinearToSrgb(Lut3DData.Clamp01(r709));
            oG = LinearToSrgb(Lut3DData.Clamp01(g709));
            oB = LinearToSrgb(Lut3DData.Clamp01(b709));
        }

        private static double HlgInverseOetf(double e)
        {
            const double a = 0.17883277;
            const double b = 0.28466892;
            const double c = 0.55991073;
            double v = Lut3DData.Clamp01(e);
            if (v <= 0.5) return (v * v) / 3.0;
            return (Math.Exp((v - c) / a) + b) / 12.0;
        }

        // Official Sony S-Log3 (S-Gamut3.Cine) -> Filmic Neutral Rec.709
        public static void TransformSonySLog3ToRec709(double r, double g, double b, out double oR, out double oG, out double oB)
        {
            double lr = SLog3ToLinear(r);
            double lg = SLog3ToLinear(g);
            double lb = SLog3ToLinear(b);
            double r709 = 1.846779 * lr - 0.525986 * lg - 0.320793 * lb;
            double g709 = -0.144156 * lr + 1.247756 * lg - 0.103600 * lb;
            double b709 = 0.021989 * lr - 0.156157 * lg + 1.134168 * lb;
            ApplyNeutralFilmicRec709(r709, g709, b709, out oR, out oG, out oB);
        }

        private static double SLog3ToLinear(double y)
        {
            double cv = y * 1023.0;
            double lin;
            if (cv >= 171.2102946929)
                lin = Math.Pow(10.0, (cv - 420.0) / 261.5) * (0.18 + 0.01) - 0.01;
            else
                lin = (cv - 95.0) * 0.01125 / (171.2102946929 - 95.0);
            return lin > 0.0 ? lin : 0.0;
        }

        // Official Canon Log 3 (Cinema Gamut) -> Filmic Neutral Rec.709
        public static void TransformCanonCLog3ToRec709(double r, double g, double b, out double oR, out double oG, out double oB)
        {
            double lr = CLog3ToLinear(r);
            double lg = CLog3ToLinear(g);
            double lb = CLog3ToLinear(b);
            double r709 = 1.489814 * lr - 0.260895 * lg - 0.228919 * lb;
            double g709 = -0.036136 * lr + 1.112133 * lg - 0.075997 * lb;
            double b709 = 0.008568 * lr - 0.060461 * lg + 1.051893 * lb;
            ApplyNeutralFilmicRec709(r709, g709, b709, out oR, out oG, out oB);
        }

        private static double CLog3ToLinear(double y)
        {
            double lin;
            if (y >= 0.15277891)
                lin = (Math.Pow(10.0, (y - 0.12783901) / 0.36726845) - 1.0) / 14.98325;
            else if (y <= 0.09746547)
                lin = -(Math.Pow(10.0, (0.12267599 - y) / 0.36726845) - 1.0) / 14.98325;
            else
                lin = (y - 0.12512219) / 1.9754798;
            return lin > 0.0 ? lin : 0.0;
        }

        private static void SoftGamutClampRec709(ref double r, ref double g, ref double b)
        {
            double y = 0.2126 * r + 0.7152 * g + 0.0722 * b;
            if (y <= 0.0)
            {
                r = 0.0; g = 0.0; b = 0.0;
                return;
            }
            double minC = Math.Min(r, Math.Min(g, b));
            if (minC < 0.0)
            {
                double t = y / (y - minC);
                r = y + (r - y) * t;
                g = y + (g - y) * t;
                b = y + (b - y) * t;
            }
        }

        // Neutral filmic scene-to-display Rec.709 transform anchored at 18% middle gray -> ~0.18 display linear (~46% sRGB)
        private static void ApplyNeutralFilmicRec709(double r, double g, double b, out double oR, out double oG, out double oB)
        {
            SoftGamutClampRec709(ref r, ref g, ref b);

            double tmR = FilmicShoulderCurve(r);
            double tmG = FilmicShoulderCurve(g);
            double tmB = FilmicShoulderCurve(b);

            // Gentle highlight desaturation toward neutral white so clipped skies/speculars never shift hue
            double yIn = 0.2126 * r + 0.7152 * g + 0.0722 * b;
            double yMapped = FilmicShoulderCurve(yIn);
            double desat = SmoothStep(0.62, 1.0, yMapped) * 0.42;

            double finR = Lut3DData.Clamp01(tmR + (yMapped - tmR) * desat);
            double finG = Lut3DData.Clamp01(tmG + (yMapped - tmG) * desat);
            double finB = Lut3DData.Clamp01(tmB + (yMapped - tmB) * desat);

            oR = LinearToSrgb(finR);
            oG = LinearToSrgb(finG);
            oB = LinearToSrgb(finB);
        }

        private static double FilmicShoulderCurve(double x)
        {
            if (x <= 0.0) return 0.0;
            // Anchored so x=0.18 -> 0.18, x=1.0 -> 0.623, x=4.0 -> 0.935, x>=8.0 -> 1.0
            double u = Math.Pow(x, 1.12);
            double v = (1.08 * u) / (u + 0.73275);
            return Lut3DData.Clamp01(v);
        }

        private static double SmoothStep(double edge0, double edge1, double x)
        {
            double t = Lut3DData.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3.0 - 2.0 * t);
        }

        private static double LinearToSrgb(double lin)
        {
            double v = Lut3DData.Clamp01(lin);
            if (v <= 0.0031308) return 12.92 * v;
            return 1.055 * Math.Pow(v, 1.0 / 2.4) - 0.055;
        }

        public static Lut3DData LoadCubeFile(string filePath, out string error)
        {
            error = "";
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                error = "LUT 文件不存在或已移动";
                return null;
            }

            try
            {
                FileInfo fi = new FileInfo(filePath);
                if (fi.Length <= 0 || fi.Length > MaxCubeFileBytes)
                {
                    error = "LUT 文件大小异常（仅支持 32 MB 以内的 .cube 文件）";
                    return null;
                }

                lock (CacheLock)
                {
                    CachedFileLut cached;
                    if (FileCache.TryGetValue(filePath, out cached) &&
                        cached.LastWriteUtc == fi.LastWriteTimeUtc &&
                        cached.FileLength == fi.Length &&
                        cached.Data != null)
                    {
                        return cached.Data;
                    }
                }

                string text = File.ReadAllText(filePath, Encoding.UTF8);
                Lut3DData parsed = ParseCubeText(text, LutPresetIds.FilePrefix + filePath, Path.GetFileNameWithoutExtension(filePath), out error);
                if (parsed == null)
                    return null;

                lock (CacheLock)
                {
                    FileCache[filePath] = new CachedFileLut
                    {
                        LastWriteUtc = fi.LastWriteTimeUtc,
                        FileLength = fi.Length,
                        Data = parsed
                    };
                }
                return parsed;
            }
            catch (Exception ex)
            {
                error = "读取 LUT 失败：" + ex.Message;
                return null;
            }
        }

        public static Lut3DData ParseCubeText(string cubeText, string id, string fallbackTitle, out string error)
        {
            error = "";
            if (string.IsNullOrWhiteSpace(cubeText))
            {
                error = "LUT 文件内容为空";
                return null;
            }

            string title = fallbackTitle ?? "Custom LUT";
            int size3D = 0;
            int size1D = 0;
            double domMinR = 0.0, domMinG = 0.0, domMinB = 0.0;
            double domMaxR = 1.0, domMaxG = 1.0, domMaxB = 1.0;
            List<float> values = new List<float>(33 * 33 * 33 * 3);

            using (StringReader sr = new StringReader(cubeText))
            {
                string rawLine;
                while ((rawLine = sr.ReadLine()) != null)
                {
                    int hashIdx = rawLine.IndexOf('#');
                    string line = (hashIdx >= 0 ? rawLine.Substring(0, hashIdx) : rawLine).Trim();
                    if (line.Length == 0) continue;

                    if (line.StartsWith("TITLE", StringComparison.OrdinalIgnoreCase))
                    {
                        string t = line.Substring(5).Trim().Trim('"', '\'').Trim();
                        if (!string.IsNullOrEmpty(t)) title = t;
                        continue;
                    }
                    if (line.StartsWith("LUT_3D_SIZE", StringComparison.OrdinalIgnoreCase))
                    {
                        string[] parts = SplitWhitespace(line);
                        int sz;
                        if (parts.Length >= 2 && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out sz) && sz >= 2 && sz <= 129)
                            size3D = sz;
                        continue;
                    }
                    if (line.StartsWith("LUT_1D_SIZE", StringComparison.OrdinalIgnoreCase))
                    {
                        string[] parts = SplitWhitespace(line);
                        int sz;
                        if (parts.Length >= 2 && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out sz) && sz >= 2 && sz <= 65536)
                            size1D = sz;
                        continue;
                    }
                    if (line.StartsWith("DOMAIN_MIN", StringComparison.OrdinalIgnoreCase))
                    {
                        string[] parts = SplitWhitespace(line);
                        double a, b, c;
                        if (parts.Length >= 4 && TryParseDouble(parts[1], out a) && TryParseDouble(parts[2], out b) && TryParseDouble(parts[3], out c))
                        {
                            domMinR = a; domMinG = b; domMinB = c;
                        }
                        continue;
                    }
                    if (line.StartsWith("DOMAIN_MAX", StringComparison.OrdinalIgnoreCase))
                    {
                        string[] parts = SplitWhitespace(line);
                        double a, b, c;
                        if (parts.Length >= 4 && TryParseDouble(parts[1], out a) && TryParseDouble(parts[2], out b) && TryParseDouble(parts[3], out c))
                        {
                            domMaxR = a; domMaxG = b; domMaxB = c;
                        }
                        continue;
                    }
                    if (line.StartsWith("LUT_1D_INPUT_RANGE", StringComparison.OrdinalIgnoreCase) ||
                        line.StartsWith("LUT_3D_INPUT_RANGE", StringComparison.OrdinalIgnoreCase))
                    {
                        string[] parts = SplitWhitespace(line);
                        double lo, hi;
                        if (parts.Length >= 3 && TryParseDouble(parts[1], out lo) && TryParseDouble(parts[2], out hi) && hi > lo)
                        {
                            domMinR = domMinG = domMinB = lo;
                            domMaxR = domMaxG = domMaxB = hi;
                        }
                        continue;
                    }

                    // Parse RGB triple
                    char first = line[0];
                    if ((first >= '0' && first <= '9') || first == '-' || first == '+' || first == '.')
                    {
                        string[] parts = SplitWhitespace(line);
                        double rv, gv, bv;
                        if (parts.Length >= 3 && TryParseDouble(parts[0], out rv) && TryParseDouble(parts[1], out gv) && TryParseDouble(parts[2], out bv))
                        {
                            values.Add((float)rv);
                            values.Add((float)gv);
                            values.Add((float)bv);
                        }
                    }
                }
            }

            if (size3D >= 2)
            {
                int expected = size3D * size3D * size3D * 3;
                if (values.Count < expected)
                {
                    error = string.Format("3D .cube 数据点不足（需要 {0} 行，实际 {1} 行）", size3D * size3D * size3D, values.Count / 3);
                    return null;
                }
                return Resample3DToGrid33(id, title, size3D, values, domMinR, domMinG, domMinB, domMaxR, domMaxG, domMaxB);
            }

            if (size1D >= 2)
            {
                int expected = size1D * 3;
                if (values.Count < expected)
                {
                    error = string.Format("1D .cube 数据点不足（需要 {0} 行，实际 {1} 行）", size1D, values.Count / 3);
                    return null;
                }
                return Bake1DToGrid33(id, title, size1D, values, domMinR, domMinG, domMinB, domMaxR, domMaxG, domMaxB);
            }

            error = "未找到有效的 LUT_3D_SIZE 或 LUT_1D_SIZE 声明";
            return null;
        }

        private static Lut3DData Resample3DToGrid33(
            string id, string title, int srcN, List<float> srcTable,
            double minR, double minG, double minB,
            double maxR, double maxG, double maxB)
        {
            double spanR = Math.Abs(maxR - minR) > 1e-6 ? (maxR - minR) : 1.0;
            double spanG = Math.Abs(maxG - minG) > 1e-6 ? (maxG - minG) : 1.0;
            double spanB = Math.Abs(maxB - minB) > 1e-6 ? (maxB - minB) : 1.0;

            bool exact33 = (srcN == Lut3DData.GridSize)
                && Math.Abs(minR) < 1e-6 && Math.Abs(minG) < 1e-6 && Math.Abs(minB) < 1e-6
                && Math.Abs(maxR - 1.0) < 1e-6 && Math.Abs(maxG - 1.0) < 1e-6 && Math.Abs(maxB - 1.0) < 1e-6;

            const int dstN = Lut3DData.GridSize;
            float[] dst = new float[dstN * dstN * dstN * 3];
            if (exact33)
            {
                for (int i = 0; i < dst.Length; i++)
                    dst[i] = (float)Lut3DData.Clamp01(srcTable[i]);
                return new Lut3DData { Id = id, Title = title, Size = dstN, RgbTable = dst };
            }

            Lut3DData srcLut = new Lut3DData
            {
                Id = id,
                Title = title,
                Size = srcN,
                RgbTable = srcTable.GetRange(0, srcN * srcN * srcN * 3).ToArray()
            };

            double inv = 1.0 / (dstN - 1);
            int idx = 0;
            for (int b = 0; b < dstN; b++)
            {
                double sb = Lut3DData.Clamp01((b * inv - minB) / spanB);
                for (int g = 0; g < dstN; g++)
                {
                    double sg = Lut3DData.Clamp01((g * inv - minG) / spanG);
                    for (int r = 0; r < dstN; r++)
                    {
                        double sr = Lut3DData.Clamp01((r * inv - minR) / spanR);
                        double oR, oG, oB;
                        srcLut.Evaluate(sr, sg, sb, out oR, out oG, out oB);
                        dst[idx++] = (float)oR;
                        dst[idx++] = (float)oG;
                        dst[idx++] = (float)oB;
                    }
                }
            }
            return new Lut3DData { Id = id, Title = title, Size = dstN, RgbTable = dst };
        }

        private static Lut3DData Bake1DToGrid33(
            string id, string title, int srcN, List<float> srcTable,
            double minR, double minG, double minB,
            double maxR, double maxG, double maxB)
        {
            double spanR = Math.Abs(maxR - minR) > 1e-6 ? (maxR - minR) : 1.0;
            double spanG = Math.Abs(maxG - minG) > 1e-6 ? (maxG - minG) : 1.0;
            double spanB = Math.Abs(maxB - minB) > 1e-6 ? (maxB - minB) : 1.0;

            const int dstN = Lut3DData.GridSize;
            float[] dst = new float[dstN * dstN * dstN * 3];
            double inv = 1.0 / (dstN - 1);

            float[] mapR = new float[dstN];
            float[] mapG = new float[dstN];
            float[] mapB = new float[dstN];
            for (int i = 0; i < dstN; i++)
            {
                double v = i * inv;
                mapR[i] = (float)Sample1DChannel(srcTable, srcN, Lut3DData.Clamp01((v - minR) / spanR), 0);
                mapG[i] = (float)Sample1DChannel(srcTable, srcN, Lut3DData.Clamp01((v - minG) / spanG), 1);
                mapB[i] = (float)Sample1DChannel(srcTable, srcN, Lut3DData.Clamp01((v - minB) / spanB), 2);
            }

            int idx = 0;
            for (int b = 0; b < dstN; b++)
            {
                for (int g = 0; g < dstN; g++)
                {
                    for (int r = 0; r < dstN; r++)
                    {
                        dst[idx++] = mapR[r];
                        dst[idx++] = mapG[g];
                        dst[idx++] = mapB[b];
                    }
                }
            }
            return new Lut3DData { Id = id, Title = title, Size = dstN, RgbTable = dst };
        }

        private static double Sample1DChannel(List<float> srcTable, int srcN, double norm, int ch)
        {
            double pos = Lut3DData.Clamp01(norm) * (srcN - 1);
            int i0 = (int)Math.Floor(pos);
            int i1 = i0 + 1 < srcN ? i0 + 1 : srcN - 1;
            double f = pos - i0;
            double v0 = srcTable[i0 * 3 + ch];
            double v1 = srcTable[i1 * 3 + ch];
            return Lut3DData.Clamp01(v0 + (v1 - v0) * f);
        }

        private static string[] SplitWhitespace(string line)
        {
            return line.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        }

        private static bool TryParseDouble(string s, out double val)
        {
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out val)
                && !double.IsNaN(val) && !double.IsInfinity(val);
        }
    }
}
