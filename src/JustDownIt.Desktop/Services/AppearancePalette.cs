using System.Windows;
using System.Windows.Media;

namespace JustDownIt.Desktop.Services;

public enum OsChromeStyle
{
    Fluent,
    Win10Fluent,
    WinXP,
    WinXPOlive,
    WinXPRoyale,
    Win7Aero,
    Win8Metro,
    Win98Classic,
    MacOsAqua,
    MacOsGraphite,
    AppleLiquidGlass,
    GnomeAdwaita,
    KdeBreeze,
    UbuntuYaru,
    KaliXfce,
    BraunTactile,
    IndigoBento,
    CyanOutline,
    PlumSunset,
    ObsidianCobalt,
    OrchidSlate
}

public sealed record ThemePresetDefinition(
    string Id,
    string DisplayName,
    string Description,
    string RecommendedMode,
    string DarkSurfaceHex,
    string DarkPanelHex,
    string DarkCardHex,
    string DarkCardInnerHex,
    string LightSurfaceHex,
    string LightPanelHex,
    string LightCardHex,
    string LightCardInnerHex,
    string AccentHex,
    string ProgressHex,
    double CardCornerRadius,
    double ButtonCornerRadius,
    string RecommendedBackdrop,
    string Category = "Style",
    OsChromeStyle ChromeStyle = OsChromeStyle.Fluent,
    string RecommendedFont = "Segoe UI",
    string DarkTitleBarStartHex = "#1B1D22",
    string DarkTitleBarEndHex = "#1B1D22",
    string LightTitleBarStartHex = "#F3F4F7",
    string LightTitleBarEndHex = "#F3F4F7",
    string TitleBarTextDarkHex = "#F3F6FC",
    string TitleBarTextLightHex = "#111827",
    bool HasGlossHighlight = false,
    bool HasClassicBevel = false)
{
    public string PickerLabel => $"[{Category}] {DisplayName}";

    public string ChromeBadgeLabel => ChromeStyle switch
    {
        OsChromeStyle.Win10Fluent => "Windows 10 Fluent (0px Chrome)",
        OsChromeStyle.WinXP => "Windows XP Luna Chrome",
        OsChromeStyle.WinXPOlive => "Windows XP Olive Chrome",
        OsChromeStyle.WinXPRoyale => "Windows XP Royale Chrome",
        OsChromeStyle.Win7Aero => "Windows 7 Aero Glass Chrome",
        OsChromeStyle.Win8Metro => "Windows 8 Metro Flat Chrome",
        OsChromeStyle.Win98Classic => "Windows 98 Classic 3D Chrome",
        OsChromeStyle.MacOsAqua => "macOS Traffic Lights (Left)",
        OsChromeStyle.MacOsGraphite => "macOS Graphite Traffic Lights",
        OsChromeStyle.AppleLiquidGlass => "Apple Liquid Glass (macOS 26)",
        OsChromeStyle.GnomeAdwaita => "GNOME Adwaita HeaderBar",
        OsChromeStyle.KdeBreeze => "KDE Plasma Breeze Header",
        OsChromeStyle.UbuntuYaru => "Ubuntu Yaru HeaderBar",
        OsChromeStyle.KaliXfce => "Kali Linux XFCE Tactical Header",
        OsChromeStyle.BraunTactile => "Braun / TE Tactile Studio",
        OsChromeStyle.IndigoBento => "Indigo Bento Smarthome",
        OsChromeStyle.CyanOutline => "Cyan Outline Clean IoT",
        OsChromeStyle.PlumSunset => "Plum Sunset ASO Glass",
        OsChromeStyle.ObsidianCobalt => "Obsidian Cobalt Carbon",
        OsChromeStyle.OrchidSlate => "Orchid Slate Midnight Glow",
        _ => "Windows 11 Fluent Chrome"
    };
}

public sealed record AppearancePalette(
    Color WindowSurface,
    Color Panel,
    Color Card,
    Color CardInner,
    Color CardBorder,
    Color Accent,
    Color ProgressFill = default,
    Color TitleBarStart = default,
    Color TitleBarEnd = default,
    Color TitleBarText = default,
    OsChromeStyle ChromeStyle = OsChromeStyle.Fluent,
    bool HasGlossHighlight = false,
    bool HasClassicBevel = false)
{
    public Color EffectiveProgressFill => ProgressFill.A == 0 ? Accent : ProgressFill;
    public Color EffectiveTitleBarStart => TitleBarStart.A == 0 ? Panel : TitleBarStart;
    public Color EffectiveTitleBarEnd => TitleBarEnd.A == 0 ? EffectiveTitleBarStart : TitleBarEnd;
    public Color EffectiveTitleBarText => TitleBarText.A == 0 ? Colors.White : TitleBarText;
}

