using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace CnfLauncher;

internal enum GpuVendor
{
    Unknown,
    Amd,
    Nvidia,
    Intel
}

internal enum GpuTier
{
    Low,
    Entry,
    Mid,
    High,
    Ultra
}

internal sealed class HardwareProfile
{
    public string CpuName { get; init; } = "Unknown CPU";
    public int PhysicalCores { get; init; }
    public int LogicalCores { get; init; }
    public int PCores { get; init; }
    public int ECores { get; init; }
    public double RamGiB { get; init; }

    public string GpuName { get; init; } = "Unknown GPU";
    public GpuVendor Vendor { get; init; } = GpuVendor.Unknown;
    public double VramGiB { get; init; }
    public bool SupportsFsr4 { get; init; }
    public GpuTier Tier { get; init; } = GpuTier.Mid;
    public bool HasHybridGraphics { get; init; }

    public int DisplayWidth { get; init; } = 1920;
    public int DisplayHeight { get; init; } = 1080;
    public int DisplayRefreshHz { get; init; } = 60;
    public int DisplayScalePercent { get; init; } = 100;
    public bool IsUltrawide => DisplayHeight > 0 && ((double)DisplayWidth / DisplayHeight) >= 2.05;
    public bool Is4K => DisplayWidth >= 3840 && DisplayHeight >= 2160;

    public string ShortGpuLabel()
    {
        var g = GpuName
            .Replace("AMD Radeon ", "", StringComparison.OrdinalIgnoreCase)
            .Replace("NVIDIA GeForce ", "", StringComparison.OrdinalIgnoreCase)
            .Replace("Intel(R) ", "", StringComparison.OrdinalIgnoreCase)
            .Replace("(TM)", "", StringComparison.OrdinalIgnoreCase)
            .Replace("(R)", "", StringComparison.OrdinalIgnoreCase)
            .Trim();
        if (g.Length > 26) g = g[..26].TrimEnd();
        return VramGiB >= 1.0 ? $"{g} ({VramGiB:0} GB)" : g;
    }

    public string ShortCpuLabel()
    {
        var c = CpuName
            .Replace("13th Gen ", "", StringComparison.OrdinalIgnoreCase)
            .Replace("14th Gen ", "", StringComparison.OrdinalIgnoreCase)
            .Replace("12th Gen ", "", StringComparison.OrdinalIgnoreCase)
            .Replace("Intel(R) Core(TM) ", "Core ", StringComparison.OrdinalIgnoreCase)
            .Replace("AMD ", "", StringComparison.OrdinalIgnoreCase)
            .Replace("(TM)", "", StringComparison.OrdinalIgnoreCase)
            .Replace("(R)", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" Processor", "", StringComparison.OrdinalIgnoreCase);
        c = Regex.Replace(c, @"\s+", " ").Trim();
        return c;
    }

    public string CoreTopologySummary()
    {
        if (PCores > 0 && ECores > 0)
            return $"{PhysicalCores}C/{LogicalCores}T ({PCores}P+{ECores}E)";
        if (PhysicalCores > 0)
            return $"{PhysicalCores}C/{LogicalCores}T";
        return $"{LogicalCores}T";
    }

    public string UpscalerFamilyLabel(bool hasDlssDll)
    {
        if (Vendor == GpuVendor.Nvidia && hasDlssDll) return "DLSS";
        if (Vendor == GpuVendor.Amd && SupportsFsr4) return "FSR 4";
        return "FSR 3.1";
    }

    public string SummaryBlock()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"• GPU: {GpuName} ({VramGiB:0.#} GB VRAM)");
        sb.AppendLine($"• CPU: {ShortCpuLabel()} — {CoreTopologySummary()}");
        sb.AppendLine($"• RAM: {Math.Round(RamGiB):0} GB");
        var dispExtra = DisplayScalePercent > 100 ? $" ({DisplayScalePercent}% DPI)" : "";
        if (IsUltrawide) dispExtra += " [Ultrawide]";
        else if (Is4K) dispExtra += " [4K]";
        sb.AppendLine($"• Display: {DisplayWidth} × {DisplayHeight} @ {DisplayRefreshHz} Hz{dispExtra}");
        return sb.ToString().TrimEnd();
    }
}

