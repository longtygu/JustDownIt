using System.Windows;
using System.Windows.Media;

namespace JustDownIt.Desktop.Services;

public sealed record GradientPresetDefinition(
    string Id,
    string DisplayName,
    string RecommendedMode,
    double Angle,
    string WindowStartHex,
    string WindowEndHex,
    string TabStartHex,
    string TabEndHex,
    string TitleStartHex,
    string TitleEndHex,
    string CardStartHex,
    string CardEndHex)
{
    public Brush SwatchBrush =>
        (Brush?)GradientBrushBuilder.CreateLinearBrush(TitleStartHex, TitleEndHex, Angle)
        ?? (Brush?)GradientBrushBuilder.CreateLinearBrush(WindowStartHex, WindowEndHex, Angle)
        ?? Brushes.SlateBlue;
}

/// <summary>
/// Builds angle-accurate, frozen WPF LinearGradientBrush instances for the Per-Zone Gradient Studio
/// (Window Background, Tab/Sidebar Rail, Title Bar, and Card surfaces) plus 8 curated presets.
/// </summary>
public static class GradientBrushBuilder
{
    public static IReadOnlyList<GradientPresetDefinition> BuiltInPresets { get; } =
    [
        new(
            Id: "OceanDepth",
            DisplayName: "Ocean Depth",
            RecommendedMode: "Dark",
            Angle: 135,
            WindowStartHex: "#0B1220",
            WindowEndHex: "#132A4A",
            TabStartHex: "#101B33",
            TabEndHex: "#1B2E4B",
            TitleStartHex: "#0F3460",
            TitleEndHex: "#0284C7",
            CardStartHex: "#162238",
            CardEndHex: "#1E314D"),
        new(
            Id: "AuroraGlass",
            DisplayName: "Aurora Glass",
            RecommendedMode: "Dark",
            Angle: 135,
            WindowStartHex: "#0A1624",
            WindowEndHex: "#142B38",
            TabStartHex: "#0E1F2D",
            TabEndHex: "#12363A",
            TitleStartHex: "#0D9488",
            TitleEndHex: "#2563EB",
            CardStartHex: "#142433",
            CardEndHex: "#1B3340"),
        new(
            Id: "SunsetEmber",
            DisplayName: "Sunset Ember",
            RecommendedMode: "Dark",
            Angle: 120,
            WindowStartHex: "#1A1020",
            WindowEndHex: "#2D1426",
            TabStartHex: "#221329",
            TabEndHex: "#38182E",
            TitleStartHex: "#9D174D",
            TitleEndHex: "#EA580C",
            CardStartHex: "#26172E",
            CardEndHex: "#361E34"),
        new(
            Id: "RoyalVelvet",
            DisplayName: "Royal Velvet",
            RecommendedMode: "Dark",
            Angle: 135,
            WindowStartHex: "#100D1E",
            WindowEndHex: "#221642",
            TabStartHex: "#16112B",
            TabEndHex: "#2C1C52",
            TitleStartHex: "#4F46E5",
            TitleEndHex: "#9333EA",
            CardStartHex: "#1C1633",
            CardEndHex: "#2A204A"),
        new(
            Id: "CyberNeon",
            DisplayName: "Cyber Neon",
            RecommendedMode: "Dark",
            Angle: 90,
            WindowStartHex: "#090D16",
            WindowEndHex: "#1A1033",
            TabStartHex: "#0E1324",
            TabEndHex: "#1F153D",
            TitleStartHex: "#DB2777",
            TitleEndHex: "#0891B2",
            CardStartHex: "#141A2E",
            CardEndHex: "#211C3B"),
        new(
            Id: "EmeraldForest",
            DisplayName: "Emerald Forest",
            RecommendedMode: "Dark",
            Angle: 135,
            WindowStartHex: "#0A1814",
            WindowEndHex: "#143026",
            TabStartHex: "#0E221C",
            TabEndHex: "#183B2E",
            TitleStartHex: "#047857",
            TitleEndHex: "#0F766E",
            CardStartHex: "#132922",
            CardEndHex: "#1B3B30"),
        new(
            Id: "DaylightSky",
            DisplayName: "Daylight Sky",
            RecommendedMode: "Light",
            Angle: 135,
            WindowStartHex: "#EEF5FF",
            WindowEndHex: "#E0ECFF",
            TabStartHex: "#E2ECFA",
            TabEndHex: "#D4E4FA",
            TitleStartHex: "#2563EB",
            TitleEndHex: "#0EA5E9",
            CardStartHex: "#FFFFFF",
            CardEndHex: "#F1F6FE"),
        new(
            Id: "WarmSand",
            DisplayName: "Warm Sand",
            RecommendedMode: "Light",
            Angle: 135,
            WindowStartHex: "#FAF6F0",
            WindowEndHex: "#F2E8DC",
            TabStartHex: "#F3ECE1",
            TabEndHex: "#E8DAC7",
            TitleStartHex: "#C2410C",
            TitleEndHex: "#D97706",
            CardStartHex: "#FFFDF9",
            CardEndHex: "#F7EFE4")
    ];

    public static GradientPresetDefinition? FindPreset(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return BuiltInPresets.FirstOrDefault(p => string.Equals(p.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public static LinearGradientBrush? CreateLinearBrush(
        string? startHex,
        string? endHex,
        double angleDegrees,
        byte alpha = 255)
    {
        if (!AppearancePaletteBuilder.TryParseColor(startHex, out var startColor) ||
            !AppearancePaletteBuilder.TryParseColor(endHex, out var endColor))
        {
            return null;
        }

        var c1 = Color.FromArgb(alpha, startColor.R, startColor.G, startColor.B);
        var c2 = Color.FromArgb(alpha, endColor.R, endColor.G, endColor.B);
        var (startPt, endPt) = AngleToPoints(angleDegrees);

        var brush = new LinearGradientBrush(c1, c2, startPt, endPt);
        brush.Freeze();
        return brush;
    }

    public static Color ComputeBlendMidpointColor(string? startHex, string? endHex, Color fallback)
    {
        if (!AppearancePaletteBuilder.TryParseColor(startHex, out var c1) ||
            !AppearancePaletteBuilder.TryParseColor(endHex, out var c2))
        {
            return fallback;
        }

        return Color.FromRgb(
            (byte)((c1.R + c2.R) / 2),
            (byte)((c1.G + c2.G) / 2),
            (byte)((c1.B + c2.B) / 2));
    }

    public static (Point Start, Point End) AngleToPoints(double angleDegrees)
    {
        var normalized = ((angleDegrees % 360.0) + 360.0) % 360.0;
        var rad = normalized * Math.PI / 180.0;
        var dx = Math.Cos(rad) * 0.5;
        var dy = Math.Sin(rad) * 0.5;
        return (new Point(0.5 - dx, 0.5 - dy), new Point(0.5 + dx, 0.5 + dy));
    }
}