/// <summary>
/// Builds cohesive Light/Dark surface, panel, card, border, accent, progress, and authentic OS titlebar
/// chrome palettes across 24 built-in OS skins and curated developer themes.
/// </summary>
public static class AppearancePaletteBuilder
{
    public static IReadOnlyList<ThemePresetDefinition> BuiltInPresets { get; } =
    [
        // ==================== 14 AUTHENTIC OS SKINS ====================
        new(
            Id: "Default",
            DisplayName: "Windows 11 — Fluent",
            Description: "Giao diện Windows 11 hiện đại cân bằng với Royal Blue",
            RecommendedMode: "Dark",
            DarkSurfaceHex: "#1B1D22",
            DarkPanelHex: "#22252C",
            DarkCardHex: "#2A2D35",
            DarkCardInnerHex: "#33373F",
            LightSurfaceHex: "#F3F4F7",
            LightPanelHex: "#FAFAFC",
            LightCardHex: "#FFFFFF",
            LightCardInnerHex: "#F2F4F8",
            AccentHex: "#2563EB",
            ProgressHex: "#38BDF8",
            CardCornerRadius: 10,
            ButtonCornerRadius: 8,
            RecommendedBackdrop: "None",
            Category: "OS Skin",
            ChromeStyle: OsChromeStyle.Fluent,
            RecommendedFont: "Segoe UI",
            DarkTitleBarStartHex: "#1B1D22",
            DarkTitleBarEndHex: "#1B1D22",
            LightTitleBarStartHex: "#F3F4F7",
            LightTitleBarEndHex: "#F3F4F7",
            TitleBarTextDarkHex: "#F3F6FC",
            TitleBarTextLightHex: "#111827"),

        new(
            Id: "Win10",
            DisplayName: "Windows 10 — Fluent Classic",
            Description: "Khung cửa sổ góc sắc 0px chuẩn Windows 10, nút điều khiển 46px phẳng, thẻ bo nhẹ 2px & xanh #0078D7",
            RecommendedMode: "Dark",
            DarkSurfaceHex: "#171717",
            DarkPanelHex: "#1F1F1F",
            DarkCardHex: "#262626",
            DarkCardInnerHex: "#303030",
            LightSurfaceHex: "#F3F3F3",
            LightPanelHex: "#F9F9F9",
            LightCardHex: "#FFFFFF",
            LightCardInnerHex: "#E8E8E8",
            AccentHex: "#0078D7",
            ProgressHex: "#0099BC",
            CardCornerRadius: 2,
            ButtonCornerRadius: 2,
            RecommendedBackdrop: "Acrylic",
            Category: "OS Skin",
            ChromeStyle: OsChromeStyle.Win10Fluent,
            RecommendedFont: "Segoe UI",
            DarkTitleBarStartHex: "#000000",
            DarkTitleBarEndHex: "#0A0A0A",
            LightTitleBarStartHex: "#FFFFFF",
            LightTitleBarEndHex: "#F7F7F7",
            TitleBarTextDarkHex: "#FFFFFF",
            TitleBarTextLightHex: "#111111"),

        new(
            Id: "WinXP",
            DisplayName: "Windows XP — Luna Blue",
            Description: "Thanh tiêu đề xanh dương bóng huyền thoại, nút X đỏ viền trắng, nền kem #ECE9D8 & font Tahoma",
            RecommendedMode: "Light",
            DarkSurfaceHex: "#172030",
            DarkPanelHex: "#1C2940",
            DarkCardHex: "#22324F",
            DarkCardInnerHex: "#2B3F63",
            LightSurfaceHex: "#ECE9D8",
            LightPanelHex: "#F3F1E5",
            LightCardHex: "#FCFBF7",
            LightCardInnerHex: "#E3DFC8",
            AccentHex: "#0054E3",
            ProgressHex: "#25B52A",
            CardCornerRadius: 4,
            ButtonCornerRadius: 3,
            RecommendedBackdrop: "None",
            Category: "OS Skin",
            ChromeStyle: OsChromeStyle.WinXP,
            RecommendedFont: "Tahoma",
            DarkTitleBarStartHex: "#083194",
            DarkTitleBarEndHex: "#1F64D6",
            LightTitleBarStartHex: "#0054E3",
            LightTitleBarEndHex: "#3D95FF",
            TitleBarTextDarkHex: "#FFFFFF",
            TitleBarTextLightHex: "#FFFFFF",
            HasGlossHighlight: true),

        new(
            Id: "WinXPOlive",
            DisplayName: "Windows XP — Olive Green",
            Description: "Phiên bản Windows XP Homestead Olive xanh rêu ấm cổ điển & nút đóng đỏ cam",
            RecommendedMode: "Light",
            DarkSurfaceHex: "#1C2118",
            DarkPanelHex: "#242B1E",
            DarkCardHex: "#2D3626",
            DarkCardInnerHex: "#384330",
            LightSurfaceHex: "#F1EFE2",
            LightPanelHex: "#F6F4EA",
            LightCardHex: "#FDFCF8",
            LightCardInnerHex: "#E4E2CC",
            AccentHex: "#7A8C4B",
            ProgressHex: "#62A936",
            CardCornerRadius: 4,
            ButtonCornerRadius: 3,
            RecommendedBackdrop: "None",
            Category: "OS Skin",
            ChromeStyle: OsChromeStyle.WinXPOlive,
            RecommendedFont: "Tahoma",
            DarkTitleBarStartHex: "#4D5C2B",
            DarkTitleBarEndHex: "#718445",
            LightTitleBarStartHex: "#879A5A",
            LightTitleBarEndHex: "#B1C185",
            TitleBarTextDarkHex: "#FFFFFF",
            TitleBarTextLightHex: "#FFFFFF",
            HasGlossHighlight: true),

        new(
            Id: "WinXPRoyale",
            DisplayName: "Windows XP — Royale Energy",
            Description: "Giao diện Windows XP Media Center Edition xanh sapphire bóng mượt",
            RecommendedMode: "Light",
            DarkSurfaceHex: "#141D2E",
            DarkPanelHex: "#1A273D",
            DarkCardHex: "#22324F",
            DarkCardInnerHex: "#2B3E61",
            LightSurfaceHex: "#EBEFF5",
            LightPanelHex: "#F3F6FA",
            LightCardHex: "#FFFFFF",
            LightCardInnerHex: "#DCE5F2",
            AccentHex: "#1B56BE",
            ProgressHex: "#1FA643",
            CardCornerRadius: 5,
            ButtonCornerRadius: 4,
            RecommendedBackdrop: "None",
            Category: "OS Skin",
            ChromeStyle: OsChromeStyle.WinXPRoyale,
            RecommendedFont: "Tahoma",
            DarkTitleBarStartHex: "#0E2D6B",
            DarkTitleBarEndHex: "#2762C7",
            LightTitleBarStartHex: "#184CA8",
            LightTitleBarEndHex: "#4B86EC",
            TitleBarTextDarkHex: "#FFFFFF",
            TitleBarTextLightHex: "#FFFFFF",
            HasGlossHighlight: true),

        new(
            Id: "Aero",
            DisplayName: "Windows 7 — Aero Glass",
            Description: "Thanh tiêu đề ánh kính thủy tinh, cụm nút caption phát sáng & thanh tiến độ xanh ngọc Win 7",
            RecommendedMode: "Light",
            DarkSurfaceHex: "#17202A",
            DarkPanelHex: "#1E2B38",
            DarkCardHex: "#253445",
            DarkCardInnerHex: "#2F4257",
            LightSurfaceHex: "#EAF1F9",
            LightPanelHex: "#F3F8FD",
            LightCardHex: "#FFFFFF",
            LightCardInnerHex: "#DCE9F7",
            AccentHex: "#2E74C2",
            ProgressHex: "#06B025",
            CardCornerRadius: 5,
            ButtonCornerRadius: 3,
            RecommendedBackdrop: "Acrylic",
            Category: "OS Skin",
            ChromeStyle: OsChromeStyle.Win7Aero,
            RecommendedFont: "Segoe UI",
            DarkTitleBarStartHex: "#1C3550",
            DarkTitleBarEndHex: "#2F567E",
            LightTitleBarStartHex: "#9AC3EB",
            LightTitleBarEndHex: "#D5E8FA",
            TitleBarTextDarkHex: "#F4F9FF",
            TitleBarTextLightHex: "#0F243B",
            HasGlossHighlight: true),

        new(
            Id: "Win8Metro",
            DisplayName: "Windows 8 / 8.1 — Metro",
            Description: "Thiết kế phẳng hoàn toàn với góc vuông sắc cạnh 0px & thanh tiêu đề màu khối đậm",
            RecommendedMode: "Light",
            DarkSurfaceHex: "#141414",
            DarkPanelHex: "#1E1E1E",
            DarkCardHex: "#262626",
            DarkCardInnerHex: "#323232",
            LightSurfaceHex: "#F2F2F2",
            LightPanelHex: "#FAFAFA",
            LightCardHex: "#FFFFFF",
            LightCardInnerHex: "#E6E6E6",
            AccentHex: "#0078D7",
            ProgressHex: "#0099BC",
            CardCornerRadius: 0,
            ButtonCornerRadius: 0,
            RecommendedBackdrop: "None",
            Category: "OS Skin",
            ChromeStyle: OsChromeStyle.Win8Metro,
            RecommendedFont: "Segoe UI",
            DarkTitleBarStartHex: "#005A9E",
            DarkTitleBarEndHex: "#005A9E",
            LightTitleBarStartHex: "#0078D7",
            LightTitleBarEndHex: "#0078D7",
            TitleBarTextDarkHex: "#FFFFFF",
            TitleBarTextLightHex: "#FFFFFF"),

        new(
            Id: "Win98Classic",
            DisplayName: "Windows 98 / 2000 — Classic",
            Description: "Cổ điển bất hủ: nền xám #D4D0C8, viền nổi 3D bevel & thanh tiêu đề xanh đậm → xanh nhạt",
            RecommendedMode: "Light",
            DarkSurfaceHex: "#1F2226",
            DarkPanelHex: "#282C32",
            DarkCardHex: "#31363D",
            DarkCardInnerHex: "#3B414A",
            LightSurfaceHex: "#D4D0C8",
            LightPanelHex: "#DFDBD2",
            LightCardHex: "#E6E3DC",
            LightCardInnerHex: "#C9C5BC",
            AccentHex: "#0A246A",
            ProgressHex: "#0A246A",
            CardCornerRadius: 0,
            ButtonCornerRadius: 0,
            RecommendedBackdrop: "None",
            Category: "OS Skin",
            ChromeStyle: OsChromeStyle.Win98Classic,
            RecommendedFont: "Tahoma",
            DarkTitleBarStartHex: "#0A246A",
            DarkTitleBarEndHex: "#3A6EA5",
            LightTitleBarStartHex: "#0A246A",
            LightTitleBarEndHex: "#A6CAF0",
            TitleBarTextDarkHex: "#FFFFFF",
            TitleBarTextLightHex: "#FFFFFF",
            HasClassicBevel: true),

        new(
            Id: "MacOsAqua",
            DisplayName: "macOS — Aqua / Sonoma",
            Description: "Cụm 3 nút đèn giao thông (Đỏ/Vàng/Xanh) bên trái, tiêu đề căn giữa & bo tròn mềm chuẩn Apple",
            RecommendedMode: "Light",
            DarkSurfaceHex: "#1E1E1F",
            DarkPanelHex: "#262628",
            DarkCardHex: "#2D2D30",
            DarkCardInnerHex: "#38383C",
            LightSurfaceHex: "#F5F5F7",
            LightPanelHex: "#ECECEF",
            LightCardHex: "#FFFFFF",
            LightCardInnerHex: "#E5E5EA",
            AccentHex: "#007AFF",
            ProgressHex: "#0A84FF",
            CardCornerRadius: 12,
            ButtonCornerRadius: 8,
            RecommendedBackdrop: "Acrylic",
            Category: "OS Skin",
            ChromeStyle: OsChromeStyle.MacOsAqua,
            RecommendedFont: "Segoe UI Variable",
            DarkTitleBarStartHex: "#2B2B2D",
            DarkTitleBarEndHex: "#242426",
            LightTitleBarStartHex: "#F2F2F4",
            LightTitleBarEndHex: "#E5E5E8",
            TitleBarTextDarkHex: "#F5F5F7",
            TitleBarTextLightHex: "#1D1D1F"),

        new(
            Id: "MacOsGraphite",
            DisplayName: "macOS — Graphite Pro",
            Description: "Phong cách macOS Pro Studio với 3 nút đèn giao thông đơn sắc Graphite tinh tế",
            RecommendedMode: "Dark",
            DarkSurfaceHex: "#191A1D",
            DarkPanelHex: "#212327",
            DarkCardHex: "#282A30",
            DarkCardInnerHex: "#33363E",
            LightSurfaceHex: "#ECECEE",
            LightPanelHex: "#E3E4E8",
            LightCardHex: "#F9F9FB",
            LightCardInnerHex: "#DCDDE2",
            AccentHex: "#6E7A8A",
            ProgressHex: "#8E9AAF",
            CardCornerRadius: 11,
            ButtonCornerRadius: 7,
            RecommendedBackdrop: "None",
            Category: "OS Skin",
            ChromeStyle: OsChromeStyle.MacOsGraphite,
            RecommendedFont: "Segoe UI Variable",
            DarkTitleBarStartHex: "#25272C",
            DarkTitleBarEndHex: "#1F2024",
            LightTitleBarStartHex: "#E6E7EB",
            LightTitleBarEndHex: "#D8DAE0",
            TitleBarTextDarkHex: "#ECEEF2",
            TitleBarTextLightHex: "#23252A"),

        new(
            Id: "AppleLiquidGlass",
            DisplayName: "Apple — Liquid Glass (macOS 26)",
            Description: "Thiết kế kính lỏng trong suốt chuẩn Apple HIG / macOS 26: mờ Acrylic xuyên thấu, viền sáng specular, đèn giao thông bên trái & bo tròn mượt mà",
            RecommendedMode: "Light",
            DarkSurfaceHex: "#141822",
            DarkPanelHex: "#1C2230",
            DarkCardHex: "#242C3D",
            DarkCardInnerHex: "#2E384D",
            LightSurfaceHex: "#EAF0F8",
            LightPanelHex: "#F4F7FC",
            LightCardHex: "#FFFFFF",
            LightCardInnerHex: "#E9EFF7",
            AccentHex: "#007AFF",
            ProgressHex: "#38BDF8",
            CardCornerRadius: 16,
            ButtonCornerRadius: 12,
            RecommendedBackdrop: "Acrylic",
            Category: "OS Skin",
            ChromeStyle: OsChromeStyle.AppleLiquidGlass,
            RecommendedFont: "Segoe UI Variable",
            DarkTitleBarStartHex: "#242B3A",
            DarkTitleBarEndHex: "#181D29",
            LightTitleBarStartHex: "#F8FAFE",
            LightTitleBarEndHex: "#E7EEF8",
            TitleBarTextDarkHex: "#F5F7FA",
            TitleBarTextLightHex: "#1D1D1F",
            HasGlossHighlight: true),

        new(
            Id: "Adwaita",
            DisplayName: "Linux GNOME — Adwaita",
            Description: "Thanh tiêu đề Libadwaita căn giữa với nút đóng hình tròn và xanh GNOME chuẩn GTK4",
            RecommendedMode: "Dark",
            DarkSurfaceHex: "#242424",
            DarkPanelHex: "#2A2A2A",
            DarkCardHex: "#303030",
            DarkCardInnerHex: "#3A3A3A",
            LightSurfaceHex: "#FAFAFA",
            LightPanelHex: "#F0F0F0",
            LightCardHex: "#FFFFFF",
            LightCardInnerHex: "#E8E8E8",
            AccentHex: "#3584E4",
            ProgressHex: "#62A0EA",
            CardCornerRadius: 12,
            ButtonCornerRadius: 8,
            RecommendedBackdrop: "None",
            Category: "OS Skin",
            ChromeStyle: OsChromeStyle.GnomeAdwaita,
            RecommendedFont: "Segoe UI",
            DarkTitleBarStartHex: "#303030",
            DarkTitleBarEndHex: "#2A2A2A",
            LightTitleBarStartHex: "#EBEBEB",
            LightTitleBarEndHex: "#E2E2E2",
            TitleBarTextDarkHex: "#FFFFFF",
            TitleBarTextLightHex: "#2E3436"),

        new(
            Id: "Breeze",
            DisplayName: "Linux KDE — Breeze",
            Description: "KDE Plasma Breeze sắc nét với đường nhấn cyan dưới thanh tiêu đề",
            RecommendedMode: "Dark",
            DarkSurfaceHex: "#1B1E20",
            DarkPanelHex: "#232629",
            DarkCardHex: "#2A2E32",
            DarkCardInnerHex: "#31363B",
            LightSurfaceHex: "#EFF0F1",
            LightPanelHex: "#F7F8F9",
            LightCardHex: "#FCFCFC",
            LightCardInnerHex: "#E3E5E7",
            AccentHex: "#3DAEE9",
            ProgressHex: "#3DAEE9",
            CardCornerRadius: 5,
            ButtonCornerRadius: 4,
            RecommendedBackdrop: "None",
            Category: "OS Skin",
            ChromeStyle: OsChromeStyle.KdeBreeze,
            RecommendedFont: "Segoe UI",
            DarkTitleBarStartHex: "#232629",
            DarkTitleBarEndHex: "#232629",
            LightTitleBarStartHex: "#E3E5E7",
            LightTitleBarEndHex: "#E3E5E7",
            TitleBarTextDarkHex: "#EFF0F1",
            TitleBarTextLightHex: "#232629"),

        new(
            Id: "UbuntuYaru",
            DisplayName: "Ubuntu — Yaru",
            Description: "Đậm chất Ubuntu với nút đóng tròn màu cam #E95420 & tông than tím đặc trưng",
            RecommendedMode: "Dark",
            DarkSurfaceHex: "#221E22",
            DarkPanelHex: "#2C272C",
            DarkCardHex: "#352F35",
            DarkCardInnerHex: "#413A41",
            LightSurfaceHex: "#F7F7F7",
            LightPanelHex: "#EFEFEF",
            LightCardHex: "#FFFFFF",
            LightCardInnerHex: "#E6E1E5",
            AccentHex: "#E95420",
            ProgressHex: "#E95420",
            CardCornerRadius: 8,
            ButtonCornerRadius: 6,
            RecommendedBackdrop: "None",
            Category: "OS Skin",
            ChromeStyle: OsChromeStyle.UbuntuYaru,
            RecommendedFont: "Segoe UI",
            DarkTitleBarStartHex: "#2C242B",
            DarkTitleBarEndHex: "#241E24",
            LightTitleBarStartHex: "#2C242B",
            LightTitleBarEndHex: "#241E24",
            TitleBarTextDarkHex: "#FFFFFF",
            TitleBarTextLightHex: "#FFFFFF"),

        new(
            Id: "KaliLinux",
            DisplayName: "Kali Linux — XFCE Dragon",
            Description: "Phong cách Kali Linux XFCE với nền xanh-đen chiến thuật #0B0F17, viền xanh Kali #367BF0 & cyan #00C2FF",
            RecommendedMode: "Dark",
            DarkSurfaceHex: "#0B0F17",
            DarkPanelHex: "#111722",
            DarkCardHex: "#161E2E",
            DarkCardInnerHex: "#1E293D",
            LightSurfaceHex: "#EDF1F7",
            LightPanelHex: "#E3E9F2",
            LightCardHex: "#FFFFFF",
            LightCardInnerHex: "#D8E1EE",
            AccentHex: "#367BF0",
            ProgressHex: "#00C2FF",
            CardCornerRadius: 4,
            ButtonCornerRadius: 3,
            RecommendedBackdrop: "None",
            Category: "OS Skin",
            ChromeStyle: OsChromeStyle.KaliXfce,
            RecommendedFont: "Segoe UI",
            DarkTitleBarStartHex: "#0F172A",
            DarkTitleBarEndHex: "#162033",
            LightTitleBarStartHex: "#DCE4F0",
            LightTitleBarEndHex: "#CFD9E8",
            TitleBarTextDarkHex: "#E6F0FF",
            TitleBarTextLightHex: "#0F172A"),

        // ==================== 16 CURATED MODERN, BENTO & DEVELOPER STYLES ====================
        new(
            Id: "BraunTactile",
            DisplayName: "Braun / TE — Tactile Studio",
            Description: "Thiết kế phần cứng công nghiệp Dieter Rams / Teenage Engineering: nhôm anodized, bề mặt mịn & cam Safety Orange #F05819",
            RecommendedMode: "Light",
            DarkSurfaceHex: "#1A1B1E",
            DarkPanelHex: "#141518",
            DarkCardHex: "#23252A",
            DarkCardInnerHex: "#2B2E35",
            LightSurfaceHex: "#DCDDE0",
            LightPanelHex: "#D2D4D8",
            LightCardHex: "#F1F2F4",
            LightCardInnerHex: "#C7C9CE",
            AccentHex: "#F05819",
            ProgressHex: "#EA580C",
            CardCornerRadius: 6,
            ButtonCornerRadius: 4,
            RecommendedBackdrop: "None",
            Category: "Style",
            ChromeStyle: OsChromeStyle.BraunTactile,
            RecommendedFont: "Segoe UI Variable",
            DarkTitleBarStartHex: "#17181B",
            DarkTitleBarEndHex: "#141518",
            LightTitleBarStartHex: "#D5D7DB",
            LightTitleBarEndHex: "#CECFD4",
            TitleBarTextDarkHex: "#F1F2F4",
            TitleBarTextLightHex: "#1C1E22"),

        new(
            Id: "IndigoBento",
            DisplayName: "Indigo Bento — Smarthome",
            Description: "Thẻ Bento bo tròn mềm mại, nền trắng oải hương / xanh chàm sâu & thanh tiêu đề gradient Indigo-Royal nổi bật",
            RecommendedMode: "Light",
            DarkSurfaceHex: "#121426",
            DarkPanelHex: "#181B32",
            DarkCardHex: "#202442",
            DarkCardInnerHex: "#292E54",
            LightSurfaceHex: "#F5F6FC",
            LightPanelHex: "#ECEEF9",
            LightCardHex: "#FFFFFF",
            LightCardInnerHex: "#EDEFF8",
            AccentHex: "#6356E5",
            ProgressHex: "#4C6EF5",
            CardCornerRadius: 14,
            ButtonCornerRadius: 10,
            RecommendedBackdrop: "None",
            Category: "Style",
            ChromeStyle: OsChromeStyle.IndigoBento,
            RecommendedFont: "Segoe UI Variable",
            DarkTitleBarStartHex: "#4338CA",
            DarkTitleBarEndHex: "#2563EB",
            LightTitleBarStartHex: "#6D5CE7",
            LightTitleBarEndHex: "#4C6EF5",
            TitleBarTextDarkHex: "#FFFFFF",
            TitleBarTextLightHex: "#FFFFFF"),

        new(
            Id: "CyanOutline",
            DisplayName: "Cyan Outline — Clean IoT",
            Description: "Thẻ viền sắc nét theo phong cách Clean IoT, thanh tiêu đề gradient Cyan → Violet & cặp màu nhấn Cyan/Tím",
            RecommendedMode: "Light",
            DarkSurfaceHex: "#0E1621",
            DarkPanelHex: "#131F2E",
            DarkCardHex: "#182638",
            DarkCardInnerHex: "#203249",
            LightSurfaceHex: "#F8FAFD",
            LightPanelHex: "#EAF4FB",
            LightCardHex: "#FFFFFF",
            LightCardInnerHex: "#F1F4FA",
            AccentHex: "#097AB0",
            ProgressHex: "#8B5CF6",
            CardCornerRadius: 12,
            ButtonCornerRadius: 10,
            RecommendedBackdrop: "None",
            Category: "Style",
            ChromeStyle: OsChromeStyle.CyanOutline,
            RecommendedFont: "Segoe UI Variable",
            DarkTitleBarStartHex: "#0A6D9E",
            DarkTitleBarEndHex: "#6D46D6",
            LightTitleBarStartHex: "#0978AC",
            LightTitleBarEndHex: "#6D45D9",
            TitleBarTextDarkHex: "#FFFFFF",
            TitleBarTextLightHex: "#FFFFFF"),

        new(
            Id: "PlumSunset",
            DisplayName: "Plum Sunset — ASO Glass",
            Description: "Nền tím mận sâu cùng cụm đèn giao thông bên trái, điểm nhấn hồng Rose #D82D6C & cam hoàng hôn #FF9F68",
            RecommendedMode: "Dark",
            DarkSurfaceHex: "#160B26",
            DarkPanelHex: "#1E0F33",
            DarkCardHex: "#271540",
            DarkCardInnerHex: "#331D52",
            LightSurfaceHex: "#FBF7FC",
            LightPanelHex: "#F4EAF7",
            LightCardHex: "#FFFFFF",
            LightCardInnerHex: "#F1E4F6",
            AccentHex: "#D82D6C",
            ProgressHex: "#FF9F68",
            CardCornerRadius: 12,
            ButtonCornerRadius: 8,
            RecommendedBackdrop: "None",
            Category: "Style",
            ChromeStyle: OsChromeStyle.PlumSunset,
            RecommendedFont: "Segoe UI Variable",
            DarkTitleBarStartHex: "#221138",
            DarkTitleBarEndHex: "#31184E",
            LightTitleBarStartHex: "#F4E9F8",
            LightTitleBarEndHex: "#FCE8F2",
            TitleBarTextDarkHex: "#F8F2FC",
            TitleBarTextLightHex: "#261138"),

        new(
            Id: "ObsidianCobalt",
            DisplayName: "Obsidian Cobalt — Carbon Bento",
            Description: "Nền đen obsidian / trắng studio siêu gọn, đường viền mảnh chuẩn Carbon & xanh Cobalt điện #3B66FF",
            RecommendedMode: "Dark",
            DarkSurfaceHex: "#0E1014",
            DarkPanelHex: "#12141A",
            DarkCardHex: "#171920",
            DarkCardInnerHex: "#20232C",
            LightSurfaceHex: "#F6F7FA",
            LightPanelHex: "#EEF0F5",
            LightCardHex: "#FFFFFF",
            LightCardInnerHex: "#E8EBF2",
            AccentHex: "#3B66FF",
            ProgressHex: "#4A74FF",
            CardCornerRadius: 12,
            ButtonCornerRadius: 8,
            RecommendedBackdrop: "None",
            Category: "Style",
            ChromeStyle: OsChromeStyle.ObsidianCobalt,
            RecommendedFont: "Segoe UI Variable",
            DarkTitleBarStartHex: "#0E1014",
            DarkTitleBarEndHex: "#0E1014",
            LightTitleBarStartHex: "#FFFFFF",
            LightTitleBarEndHex: "#F6F7FA",
            TitleBarTextDarkHex: "#F4F6FA",
            TitleBarTextLightHex: "#0F1117"),

        new(
            Id: "OrchidSlate",
            DisplayName: "Orchid Slate — Midnight Glow",
            Description: "Nền xanh phiến đêm sâu kết hợp tiêu đề gradient Tím → Hồng rực rỡ cùng điểm nhấn Orchid & Cyan",
            RecommendedMode: "Dark",
            DarkSurfaceHex: "#202537",
            DarkPanelHex: "#262C42",
            DarkCardHex: "#2E354F",
            DarkCardInnerHex: "#38415F",
            LightSurfaceHex: "#F2F4FA",
            LightPanelHex: "#E7ECF7",
            LightCardHex: "#FFFFFF",
            LightCardInnerHex: "#ECEFF8",
            AccentHex: "#C42E91",
            ProgressHex: "#38BDF8",
            CardCornerRadius: 12,
            ButtonCornerRadius: 9,
            RecommendedBackdrop: "None",
            Category: "Style",
            ChromeStyle: OsChromeStyle.OrchidSlate,
            RecommendedFont: "Segoe UI Variable",
            DarkTitleBarStartHex: "#6E4ED6",
            DarkTitleBarEndHex: "#C2277B",
            LightTitleBarStartHex: "#6848CC",
            LightTitleBarEndHex: "#BA2273",
            TitleBarTextDarkHex: "#FFFFFF",
            TitleBarTextLightHex: "#FFFFFF"),

        new(
            Id: "Emerald",
            DisplayName: "Emerald",
            Description: "Than đá sâu kết hợp điểm nhấn ngọc lục bảo tươi sáng",
            RecommendedMode: "Dark",
            DarkSurfaceHex: "#181A19",
            DarkPanelHex: "#1E2220",
            DarkCardHex: "#242A27",
            DarkCardInnerHex: "#2C3430",
            LightSurfaceHex: "#F4F8F6",
            LightPanelHex: "#FAFDFB",
            LightCardHex: "#FFFFFF",
            LightCardInnerHex: "#EAF5EF",
            AccentHex: "#17A673",
            ProgressHex: "#3ECF8E",
            CardCornerRadius: 8,
            ButtonCornerRadius: 6,
            RecommendedBackdrop: "None",
            Category: "Style",
            ChromeStyle: OsChromeStyle.Fluent,
            DarkTitleBarStartHex: "#181A19",
            DarkTitleBarEndHex: "#181A19",
            LightTitleBarStartHex: "#F4F8F6",
            LightTitleBarEndHex: "#F4F8F6"),

        new(
            Id: "Nord",
            DisplayName: "Nord Frost",
            Description: "Xám băng Bắc Cực & xanh băng dịu mắt cho làm việc ban đêm",
            RecommendedMode: "Dark",
            DarkSurfaceHex: "#242933",
            DarkPanelHex: "#2E3440",
            DarkCardHex: "#353C4A",
            DarkCardInnerHex: "#3E4758",
            LightSurfaceHex: "#ECEFF4",
            LightPanelHex: "#F4F6FA",
            LightCardHex: "#FFFFFF",
            LightCardInnerHex: "#E5E9F0",
            AccentHex: "#5E81AC",
            ProgressHex: "#88C0D0",
            CardCornerRadius: 10,
            ButtonCornerRadius: 8,
            RecommendedBackdrop: "None",
            Category: "Style",
            ChromeStyle: OsChromeStyle.Fluent,
            DarkTitleBarStartHex: "#242933",
            DarkTitleBarEndHex: "#2E3440",
            LightTitleBarStartHex: "#E5E9F0",
            LightTitleBarEndHex: "#ECEFF4"),

        new(
            Id: "Dracula",
            DisplayName: "Dracula Neon",
            Description: "Tím đêm huyền bí cùng điểm nhấn tím neon & xanh lá rực rỡ",
            RecommendedMode: "Dark",
            DarkSurfaceHex: "#1E1F29",
            DarkPanelHex: "#252734",
            DarkCardHex: "#2B2E3D",
            DarkCardInnerHex: "#363A4F",
            LightSurfaceHex: "#F6F4FA",
            LightPanelHex: "#FBF9FE",
            LightCardHex: "#FFFFFF",
            LightCardInnerHex: "#EFEBF8",
            AccentHex: "#BD93F9",
            ProgressHex: "#50FA7B",
            CardCornerRadius: 12,
            ButtonCornerRadius: 10,
            RecommendedBackdrop: "None",
            Category: "Style",
            ChromeStyle: OsChromeStyle.Fluent,
            DarkTitleBarStartHex: "#1E1F29",
            DarkTitleBarEndHex: "#282A36",
            LightTitleBarStartHex: "#EFEBF8",
            LightTitleBarEndHex: "#F6F4FA"),

        new(
            Id: "Catppuccin",
            DisplayName: "Catppuccin Mocha / Latte",
            Description: "Tông nhung espresso pastel dịu mắt với sắc tím lavender & xanh mint",
            RecommendedMode: "Dark",
            DarkSurfaceHex: "#181825",
            DarkPanelHex: "#1E1E2E",
            DarkCardHex: "#262637",
            DarkCardInnerHex: "#313244",
            LightSurfaceHex: "#EFF1F5",
            LightPanelHex: "#F7F8FB",
            LightCardHex: "#FFFFFF",
            LightCardInnerHex: "#E6E9EF",
            AccentHex: "#CBA6F7",
            ProgressHex: "#94E2D5",
            CardCornerRadius: 12,
            ButtonCornerRadius: 9,
            RecommendedBackdrop: "None",
            Category: "Style",
            ChromeStyle: OsChromeStyle.Fluent,
            DarkTitleBarStartHex: "#181825",
            DarkTitleBarEndHex: "#1E1E2E",
            LightTitleBarStartHex: "#E6E9EF",
            LightTitleBarEndHex: "#EFF1F5"),

        new(
            Id: "TokyoNight",
            DisplayName: "Tokyo Night",
            Description: "Xanh chàm đêm Tokyo kết hợp xanh điện #7AA2F7 & cyan #7DCFFF",
            RecommendedMode: "Dark",
            DarkSurfaceHex: "#16161E",
            DarkPanelHex: "#1A1B26",
            DarkCardHex: "#24283B",
            DarkCardInnerHex: "#2F3549",
            LightSurfaceHex: "#E6E7ED",
            LightPanelHex: "#F0F1F5",
            LightCardHex: "#FFFFFF",
            LightCardInnerHex: "#DFE1EA",
            AccentHex: "#7AA2F7",
            ProgressHex: "#7DCFFF",
            CardCornerRadius: 10,
            ButtonCornerRadius: 8,
            RecommendedBackdrop: "None",
            Category: "Style",
            ChromeStyle: OsChromeStyle.Fluent,
            DarkTitleBarStartHex: "#16161E",
            DarkTitleBarEndHex: "#1A1B26",
            LightTitleBarStartHex: "#DFE1EA",
            LightTitleBarEndHex: "#E6E7ED"),

        new(
            Id: "Gruvbox",
            DisplayName: "Gruvbox Retro",
            Description: "Bảng màu retro ấm áp (nâu than / giấy cổ) cùng cam đất & xanh lá cổ điển",
            RecommendedMode: "Dark",
            DarkSurfaceHex: "#1D2021",
            DarkPanelHex: "#282828",
            DarkCardHex: "#32302F",
            DarkCardInnerHex: "#3C3836",
            LightSurfaceHex: "#FBF1C7",
            LightPanelHex: "#F2E5BC",
            LightCardHex: "#FFFBE6",
            LightCardInnerHex: "#EBDBB2",
            AccentHex: "#D65D0E",
            ProgressHex: "#98971A",
            CardCornerRadius: 6,
            ButtonCornerRadius: 4,
            RecommendedBackdrop: "None",
            Category: "Style",
            ChromeStyle: OsChromeStyle.Fluent,
            DarkTitleBarStartHex: "#1D2021",
            DarkTitleBarEndHex: "#282828",
            LightTitleBarStartHex: "#EBDBB2",
            LightTitleBarEndHex: "#F2E5BC"),

        new(
            Id: "Solarized",
            DisplayName: "Solarized Precision",
            Description: "Bảng màu khoa học chuẩn tỷ lệ tương phản cho đọc lâu không mỏi mắt",
            RecommendedMode: "Dark",
            DarkSurfaceHex: "#002B36",
            DarkPanelHex: "#073642",
            DarkCardHex: "#0C404E",
            DarkCardInnerHex: "#144C5B",
            LightSurfaceHex: "#FDF6E3",
            LightPanelHex: "#EEE8D5",
            LightCardHex: "#FFFDF5",
            LightCardInnerHex: "#E5DEC9",
            AccentHex: "#268BD2",
            ProgressHex: "#2AA198",
            CardCornerRadius: 8,
            ButtonCornerRadius: 6,
            RecommendedBackdrop: "None",
            Category: "Style",
            ChromeStyle: OsChromeStyle.Fluent,
            DarkTitleBarStartHex: "#002B36",
            DarkTitleBarEndHex: "#073642",
            LightTitleBarStartHex: "#EEE8D5",
            LightTitleBarEndHex: "#FDF6E3"),

        new(
            Id: "Sunset",
            DisplayName: "Sunset Amber",
            Description: "Đá obsidian ấm áp kết hợp ánh hoàng hôn hổ phách",
            RecommendedMode: "Dark",
            DarkSurfaceHex: "#191614",
            DarkPanelHex: "#221E1B",
            DarkCardHex: "#2B2521",
            DarkCardInnerHex: "#372F2A",
            LightSurfaceHex: "#FAF6F2",
            LightPanelHex: "#FDFBF8",
            LightCardHex: "#FFFFFF",
            LightCardInnerHex: "#F5ECE2",
            AccentHex: "#D97706",
            ProgressHex: "#F59E0B",
            CardCornerRadius: 10,
            ButtonCornerRadius: 8,
            RecommendedBackdrop: "None",
            Category: "Style",
            ChromeStyle: OsChromeStyle.Fluent,
            DarkTitleBarStartHex: "#191614",
            DarkTitleBarEndHex: "#221E1B",
            LightTitleBarStartHex: "#F5ECE2",
            LightTitleBarEndHex: "#FAF6F2"),

        new(
            Id: "Cyberpunk",
            DisplayName: "Cyberpunk Neon",
            Description: "Nền đêm sâu tương lai cùng hồng magenta #FF2A85 & cyan điện #00F0FF",
            RecommendedMode: "Dark",
            DarkSurfaceHex: "#0B0816",
            DarkPanelHex: "#130E24",
            DarkCardHex: "#1B1433",
            DarkCardInnerHex: "#251C45",
            LightSurfaceHex: "#F4F0FA",
            LightPanelHex: "#FAF7FF",
            LightCardHex: "#FFFFFF",
            LightCardInnerHex: "#EAE0F7",
            AccentHex: "#FF2A85",
            ProgressHex: "#00F0FF",
            CardCornerRadius: 4,
            ButtonCornerRadius: 2,
            RecommendedBackdrop: "None",
            Category: "Style",
            ChromeStyle: OsChromeStyle.Win8Metro,
            RecommendedFont: "Consolas",
            DarkTitleBarStartHex: "#150A2B",
            DarkTitleBarEndHex: "#290F4A",
            LightTitleBarStartHex: "#36125E",
            LightTitleBarEndHex: "#5C1B8A",
            TitleBarTextDarkHex: "#00F0FF",
            TitleBarTextLightHex: "#FFFFFF"),

        new(
            Id: "HighContrast",
            DisplayName: "High Contrast",
            Description: "Độ tương phản cực đại cho khả năng đọc rõ nét tối đa",
            RecommendedMode: "Dark",
            DarkSurfaceHex: "#000000",
            DarkPanelHex: "#0B0D12",
            DarkCardHex: "#11151E",
            DarkCardInnerHex: "#1B2230",
            LightSurfaceHex: "#FFFFFF",
            LightPanelHex: "#F8FAFC",
            LightCardHex: "#FFFFFF",
            LightCardInnerHex: "#E2E8F0",
            AccentHex: "#38BDF8",
            ProgressHex: "#22D3EE",
            CardCornerRadius: 2,
            ButtonCornerRadius: 2,
            RecommendedBackdrop: "None",
            Category: "Style",
            ChromeStyle: OsChromeStyle.Win8Metro,
            DarkTitleBarStartHex: "#000000",
            DarkTitleBarEndHex: "#000000",
            LightTitleBarStartHex: "#000000",
            LightTitleBarEndHex: "#000000",
            TitleBarTextDarkHex: "#FFFFFF",
            TitleBarTextLightHex: "#FFFFFF")
    ];