internal sealed class AutoConfigPreset
{
    public string DisplayMode { get; init; } = "borderless";
    public string ConsoleProfile { get; init; } = "series-x";
    public string Resolution { get; init; } = "2560x1440";
    public string FrameRate { get; init; } = "40";
    public string UpscalerTag { get; init; } = "fsr:quality";
    public string FrameGenTag { get; init; } = "off";
    public string WaterPreset { get; init; } = "high";
    public string StreamingPreset { get; init; } = "auto";
    public string AntiLagTag { get; init; } = "0";
    public bool SharpTextures { get; init; } = true;
    public bool MotionBlur { get; init; } = false;
    public bool SkipIntro { get; init; } = true;
    public string UpscalerFriendly { get; init; } = "FSR 3.1 Quality";
    public List<string> Notes { get; init; } = new();

    public string SummaryBlock()
    {
        var dispLabel = DisplayMode switch
        {
            "fullscreen" => "Exclusive Fullscreen",
            "windowed" => "Windowed",
            _ => "Borderless Fullscreen"
        };
        var sb = new StringBuilder();
        sb.AppendLine($"• Console Profile: {(ConsoleProfile == "series-x" ? "Xbox Series X (16 GB)" : "Xbox Series S (Lighter)")}");
        sb.AppendLine($"• Display & Resolution: {Resolution} ({dispLabel})");
        sb.AppendLine($"• Upscaler: {UpscalerFriendly}");
        sb.AppendLine($"• Frame Rate Cap: {FrameRate} FPS");
        sb.AppendLine($"• Water & Reflections: {(WaterPreset == "high" ? "High + Native Water 4" : "Console Stock Default")}");
        sb.AppendLine($"• Streaming Workers (CPU): {(StreamingPreset == "low" ? "Low (2 Workers)" : "Auto (CPU/4 — Recommended)")}");
        sb.AppendLine($"• Crisp Textures (-0.5): {(SharpTextures ? "On" : "Off")}  |  Motion Blur: Off");
        if (Notes.Count > 0)
        {
            sb.AppendLine();
            foreach (var n in Notes)
                sb.AppendLine($"Note: {n}");
        }
        return sb.ToString().TrimEnd();
    }
}

internal static class HardwareAdvisor
{
    public static bool HasDlssDll(string cnfRoot)
    {
        try
        {
            return File.Exists(Path.Combine(cnfRoot, "bin", "dlss", "nvngx_dlss.dll"));
        }
        catch
        {
            return false;
        }
    }

    public static HardwareProfile Detect()
    {
        var cpuName = ReadCpuName();
        var (physCores, logCores, pCores, eCores) = DetectCpuTopology();
        var ramGiB = DetectRamGiB();
        var (gpuName, vendor, vramGiB, hasHybrid) = DetectBestGpu();
        var (dispW, dispH, dispHz, dispScale) = DetectPrimaryDisplay();

        var supportsFsr4 = AmdRunsFsr4(vendor, gpuName);
        var tier = ClassifyGpuTier(vendor, gpuName, vramGiB);

        return new HardwareProfile
        {
            CpuName = cpuName,
            PhysicalCores = physCores,
            LogicalCores = logCores,
            PCores = pCores,
            ECores = eCores,
            RamGiB = ramGiB,
            GpuName = gpuName,
            Vendor = vendor,
            VramGiB = vramGiB,
            SupportsFsr4 = supportsFsr4,
            Tier = tier,
            HasHybridGraphics = hasHybrid,
            DisplayWidth = dispW,
            DisplayHeight = dispH,
            DisplayRefreshHz = dispHz,
            DisplayScalePercent = dispScale
        };
    }

