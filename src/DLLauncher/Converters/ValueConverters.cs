using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using DLLauncher.Models;

namespace DLLauncher.Converters;

public static class LauncherConverters
{
    public static readonly IValueConverter SeverityToBrush =
        new FuncValueConverter<WarningSeverity, IBrush>(severity => severity switch
        {
            WarningSeverity.Error => new SolidColorBrush(Color.Parse("#FF5C7A")),
            WarningSeverity.Warning => new SolidColorBrush(Color.Parse("#FBBF24")),
            _ => new SolidColorBrush(Color.Parse("#38E1FF"))
        });

    public static readonly IValueConverter ServerStatusToBrush =
        new FuncValueConverter<ServerStatus, IBrush>(status => status switch
        {
            ServerStatus.Running => new SolidColorBrush(Color.Parse("#4ADE80")),
            ServerStatus.Starting or ServerStatus.Preparing or ServerStatus.Stopping => new SolidColorBrush(Color.Parse("#FBBF24")),
            ServerStatus.Error => new SolidColorBrush(Color.Parse("#FF5C7A")),
            _ => new SolidColorBrush(Color.Parse("#8A93B0"))
        });

    public static readonly IValueConverter LoaderToBadgeBrush =
        new FuncValueConverter<LoaderType, IBrush>(loader => loader switch
        {
            LoaderType.Vanilla => new SolidColorBrush(Color.Parse("#4ADE80")),
            LoaderType.OptiFine => new SolidColorBrush(Color.Parse("#FF5C7A")),
            LoaderType.Fabric => new SolidColorBrush(Color.Parse("#E5C07B")),
            LoaderType.Forge => new SolidColorBrush(Color.Parse("#60A5FA")),
            LoaderType.NeoForge => new SolidColorBrush(Color.Parse("#FB923C")),
            LoaderType.Quilt => new SolidColorBrush(Color.Parse("#C084FC")),
            LoaderType.LiteLoader => new SolidColorBrush(Color.Parse("#38E1FF")),
            _ => new SolidColorBrush(Color.Parse("#8A93B0"))
        });

    public static readonly IValueConverter BoolToOpacity =
        new FuncValueConverter<bool, double>(enabled => enabled ? 1.0 : 0.48);

    public static readonly IValueConverter InverseBool =
        new FuncValueConverter<bool, bool>(value => !value);

    public static readonly IValueConverter IntGreaterThanZero =
        new FuncValueConverter<int, bool>(value => value > 0);

    public static readonly IValueConverter RamMbToGbLabel =
        new FuncValueConverter<int, string>(mb => $"{mb / 1024.0:F1} GB ({mb} MB)");

    public static readonly IValueConverter PercentToText =
        new FuncValueConverter<double, string>(pct => $"{pct:F0}%");

    public static readonly IValueConverter IntToDecimal = new IntDecimalTwoWayConverter();

    public static readonly IValueConverter AccountTypeToBrush =
        new FuncValueConverter<AccountType, IBrush>(type => type switch
        {
            AccountType.Microsoft => new SolidColorBrush(Color.Parse("#34D399")),
            AccountType.ElyBy => new SolidColorBrush(Color.Parse("#38BDF8")),
            AccountType.CustomAuthlib => new SolidColorBrush(Color.Parse("#FBBF24")),
            _ => new SolidColorBrush(Color.Parse("#A78BFA"))
        });

    public static readonly IValueConverter HexToBrush =
        new FuncValueConverter<string?, IBrush>(hex =>
        {
            if (!string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex, out var c))
                return new SolidColorBrush(c);
            return new SolidColorBrush(Color.Parse("#3B82F6"));
        });

    public static readonly IValueConverter HexToSoftBrush =
        new FuncValueConverter<string?, IBrush>(hex =>
        {
            if (!string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex, out var c))
                return new SolidColorBrush(Color.FromArgb(34, c.R, c.G, c.B));
            return new SolidColorBrush(Color.FromArgb(34, 59, 130, 246));
        });

    public static readonly IValueConverter HexToBorderBrush =
        new FuncValueConverter<string?, IBrush>(hex =>
        {
            if (!string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex, out var c))
                return new SolidColorBrush(Color.FromArgb(95, c.R, c.G, c.B));
            return new SolidColorBrush(Color.FromArgb(95, 59, 130, 246));
        });

    public static readonly IValueConverter RamMbShortLabel =
        new FuncValueConverter<int, string>(mb => $"{mb / 1024.0:0.#} ГБ RAM");

    private sealed class IntDecimalTwoWayConverter : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
            => value is int i ? (decimal?)i : 0m;

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => value is decimal d ? (int)Math.Round(d) : 0;
    }
}
