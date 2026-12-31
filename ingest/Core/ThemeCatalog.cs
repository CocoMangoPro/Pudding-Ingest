using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace PuddingIngest.Core
{
    public class AccentPaletteInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string SwatchHex { get; set; }
        public string DarkAccentHex { get; set; }
        public string DarkHoverHex { get; set; }
        public string DarkPressedHex { get; set; }
        public string DarkTextHex { get; set; }
        public string DarkInfoBgHex { get; set; }
        public string DarkInfoFgHex { get; set; }
        public string LightAccentHex { get; set; }
        public string LightHoverHex { get; set; }
        public string LightPressedHex { get; set; }
        public string LightTextHex { get; set; }
        public string LightInfoBgHex { get; set; }
        public string LightInfoFgHex { get; set; }
    }

    public class BackgroundPaletteInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string DarkSwatchHex { get; set; }
        public string DarkTooltip { get; set; }
        public string DarkWindowBgHex { get; set; }
        public string DarkSurfaceLayerHex { get; set; }
        public string DarkCardBgHex { get; set; }
        public string DarkCardHoverHex { get; set; }
        public string DarkPopupBgHex { get; set; }
        public string DarkInputBgHex { get; set; }
        public string LightSwatchHex { get; set; }
        public string LightTooltip { get; set; }
        public string LightWindowBgHex { get; set; }
        public string LightSurfaceLayerHex { get; set; }
        public string LightCardBgHex { get; set; }
        public string LightCardHoverHex { get; set; }
        public string LightPopupBgHex { get; set; }
        public string LightInputBgHex { get; set; }
    }

    public class ResolvedSurfacePalette
    {
        public bool EffectiveDark { get; set; }
        public bool UsesMica { get; set; }
        public bool UsesMicaAlt { get; set; }
        public bool UsesAcrylic { get; set; }
        public bool IsLiquidGlass { get; set; }
        public bool IsFrostedPudding { get; set; }
        public WindowBackdropKind BackdropKind { get; set; }
        public string BackgroundId { get; set; }
        public string DisplayLabel { get; set; }
        public string WindowBgHex { get; set; }
        public string SurfaceLayerHex { get; set; }
        public string CardBgHex { get; set; }
        public string CardHoverHex { get; set; }
        public string PopupBgHex { get; set; }
        public string InputBgHex { get; set; }
    }

    public static class ThemeCatalog
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        public static readonly double[] FontScaleSteps = new double[] { 0.90, 1.00, 1.12, 1.25 };

        public static double StepFontScaleValue(double currentScale, int delta)
        {
            double cur = IngestSettings.NormalizeFontScale(currentScale);
            int idx = 1;
            for (int i = 0; i < FontScaleSteps.Length; i++)
            {
                if (Math.Abs(FontScaleSteps[i] - cur) < 0.02)
                {
                    idx = i;
                    break;
                }
            }
            int next = Math.Max(0, Math.Min(FontScaleSteps.Length - 1, idx + delta));
            return FontScaleSteps[next];
        }

        // WCAG AA-verified semantic foreground/action constants shared across themes & regression tests
        public const string DarkTextSecondaryHex = "#FFBAC0C9";
        public const string LightTextSecondaryHex = "#FF3D4149";
        public const string DarkTextMutedHex = "#FFAEB4BE";
        public const string LightTextMutedHex = "#FF525862";
        public const string DangerButtonBgHex = "#FFC62E41";
        public const string DangerButtonHoverHex = "#FFD43A4D";
        public const string DangerButtonPressedHex = "#FFA82334";
        public const string SuccessButtonBgHex = "#FF15803D";
        public const string SuccessButtonHoverHex = "#FF166534";
        public const string SuccessButtonPressedHex = "#FF14532D";
        public const string DarkStarBadgeFgHex = "#FFFBBF24";
        public const string LightStarBadgeFgHex = "#FFB45309";

        public static readonly List<BackgroundPaletteInfo> Backgrounds = new List<BackgroundPaletteInfo>
        {
            new BackgroundPaletteInfo
            {
                Id = "mica", Name = "Mica 通透",
                DarkSwatchHex = "#FF2B2D32", DarkTooltip = "深色 Mica 通透（随桌面微透）",
                DarkWindowBgHex = "#DF1B1C1E", DarkSurfaceLayerHex = "#99242528", DarkCardBgHex = "#CC2B2D30",
                DarkCardHoverHex = "#E034373B", DarkPopupBgHex = "#FF292B2E", DarkInputBgHex = "#B01F2023",
                LightSwatchHex = "#FFE8ECF0", LightTooltip = "浅色 Mica 通透（随桌面微透）",
                LightWindowBgHex = "#EBF3F4F6", LightSurfaceLayerHex = "#D8F8F9FA", LightCardBgHex = "#F7FFFFFF",
                LightCardHoverHex = "#FFF0F3F7", LightPopupBgHex = "#FFFFFFFF", LightInputBgHex = "#FFF5F6F8"
            },
            new BackgroundPaletteInfo
            {
                Id = "pure", Name = "纯黑 / 纯白",
                DarkSwatchHex = "#FF09090B", DarkTooltip = "影院纯黑（OLED 实色背景）",
                DarkWindowBgHex = "#FF09090B", DarkSurfaceLayerHex = "#FF111114", DarkCardBgHex = "#FF16171B",
                DarkCardHoverHex = "#FF202228", DarkPopupBgHex = "#FF1B1C21", DarkInputBgHex = "#FF0D0E11",
                LightSwatchHex = "#FFFFFFFF", LightTooltip = "极简纯白（净白实色背景）",
                LightWindowBgHex = "#FFFFFFFF", LightSurfaceLayerHex = "#FFF6F7F9", LightCardBgHex = "#FFF2F4F7",
                LightCardHoverHex = "#FFE8EBF0", LightPopupBgHex = "#FFFFFFFF", LightInputBgHex = "#FFF8F9FB"
            },
            new BackgroundPaletteInfo
            {
                Id = "neutral", Name = "中性调色灰",
                DarkSwatchHex = "#FF23252A", DarkTooltip = "中性调色灰（专业暗房灰）",
                DarkWindowBgHex = "#FF1E2024", DarkSurfaceLayerHex = "#FF25272C", DarkCardBgHex = "#FF2C2E34",
                DarkCardHoverHex = "#FF353840", DarkPopupBgHex = "#FF2A2C32", DarkInputBgHex = "#FF18191D",
                LightSwatchHex = "#FFDCDFE5", LightTooltip = "中性柔灰（柔和浅灰）",
                LightWindowBgHex = "#FFE2E5EA", LightSurfaceLayerHex = "#FFEBEDF1", LightCardBgHex = "#FFF8F9FB",
                LightCardHoverHex = "#FFEEF0F4", LightPopupBgHex = "#FFFCFDFF", LightInputBgHex = "#FFEEF0F3"
            },
            new BackgroundPaletteInfo
            {
                Id = "slate", Name = "石板深蓝 / 浅蓝",
                DarkSwatchHex = "#FF142033", DarkTooltip = "深海石板蓝（沉稳冷调）",
                DarkWindowBgHex = "#FF111824", DarkSurfaceLayerHex = "#FF162030", DarkCardBgHex = "#FF1C283C",
                DarkCardHoverHex = "#FF25344C", DarkPopupBgHex = "#FF1A2536", DarkInputBgHex = "#FF0E141F",
                LightSwatchHex = "#FFD9E6F6", LightTooltip = "晨雾浅蓝（清爽冷调）",
                LightWindowBgHex = "#FFE3ECF7", LightSurfaceLayerHex = "#FFEDF3FB", LightCardBgHex = "#FFF9FCFF",
                LightCardHoverHex = "#FFECF4FD", LightPopupBgHex = "#FFFAFCFF", LightInputBgHex = "#FFF0F5FC"
            },
            new BackgroundPaletteInfo
            {
                Id = "warm", Name = "暖调暗咖 / 米白",
                DarkSwatchHex = "#FF26201B", DarkTooltip = "暖调暗咖（低蓝光暗房）",
                DarkWindowBgHex = "#FF1D1916", DarkSurfaceLayerHex = "#FF241F1B", DarkCardBgHex = "#FF2D2722",
                DarkCardHoverHex = "#FF38312B", DarkPopupBgHex = "#FF2A2420", DarkInputBgHex = "#FF171411",
                LightSwatchHex = "#FFF0E7D8", LightTooltip = "护眼米白（暖纸张质感）",
                LightWindowBgHex = "#FFF1EAE0", LightSurfaceLayerHex = "#FFF6F1E9", LightCardBgHex = "#FFFDFBF7",
                LightCardHoverHex = "#FFF4EDE2", LightPopupBgHex = "#FFFEFCF8", LightInputBgHex = "#FFF7F3EC"
            },
            new BackgroundPaletteInfo
            {
                Id = "glass", Name = "液态玻璃",
                DarkSwatchHex = "#FF2D4560", DarkTooltip = "液态玻璃 · 暗夜（Win11 Mica Alt 壁纸柔透 + 晶体高光描边）",
                DarkWindowBgHex = "#C00F1828", DarkSurfaceLayerHex = "#7E192436", DarkCardBgHex = "#921F2B3F",
                DarkCardHoverHex = "#AD2A3952", DarkPopupBgHex = "#EA172132", DarkInputBgHex = "#80101724",
                LightSwatchHex = "#FFD8EAFA", LightTooltip = "液态玻璃 · 冰晶（Win11 Mica Alt 壁纸柔透 + 晶体高光描边）",
                LightWindowBgHex = "#B6DCEAF8", LightSurfaceLayerHex = "#B4F4F9FF", LightCardBgHex = "#D2FFFFFF",
                LightCardHoverHex = "#E4EEF6FF", LightPopupBgHex = "#F4F8FCFF", LightInputBgHex = "#BCEEF5FE"
            },
            new BackgroundPaletteInfo
            {
                Id = "pudding", Name = "焦糖布丁 / 奶油布丁",
                DarkSwatchHex = "#FF734016", DarkTooltip = "焦糖布丁（暖醇焦糖毛玻璃，Win11 Mica Alt 柔透）",
                DarkWindowBgHex = "#CC2A170C", DarkSurfaceLayerHex = "#D43C291B", DarkCardBgHex = "#C6362318",
                DarkCardHoverHex = "#CC3C271A", DarkPopupBgHex = "#EA412C1D", DarkInputBgHex = "#CE422D1F",
                LightSwatchHex = "#FFF5DE9A", LightTooltip = "奶油布丁（温润奶油毛玻璃，Win11 Mica Alt 柔透）",
                LightWindowBgHex = "#C6FAF0D0", LightSurfaceLayerHex = "#CCFDF7E4", LightCardBgHex = "#DEFFFDF6",
                LightCardHoverHex = "#EAF9ECCC", LightPopupBgHex = "#F4FFFDF6", LightInputBgHex = "#CCFBF3DC"
            }
        };

        public static readonly List<AccentPaletteInfo> Palettes = new List<AccentPaletteInfo>
        {
            new AccentPaletteInfo
            {
                Id = "blue", Name = "经典钴蓝", SwatchHex = "#FF0078D4",
                DarkAccentHex = "#FF60CDFF", DarkHoverHex = "#FF7AD5FF", DarkPressedHex = "#FF49B8EC", DarkTextHex = "#FF0D1B24",
                DarkInfoBgHex = "#2660CDFF", DarkInfoFgHex = "#FF78D6FF",
                LightAccentHex = "#FF0067C0", LightHoverHex = "#FF1678CD", LightPressedHex = "#FF0055A2", LightTextHex = "#FFFFFFFF",
                LightInfoBgHex = "#1A0067C0", LightInfoFgHex = "#FF00539C"
            },
            new AccentPaletteInfo
            {
                Id = "green", Name = "清新果绿", SwatchHex = "#FF4DCC7B",
                DarkAccentHex = "#FF57D483", DarkHoverHex = "#FF6FE096", DarkPressedHex = "#FF41BE6C", DarkTextHex = "#FF071F0E",
                DarkInfoBgHex = "#2657D483", DarkInfoFgHex = "#FF6FDE92",
                LightAccentHex = "#FF42C474", LightHoverHex = "#FF55CE82", LightPressedHex = "#FF32AF60", LightTextHex = "#FF07210E",
                LightInfoBgHex = "#1F42C474", LightInfoFgHex = "#FF167931"
            },
            new AccentPaletteInfo
            {
                Id = "teal", Name = "青碧翠绿", SwatchHex = "#FF129276",
                DarkAccentHex = "#FF32BE9E", DarkHoverHex = "#FF46CEAE", DarkPressedHex = "#FF27A88B", DarkTextHex = "#FF061B15",
                DarkInfoBgHex = "#2432BE9E", DarkInfoFgHex = "#FF5FD7B8",
                LightAccentHex = "#FF0E7C64", LightHoverHex = "#FF0E7E66", LightPressedHex = "#FF0B6955", LightTextHex = "#FFFFFFFF",
                LightInfoBgHex = "#1A0E7C64", LightInfoFgHex = "#FF0C6550"
            },
            new AccentPaletteInfo
            {
                Id = "violet", Name = "幽韵紫罗", SwatchHex = "#FF7E6AA8",
                DarkAccentHex = "#FFA899C8", DarkHoverHex = "#FFB8ABD5", DarkPressedHex = "#FF9584B8", DarkTextHex = "#FF181326",
                DarkInfoBgHex = "#26A899C8", DarkInfoFgHex = "#FFC1B4DC",
                LightAccentHex = "#FF6B5896", LightHoverHex = "#FF7A67A5", LightPressedHex = "#FF5A4882", LightTextHex = "#FFFFFFFF",
                LightInfoBgHex = "#1A6B5896", LightInfoFgHex = "#FF594782"
            },
            new AccentPaletteInfo
            {
                Id = "rose", Name = "珊瑚绯红", SwatchHex = "#FFBA6876",
                DarkAccentHex = "#FFD18F9A", DarkHoverHex = "#FFDEA1AB", DarkPressedHex = "#FFC17B87", DarkTextHex = "#FF240F13",
                DarkInfoBgHex = "#26D18F9A", DarkInfoFgHex = "#FFE2ABB4",
                LightAccentHex = "#FFA85363", LightHoverHex = "#FFAD5868", LightPressedHex = "#FF914352", LightTextHex = "#FFFFFFFF",
                LightInfoBgHex = "#1AA85363", LightInfoFgHex = "#FF8E3F4F"
            },
            new AccentPaletteInfo
            {
                Id = "glass", Name = "液态玻璃", SwatchHex = "#FF7BB8E6",
                DarkAccentHex = "#FFA8D6F8", DarkHoverHex = "#FFC2E4FC", DarkPressedHex = "#FF8CC2EC", DarkTextHex = "#FF0B1726",
                DarkInfoBgHex = "#2EA8D6F8", DarkInfoFgHex = "#FFC4E4FF",
                LightAccentHex = "#FF30649A", LightHoverHex = "#FF386FA8", LightPressedHex = "#FF265384", LightTextHex = "#FFFFFFFF",
                LightInfoBgHex = "#1E30649A", LightInfoFgHex = "#FF245282"
            },
            new AccentPaletteInfo
            {
                Id = "pudding", Name = "焦糖琥珀", SwatchHex = "#FFE0A440",
                DarkAccentHex = "#FFECB04E", DarkHoverHex = "#FFF6C667", DarkPressedHex = "#FFE09A34", DarkTextHex = "#FF221100",
                DarkInfoBgHex = "#30ECB04E", DarkInfoFgHex = "#FFF6CD7E",
                LightAccentHex = "#FFD29233", LightHoverHex = "#FFDEA242", LightPressedHex = "#FFBE7C22", LightTextHex = "#FF221100",
                LightInfoBgHex = "#24D29333", LightInfoFgHex = "#FF9C4E08"
            }
        };

        public static AccentPaletteInfo GetPalette(string id)
        {
            if (!string.IsNullOrEmpty(id))
            {
                string lookup = (string.Equals(id, "nikon", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(id, "amber", StringComparison.OrdinalIgnoreCase))
                    ? "pudding"
                    : id;
                foreach (AccentPaletteInfo p in Palettes)
                {
                    if (string.Equals(p.Id, lookup, StringComparison.OrdinalIgnoreCase))
                        return p;
                }
            }
            return Palettes[0];
        }

        public static string NormalizeAccentId(string id)
        {
            if (string.Equals(id, "custom", StringComparison.OrdinalIgnoreCase))
                return "custom";
            return GetPalette(id).Id;
        }

        public static string NormalizeCustomAccentHex(string hex, string fallbackHex)
        {
            Color defCol = ParseColor(GetPalette(null).SwatchHex, Color.FromArgb(0, 120, 212));
            Color fallback = ParseColor(fallbackHex, defCol);
            Color c = ParseColor(hex, fallback);
            return ToOpaqueHex(c);
        }

        public static AccentPaletteInfo ResolveAccentPalette(string accentId, string customAccentHex)
        {
            string normId = NormalizeAccentId(accentId);
            if (normId != "custom")
                return GetPalette(normId);

            AccentPaletteInfo fallbackPal = GetPalette(null);
            string normHex = NormalizeCustomAccentHex(customAccentHex, fallbackPal.SwatchHex);
            Color baseCol = ParseColor(normHex, ParseColor(fallbackPal.SwatchHex, Color.FromArgb(0, 120, 212)));
            double baseLum = GetRelativeLuminance(baseCol);

            // Dark mode: ensure accent stands out clearly on dark surfaces
            Color darkCol = baseCol;
            if (baseLum < 0.14)
                darkCol = EnsureMinLuminance(baseCol, 0.22, Color.White);
            else if (baseLum < 0.26)
                darkCol = BlendColor(baseCol, Color.White, 0.20);
            Color darkHover = BlendColor(darkCol, Color.White, 0.16);
            Color darkPressed = BlendColor(darkCol, Color.Black, 0.16);
            Color darkInfoFg = EnsureMinLuminance(BlendColor(darkCol, Color.White, 0.18), 0.36, Color.White);
            string darkHex = ToOpaqueHex(darkCol);

            // Light mode: ensure accent stays crisp on light surfaces
            Color darkAnchor = Color.FromArgb(18, 21, 28);
            Color lightCol = baseCol;
            if (baseLum > 0.38)
                lightCol = EnsureMaxLuminance(baseCol, 0.32, darkAnchor);
            else if (baseLum > 0.28)
                lightCol = BlendColor(baseCol, darkAnchor, 0.12);
            Color lightHover = (GetRelativeLuminance(lightCol) < 0.30)
                ? BlendColor(lightCol, Color.White, 0.12)
                : BlendColor(lightCol, darkAnchor, 0.10);
            Color lightPressed = BlendColor(lightCol, Color.FromArgb(12, 15, 20), 0.18);
            Color lightInfoFg = EnsureMaxLuminance(lightCol, 0.14, darkAnchor);
            string lightHex = ToOpaqueHex(lightCol);

            return new AccentPaletteInfo
            {
                Id = "custom",
                Name = "自定义 #" + normHex.Substring(3),
                SwatchHex = normHex,
                DarkAccentHex = darkHex,
                DarkHoverHex = ToOpaqueHex(darkHover),
                DarkPressedHex = ToOpaqueHex(darkPressed),
                DarkTextHex = GetContrastingTextHex(darkHex),
                DarkInfoBgHex = string.Format("#26{0:X2}{1:X2}{2:X2}", darkCol.R, darkCol.G, darkCol.B),
                DarkInfoFgHex = ToOpaqueHex(darkInfoFg),
                LightAccentHex = lightHex,
                LightHoverHex = ToOpaqueHex(lightHover),
                LightPressedHex = ToOpaqueHex(lightPressed),
                LightTextHex = GetContrastingTextHex(lightHex),
                LightInfoBgHex = string.Format("#1A{0:X2}{1:X2}{2:X2}", lightCol.R, lightCol.G, lightCol.B),
                LightInfoFgHex = ToOpaqueHex(lightInfoFg)
            };
        }

        public static double GetContrastRatio(string hexA, string hexB)
        {
            double l1 = GetRelativeLuminance(ParseColor(hexA, Color.Black));
            double l2 = GetRelativeLuminance(ParseColor(hexB, Color.White));
            double hi = Math.Max(l1, l2);
            double lo = Math.Min(l1, l2);
            return (hi + 0.05) / (lo + 0.05);
        }

        public static string GetContrastingTextHex(string bgHex)
        {
            Color bg = ParseColor(bgHex, Color.Black);
            double lBg = GetRelativeLuminance(bg);
            Color darkInk = Color.FromArgb(14, 17, 22);
            double cWhite = (1.0 + 0.05) / (lBg + 0.05);
            double lDark = GetRelativeLuminance(darkInk);
            double cDark = (lBg + 0.05) / (lDark + 0.05);
            return (cDark >= cWhite) ? "#FF0E1116" : "#FFFFFFFF";
        }

        public static BackgroundPaletteInfo GetBackgroundPalette(string id)
        {
            if (!string.IsNullOrEmpty(id))
            {
                foreach (BackgroundPaletteInfo b in Backgrounds)
                {
                    if (string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase))
                        return b;
                }
            }
            return Backgrounds[0];
        }

        public static string NormalizeBackgroundId(string id)
        {
            if (string.Equals(id, "custom", StringComparison.OrdinalIgnoreCase))
                return "custom";
            return GetBackgroundPalette(id).Id;
        }

        public static string NormalizeCustomBackgroundHex(string hex, string fallbackHex)
        {
            Color fallback = ParseColor(fallbackHex, Color.FromArgb(24, 26, 31));
            Color c = ParseColor(hex, fallback);
            return string.Format("#FF{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B);
        }

        public static bool IsColorDark(string hex)
        {
            Color c = ParseColor(hex, Color.FromArgb(24, 26, 31));
            double lum = 0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B;
            return lum < 138.0;
        }

        public static ResolvedSurfacePalette ResolveSurfacePalette(bool darkTheme, string backgroundId, string customBackgroundHex)
        {
            return ResolveSurfacePalette(darkTheme, backgroundId, customBackgroundHex, Win11Backdrop.SupportsMica);
        }

        public static ResolvedSurfacePalette ResolveSurfacePalette(bool darkTheme, string backgroundId, string customBackgroundHex, bool supportsMica)
        {
            string normId = NormalizeBackgroundId(backgroundId);
            if (normId == "custom")
            {
                string normHex = NormalizeCustomBackgroundHex(customBackgroundHex, darkTheme ? "#FF181A1F" : "#FFF2F4F7");
                Color baseCol = ParseColor(normHex, Color.FromArgb(24, 26, 31));
                double lum = 0.2126 * baseCol.R + 0.7152 * baseCol.G + 0.0722 * baseCol.B;
                bool effDark = lum < 138.0;
                ResolvedSurfacePalette custom = new ResolvedSurfacePalette
                {
                    EffectiveDark = effDark,
                    UsesMica = false,
                    UsesMicaAlt = false,
                    UsesAcrylic = false,
                    IsLiquidGlass = false,
                    IsFrostedPudding = false,
                    BackdropKind = WindowBackdropKind.None,
                    BackgroundId = "custom",
                    DisplayLabel = "自定义 #" + normHex.Substring(3),
                    WindowBgHex = normHex
                };

                if (effDark)
                {
                    custom.SurfaceLayerHex = BlendToHex(baseCol, Color.White, 0.045);
                    custom.CardBgHex = BlendToHex(baseCol, Color.White, 0.095);
                    custom.CardHoverHex = BlendToHex(baseCol, Color.White, 0.145);
                    custom.PopupBgHex = BlendToHex(baseCol, Color.White, 0.085);
                    custom.InputBgHex = BlendToHex(baseCol, Color.Black, 0.18);
                }
                else if (lum > 240.0)
                {
                    Color darkAnchor = Color.FromArgb(18, 20, 26);
                    custom.SurfaceLayerHex = BlendToHex(baseCol, darkAnchor, 0.035);
                    custom.CardBgHex = BlendToHex(baseCol, darkAnchor, 0.055);
                    custom.CardHoverHex = BlendToHex(baseCol, darkAnchor, 0.100);
                    custom.PopupBgHex = "#FFFFFFFF";
                    custom.InputBgHex = BlendToHex(baseCol, darkAnchor, 0.025);
                }
                else
                {
                    custom.SurfaceLayerHex = BlendToHex(baseCol, Color.White, 0.42);
                    custom.CardBgHex = BlendToHex(baseCol, Color.White, 0.74);
                    custom.CardHoverHex = BlendToHex(baseCol, Color.White, 0.54);
                    custom.PopupBgHex = BlendToHex(baseCol, Color.White, 0.86);
                    custom.InputBgHex = BlendToHex(baseCol, Color.White, 0.56);
                }
                return custom;
            }

            BackgroundPaletteInfo p = GetBackgroundPalette(normId);
            bool isGlass = (p.Id == "glass");
            bool isPudding = (p.Id == "pudding");
            bool useMica = (p.Id == "mica") && supportsMica;
            bool useMicaAlt = (isGlass || isPudding) && supportsMica;
            bool flattenTranslucent = (p.Id == "mica" && !useMica) || ((isGlass || isPudding) && !useMicaAlt);
            WindowBackdropKind backdropKind = useMica
                ? WindowBackdropKind.Mica
                : (useMicaAlt ? WindowBackdropKind.MicaAlt : WindowBackdropKind.None);

            if (darkTheme)
            {
                string shortLabel = p.Id == "mica" ? (useMica ? "Mica 通透" : "默认实色")
                    : (p.Id == "pure" ? "影院纯黑"
                    : (p.Id == "neutral" ? "中性调色灰"
                    : (p.Id == "slate" ? "石板深蓝"
                    : (p.Id == "warm" ? "暖调暗咖"
                    : (p.Id == "glass" ? "液态玻璃" : "焦糖布丁")))));
                string solidBase = isGlass ? "#FF111824" : (isPudding ? "#FF261910" : "#FF1B1C1E");
                return new ResolvedSurfacePalette
                {
                    EffectiveDark = true,
                    UsesMica = useMica,
                    UsesMicaAlt = useMicaAlt,
                    UsesAcrylic = false,
                    IsLiquidGlass = isGlass,
                    IsFrostedPudding = isPudding,
                    BackdropKind = backdropKind,
                    BackgroundId = p.Id,
                    DisplayLabel = shortLabel,
                    WindowBgHex = flattenTranslucent ? FlattenAlphaToOpaqueHex(solidBase, p.DarkWindowBgHex) : p.DarkWindowBgHex,
                    SurfaceLayerHex = flattenTranslucent ? FlattenAlphaToOpaqueHex(solidBase, p.DarkSurfaceLayerHex) : p.DarkSurfaceLayerHex,
                    CardBgHex = flattenTranslucent ? FlattenAlphaToOpaqueHex(solidBase, p.DarkCardBgHex) : p.DarkCardBgHex,
                    CardHoverHex = flattenTranslucent ? FlattenAlphaToOpaqueHex(solidBase, p.DarkCardHoverHex) : p.DarkCardHoverHex,
                    PopupBgHex = ((isGlass || isPudding) && !useMicaAlt) ? FlattenAlphaToOpaqueHex(solidBase, p.DarkPopupBgHex) : p.DarkPopupBgHex,
                    InputBgHex = flattenTranslucent ? FlattenAlphaToOpaqueHex(solidBase, p.DarkInputBgHex) : p.DarkInputBgHex
                };
            }
            else
            {
                string shortLabel = p.Id == "mica" ? (useMica ? "Mica 通透" : "默认实色")
                    : (p.Id == "pure" ? "极简纯白"
                    : (p.Id == "neutral" ? "中性柔灰"
                    : (p.Id == "slate" ? "晨雾浅蓝"
                    : (p.Id == "warm" ? "护眼米白"
                    : (p.Id == "glass" ? "液态玻璃" : "奶油布丁")))));
                string solidBase = isGlass ? "#FFDCE8F7" : (isPudding ? "#FFF8ECCB" : "#FFF3F4F6");
                return new ResolvedSurfacePalette
                {
                    EffectiveDark = false,
                    UsesMica = useMica,
                    UsesMicaAlt = useMicaAlt,
                    UsesAcrylic = false,
                    IsLiquidGlass = isGlass,
                    IsFrostedPudding = isPudding,
                    BackdropKind = backdropKind,
                    BackgroundId = p.Id,
                    DisplayLabel = shortLabel,
                    WindowBgHex = flattenTranslucent ? FlattenAlphaToOpaqueHex(solidBase, p.LightWindowBgHex) : p.LightWindowBgHex,
                    SurfaceLayerHex = flattenTranslucent ? FlattenAlphaToOpaqueHex(solidBase, p.LightSurfaceLayerHex) : p.LightSurfaceLayerHex,
                    CardBgHex = flattenTranslucent ? FlattenAlphaToOpaqueHex(solidBase, p.LightCardBgHex) : p.LightCardBgHex,
                    CardHoverHex = flattenTranslucent ? FlattenAlphaToOpaqueHex(solidBase, p.LightCardHoverHex) : p.LightCardHoverHex,
                    PopupBgHex = ((isGlass || isPudding) && !useMicaAlt) ? FlattenAlphaToOpaqueHex(solidBase, p.LightPopupBgHex) : p.LightPopupBgHex,
                    InputBgHex = flattenTranslucent ? FlattenAlphaToOpaqueHex(solidBase, p.LightInputBgHex) : p.LightInputBgHex
                };
            }
        }

        private static string FlattenAlphaToOpaqueHex(string baseHex, string overlayHex)
        {
            if (string.IsNullOrEmpty(overlayHex)) return baseHex;
            string h = overlayHex.Trim();
            double alpha = 1.0;
            if (h.StartsWith("#") && h.Length == 9)
            {
                try
                {
                    byte a = Convert.ToByte(h.Substring(1, 2), 16);
                    alpha = a / 255.0;
                }
                catch { alpha = 1.0; }
            }
            return BlendHex(baseHex, h, alpha);
        }

        public static int[] BuildColorDialogCustomColors()
        {
            List<int> list = new List<int>();
            foreach (BackgroundPaletteInfo b in Backgrounds)
                list.Add(ColorTranslator.ToWin32(ParseColor(b.DarkWindowBgHex, Color.Black)));
            foreach (BackgroundPaletteInfo b in Backgrounds)
                list.Add(ColorTranslator.ToWin32(ParseColor(b.LightWindowBgHex, Color.White)));
            foreach (AccentPaletteInfo p in Palettes)
                list.Add(ColorTranslator.ToWin32(ParseColor(p.SwatchHex, Color.DodgerBlue)));
            while (list.Count < 16)
                list.Add(0xFFFFFF);
            if (list.Count > 16)
                list.RemoveRange(16, list.Count - 16);
            return list.ToArray();
        }

        public static Color ParseDrawingColor(string hex, Color fallback)
        {
            return ParseColor(hex, fallback);
        }

        public static string BlendHex(string baseHex, string overlayHex, double alpha)
        {
            Color bg = ParseColor(baseHex, Color.FromArgb(24, 24, 27));
            Color fg = ParseColor(overlayHex, Color.FromArgb(251, 191, 36));
            double t = alpha < 0.0 ? 0.0 : (alpha > 1.0 ? 1.0 : alpha);
            return BlendToHex(bg, fg, t);
        }

        private static double LinearizeChannel(byte ch)
        {
            double u = ch / 255.0;
            return (u <= 0.03928) ? (u / 12.92) : Math.Pow((u + 0.055) / 1.055, 2.4);
        }

        private static double GetRelativeLuminance(Color c)
        {
            return 0.2126 * LinearizeChannel(c.R)
                 + 0.7152 * LinearizeChannel(c.G)
                 + 0.0722 * LinearizeChannel(c.B);
        }

        private static Color EnsureMinLuminance(Color c, double minRelLum, Color lightTarget)
        {
            if (GetRelativeLuminance(c) >= minRelLum) return c;
            Color cur = c;
            for (int step = 1; step <= 40; step++)
            {
                Color cand = BlendColor(c, lightTarget, step / 40.0);
                if (GetRelativeLuminance(cand) >= minRelLum)
                    return cand;
                cur = cand;
            }
            return cur;
        }

        private static Color EnsureMaxLuminance(Color c, double maxRelLum, Color darkTarget)
        {
            if (GetRelativeLuminance(c) <= maxRelLum) return c;
            Color cur = c;
            for (int step = 1; step <= 40; step++)
            {
                Color cand = BlendColor(c, darkTarget, step / 40.0);
                if (GetRelativeLuminance(cand) <= maxRelLum)
                    return cand;
                cur = cand;
            }
            return cur;
        }

        private static Color BlendColor(Color a, Color b, double t)
        {
            int r = ClampByte((int)Math.Round(a.R + (b.R - a.R) * t));
            int g = ClampByte((int)Math.Round(a.G + (b.G - a.G) * t));
            int bl = ClampByte((int)Math.Round(a.B + (b.B - a.B) * t));
            return Color.FromArgb(255, r, g, bl);
        }

        private static string ToOpaqueHex(Color c)
        {
            return string.Format("#FF{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B);
        }

        private static string BlendToHex(Color a, Color b, double t)
        {
            return ToOpaqueHex(BlendColor(a, b, t));
        }

        private static int ClampByte(int v)
        {
            if (v < 0) return 0;
            if (v > 255) return 255;
            return v;
        }

        public static Icon CreateSafeTrayIcon(string bgArgbHex, string textArgbHex)
        {
            IntPtr hIcon = IntPtr.Zero;
            using (Bitmap bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                Color bgCol = ParseColor(bgArgbHex, Color.FromArgb(217, 144, 0));
                Color fgCol = ParseColor(textArgbHex, Color.White);

                using (GraphicsPath path = CreateRoundedRect(new Rectangle(1, 1, 30, 30), 7))
                using (SolidBrush br = new SolidBrush(bgCol))
                {
                    g.FillPath(br, path);
                }

                using (Font font = new Font("Segoe UI", 11.5f, FontStyle.Bold, GraphicsUnit.Point))
                using (SolidBrush txtBr = new SolidBrush(fgCol))
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    g.DrawString("NX", font, txtBr, new RectangleF(0, 1, 32, 31), sf);
                }

                hIcon = bmp.GetHicon();
                try
                {
                    using (Icon tmp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)tmp.Clone();
                    }
                }
                finally
                {
                    if (hIcon != IntPtr.Zero) DestroyIcon(hIcon);
                }
            }
        }

        private static Color ParseColor(string hex, Color fallback)
        {
            try
            {
                if (string.IsNullOrEmpty(hex)) return fallback;
                string h = hex.Trim();
                if (h.StartsWith("#") && h.Length == 9)
                    h = "#" + h.Substring(3);
                return ColorTranslator.FromHtml(h);
            }
            catch { return fallback; }
        }

        private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
        {
            int d = radius * 2;
            GraphicsPath gp = new GraphicsPath();
            gp.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            gp.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            gp.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            gp.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            gp.CloseFigure();
            return gp;
        }
    }
}