    public static AutoConfigPreset Recommend(HardwareProfile hw, bool hasDlssDll)
    {
        var notes = new List<string>();
        var unsupportedGpu = UnsupportedGpuReason(hw.Vendor, hw.GpuName);
        if (unsupportedGpu != null) notes.Add(unsupportedGpu);

        // 1. Console Profile: Series X requires >= ~14 GB VRAM and >= ~22 GB RAM
        var useSeriesX = hw.VramGiB >= 13.5 && hw.RamGiB >= 22.0;
        var consoleProfile = useSeriesX ? "series-x" : "series-s";
        if (!useSeriesX)
        {
            if (hw.VramGiB < 13.5)
                notes.Add($"Xbox Series S selected for {hw.VramGiB:0.#} GB VRAM to prevent VRAM/WaterTarget crashes.");
            else
                notes.Add($"Xbox Series S selected for {Math.Round(hw.RamGiB):0} GB system RAM headroom.");
        }

        // 2. Resolution & Display Mode matched to physical monitor + VRAM + GPU tier
        // Avoids 4K DPI/scaling bugs AND prevents setting a resolution bigger than the monitor.
        string resolution;
        string displayMode = "borderless";
        if (hw.Is4K)
        {
            if (useSeriesX && hw.Tier is GpuTier.Ultra or GpuTier.High)
            {
                // Native 4K output with upscaling fills the 4K panel 1:1 cleanly in Borderless without DPI/scaling bugs
                resolution = "3840x2160";
                displayMode = "borderless";
            }
            else if (hw.Tier >= GpuTier.Mid && hw.VramGiB >= 11.0)
            {
                resolution = "2560x1440";
                displayMode = "fullscreen";
                notes.Add("4K monitor + <16 GB VRAM: set 1440p Exclusive Fullscreen to fill your 4K screen cleanly while staying safe on VRAM.");
            }
            else
            {
                resolution = "1920x1080";
                displayMode = "fullscreen";
                notes.Add("4K monitor + 8 GB VRAM: set 1080p Exclusive Fullscreen for clean 2x integer scaling without 4K VRAM overhead.");
            }
        }
        else if (hw.IsUltrawide && hw.DisplayWidth >= 5120 && hw.DisplayHeight >= 1440 && useSeriesX && hw.Tier is GpuTier.Ultra or GpuTier.High)
        {
            resolution = "5120x1440";
            displayMode = "borderless";
        }
        else if (hw.IsUltrawide && hw.DisplayWidth >= 3440 && hw.DisplayHeight >= 1440 && useSeriesX && hw.Tier >= GpuTier.Mid)
        {
            resolution = "3440x1440";
            displayMode = "borderless";
        }
        else if (hw.DisplayHeight >= 1440 && hw.DisplayWidth >= 2560)
        {
            if (hw.Tier >= GpuTier.Mid)
            {
                resolution = "2560x1440";
                displayMode = "borderless";
            }
            else if (hw.Tier == GpuTier.Entry)
            {
                resolution = "1920x1080";
                displayMode = "fullscreen";
            }
            else
            {
                resolution = "1664x936";
                displayMode = "fullscreen";
            }
        }
        else if (hw.DisplayHeight >= 1080 && hw.DisplayWidth >= 1920)
        {
            resolution = hw.Tier == GpuTier.Low ? "1664x936" : "1920x1080";
            displayMode = resolution == "1920x1080" ? "borderless" : "fullscreen";
        }
        else
        {
            resolution = "1280x720";
            displayMode = "borderless";
        }

        if (hw.IsUltrawide)
        {
            if (resolution is "3440x1440" or "5120x1440")
                notes.Add($"Native ultrawide ({resolution}) enabled for your {hw.DisplayWidth}×{hw.DisplayHeight} display.");
            else
                notes.Add($"Ultrawide display ({hw.DisplayWidth}×{hw.DisplayHeight}) detected — using {resolution} for your GPU/VRAM tier (native 3440×1440 / 5120×1440 available in the Resolution dropdown).");
        }
        if (hw.DisplayScalePercent > 100 && hw.Is4K && resolution == "3840x2160")
            notes.Add($"Windows {hw.DisplayScalePercent}% DPI scaling detected on 4K display — matched native 3840×2160 output with upscaling.");

        // 3. Upscaler family & mode
        var useDlss = hw.Vendor == GpuVendor.Nvidia && hasDlssDll;
        var familyPrefix = useDlss ? "dlss" : "fsr";
        var familyLabel = hw.UpscalerFamilyLabel(hasDlssDll);

        string upMode = (hw.Tier, resolution) switch
        {
            (GpuTier.Ultra, "3840x2160" or "5120x1440") => "quality",
            (GpuTier.Ultra, _) => "native",
            (GpuTier.High, "3840x2160") => "performance",
            (GpuTier.High, "5120x1440") => "balanced",
            (GpuTier.High, "1920x1080") => "ultra quality",
            (GpuTier.High, _) => "quality",
            (GpuTier.Mid, "1920x1080") => "ultra quality",
            (GpuTier.Mid, "3440x1440") => "balanced",
            (GpuTier.Mid, _) => "quality",
            (GpuTier.Entry, "2560x1440") => "balanced",
            (GpuTier.Entry, _) => "quality",
            _ => "balanced"
        };

        var friendlyMode = upMode switch
        {
            "native" => hw.SupportsFsr4 && !useDlss ? "Native AA (100% + ML)" : "Native AA (100%)",
            "ultra quality" => "Ultra Quality (77%)",
            "quality" => "Quality (67%)",
            "balanced" => "Balanced (58%)",
            "performance" => "Performance (50%)",
            _ => upMode
        };

        // 4. Frame rate cap (respects monitor refresh rate too: 40 FPS shines on 120Hz+/VRR, 30 FPS is rock-steady on 60Hz/4K)
        var frameRate = (hw.Tier is GpuTier.Ultra or GpuTier.High) && resolution is not ("3840x2160" or "5120x1440") && hw.DisplayRefreshHz >= 75
            ? "40"
            : "30";

        // 5. Water & reflections
        var waterPreset = (hw.Tier is GpuTier.Ultra or GpuTier.High) && useSeriesX
            ? "high"
            : "default";

        // 6. CPU streaming workers
        var streamingPreset = hw.LogicalCores <= 8 ? "low" : "auto";
        if (hw.LogicalCores <= 8)
            notes.Add($"Low streaming workers (2) selected for {hw.LogicalCores}-thread CPU to avoid frame/audio hitching.");

        // 7. Helpful hardware notes
        if (hw.Vendor == GpuVendor.Amd && !hw.SupportsFsr4)
            notes.Add("Your AMD GPU automatically uses FSR 3.1 via the bundled FidelityFX runtime.");
        if (hw.Vendor == GpuVendor.Nvidia)
        {
            if (!hasDlssDll)
                notes.Add("Using bundled FSR 3.1 on NVIDIA (add bin\\dlss\\nvngx_dlss.dll if you prefer DLSS).");
            notes.Add("On NVIDIA GPUs, run 'larp.exe nv-profile --mb 2048' once from Admin PowerShell to prevent shader-heap crashes.");
        }
        if (hw.HasHybridGraphics)
            notes.Add("Multiple GPUs detected — ensure bin\\larp.exe is set to High Performance in Windows Graphics Settings.");
        if (hw.RamGiB > 0 && hw.RamGiB < 15.5)
            notes.Add("16 GB+ system RAM is strongly recommended — close browsers/background apps before playing.");

        return new AutoConfigPreset
        {
            DisplayMode = displayMode,
            ConsoleProfile = consoleProfile,
            Resolution = resolution,
            FrameRate = frameRate,
            UpscalerTag = $"{familyPrefix}:{upMode}",
            FrameGenTag = "off",
            WaterPreset = waterPreset,
            StreamingPreset = streamingPreset,
            AntiLagTag = "0",
            SharpTextures = hw.Tier >= GpuTier.Mid,
            MotionBlur = false,
            SkipIntro = true,
            UpscalerFriendly = $"{familyLabel} {friendlyMode}",
            Notes = notes
        };
    }

