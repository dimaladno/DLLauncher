using System;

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
    string SummaryRu);

/// <summary>
/// Detects CPU cores and available physical RAM on startup to automatically tune
/// particle count, blur fallback, and target FPS for low-end PCs.
/// </summary>
public static class HardwareProfileService
{
    public static HardwareProfile Detect()
    {
        var cores = Math.Max(1, Environment.ProcessorCount);
        var ramBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var ramGb = Math.Max(1.0, ramBytes / (1024.0 * 1024.0 * 1024.0));

        if (cores <= 4 || ramGb <= 6.0)
        {
            return new HardwareProfile(
                HardwareTier.LowEnd,
                cores,
                ramGb,
                RecommendedTargetFps: 15,
                RecommendLowEndMode: true,
                $"Слабый ПК ({cores} ядер, {ramGb:F1} ГБ ОЗУ) — авто-оптимизация (15 FPS, без блюра)");
        }

        if (cores <= 8 || ramGb <= 12.0)
        {
            return new HardwareProfile(
                HardwareTier.Balanced,
                cores,
                ramGb,
                RecommendedTargetFps: 30,
                RecommendLowEndMode: false,
                $"Средний ПК ({cores} ядер, {ramGb:F1} ГБ ОЗУ) — сбалансированный (30 FPS)");
        }

        return new HardwareProfile(
            HardwareTier.High,
            cores,
            ramGb,
            RecommendedTargetFps: 60,
            RecommendLowEndMode: false,
            $"Производительный ПК ({cores} ядер, {ramGb:F1} ГБ ОЗУ) — 60 FPS Ultra");
    }
}
