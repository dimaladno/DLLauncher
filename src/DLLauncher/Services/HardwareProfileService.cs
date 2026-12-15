using System;
using System.Runtime.InteropServices;

namespace DLLauncher.Services;

public enum HardwareTier
{
    LowEnd,
    Balanced,
    High
}

public sealed record HardwareProfile(
    HardwareTier Tier,
    int CpuCores,
    double TotalRamGb,
    int RecommendedTargetFps,
    bool RecommendLowEndMode,
    string SummaryRu,
    bool SystemReducedMotion = false);

/// <summary>
/// Detects CPU cores, available physical RAM, and OS Reduced Motion preference on startup
/// to automatically tune animations, blur fallback, and target FPS.
/// </summary>
public static class HardwareProfileService
{
    private const uint SpiGetClientAreaAnimation = 0x1042;

    [DllImport("user32.dll", SetLastError = false)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, out bool pvParam, uint fWinIni);

    public static bool IsSystemReducedMotionEnabled()
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            // pvParam == true means client-area animations are enabled; false means OS Reduced Motion is active
            if (SystemParametersInfo(SpiGetClientAreaAnimation, 0, out var animationsEnabled, 0))
                return !animationsEnabled;
        }
        catch { /* safe fallback */ }
        return false;
    }

    public static HardwareProfile Detect()
    {
        var cores = Math.Max(1, Environment.ProcessorCount);
        var ramBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var ramGb = Math.Max(1.0, ramBytes / (1024.0 * 1024.0 * 1024.0));
        var reducedMotion = IsSystemReducedMotionEnabled();

        if (cores <= 2 || ramGb <= 4.5)
        {
            return new HardwareProfile(
                HardwareTier.LowEnd,
                cores,
                ramGb,
                RecommendedTargetFps: 15,
                RecommendLowEndMode: true,
                $"Слабый ПК ({cores} ядер, {ramGb:F1} ГБ ОЗУ) — авто-оптимизация (15 FPS, без блюра)",
                reducedMotion);
        }

        if (cores <= 6 || ramGb <= 10.0)
        {
            return new HardwareProfile(
                HardwareTier.Balanced,
                cores,
                ramGb,
                RecommendedTargetFps: 30,
                RecommendLowEndMode: false,
                $"Средний ПК ({cores} ядер, {ramGb:F1} ГБ ОЗУ) — сбалансированный (30 FPS)",
                reducedMotion);
        }

        return new HardwareProfile(
            HardwareTier.High,
            cores,
            ramGb,
            RecommendedTargetFps: 60,
            RecommendLowEndMode: false,
            $"Производительный ПК ({cores} ядер, {ramGb:F1} ГБ ОЗУ) — 60 FPS Ultra",
            reducedMotion);
    }
}