    public static string? CheckResolutionWarning(HardwareProfile hw, string configuredRes)
    {
        if (string.IsNullOrWhiteSpace(configuredRes) || hw.DisplayWidth <= 0 || hw.DisplayHeight <= 0)
            return null;
        var parts = configuredRes.Split('x', 'X');
        if (parts.Length == 2 && int.TryParse(parts[0], out var rw) && int.TryParse(parts[1], out var rh))
        {
            if (rw > hw.DisplayWidth || rh > hw.DisplayHeight)
                return $"Configured {rw}×{rh} exceeds your {hw.DisplayWidth}×{hw.DisplayHeight} monitor — click Auto to match your display.";
        }
        return null;
    }

    /// <summary>
    /// Whether AMD's FSR runtime the launcher downloads (FSR Upscaling 4.1.2, FSR SDK 2.4.0) runs FSR 4 on this GPU,
    /// as AMD's SDK release notes list it: RX 9000 and Radeon AI PRO (RDNA 4), RX 7000 (RDNA 3, since 4.1.1) and RX 6000
    /// (RDNA 2, since 4.1.2), and the Ryzen AI processors' Radeon graphics (Strix Halo 8040S/8050S/8060S, Strix Point
    /// 880M/890M). Others run FSR 3.1 from the same files.
    /// </summary>
    internal static bool AmdRunsFsr4(GpuVendor vendor, string gpuName)
    {
        if (vendor != GpuVendor.Amd) return false;
        var n = PlainGpuName(gpuName);
        return Regex.IsMatch(n, @"\bRX\s*(6\d\d\d|7\d\d\d|90\d\d)\b", RegexOptions.IgnoreCase)
            || Regex.IsMatch(n, @"\bRadeon\s+AI\s+PRO\s+R9\d\d\d\b", RegexOptions.IgnoreCase)
            || Regex.IsMatch(n, @"\bRadeon\s+(80[456]0S|8[89]0M)\b", RegexOptions.IgnoreCase);
    }