    public static ThemePresetDefinition ResolvePreset(string? presetId)
    {
        if (!string.IsNullOrWhiteSpace(presetId))
        {
            foreach (var p in BuiltInPresets)
            {
                if (string.Equals(p.Id, presetId.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return p;
                }
            }
        }

        return BuiltInPresets[0];
    }

    public static bool IsSolid(double windowOpacity) => windowOpacity >= 0.995;

    public static AppearancePalette Build(
        bool isDark,
        string? accentHex,
        double windowOpacity,
        string? backdropType,
        double cardOpacity,
        double cardTintStrength,
        bool useSystemAccent = false,
        int backdropBlurStrength = 60,
        string? themePreset = null,
        string? customSurfaceHex = null,
        string? customCardHex = null,
        string? customProgressHex = null)
    {
        var preset = ResolvePreset(themePreset);
        var isHighContrast = string.Equals(preset.Id, "HighContrast", StringComparison.OrdinalIgnoreCase);
        var isClassicOs = preset.ChromeStyle is OsChromeStyle.WinXP or OsChromeStyle.WinXPOlive or OsChromeStyle.WinXPRoyale or OsChromeStyle.Win98Classic;
        var isLiquidGlass = preset.ChromeStyle == OsChromeStyle.AppleLiquidGlass;

        var solid = IsSolid(windowOpacity);
        var hasBackdrop = !string.IsNullOrWhiteSpace(backdropType) &&
                          !string.Equals(backdropType, "None", StringComparison.OrdinalIgnoreCase);
        var blurFactor = hasBackdrop && !solid
            ? Math.Clamp(backdropBlurStrength, 0, 100) / 100.0
            : 0.0;

        var o = Math.Clamp(windowOpacity, 0.30, 1.0);
        var cardAlpha = Math.Clamp(cardOpacity, 0.40, 1.0);
        var tint = isClassicOs ? 0.0 : Math.Clamp(cardTintStrength, 0.0, 0.40);
        var accent = useSystemAccent
            ? SystemParameters.WindowGlassColor
            : ParseColor(string.IsNullOrWhiteSpace(accentHex) ? preset.AccentHex : accentHex);

        var baseSurface = TryParseColor(customSurfaceHex, out var customSurf)
            ? customSurf
            : ParseColor(isDark ? preset.DarkSurfaceHex : preset.LightSurfaceHex);
        var basePanel = TryParseColor(customSurfaceHex, out var customPanelSurf)
            ? Mix(customPanelSurf, isDark ? Colors.White : Colors.Black, isDark ? 0.04 : 0.02)
            : ParseColor(isDark ? preset.DarkPanelHex : preset.LightPanelHex);
        var baseCard = TryParseColor(customCardHex, out var customCard)
            ? customCard
            : ParseColor(isDark ? preset.DarkCardHex : preset.LightCardHex);
        var baseInner = TryParseColor(customCardHex, out var customCardForInner)
            ? Mix(customCardForInner, isDark ? Colors.White : Colors.Black, isDark ? 0.06 : 0.04)
            : ParseColor(isDark ? preset.DarkCardInnerHex : preset.LightCardInnerHex);

        var progressFill = TryParseColor(customProgressHex, out var customProg)
            ? customProg
            : (string.Equals(preset.Id, "Default", StringComparison.OrdinalIgnoreCase) && !useSystemAccent
                ? accent
                : ParseColor(preset.ProgressHex));

        var frostColor = isDark ? Color.FromRgb(0x2D, 0x34, 0x42) : Color.FromRgb(0xFF, 0xFF, 0xFF);
        var surfaceRgb = (isHighContrast || isClassicOs) ? baseSurface : Mix(baseSurface, accent, 0.035);
        if (blurFactor > 0)
        {
            surfaceRgb = Mix(surfaceRgb, frostColor, blurFactor * 0.16);
        }

        var surfaceAlpha = solid ? 1.0 : o;
        var panelAlpha = solid
            ? (isLiquidGlass ? 0.90 : 1.0)
            : (isLiquidGlass ? Math.Clamp(o * 0.48, 0.24, 0.62) : Math.Clamp(o * 0.30, 0.08, 0.45));
        var effectiveCardAlpha = isLiquidGlass && !solid
            ? Math.Clamp(cardAlpha, 0.56, 0.88)
            : cardAlpha;

        var windowSurface = WithAlpha(surfaceRgb, surfaceAlpha);
        var panel = WithAlpha((isHighContrast || isClassicOs) ? basePanel : Mix(basePanel, accent, tint * 0.45), panelAlpha);
        var card = WithAlpha((isHighContrast || isClassicOs) ? baseCard : Mix(baseCard, accent, tint), effectiveCardAlpha);
        var cardInner = WithAlpha((isHighContrast || isClassicOs) ? baseInner : Mix(baseInner, accent, Math.Min(0.5, tint * 1.4)), Math.Max(0.45, effectiveCardAlpha));
        var cardBorder = isHighContrast
            ? WithAlpha(isDark ? Colors.White : Colors.Black, 0.72)
            : preset.HasClassicBevel
                ? (isDark ? Color.FromRgb(0x52, 0x58, 0x62) : Color.FromRgb(0x80, 0x80, 0x80))
                : isLiquidGlass
                    ? WithAlpha(Colors.White, isDark ? 0.22 : 0.72)
                    : preset.ChromeStyle == OsChromeStyle.CyanOutline
                        ? WithAlpha(accent, isDark ? 0.42 : 0.32)
                        : preset.ChromeStyle == OsChromeStyle.BraunTactile
                            ? (isDark ? Color.FromRgb(0x36, 0x3A, 0x42) : Color.FromRgb(0xB4, 0xB7, 0xBE))
                            : preset.ChromeStyle == OsChromeStyle.ObsidianCobalt
                                ? WithAlpha(isDark ? Colors.White : Colors.Black, isDark ? 0.14 : 0.10)
                                : WithAlpha(
                                    Mix(isDark ? Colors.White : Colors.Black, accent, Math.Min(1.0, tint * 4.0)),
                                    (isDark ? 0.16 : 0.12) + tint);

        var titleStart = ParseColor(isDark ? preset.DarkTitleBarStartHex : preset.LightTitleBarStartHex);
        var titleEnd = ParseColor(isDark ? preset.DarkTitleBarEndHex : preset.LightTitleBarEndHex);
        var titleText = ParseColor(isDark ? preset.TitleBarTextDarkHex : preset.TitleBarTextLightHex);

        return new AppearancePalette(
            windowSurface,
            panel,
            card,
            cardInner,
            cardBorder,
            accent,
            progressFill,
            titleStart,
            titleEnd,
            titleText,
            preset.ChromeStyle,
            preset.HasGlossHighlight,
            preset.HasClassicBevel);
    }

    public static Color Mix(Color a, Color b, double t)
    {
        var clamped = Math.Clamp(t, 0.0, 1.0);
        var r = (byte)Math.Round((a.R * (1.0 - clamped)) + (b.R * clamped));
        var g = (byte)Math.Round((a.G * (1.0 - clamped)) + (b.G * clamped));
        var bl = (byte)Math.Round((a.B * (1.0 - clamped)) + (b.B * clamped));
        return Color.FromArgb(255, r, g, bl);
    }

    public static Color WithAlpha(Color c, double alpha)
    {
        var a = (byte)Math.Round(Math.Clamp(alpha, 0.0, 1.0) * 255.0);
        return Color.FromArgb(a, c.R, c.G, c.B);
    }

    public static bool TryParseColor(string? hex, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(hex))
        {
            return false;
        }

        var normalized = hex.Trim();
        if (!normalized.StartsWith('#'))
        {
            normalized = "#" + normalized;
        }

        try
        {
            if (ColorConverter.ConvertFromString(normalized) is Color parsed)
            {
                color = parsed;
                return true;
            }
        }
        catch (FormatException)
        {
            // Invalid hex string.
        }

        return false;
    }

    private static Color ParseColor(string hex) =>
        TryParseColor(hex, out var parsed) ? parsed : Color.FromRgb(0x25, 0x63, 0xEB);
}
