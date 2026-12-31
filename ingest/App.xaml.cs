using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using PuddingIngest.Core;

namespace PuddingIngest
{
    public partial class App : Application
    {
        private static readonly object CrashLogLock = new object();
        private static Mutex _singleInstanceMutex;

        public static string GetScopedIpcPipeName()
        {
            int sessionId = 0;
            try { sessionId = Process.GetCurrentProcess().SessionId; } catch { }
            string sid = "";
            try
            {
                WindowsIdentity id = WindowsIdentity.GetCurrent();
                if (id != null && id.User != null)
                    sid = id.User.Value ?? "";
            }
            catch { }

            byte[] sidBytes = Encoding.UTF8.GetBytes(sid);
            ulong h = 14695981039346656037UL;
            for (int i = 0; i < sidBytes.Length; i++)
            {
                h ^= sidBytes[i];
                h *= 1099511628211UL;
            }
            return string.Format("Pudding_Ipc_v1_S{0}_{1}", sessionId, h.ToString("x12"));
        }

        public static bool IsSmokeRenderInvocation(string[] args, int startIndex)
        {
            if (args == null) return false;
            if (startIndex < 0) startIndex = 0;
            for (int i = startIndex; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], "--smoke-render", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(args[i + 1]))
                {
                    return true;
                }
            }
            return false;
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs ev)
            {
                LogCrash(ev.ExceptionObject as Exception);
            };
            DispatcherUnhandledException += delegate(object s, DispatcherUnhandledExceptionEventArgs ev)
            {
                LogCrash(ev.Exception);
            };
            TaskScheduler.UnobservedTaskException += delegate(object s, UnobservedTaskExceptionEventArgs ev)
            {
                if (ev.Exception != null)
                    LogCrash(ev.Exception);
                ev.SetObserved();
            };

            bool isSmoke = IsSmokeRenderInvocation(e != null ? e.Args : null, 0);

            if (!isSmoke)
            {
                bool createdNew;
                _singleInstanceMutex = new Mutex(true, "Local\\Pudding_SingleInstance_Mutex", out createdNew);
                if (!createdNew)
                {
                    TryWakePrimaryInstance(e != null ? e.Args : new string[0]);
                    Shutdown(0);
                    return;
                }
            }

            base.OnStartup(e);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (_singleInstanceMutex != null)
            {
                try { _singleInstanceMutex.ReleaseMutex(); } catch { }
                try { _singleInstanceMutex.Dispose(); } catch { }
                _singleInstanceMutex = null;
            }
            base.OnExit(e);
        }

        private static void TryWakePrimaryInstance(string[] args)
        {
            try
            {
                using (NamedPipeClientStream client = new NamedPipeClientStream(".", GetScopedIpcPipeName(), PipeDirection.InOut))
                {
                    client.Connect(1500);
                    string payload = string.Join("\n", args ?? new string[0]);
                    byte[] bytes = Encoding.UTF8.GetBytes(payload + "\0");
                    client.Write(bytes, 0, bytes.Length);
                    client.Flush();
                    try { client.ReadByte(); } catch { }
                }
            }
            catch { }
        }

        public static ResolvedSurfacePalette ApplyThemeResources(bool dark, string accentId, double uiFontScale)
        {
            return ApplyThemeResources(dark, accentId, "#FF0078D4", "mica", "#FF181A1F", uiFontScale);
        }

        public static ResolvedSurfacePalette ApplyThemeResources(bool dark, string accentId, string backgroundId, string customBackgroundHex, double uiFontScale)
        {
            return ApplyThemeResources(dark, accentId, "#FF0078D4", backgroundId, customBackgroundHex, uiFontScale);
        }

        private static string _lastAppliedBrushSignature = null;
        private static double _lastAppliedFontScale = double.NaN;

        public static ResolvedSurfacePalette ApplyThemeResources(bool dark, string accentId, string customAccentHex, string backgroundId, string customBackgroundHex, double uiFontScale)
        {
            ResolvedSurfacePalette surf = ThemeCatalog.ResolveSurfacePalette(dark, backgroundId, customBackgroundHex);
            ResourceDictionary res = (Current != null) ? Current.Resources : null;
            if (res == null) return surf;

            AccentPaletteInfo pal = ThemeCatalog.ResolveAccentPalette(accentId, customAccentHex);
            double normScale = IngestSettings.NormalizeFontScale(uiFontScale);

            bool usesTranslucentBackdrop = surf.UsesMicaAlt || surf.UsesAcrylic;
            string brushSig = string.Concat(
                surf.EffectiveDark ? "D|" : "L|",
                ((int)surf.BackdropKind).ToString(), "|",
                surf.IsLiquidGlass ? "G|" : (surf.IsFrostedPudding ? "P|" : "S|"),
                usesTranslucentBackdrop ? "T|" : "O|",
                surf.WindowBgHex, "|",
                surf.SurfaceLayerHex, "|",
                surf.CardBgHex, "|",
                pal.Id, "|",
                surf.EffectiveDark ? pal.DarkAccentHex : pal.LightAccentHex);

            bool brushChanged = !string.Equals(brushSig, _lastAppliedBrushSignature, StringComparison.Ordinal);
            bool fontChanged = double.IsNaN(_lastAppliedFontScale) || Math.Abs(normScale - _lastAppliedFontScale) > 0.001;

            // Ensure MergedDictionaries slots [0]=theme brushes, [1]=font sizes exist
            while (res.MergedDictionaries.Count < 2)
                res.MergedDictionaries.Add(new ResourceDictionary());

            if (brushChanged)
            {
                ResourceDictionary nextBrushDict = new ResourceDictionary();
                nextBrushDict["WindowBackdropKind"] = surf.BackdropKind;
                Color fadeBase = (Color)ColorConverter.ConvertFromString(surf.WindowBgHex);
                nextBrushDict["WindowFallbackColor"] = Color.FromRgb(fadeBase.R, fadeBase.G, fadeBase.B);

                bool hasCustomSurfaceBorders = surf.IsLiquidGlass || surf.IsFrostedPudding;
                if (surf.IsLiquidGlass)
                {
                    ApplyLiquidGlassSurfaceBrushes(nextBrushDict, surf.EffectiveDark, usesTranslucentBackdrop);
                }
                else if (surf.IsFrostedPudding)
                {
                    ApplyFrostedPuddingSurfaceBrushes(nextBrushDict, surf.EffectiveDark, usesTranslucentBackdrop);
                }
                else
                {
                    SetColorBrush(nextBrushDict, "WindowBgBrush", surf.WindowBgHex);
                    SetColorBrush(nextBrushDict, "SurfaceLayerBrush", surf.SurfaceLayerHex);
                    SetColorBrush(nextBrushDict, "CardBgBrush", surf.CardBgHex);
                    SetColorBrush(nextBrushDict, "CardHoverBrush", surf.CardHoverHex);
                    SetColorBrush(nextBrushDict, "PopupBgBrush", surf.PopupBgHex);
                    SetColorBrush(nextBrushDict, "InputBgBrush", surf.InputBgHex);
                }

                bool isGlassAccent = string.Equals(pal.Id, "glass", StringComparison.OrdinalIgnoreCase);
                bool isAmberFrostAccent = string.Equals(pal.Id, "pudding", StringComparison.OrdinalIgnoreCase);

                if (surf.EffectiveDark)
                {
                    if (!hasCustomSurfaceBorders)
                    {
                        SetColorBrush(nextBrushDict, "BorderHairlineBrush", "#1EFFFFFF");
                        SetColorBrush(nextBrushDict, "BorderStrongBrush", "#3DFFFFFF");
                        SetColorBrush(nextBrushDict, "SegmentTrackBgBrush", "#38000000");
                        SetColorBrush(nextBrushDict, "NeutralBadgeBgBrush", "#24FFFFFF");
                    }
                    SetColorBrush(nextBrushDict, "TextPrimaryBrush", "#FFF5F5F7");
                    SetColorBrush(nextBrushDict, "TextSecondaryBrush", ThemeCatalog.DarkTextSecondaryHex);
                    SetColorBrush(nextBrushDict, "TextMutedBrush", ThemeCatalog.DarkTextMutedHex);
                    SetColorBrush(nextBrushDict, "StarBadgeFgBrush", ThemeCatalog.DarkStarBadgeFgHex);
                    if (isGlassAccent)
                    {
                        ApplyLiquidGlassAccentBrushes(nextBrushDict, true, pal);
                    }
                    else if (isAmberFrostAccent)
                    {
                        ApplyCaramelAmberAccentBrushes(nextBrushDict, true, pal);
                    }
                    else
                    {
                        SetColorBrush(nextBrushDict, "AccentBrush", pal.DarkAccentHex);
                        SetColorBrush(nextBrushDict, "AccentSoftBorderBrush", ThemeCatalog.BlendHex(surf.WindowBgHex, pal.DarkAccentHex, 0.38));
                        SetColorBrush(nextBrushDict, "AccentHoverBrush", pal.DarkHoverHex);
                        SetColorBrush(nextBrushDict, "AccentPressedBrush", pal.DarkPressedHex);
                        SetColorBrush(nextBrushDict, "InfoBgBrush", pal.DarkInfoBgHex);
                        nextBrushDict["AccentGlassRimBrush"] = Brushes.Transparent;
                    }
                    SetColorBrush(nextBrushDict, "AccentTextBrush", pal.DarkTextHex);
                    SetColorBrush(nextBrushDict, "SuccessBgBrush", "#284CC38A");
                    SetColorBrush(nextBrushDict, "SuccessFgBrush", "#FF6EE7B7");
                    SetColorBrush(nextBrushDict, "InfoFgBrush", pal.DarkInfoFgHex);
                    SetColorBrush(nextBrushDict, "WarnBgBrush", "#2CF97316");
                    SetColorBrush(nextBrushDict, "WarnFgBrush", "#FFFB923C");
                    SetColorBrush(nextBrushDict, "ErrorBgBrush", "#2CEF4444");
                    SetColorBrush(nextBrushDict, "ErrorFgBrush", "#FFFCA5A5");
                    SetColorBrush(nextBrushDict, "DisabledBgBrush", "#2A000000");
                    SetColorBrush(nextBrushDict, "DisabledBorderBrush", "#1CFFFFFF");
                    SetColorBrush(nextBrushDict, "DisabledFgBrush", "#FF8A919C");
                    SetColorBrush(nextBrushDict, "ThumbMatteBgBrush", ThemeCatalog.BlendHex(surf.InputBgHex, "#FF000000", 0.25));
                }
                else
                {
                    if (!hasCustomSurfaceBorders)
                    {
                        SetColorBrush(nextBrushDict, "BorderHairlineBrush", "#17000000");
                        SetColorBrush(nextBrushDict, "BorderStrongBrush", "#32000000");
                        SetColorBrush(nextBrushDict, "SegmentTrackBgBrush", "#18000000");
                        SetColorBrush(nextBrushDict, "NeutralBadgeBgBrush", "#14000000");
                    }
                    SetColorBrush(nextBrushDict, "TextPrimaryBrush", "#FF18191B");
                    SetColorBrush(nextBrushDict, "TextSecondaryBrush", ThemeCatalog.LightTextSecondaryHex);
                    SetColorBrush(nextBrushDict, "TextMutedBrush", ThemeCatalog.LightTextMutedHex);
                    SetColorBrush(nextBrushDict, "StarBadgeFgBrush", ThemeCatalog.LightStarBadgeFgHex);
                    if (isGlassAccent)
                    {
                        ApplyLiquidGlassAccentBrushes(nextBrushDict, false, pal);
                    }
                    else if (isAmberFrostAccent)
                    {
                        ApplyCaramelAmberAccentBrushes(nextBrushDict, false, pal);
                    }
                    else
                    {
                        SetColorBrush(nextBrushDict, "AccentBrush", pal.LightAccentHex);
                        SetColorBrush(nextBrushDict, "AccentSoftBorderBrush", ThemeCatalog.BlendHex(surf.WindowBgHex, pal.LightAccentHex, 0.35));
                        SetColorBrush(nextBrushDict, "AccentHoverBrush", pal.LightHoverHex);
                        SetColorBrush(nextBrushDict, "AccentPressedBrush", pal.LightPressedHex);
                        SetColorBrush(nextBrushDict, "InfoBgBrush", pal.LightInfoBgHex);
                        nextBrushDict["AccentGlassRimBrush"] = Brushes.Transparent;
                    }
                    SetColorBrush(nextBrushDict, "AccentTextBrush", pal.LightTextHex);
                    SetColorBrush(nextBrushDict, "SuccessBgBrush", "#1E0F7B48");
                    SetColorBrush(nextBrushDict, "SuccessFgBrush", "#FF0B6A3D");
                    SetColorBrush(nextBrushDict, "InfoFgBrush", pal.LightInfoFgHex);
                    SetColorBrush(nextBrushDict, "WarnBgBrush", "#20EA580C");
                    SetColorBrush(nextBrushDict, "WarnFgBrush", "#FFC2410C");
                    SetColorBrush(nextBrushDict, "ErrorBgBrush", "#1EC81E1E");
                    SetColorBrush(nextBrushDict, "ErrorFgBrush", "#FFB91C1C");
                    SetColorBrush(nextBrushDict, "DisabledBgBrush", "#12000000");
                    SetColorBrush(nextBrushDict, "DisabledBorderBrush", "#1D000000");
                    SetColorBrush(nextBrushDict, "DisabledFgBrush", "#FF636A75");
                    SetColorBrush(nextBrushDict, "ThumbMatteBgBrush", ThemeCatalog.BlendHex(surf.CardBgHex, "#FF000000", 0.085));
                }

                SolidColorBrush dropScrim = new SolidColorBrush(Color.FromArgb(
                    surf.EffectiveDark ? (byte)0xC4 : (byte)0xBC,
                    fadeBase.R, fadeBase.G, fadeBase.B));
                dropScrim.Freeze();
                nextBrushDict["DropOverlayScrimBrush"] = dropScrim;

                LinearGradientBrush scrollFade = new LinearGradientBrush();
                scrollFade.StartPoint = new Point(0.5, 0.0);
                scrollFade.EndPoint = new Point(0.5, 1.0);
                scrollFade.GradientStops.Add(new GradientStop(Color.FromArgb(0, fadeBase.R, fadeBase.G, fadeBase.B), 0.0));
                scrollFade.GradientStops.Add(new GradientStop(Color.FromArgb(204, fadeBase.R, fadeBase.G, fadeBase.B), 0.58));
                scrollFade.GradientStops.Add(new GradientStop(Color.FromArgb(245, fadeBase.R, fadeBase.G, fadeBase.B), 1.0));
                scrollFade.Freeze();
                nextBrushDict["ScrollFadeBottomBrush"] = scrollFade;

                // Single atomic swap -> 1 WPF visual-tree resource broadcast instead of ~38 individual broadcasts!
                res.MergedDictionaries[0] = nextBrushDict;
                _lastAppliedBrushSignature = brushSig;
            }

            if (fontChanged)
            {
                ResourceDictionary nextFontDict = new ResourceDictionary();
                nextFontDict["FontSizeHero"] = Math.Round(17.0 * normScale, 1);
                nextFontDict["FontSizeSection"] = Math.Round(13.5 * normScale, 1);
                nextFontDict["FontSizeDropTitle"] = Math.Round(13.0 * normScale, 1);
                nextFontDict["FontSizeBody"] = Math.Round(12.5 * normScale, 1);
                nextFontDict["FontSizeLabel"] = Math.Round(12.0 * normScale, 1);
                nextFontDict["FontSizeSmall"] = Math.Round(11.0 * normScale, 1);
                nextFontDict["FontSizeTiny"] = Math.Round(10.5 * normScale, 1);
                nextFontDict["FontSizeMicro"] = Math.Round(9.0 * normScale, 1);

                // Single atomic swap -> 1 WPF font broadcast instead of 8!
                res.MergedDictionaries[1] = nextFontDict;
                _lastAppliedFontScale = normScale;
            }

            return surf;
        }

        private static void SetColorBrush(ResourceDictionary res, string key, string hex)
        {
            Color c = (Color)ColorConverter.ConvertFromString(hex);
            SolidColorBrush br = new SolidColorBrush(c);
            br.Freeze();
            res[key] = br;
        }

        private static void SetLinearGradientBrush(ResourceDictionary res, string key, Point start, Point end, string[] hexStops, double[] offsets)
        {
            LinearGradientBrush lg = new LinearGradientBrush();
            lg.StartPoint = start;
            lg.EndPoint = end;
            int n = Math.Min(hexStops.Length, offsets.Length);
            for (int i = 0; i < n; i++)
            {
                Color c = (Color)ColorConverter.ConvertFromString(hexStops[i]);
                lg.GradientStops.Add(new GradientStop(c, offsets[i]));
            }
            lg.Freeze();
            res[key] = lg;
        }

        private static void ApplyLiquidGlassSurfaceBrushes(ResourceDictionary res, bool effectiveDark, bool usesBackdrop)
        {
            if (effectiveDark)
            {
                if (usesBackdrop)
                {
                    // Win11 Mica Alt (DWMSBT_TABBEDWINDOW): stable low-tint-drift translucent veil (72-78% opaque)
                    // Keeps soft desktop wallpaper depth while preventing focus-loss luminance jump
                    SetLinearGradientBrush(res, "WindowBgBrush", new Point(0, 0), new Point(1, 1),
                        new string[] { "#C20F1828", "#B8121D30", "#C8182438" },
                        new double[] { 0.0, 0.5, 1.0 });
                    SetLinearGradientBrush(res, "SurfaceLayerBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#88223047", "#78182334" },
                        new double[] { 0.0, 1.0 });
                    SetLinearGradientBrush(res, "CardBgBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#A42C3D58", "#8E1F2B3F", "#921A2436" },
                        new double[] { 0.0, 0.16, 1.0 });
                    SetLinearGradientBrush(res, "CardHoverBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#BA364A6A", "#A8283852", "#AE233148" },
                        new double[] { 0.0, 0.18, 1.0 });
                    SetLinearGradientBrush(res, "PopupBgBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#EE202E44", "#E8172132", "#EC141C2B" },
                        new double[] { 0.0, 0.22, 1.0 });
                    SetLinearGradientBrush(res, "InputBgBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#84101827", "#8E131D2E" },
                        new double[] { 0.0, 1.0 });
                }
                else
                {
                    SetLinearGradientBrush(res, "WindowBgBrush", new Point(0, 0), new Point(1, 1),
                        new string[] { "#FF101725", "#FF131D2E", "#FF182436" },
                        new double[] { 0.0, 0.5, 1.0 });
                    SetLinearGradientBrush(res, "SurfaceLayerBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#FF1B2638", "#FF151E2D" },
                        new double[] { 0.0, 1.0 });
                    SetLinearGradientBrush(res, "CardBgBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#FF243248", "#FF1B2536", "#FF182132" },
                        new double[] { 0.0, 0.16, 1.0 });
                    SetLinearGradientBrush(res, "CardHoverBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#FF2E3F5A", "#FF243248", "#FF212E43" },
                        new double[] { 0.0, 0.18, 1.0 });
                    SetLinearGradientBrush(res, "PopupBgBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#FF1F2B3F", "#FF172030" },
                        new double[] { 0.0, 1.0 });
                    SetLinearGradientBrush(res, "InputBgBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#FF101724", "#FF121A29" },
                        new double[] { 0.0, 1.0 });
                }

                // Specular diagonal glass rim highlights (top-left catchlight -> refractive edge -> soft lower-right bounce)
                SetLinearGradientBrush(res, "BorderHairlineBrush", new Point(0, 0), new Point(1, 1),
                    new string[] { "#74FFFFFF", "#2AC0E0FF", "#1E9AC4EE", "#4CD8EEFF" },
                    new double[] { 0.0, 0.28, 0.72, 1.0 });
                SetLinearGradientBrush(res, "BorderStrongBrush", new Point(0, 0), new Point(1, 1),
                    new string[] { "#AEFFFFFF", "#54C6E4FF", "#42A8D2F8", "#80E4F4FF" },
                    new double[] { 0.0, 0.30, 0.72, 1.0 });
                SetColorBrush(res, "SegmentTrackBgBrush", "#4A0A1220");
                SetColorBrush(res, "NeutralBadgeBgBrush", "#2AD8ECFF");
            }
            else
            {
                if (usesBackdrop)
                {
                    // Win11 Mica Alt: crisp icy crystal veil (67-75% opaque) immune to dark wallpaper muddying & focus jump
                    SetLinearGradientBrush(res, "WindowBgBrush", new Point(0, 0), new Point(1, 1),
                        new string[] { "#B6DCEAF8", "#ACDAEBF9", "#C0DCE8F7" },
                        new double[] { 0.0, 0.5, 1.0 });
                    SetLinearGradientBrush(res, "SurfaceLayerBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#CCFFFFFF", "#B2ECF4FD" },
                        new double[] { 0.0, 1.0 });
                    SetLinearGradientBrush(res, "CardBgBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#EBFFFFFF", "#D2F7FBFF", "#C6EAF3FD" },
                        new double[] { 0.0, 0.18, 1.0 });
                    SetLinearGradientBrush(res, "CardHoverBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#F6FFFFFF", "#E2F0F7FF", "#D6E4EFFC" },
                        new double[] { 0.0, 0.20, 1.0 });
                    SetLinearGradientBrush(res, "PopupBgBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#F6FFFFFF", "#EFF4F9FF", "#F2ECF4FE" },
                        new double[] { 0.0, 0.25, 1.0 });
                    SetLinearGradientBrush(res, "InputBgBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#B8F2F7FE", "#C8E7F0FC" },
                        new double[] { 0.0, 1.0 });
                }
                else
                {
                    SetLinearGradientBrush(res, "WindowBgBrush", new Point(0, 0), new Point(1, 1),
                        new string[] { "#FFDAE7F6", "#FFE6F0FB", "#FFDCE9F8" },
                        new double[] { 0.0, 0.5, 1.0 });
                    SetLinearGradientBrush(res, "SurfaceLayerBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#FFF5F9FF", "#FFECF4FD" },
                        new double[] { 0.0, 1.0 });
                    SetLinearGradientBrush(res, "CardBgBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#FFFFFFFF", "#FFF7FBFF", "#FFEFF6FE" },
                        new double[] { 0.0, 0.18, 1.0 });
                    SetLinearGradientBrush(res, "CardHoverBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#FFFFFFFF", "#FFEFF6FF", "#FFE7F1FD" },
                        new double[] { 0.0, 0.20, 1.0 });
                    SetLinearGradientBrush(res, "PopupBgBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#FFFFFFFF", "#FFF4F9FF" },
                        new double[] { 0.0, 1.0 });
                    SetLinearGradientBrush(res, "InputBgBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#FFF0F6FE", "#FFE8F1FC" },
                        new double[] { 0.0, 1.0 });
                }

                // Crisp icy glass specular edges for Light Liquid Glass
                SetLinearGradientBrush(res, "BorderHairlineBrush", new Point(0, 0), new Point(1, 1),
                    new string[] { "#F6FFFFFF", "#78A2C0DF", "#6898B8D8", "#DCFFFFFF" },
                    new double[] { 0.0, 0.30, 0.72, 1.0 });
                SetLinearGradientBrush(res, "BorderStrongBrush", new Point(0, 0), new Point(1, 1),
                    new string[] { "#FFFFFFFF", "#9E7CA4C8", "#8E749CC2", "#EEFFFFFF" },
                    new double[] { 0.0, 0.30, 0.72, 1.0 });
                SetColorBrush(res, "SegmentTrackBgBrush", "#1E5C82AE");
                SetColorBrush(res, "NeutralBadgeBgBrush", "#1C4A709A");
            }
        }

        private static void ApplyFrostedPuddingSurfaceBrushes(ResourceDictionary res, bool effectiveDark, bool usesBackdrop)
        {
            if (effectiveDark)
            {
                // 焦糖布丁：温润蜜糖琥珀毛玻璃（Win11 Mica Alt 壁纸柔透，稳住底色不跳变、不染背后窗口杂色）
                if (usesBackdrop)
                {
                    // Stable warm caramel veil over Mica Alt (77-82% opaque)
                    SetLinearGradientBrush(res, "WindowBgBrush", new Point(0, 0), new Point(1, 1),
                        new string[] { "#CC2A170C", "#C4241206", "#D22C190D" },
                        new double[] { 0.0, 0.5, 1.0 });
                    SetLinearGradientBrush(res, "SurfaceLayerBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#D43E2B1C", "#D43C291B", "#D439281A" },
                        new double[] { 0.0, 0.16, 1.0 });
                    SetLinearGradientBrush(res, "CardBgBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#C6382519", "#C6362318", "#C6342216" },
                        new double[] { 0.0, 0.16, 1.0 });
                    SetLinearGradientBrush(res, "CardHoverBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#CC3E291B", "#CC3C271A", "#CC3B2618" },
                        new double[] { 0.0, 0.18, 1.0 });
                    SetLinearGradientBrush(res, "PopupBgBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#EA432D1E", "#EA412C1D", "#EA402B1B" },
                        new double[] { 0.0, 0.25, 1.0 });
                    SetLinearGradientBrush(res, "InputBgBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#CE422D1F", "#CE412C1E" },
                        new double[] { 0.0, 1.0 });
                }
                else
                {
                    SetLinearGradientBrush(res, "WindowBgBrush", new Point(0, 0), new Point(1, 1),
                        new string[] { "#FF281910", "#FF261910", "#FF2A1A10" },
                        new double[] { 0.0, 0.5, 1.0 });
                    SetLinearGradientBrush(res, "SurfaceLayerBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#FF3C2A1B", "#FF3A281A" },
                        new double[] { 0.0, 1.0 });
                    SetLinearGradientBrush(res, "CardBgBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#FF342318", "#FF322116" },
                        new double[] { 0.0, 1.0 });
                    SetLinearGradientBrush(res, "CardHoverBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#FF3C271A", "#FF3A2619" },
                        new double[] { 0.0, 1.0 });
                    SetLinearGradientBrush(res, "PopupBgBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#FF422C1D", "#FF402B1C" },
                        new double[] { 0.0, 1.0 });
                    SetLinearGradientBrush(res, "InputBgBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#FF412C1E", "#FF3F2B1D" },
                        new double[] { 0.0, 1.0 });
                }

                // Warm honey-copper hairline borders (soft contour on translucent amber surfaces)
                SetLinearGradientBrush(res, "BorderHairlineBrush", new Point(0, 0), new Point(1, 1),
                    new string[] { "#3CF2BA82", "#22E0A86C", "#1ED89860", "#32F0B47A" },
                    new double[] { 0.0, 0.30, 0.72, 1.0 });
                SetLinearGradientBrush(res, "BorderStrongBrush", new Point(0, 0), new Point(1, 1),
                    new string[] { "#66F2C086", "#44E0A870", "#3ED4945E", "#56F0B87E" },
                    new double[] { 0.0, 0.30, 0.72, 1.0 });
                SetColorBrush(res, "SegmentTrackBgBrush", "#42140A04");
                SetColorBrush(res, "NeutralBadgeBgBrush", "#24F0BE80");
            }
            else
            {
                // 奶油布丁：温润奶油毛玻璃（Win11 Mica Alt 柔透底色 + 丝滑奶盖高光）
                if (usesBackdrop)
                {
                    // Stable silky cream veil over Mica Alt (75-81% opaque)
                    SetLinearGradientBrush(res, "WindowBgBrush", new Point(0, 0), new Point(1, 1),
                        new string[] { "#C6FAF0D0", "#BEFDF5DC", "#CEF7E9C4" },
                        new double[] { 0.0, 0.5, 1.0 });
                    SetLinearGradientBrush(res, "SurfaceLayerBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#D4FFFDF5", "#C0FBF4DF" },
                        new double[] { 0.0, 1.0 });
                    SetLinearGradientBrush(res, "CardBgBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#ECFFFFFA", "#DCFFFDF4", "#D4FBF4E0" },
                        new double[] { 0.0, 0.20, 1.0 });
                    SetLinearGradientBrush(res, "CardHoverBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#F4FFFDF5", "#E8FAF0D4", "#E2F6E8C4" },
                        new double[] { 0.0, 0.20, 1.0 });
                    SetLinearGradientBrush(res, "PopupBgBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#F6FFFFFA", "#F0FFFBF0", "#F2FBF3DE" },
                        new double[] { 0.0, 0.25, 1.0 });
                    SetLinearGradientBrush(res, "InputBgBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#C6FCF5E1", "#D2F8EED4" },
                        new double[] { 0.0, 1.0 });
                }
                else
                {
                    SetLinearGradientBrush(res, "WindowBgBrush", new Point(0, 0), new Point(1, 1),
                        new string[] { "#FFFAF0D0", "#FFFDF5DC", "#FFF7EAC6" },
                        new double[] { 0.0, 0.5, 1.0 });
                    SetLinearGradientBrush(res, "SurfaceLayerBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#FFFFFCF2", "#FFFBF4DE" },
                        new double[] { 0.0, 1.0 });
                    SetLinearGradientBrush(res, "CardBgBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#FFFFFFFF", "#FFFFFDF4", "#FFFBF5E4" },
                        new double[] { 0.0, 0.20, 1.0 });
                    SetLinearGradientBrush(res, "CardHoverBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#FFFFFDF5", "#FFF9EED2", "#FFF6E7C3" },
                        new double[] { 0.0, 0.20, 1.0 });
                    SetLinearGradientBrush(res, "PopupBgBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#FFFFFFFF", "#FFFFFBF0" },
                        new double[] { 0.0, 1.0 });
                    SetLinearGradientBrush(res, "InputBgBrush", new Point(0, 0), new Point(0, 1),
                        new string[] { "#FFFCF5E0", "#FFF8EED4" },
                        new double[] { 0.0, 1.0 });
                }

                // Warm silky cream-pudding frosted edges
                SetLinearGradientBrush(res, "BorderHairlineBrush", new Point(0, 0), new Point(1, 1),
                    new string[] { "#F2FFFFFA", "#64C8A874", "#54BD9D68", "#D4FFFBF0" },
                    new double[] { 0.0, 0.30, 0.72, 1.0 });
                SetLinearGradientBrush(res, "BorderStrongBrush", new Point(0, 0), new Point(1, 1),
                    new string[] { "#FFFFFFFF", "#8CB49058", "#7EA8844C", "#EAFFFBF0" },
                    new double[] { 0.0, 0.30, 0.72, 1.0 });
                SetColorBrush(res, "SegmentTrackBgBrush", "#1B8F6A2E");
                SetColorBrush(res, "NeutralBadgeBgBrush", "#197A5820");
            }
        }

        private static void ApplyLiquidGlassAccentBrushes(ResourceDictionary res, bool effectiveDark, AccentPaletteInfo pal)
        {
            if (effectiveDark)
            {
                // Frosted translucent glacial crystal accent (top specular sheen + misty ice refraction)
                SetLinearGradientBrush(res, "AccentBrush", new Point(0, 0), new Point(0, 1),
                    new string[] { "#E6F0FAFF", "#D0A6D6FC", "#C686C0EE", "#D89CD0F8" },
                    new double[] { 0.0, 0.26, 0.78, 1.0 });
                SetLinearGradientBrush(res, "AccentHoverBrush", new Point(0, 0), new Point(0, 1),
                    new string[] { "#F2FAFDFF", "#DEBBE2FE", "#D49ACDF5", "#E4B2DDFC" },
                    new double[] { 0.0, 0.26, 0.78, 1.0 });
                SetLinearGradientBrush(res, "AccentPressedBrush", new Point(0, 0), new Point(0, 1),
                    new string[] { "#CC94C2EA", "#C078B0E0", "#CC8ABEEB" },
                    new double[] { 0.0, 0.50, 1.0 });
                SetLinearGradientBrush(res, "InfoBgBrush", new Point(0, 0), new Point(0, 1),
                    new string[] { "#50E2F2FF", "#2E96CCF8", "#226AA8E0" },
                    new double[] { 0.0, 0.32, 1.0 });
                SetLinearGradientBrush(res, "AccentSoftBorderBrush", new Point(0, 0), new Point(1, 1),
                    new string[] { "#B8FFFFFF", "#6E9AD0FA", "#96DEF0FF" },
                    new double[] { 0.0, 0.45, 1.0 });
                SetLinearGradientBrush(res, "AccentGlassRimBrush", new Point(0, 0), new Point(1, 1),
                    new string[] { "#B4FFFFFF", "#3AD6EEFF", "#76ECFAFF" },
                    new double[] { 0.0, 0.45, 1.0 });
            }
            else
            {
                // Specular glacial sapphire liquid-glass accent for Light mode (vertical glossy depth + crystalline rim, every stop >=4.8:1 white text over white)
                SetLinearGradientBrush(res, "AccentBrush", new Point(0, 0), new Point(0, 1),
                    new string[] { "#F22F6BA8", "#F0255A94", "#F41B497D", "#F02D66A2" },
                    new double[] { 0.0, 0.24, 0.76, 1.0 });
                SetLinearGradientBrush(res, "AccentHoverBrush", new Point(0, 0), new Point(0, 1),
                    new string[] { "#F3326FAA", "#F02B639F", "#F3215288", "#F0336EA9" },
                    new double[] { 0.0, 0.24, 0.76, 1.0 });
                SetLinearGradientBrush(res, "AccentPressedBrush", new Point(0, 0), new Point(0, 1),
                    new string[] { "#F324568B", "#F51A4474", "#F3225285" },
                    new double[] { 0.0, 0.50, 1.0 });
                SetLinearGradientBrush(res, "InfoBgBrush", new Point(0, 0), new Point(0, 1),
                    new string[] { "#56FFFFFF", "#2A4C84BC", "#1E35689E" },
                    new double[] { 0.0, 0.34, 1.0 });
                SetLinearGradientBrush(res, "AccentSoftBorderBrush", new Point(0, 0), new Point(1, 1),
                    new string[] { "#E8FFFFFF", "#824A80B8", "#C8B2D6F6" },
                    new double[] { 0.0, 0.45, 1.0 });
                SetLinearGradientBrush(res, "AccentGlassRimBrush", new Point(0, 0), new Point(1, 1),
                    new string[] { "#DCFFFFFF", "#44A8D8FF", "#96E4F4FF" },
                    new double[] { 0.0, 0.45, 1.0 });
            }
        }

        private static void ApplyCaramelAmberAccentBrushes(ResourceDictionary res, bool effectiveDark, AccentPaletteInfo pal)
        {
            if (effectiveDark)
            {
                // 焦糖琥珀（配焦糖布丁深底）：蜜金高光顶 -> 琥珀身 -> 暖金回弹，约 91-94% 微透磨砂 + 柔和琥珀光边
                SetLinearGradientBrush(res, "AccentBrush", new Point(0, 0), new Point(0, 1),
                    new string[] { "#F0FAD682", "#ECF3C163", "#E8E8A848", "#EEF3C468" },
                    new double[] { 0.0, 0.26, 0.78, 1.0 });
                SetLinearGradientBrush(res, "AccentHoverBrush", new Point(0, 0), new Point(0, 1),
                    new string[] { "#F6FDE092", "#F2F7CC70", "#EEF0B65A", "#F3F6D07A" },
                    new double[] { 0.0, 0.26, 0.78, 1.0 });
                SetLinearGradientBrush(res, "AccentPressedBrush", new Point(0, 0), new Point(0, 1),
                    new string[] { "#F0EAA63E", "#E8DC9432", "#E2CC7E26", "#EAD49432" },
                    new double[] { 0.0, 0.26, 0.78, 1.0 });
                SetLinearGradientBrush(res, "InfoBgBrush", new Point(0, 0), new Point(0, 1),
                    new string[] { "#3CEEB84E", "#26D6962E", "#1CB67218" },
                    new double[] { 0.0, 0.32, 1.0 });
                SetLinearGradientBrush(res, "AccentSoftBorderBrush", new Point(0, 0), new Point(1, 1),
                    new string[] { "#C8FFE2AE", "#7EE0A248", "#A8F8CC78" },
                    new double[] { 0.0, 0.45, 1.0 });
                SetLinearGradientBrush(res, "AccentGlassRimBrush", new Point(0, 0), new Point(1, 1),
                    new string[] { "#C8FFF1D4", "#6CF0BA62", "#98FFE0A6" },
                    new double[] { 0.0, 0.45, 1.0 });
            }
            else
            {
                // 焦糖琥珀（配奶油布丁浅底）：醇润金琥珀磨砂防融底 + 深咖字 + 琥珀奶雾信息底与暖琥珀边圈
                SetLinearGradientBrush(res, "AccentBrush", new Point(0, 0), new Point(0, 1),
                    new string[] { "#F2E8B453", "#ECD29233", "#E6C07820", "#EED18C2E" },
                    new double[] { 0.0, 0.26, 0.78, 1.0 });
                SetLinearGradientBrush(res, "AccentHoverBrush", new Point(0, 0), new Point(0, 1),
                    new string[] { "#F4F0BD62", "#F0DA9D40", "#EAD0852B", "#F2D79736" },
                    new double[] { 0.0, 0.26, 0.78, 1.0 });
                SetLinearGradientBrush(res, "AccentPressedBrush", new Point(0, 0), new Point(0, 1),
                    new string[] { "#F0D4942C", "#E4C67C1E", "#DCB86C14", "#E8CA8430" },
                    new double[] { 0.0, 0.26, 0.78, 1.0 });
                SetLinearGradientBrush(res, "InfoBgBrush", new Point(0, 0), new Point(0, 1),
                    new string[] { "#34E8AE46", "#20CC8C2C", "#18B8761C" },
                    new double[] { 0.0, 0.32, 1.0 });
                SetLinearGradientBrush(res, "AccentSoftBorderBrush", new Point(0, 0), new Point(1, 1),
                    new string[] { "#D8F0C882", "#A8CE882E", "#C8E4A44C" },
                    new double[] { 0.0, 0.45, 1.0 });
                SetLinearGradientBrush(res, "AccentGlassRimBrush", new Point(0, 0), new Point(1, 1),
                    new string[] { "#D8FFFDF4", "#90CC8C3A", "#B8EECA7C" },
                    new double[] { 0.0, 0.45, 1.0 });
            }
        }

        public static void LogCrash(Exception ex)
        {
            if (ex == null) return;
            try
            {
                lock (CrashLogLock)
                {
                    string dir = Path.Combine(SettingsStore.GetSettingsDirectory(), "logs");
                    Directory.CreateDirectory(dir);
                    string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
                    string filePath = Path.Combine(dir, "crash_" + stamp + ".log");
                    File.WriteAllText(filePath, ex.ToString(), Encoding.UTF8);

                    string[] existing = Directory.GetFiles(dir, "crash_*.log");
                    if (existing.Length > 20)
                    {
                        Array.Sort(existing, StringComparer.OrdinalIgnoreCase);
                        for (int i = 0; i < existing.Length - 20; i++)
                        {
                            try { File.Delete(existing[i]); } catch { }
                        }
                    }
                }
            }
            catch { }
        }
    }
}