    /// <summary>
    /// Why this GPU cannot run larp, or null if it can. larp needs DirectX 12 Ultimate (hardware ray tracing,
    /// mesh shaders, Shader Model 6.6; docs/troubleshooting-and-crashes.md): NVIDIA RTX 20 or newer, AMD RX 6000
    /// or newer, Intel Arc. GTX cards, RX 5000 and older Radeons, and Intel UHD / Iris Xe graphics have none of it.
    /// </summary>
    /// <summary>The GPU name without "(R)" / "(TM)" marks, which Windows puts in ("Intel(R) Arc(TM) B580 Graphics").</summary>
    private static string PlainGpuName(string? gpuName) =>
        Regex.Replace(gpuName ?? "", @"\((R|TM)\)", " ", RegexOptions.IgnoreCase).Replace("  ", " ").Trim();

    internal static string? UnsupportedGpuReason(GpuVendor vendor, string gpuName)
    {
        var n = PlainGpuName(gpuName);
        bool unsupported = vendor switch
        {
            GpuVendor.Nvidia => Regex.IsMatch(n, @"\b(GTX|GT)\s*\d{3,4}\b", RegexOptions.IgnoreCase),
            GpuVendor.Amd => Regex.IsMatch(n, @"\bRX\s*(4\d\d|5\d\d|5\d\d\d)\b", RegexOptions.IgnoreCase)
                || Regex.IsMatch(n, @"\b(Vega|Radeon\s+VII|R[579]\s+\d{3})\b", RegexOptions.IgnoreCase),
            GpuVendor.Intel => Regex.IsMatch(n, @"\b(UHD|HD\s+Graphics|Iris)\b", RegexOptions.IgnoreCase)
                && !Regex.IsMatch(n, @"\bArc\b", RegexOptions.IgnoreCase),
            _ => false
        };
        return unsupported
            ? $"{n} is NOT supported: CNF-KittyGasm needs a DirectX 12 Ultimate GPU (hardware ray tracing, mesh shaders, " +
              "Shader Model 6.6) — NVIDIA RTX 20 series or newer, AMD Radeon RX 6000 or newer, or Intel Arc. " +
              "The game will most likely not start on this card; the safest settings below are only a fallback."
            : null;
    }

    internal static GpuTier ClassifyGpuTier(GpuVendor vendor, string gpuName, double vramGiB)
    {
        var n = PlainGpuName(gpuName);
        if (UnsupportedGpuReason(vendor, n) != null) return GpuTier.Low;
        if (vramGiB > 0 && vramGiB < 7.2) return GpuTier.Low;

        if (vendor == GpuVendor.Amd)
        {
            if (Regex.IsMatch(n, @"\b(9070\s*XT|7900\s*XTX|7900\s*XT)\b", RegexOptions.IgnoreCase))
                return GpuTier.Ultra;
            if (Regex.IsMatch(n, @"\b(9070|7900\s*GRE|7800\s*XT|6950\s*XT|6900\s*XT|6800\s*XT)\b", RegexOptions.IgnoreCase))
                return GpuTier.High;
            if (Regex.IsMatch(n, @"\b(9060\s*XT|7700\s*XT|6800|6750\s*XT|6700\s*XT)\b", RegexOptions.IgnoreCase))
                return vramGiB >= 11.5 ? GpuTier.Mid : GpuTier.Entry;
            if (Regex.IsMatch(n, @"\b(9060|7600|6700|6650|6600)\b", RegexOptions.IgnoreCase))
                return GpuTier.Entry;
        }
        else if (vendor == GpuVendor.Nvidia)
        {
            if (Regex.IsMatch(n, @"\bRTX\s*(5090|5080|5070\s*Ti|4090|4080|4070\s*Ti\s*Super)\b", RegexOptions.IgnoreCase))
                return GpuTier.Ultra;
            if (Regex.IsMatch(n, @"\bRTX\s*(5070|4070\s*Ti|4070\s*Super|3090|3080\s*Ti)\b", RegexOptions.IgnoreCase))
                return GpuTier.High;
            if (Regex.IsMatch(n, @"\bRTX\s*(4070|3080|3070|5060\s*Ti|4060\s*Ti)\b", RegexOptions.IgnoreCase))
                return vramGiB >= 11.5 ? GpuTier.Mid : GpuTier.Entry;
            if (Regex.IsMatch(n, @"\bRTX\s*(5060|4060|3060|2080|2070|2060)\b", RegexOptions.IgnoreCase))
                return GpuTier.Entry;
            if (Regex.IsMatch(n, @"\bRTX\s*(3050|2050)\b", RegexOptions.IgnoreCase))
                return GpuTier.Low;
        }
        else if (vendor == GpuVendor.Intel)
        {
            if (Regex.IsMatch(n, @"\bArc\s*(B580|A770)\b", RegexOptions.IgnoreCase) && vramGiB >= 11.5)
                return GpuTier.Mid;
            if (Regex.IsMatch(n, @"\bArc\s*(B570|A750|A580)\b", RegexOptions.IgnoreCase))
                return GpuTier.Entry;
            return GpuTier.Low;
        }

        // Generic VRAM fallback for newer/unlisted GPUs
        if (vramGiB >= 15.0) return GpuTier.High;
        if (vramGiB >= 11.0) return GpuTier.Mid;
        if (vramGiB >= 7.5) return GpuTier.Entry;
        return GpuTier.Low;
    }

    // ─────────────────────────── Native Detection ───────────────────────────

    private static string ReadCpuName()
    {
        try
        {
            var val = Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0",
                "ProcessorNameString",
                null) as string;
            if (!string.IsNullOrWhiteSpace(val))
                return Regex.Replace(val, @"\s+", " ").Trim();
        }
        catch { }
        return "Unknown CPU";
    }

    private static (int PhysicalCores, int LogicalCores, int PCores, int ECores) DetectCpuTopology()
    {
        var fallbackLogical = Environment.ProcessorCount;
        try
        {
            int len = 0;
            GetLogicalProcessorInformationEx(0 /* RelationProcessorCore */, IntPtr.Zero, ref len);
            if (len <= 0) return (0, fallbackLogical, 0, 0);

            var buf = Marshal.AllocHGlobal(len);
            try
            {
                if (!GetLogicalProcessorInformationEx(0, buf, ref len))
                    return (0, fallbackLogical, 0, 0);

                var cores = new List<(byte EffClass, int Threads)>();
                int offset = 0;
                while (offset + 32 <= len)
                {
                    int relationship = Marshal.ReadInt32(buf, offset);
                    int size = Marshal.ReadInt32(buf, offset + 4);
                    if (size <= 0 || offset + size > len) break;

                    if (relationship == 0) // RelationProcessorCore
                    {
                        byte effClass = Marshal.ReadByte(buf, offset + 9);
                        ushort groupCount = (ushort)Marshal.ReadInt16(buf, offset + 30);
                        int threads = 0;
                        int gOff = offset + 32;
                        for (int g = 0; g < groupCount && gOff + 16 <= offset + size; g++)
                        {
                            ulong mask = (ulong)Marshal.ReadInt64(buf, gOff);
                            threads += BitOperations.PopCount(mask);
                            gOff += 16;
                        }
                        cores.Add((effClass, Math.Max(1, threads)));
                    }
                    offset += size;
                }

                if (cores.Count == 0)
                    return (0, fallbackLogical, 0, 0);

                int phys = cores.Count;
                int log = cores.Sum(c => c.Threads);
                var distinctClasses = cores.Select(c => c.EffClass).Distinct().Count();
                if (distinctClasses > 1)
                {
                    byte maxEff = cores.Max(c => c.EffClass);
                    int pCores = cores.Count(c => c.EffClass == maxEff);
                    int eCores = phys - pCores;
                    return (phys, log, pCores, eCores);
                }
                return (phys, log, 0, 0);
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
        catch
        {
            return (0, fallbackLogical, 0, 0);
        }
    }

    private static double DetectRamGiB()
    {
        try
        {
            var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref status))
                return status.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
        }
        catch { }
        return 0;
    }

    private static (int Width, int Height, int RefreshHz, int ScalePercent) DetectPrimaryDisplay()
    {
        int scalePct = 100;
        try
        {
            uint dpi = GetDpiForSystem();
            if (dpi >= 96) scalePct = (int)Math.Round(dpi * 100.0 / 96.0);
        }
        catch { }

        try
        {
            var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
            if (EnumDisplaySettingsW(null, -1 /* ENUM_CURRENT_SETTINGS */, ref dm) && dm.dmPelsWidth > 0 && dm.dmPelsHeight > 0)
            {
                return (dm.dmPelsWidth, dm.dmPelsHeight, dm.dmDisplayFrequency > 0 ? dm.dmDisplayFrequency : 60, scalePct);
            }
        }
        catch { }
        return (1920, 1080, 60, scalePct);
    }

    private static (string Name, GpuVendor Vendor, double VramGiB, bool HasHybrid) DetectBestGpu()
    {
        IntPtr factory = IntPtr.Zero;
        try
        {
            var iidFactory1 = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            int hr = CreateDXGIFactory1(in iidFactory1, out factory);
            if (hr < 0 || factory == IntPtr.Zero)
                return ("Unknown GPU", GpuVendor.Unknown, 0, false);

            var factoryVtbl = Marshal.ReadIntPtr(factory);
            var enumAdapters1Ptr = Marshal.ReadIntPtr(factoryVtbl, 12 * IntPtr.Size);
            var enumAdapters1 = Marshal.GetDelegateForFunctionPointer<EnumAdapters1Delegate>(enumAdapters1Ptr);

            var hwAdapters = new List<(string Name, GpuVendor Vendor, ulong VramBytes)>();
            for (uint i = 0; i < 16; i++)
            {
                int ehr = enumAdapters1(factory, i, out var adapter);
                if (ehr < 0 || adapter == IntPtr.Zero) break;

                try
                {
                    var adapterVtbl = Marshal.ReadIntPtr(adapter);
                    var getDesc1Ptr = Marshal.ReadIntPtr(adapterVtbl, 10 * IntPtr.Size);
                    var getDesc1 = Marshal.GetDelegateForFunctionPointer<GetDesc1Delegate>(getDesc1Ptr);

                    if (getDesc1(adapter, out var desc) >= 0)
                    {
                        const uint DXGI_ADAPTER_FLAG_SOFTWARE = 2;
                        if ((desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0)
                            continue;

                        var vendor = desc.VendorId switch
                        {
                            0x1002 => GpuVendor.Amd,
                            0x10DE => GpuVendor.Nvidia,
                            0x8086 => GpuVendor.Intel,
                            _ => GpuVendor.Unknown
                        };
                        var name = (desc.Description ?? "").Trim();
                        if (string.IsNullOrEmpty(name)) continue;
                        hwAdapters.Add((name, vendor, desc.DedicatedVideoMemory.ToUInt64()));
                    }
                }
                finally
                {
                    Marshal.Release(adapter);
                }
            }

            if (hwAdapters.Count == 0)
                return ("Unknown GPU", GpuVendor.Unknown, 0, false);

            // Pick adapter with highest dedicated VRAM (discrete GPU always wins over iGPU)
            var best = hwAdapters
                .OrderByDescending(a => a.VramBytes)
                .ThenByDescending(a => a.Vendor is GpuVendor.Amd or GpuVendor.Nvidia ? 1 : 0)
                .First();

            bool hasHybrid = hwAdapters.Count > 1
                && hwAdapters.Any(a => a.VramBytes < 2UL * 1024 * 1024 * 1024);

            return (best.Name, best.Vendor, best.VramBytes / (1024.0 * 1024.0 * 1024.0), hasHybrid);
        }
        catch
        {
            return ("Unknown GPU", GpuVendor.Unknown, 0, false);
        }
        finally
        {
            if (factory != IntPtr.Zero)
                Marshal.Release(factory);
        }
    }

    // ─────────────────────────── Win32 / DXGI P/Invoke ───────────────────────────

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(in Guid riid, out IntPtr ppFactory);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAdapters1Delegate(IntPtr factory, uint adapter, out IntPtr ppAdapter);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDesc1Delegate(IntPtr adapter, out DXGI_ADAPTER_DESC1 pDesc);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DXGI_ADAPTER_DESC1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public UIntPtr DedicatedVideoMemory;
        public UIntPtr DedicatedSystemMemory;
        public UIntPtr SharedSystemMemory;
        public long AdapterLuid;
        public uint Flags;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLogicalProcessorInformationEx(int relationshipType, IntPtr buffer, ref int returnedLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettingsW(string? lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODEW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public uint dmDisplayFlags;
        public int dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }
}
