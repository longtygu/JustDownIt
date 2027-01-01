using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using JustDownIt.Core.Models;
using JustDownIt.Desktop.Controls;
using JustDownIt.Desktop.Interop;
using JustDownIt.Desktop.Views;
using Microsoft.Win32;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace JustDownIt.Desktop.Services;

public sealed record AccentPreset(string Name, string Hex);

/// <summary>
/// Orchestrates dynamic Dark/Light/System themes, accent palette presets, window transparency,
/// backdrop materials, typography sizing, and card/sidebar geometry tokens (modeled after EzCompany)
/// with seamless Windows 10 (19041+) and Windows 11 support.
/// </summary>
public sealed class ThemeManagerService : IDisposable
{
    public static IReadOnlyList<AccentPreset> AccentPresets { get; } =
    [
        new("Royal Blue", "#2563EB"),
        new("Fluent Blue", "#0078D4"),
        new("Teal", "#008272"),
        new("Emerald", "#107C10"),
        new("Violet", "#744DA9"),
        new("Amber", "#CA5010"),
        new("Ruby", "#C50F1F"),
        new("Slate", "#5D5A58")
    ];

    public static IReadOnlyList<string> AvailableBackdrops { get; } = ["None", "Blur", "Acrylic", "Mica", "Tabbed"];
    public static IReadOnlyList<ThemePresetDefinition> ThemePresets => AppearancePaletteBuilder.BuiltInPresets;
    public static IReadOnlyList<string> AvailableFontFamilies { get; } = ["Segoe UI", "Segoe UI Variable", "Calibri", "Tahoma", "Consolas"];

    private PortableSettings _currentSettings = new();
    private bool? _lastAppliedDarkMode;
    private bool _systemHooked;

    public bool IsDarkTheme { get; private set; } = true;
    public string CurrentBackdrop { get; private set; } = "None";
    public string LastEffectiveMaterial { get; private set; } = string.Empty;

    public event EventHandler? AppearanceChanged;
    public static event EventHandler? GlobalAppearanceChanged;

    public static bool ResolveIsDark(string? themeName, Func<bool>? readWindowsIsDark = null)
    {
        if (string.Equals(themeName, "Light", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.Equals(themeName, "System", StringComparison.OrdinalIgnoreCase))
        {
            return (readWindowsIsDark ?? ReadWindowsAppIsDark)();
        }

        return true;
    }

    public static bool ReadWindowsAppIsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is not int value || value != 1;
        }
        catch
        {
            return true;
        }
    }

    public static double GetFontScale(string? textSize)
    {
        if (string.Equals(textSize, "Small", StringComparison.OrdinalIgnoreCase))
        {
            return 0.92;
        }

        if (string.Equals(textSize, "Large", StringComparison.OrdinalIgnoreCase))
        {
            return 1.12;
        }

        return 1.0;
    }

    public static double GetRowHeight(string? density)
    {
        if (string.Equals(density, "Compact", StringComparison.OrdinalIgnoreCase))
        {
            return 34.0;
        }

        if (string.Equals(density, "Spacious", StringComparison.OrdinalIgnoreCase))
        {
            return 54.0;
        }

        return 44.0;
    }

    public static Thickness GetCardPadding(string? density)
    {
        if (string.Equals(density, "Compact", StringComparison.OrdinalIgnoreCase))
        {
            return new Thickness(10, 8, 10, 8);
        }

        if (string.Equals(density, "Spacious", StringComparison.OrdinalIgnoreCase))
        {
            return new Thickness(18, 16, 18, 16);
        }

        return new Thickness(14, 12, 14, 12);
    }

    public static string GetEffectiveBackdropMode(string? requestedBackdrop, bool isWindows11)
    {
        if (!isWindows11)
        {
            return "None";
        }

        if (string.Equals(requestedBackdrop, "Acrylic", StringComparison.OrdinalIgnoreCase))
        {
            return "Acrylic";
        }

        if (string.Equals(requestedBackdrop, "None", StringComparison.OrdinalIgnoreCase))
        {
            return "None";
        }

        if (string.Equals(requestedBackdrop, "Blur", StringComparison.OrdinalIgnoreCase))
        {
            return "Blur";
        }

        if (string.Equals(requestedBackdrop, "Tabbed", StringComparison.OrdinalIgnoreCase))
        {
            return "Tabbed";
        }

        return "Mica";
    }

    public static PortableSettings NormalizeAppearance(PortableSettings source)
    {
        ArgumentNullException.ThrowIfNull(source);

        return new PortableSettings
        {
            Theme = string.Equals(source.Theme, "Light", StringComparison.OrdinalIgnoreCase)
                ? "Light"
                : string.Equals(source.Theme, "System", StringComparison.OrdinalIgnoreCase)
                    ? "System"
                    : "Dark",
            ThemePreset = AppearancePaletteBuilder.ResolvePreset(source.ThemePreset).Id,
            AccentColorHex = NormalizeHex(source.AccentColorHex),
            CustomSurfaceColorHex = NormalizeOptionalHex(source.CustomSurfaceColorHex),
            CustomCardColorHex = NormalizeOptionalHex(source.CustomCardColorHex),
            CustomProgressColorHex = NormalizeOptionalHex(source.CustomProgressColorHex),
            FontFamilyName = string.IsNullOrWhiteSpace(source.FontFamilyName) ? "Segoe UI" : source.FontFamilyName.Trim(),
            ButtonCornerRadius = Math.Round(Math.Clamp(source.ButtonCornerRadius, 0.0, 14.0), 0),
            UseSystemAccent = source.UseSystemAccent,
            WindowBackdrop = WindowTransparencyHelper.NormalizeBackdropName(source.WindowBackdrop),
            BackdropBlurStrength = Math.Clamp(source.BackdropBlurStrength, 0, 100),
            UiDensity = string.IsNullOrWhiteSpace(source.UiDensity) ? "Comfortable" : source.UiDensity,
            TextSize = string.IsNullOrWhiteSpace(source.TextSize) ? "Normal" : source.TextSize,
            BaseFontSize = Math.Round(Math.Clamp(source.BaseFontSize, 11.0, 20.0), 1),
            CardMaxWidth = Math.Round(Math.Clamp(source.CardMaxWidth, 560.0, 1600.0), 0),
            CardCornerRadius = Math.Round(Math.Clamp(source.CardCornerRadius, 0.0, 20.0), 0),
            CardPadding = Math.Round(Math.Clamp(source.CardPadding, 8.0, 28.0), 0),
            SidebarWidth = Math.Round(Math.Clamp(source.SidebarWidth, 210.0, 340.0), 0),
            WindowOpacity = Math.Round(Math.Clamp(source.WindowOpacity, 0.30, 1.00), 2),
            CardOpacity = Math.Round(Math.Clamp(source.CardOpacity, 0.40, 1.00), 2),
            CardTintStrength = Math.Round(Math.Clamp(source.CardTintStrength, 0.00, 0.40), 2),
            EnableAnimations = source.EnableAnimations,
            ShowSpeedGraphInInspector = source.ShowSpeedGraphInInspector,
            ChartStyle = string.IsNullOrWhiteSpace(source.ChartStyle) ? "SmoothWave" : source.ChartStyle.Trim(),
            EnableGradientStudio = source.EnableGradientStudio,
            GradientPreset = string.IsNullOrWhiteSpace(source.GradientPreset) ? "None" : source.GradientPreset.Trim(),
            GradientAngle = Math.Round(Math.Clamp(source.GradientAngle, 0.0, 360.0), 0),
            WindowGradientStartHex = NormalizeOptionalHex(source.WindowGradientStartHex),
            WindowGradientEndHex = NormalizeOptionalHex(source.WindowGradientEndHex),
            TabAreaGradientStartHex = NormalizeOptionalHex(source.TabAreaGradientStartHex),
            TabAreaGradientEndHex = NormalizeOptionalHex(source.TabAreaGradientEndHex),
            TitleBarGradientStartHex = NormalizeOptionalHex(source.TitleBarGradientStartHex),
            TitleBarGradientEndHex = NormalizeOptionalHex(source.TitleBarGradientEndHex),
            CardGradientStartHex = NormalizeOptionalHex(source.CardGradientStartHex),
            CardGradientEndHex = NormalizeOptionalHex(source.CardGradientEndHex),
            Language = source.Language
        };
    }

    public void ApplyTheme(string? themeName, string? accentHex)
    {
        ApplyAppearance(new PortableSettings
        {
            Theme = string.IsNullOrWhiteSpace(themeName) ? "Dark" : themeName,
            AccentColorHex = string.IsNullOrWhiteSpace(accentHex) ? "#2563EB" : accentHex,
            UseSystemAccent = _currentSettings.UseSystemAccent,
            WindowBackdrop = _currentSettings.WindowBackdrop,
            BackdropBlurStrength = _currentSettings.BackdropBlurStrength,
            UiDensity = _currentSettings.UiDensity,
            TextSize = _currentSettings.TextSize,
            BaseFontSize = _currentSettings.BaseFontSize,
            CardMaxWidth = _currentSettings.CardMaxWidth,
            CardCornerRadius = _currentSettings.CardCornerRadius,
            CardPadding = _currentSettings.CardPadding,
            SidebarWidth = _currentSettings.SidebarWidth,
            WindowOpacity = _currentSettings.WindowOpacity,
            CardOpacity = _currentSettings.CardOpacity,
            CardTintStrength = _currentSettings.CardTintStrength
        });
    }

    public void ApplyAppearance(PortableSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        _currentSettings = NormalizeAppearance(settings);
        UpdateSystemThemeHook();
        ApplyCore();
    }

    public void ApplyToWindow(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (window is TaskbarMiniWidgetWindow or DropZoneWindow)
        {
            return;
        }

        var isDark = ResolveIsDark(_currentSettings.Theme);
        TextElement.SetFontSize(window, _currentSettings.BaseFontSize);
        TextElement.SetFontFamily(window, BuildUnicodeFontFamily(_currentSettings.FontFamilyName));

        var palette = BuildCurrentPalette(isDark);
        if (window is AppFluentWindow)
        {
            var forceOpaque = AppearancePaletteBuilder.IsSolid(_currentSettings.WindowOpacity);
            Brush? windowGradient = _currentSettings.EnableGradientStudio
                ? GradientBrushBuilder.CreateLinearBrush(
                    _currentSettings.WindowGradientStartHex,
                    _currentSettings.WindowGradientEndHex,
                    _currentSettings.GradientAngle,
                    forceOpaque ? (byte)255 : palette.WindowSurface.A)
                : null;

            LastEffectiveMaterial = WindowTransparencyHelper.Apply(
                window,
                palette,
                _currentSettings.WindowBackdrop,
                isDark,
                forceOpaque: forceOpaque,
                backdropBlurStrength: _currentSettings.BackdropBlurStrength,
                windowBackgroundOverride: windowGradient);
        }
        else if (window is FluentWindow)
        {
            Win32WindowHelper.ApplyAdaptiveChrome(window, isDark, _currentSettings.WindowBackdrop);
        }
    }

    private AppearancePalette BuildCurrentPalette(bool isDark) =>
        AppearancePaletteBuilder.Build(
            isDark,
            _currentSettings.AccentColorHex,
            _currentSettings.WindowOpacity,
            _currentSettings.WindowBackdrop,
            _currentSettings.CardOpacity,
            _currentSettings.CardTintStrength,
            _currentSettings.UseSystemAccent,
            _currentSettings.BackdropBlurStrength,
            _currentSettings.ThemePreset,
            _currentSettings.CustomSurfaceColorHex,
            _currentSettings.CustomCardColorHex,
            _currentSettings.CustomProgressColorHex);

    private void ApplyCore()
    {
        var isDark = ResolveIsDark(_currentSettings.Theme);
        IsDarkTheme = isDark;
        CurrentBackdrop = _currentSettings.WindowBackdrop;

        var palette = BuildCurrentPalette(isDark);
        var app = Application.Current;
        if (app is null)
        {
            LastEffectiveMaterial = _currentSettings.WindowBackdrop;
            AppearanceChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        var appTheme = isDark ? ApplicationTheme.Dark : ApplicationTheme.Light;
        var themeChanged = _lastAppliedDarkMode != isDark;
        if (themeChanged)
        {
            ApplicationThemeManager.Apply(appTheme, WindowBackdropType.None, updateAccent: false);
            _lastAppliedDarkMode = isDark;
        }

        if (_currentSettings.UseSystemAccent)
        {
            ApplicationAccentColorManager.ApplySystemAccent();
        }
        else
        {
            ApplicationAccentColorManager.Apply(palette.Accent, appTheme, false, false);
        }

        ApplyDesignTokens(app.Resources, isDark, palette, _currentSettings);

        foreach (Window win in app.Windows)
        {
            ApplyToWindow(win);
        }

        if (themeChanged)
        {
            app.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
            {
                if (Application.Current is null)
                {
                    return;
                }

                // Re-apply design tokens after WPF-UI finishes dictionary merge so contrast brushes never revert.
                ApplyDesignTokens(Application.Current.Resources, isDark, palette, _currentSettings);
                foreach (Window win in Application.Current.Windows)
                {
                    ApplyToWindow(win);
                }
            });
        }

        AppearanceChanged?.Invoke(this, EventArgs.Empty);
        GlobalAppearanceChanged?.Invoke(this, EventArgs.Empty);
    }

    private static void ApplyDesignTokens(
        ResourceDictionary resources,
        bool isDark,
        AppearancePalette palette,
        PortableSettings settings)
    {
        SetBrush(resources, "App.WindowBg", palette.WindowSurface);
        SetBrush(resources, "App.SidebarBg", palette.Panel);
        SetBrush(resources, "App.ToolbarBg", palette.Panel);
        SetBrush(resources, "App.CardBg", palette.Card);
        SetBrush(resources, "App.CardInnerBg", palette.CardInner);
        SetBrush(resources, "App.CardBorder", palette.CardBorder);
        SetBrush(resources, "App.DividerBrush", palette.CardBorder);

        // Authentic OS Chrome TitleBar dynamic tokens
        resources["App.ChromeStyle"] = palette.ChromeStyle;
        var titleBarBrush = BuildTitleBarBrush(palette);
        resources["App.TitleBarBg"] = titleBarBrush;
        SetBrush(resources, "App.TitleBarText", palette.EffectiveTitleBarText);
        var titleIsLight = GetContrastForegroundColor(palette.EffectiveTitleBarStart) != Colors.White;
        SetBrush(resources, "App.TitleBarBtnHover", titleIsLight
            ? Color.FromArgb(0x18, 0x00, 0x00, 0x00)
            : Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
        SetBrush(resources, "App.TitleBarBtnPressed", titleIsLight
            ? Color.FromArgb(0x2C, 0x00, 0x00, 0x00)
            : Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
        SetBrush(resources, "App.LinuxBtnBg", titleIsLight
            ? Color.FromArgb(0x16, 0x00, 0x00, 0x00)
            : Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
        SetBrush(resources, "App.KaliBtnBg", titleIsLight
            ? Color.FromArgb(0x1A, 0x1E, 0x29, 0x3B)
            : Color.FromArgb(0x36, 0x36, 0x7B, 0xF0));
        SetBrush(resources, "App.TitleBarBorder", palette.ChromeStyle switch
        {
            OsChromeStyle.KdeBreeze => palette.Accent,
            OsChromeStyle.KaliXfce => palette.Accent,
            OsChromeStyle.Win10Fluent => Color.FromArgb(isDark ? (byte)0x55 : (byte)0x40, palette.Accent.R, palette.Accent.G, palette.Accent.B),
            OsChromeStyle.Win7Aero => Color.FromArgb(0x90, 0x80, 0xB8, 0xE8),
            OsChromeStyle.AppleLiquidGlass => Color.FromArgb(isDark ? (byte)0x38 : (byte)0xB0, 0xFF, 0xFF, 0xFF),
            OsChromeStyle.BraunTactile => isDark ? Color.FromRgb(0x32, 0x35, 0x3D) : Color.FromRgb(0xB4, 0xB7, 0xBE),
            OsChromeStyle.IndigoBento or OsChromeStyle.CyanOutline or OsChromeStyle.OrchidSlate => Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF),
            _ => palette.CardBorder
        });
        resources["App.TitleBarGlossVisibility"] = palette.HasGlossHighlight ? Visibility.Visible : Visibility.Collapsed;
        resources["App.CardBorderThickness"] = palette.HasClassicBevel ? new Thickness(2) : new Thickness(1);

        // Per-Zone Gradient Studio overrides (Window Background, Tab/Sidebar Rail, Title Bar, Cards)
        if (settings.EnableGradientStudio)
        {
            var windowGrad = GradientBrushBuilder.CreateLinearBrush(
                settings.WindowGradientStartHex,
                settings.WindowGradientEndHex,
                settings.GradientAngle,
                palette.WindowSurface.A);
            if (windowGrad is not null)
            {
                resources["App.WindowBg"] = windowGrad;
            }

            var tabGrad = GradientBrushBuilder.CreateLinearBrush(
                settings.TabAreaGradientStartHex,
                settings.TabAreaGradientEndHex,
                settings.GradientAngle,
                palette.Panel.A);
            if (tabGrad is not null)
            {
                resources["App.SidebarBg"] = tabGrad;
                resources["App.ToolbarBg"] = tabGrad;
            }

            var titleGrad = GradientBrushBuilder.CreateLinearBrush(
                settings.TitleBarGradientStartHex,
                settings.TitleBarGradientEndHex,
                settings.GradientAngle);
            if (titleGrad is not null)
            {
                resources["App.TitleBarBg"] = titleGrad;
                var avgTitle = GradientBrushBuilder.ComputeBlendMidpointColor(
                    settings.TitleBarGradientStartHex,
                    settings.TitleBarGradientEndHex,
                    palette.EffectiveTitleBarStart);
                var titleFg = GetContrastForegroundColor(avgTitle);
                var gradTitleIsLight = titleFg != Colors.White;
                SetBrush(resources, "App.TitleBarText", titleFg);
                SetBrush(resources, "App.TitleBarBtnHover", gradTitleIsLight
                    ? Color.FromArgb(0x18, 0x00, 0x00, 0x00)
                    : Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
                SetBrush(resources, "App.TitleBarBtnPressed", gradTitleIsLight
                    ? Color.FromArgb(0x2C, 0x00, 0x00, 0x00)
                    : Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
                SetBrush(resources, "App.LinuxBtnBg", gradTitleIsLight
                    ? Color.FromArgb(0x16, 0x00, 0x00, 0x00)
                    : Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
            }

            var cardGrad = GradientBrushBuilder.CreateLinearBrush(
                settings.CardGradientStartHex,
                settings.CardGradientEndHex,
                settings.GradientAngle,
                palette.Card.A);
            if (cardGrad is not null)
            {
                resources["App.CardBg"] = cardGrad;
            }
        }

        if (isDark)
        {
            SetBrush(resources, "App.CardBgHover", AppearancePaletteBuilder.Mix(palette.Card, Colors.White, 0.06));
            SetBrush(resources, "App.TextPrimary", Color.FromArgb(0xFF, 0xF3, 0xF6, 0xFC));
            SetBrush(resources, "App.TextSecondary", Color.FromArgb(0xFF, 0x9C, 0xA8, 0xBA));
            SetBrush(resources, "App.TextMuted", Color.FromArgb(0xFF, 0x6D, 0x79, 0x8C));
            SetBrush(resources, "App.GraphBg", Color.FromArgb(0xFF, 0x11, 0x16, 0x1F));
            SetBrush(resources, "App.RowAltBg", Color.FromArgb(0x30, 0x1C, 0x24, 0x33));
            SetBrush(resources, "App.BadgeBg", palette.CardInner);
            SetBrush(resources, "App.WidgetBg", Color.FromArgb(0xEC, 0x14, 0x19, 0x23));
            SetBrush(resources, "App.WidgetBorder", palette.CardBorder);
        }
        else
        {
            SetBrush(resources, "App.CardBgHover", AppearancePaletteBuilder.Mix(palette.Card, Colors.Black, 0.04));
            SetBrush(resources, "App.TextPrimary", Color.FromArgb(0xFF, 0x11, 0x18, 0x27));
            SetBrush(resources, "App.TextSecondary", Color.FromArgb(0xFF, 0x4B, 0x55, 0x63));
            SetBrush(resources, "App.TextMuted", Color.FromArgb(0xFF, 0x6B, 0x72, 0x80));
            SetBrush(resources, "App.GraphBg", Color.FromArgb(0xFF, 0xF1, 0xF5, 0xF9));
            SetBrush(resources, "App.RowAltBg", Color.FromArgb(0x55, 0xE2, 0xE8, 0xF0));
            SetBrush(resources, "App.BadgeBg", palette.CardInner);
            SetBrush(resources, "App.WidgetBg", Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF));
            SetBrush(resources, "App.WidgetBorder", palette.CardBorder);
        }

        var vividAccent = EnsureHighContrastAccent(palette.Accent, isDark);
        var progressColor = EnsureHighContrastAccent(palette.EffectiveProgressFill, isDark);
        var accentForeground = GetContrastForegroundColor(palette.Accent);
        var accentHover = AppearancePaletteBuilder.Mix(palette.Accent, accentForeground == Colors.White ? Colors.White : Colors.Black, 0.14);
        var accentPressed = AppearancePaletteBuilder.Mix(palette.Accent, accentForeground == Colors.White ? Colors.Black : Colors.White, 0.16);

        SetBrush(resources, "App.AccentBrush", palette.Accent);
        SetBrush(resources, "App.AccentForegroundBrush", accentForeground);
        SetBrush(resources, "App.AccentVividBrush", vividAccent);
        SetBrush(resources, "App.ProgressFillBrush", progressColor);
        SetBrush(resources, "App.AccentSubtleBrush", Color.FromArgb(isDark ? (byte)0x38 : (byte)0x24, vividAccent.R, vividAccent.G, vividAccent.B));

        // Theme-Matched CheckBox tokens (adapts geometry, border, glass sheen, and colors to every OS skin & theme)
        var checkCorner = palette.ChromeStyle switch
        {
            OsChromeStyle.Win98Classic or OsChromeStyle.Win8Metro => 0.0,
            OsChromeStyle.Win10Fluent => 2.0,
            OsChromeStyle.WinXP or OsChromeStyle.WinXPOlive or OsChromeStyle.WinXPRoyale or OsChromeStyle.Win7Aero or OsChromeStyle.KaliXfce or OsChromeStyle.BraunTactile => 3.0,
            OsChromeStyle.ObsidianCobalt => 4.0,
            OsChromeStyle.AppleLiquidGlass => 6.0,
            OsChromeStyle.MacOsAqua or OsChromeStyle.MacOsGraphite or OsChromeStyle.GnomeAdwaita or OsChromeStyle.UbuntuYaru or OsChromeStyle.IndigoBento or OsChromeStyle.CyanOutline or OsChromeStyle.PlumSunset or OsChromeStyle.OrchidSlate => 5.0,
            _ => Math.Clamp(settings.ButtonCornerRadius * 0.55, 2.0, 6.0)
        };
        var checkBg = palette.ChromeStyle switch
        {
            OsChromeStyle.Win98Classic => isDark ? Color.FromRgb(0x26, 0x2A, 0x30) : Colors.White,
            OsChromeStyle.AppleLiquidGlass => isDark ? Color.FromArgb(0x78, 0x2C, 0x34, 0x46) : Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF),
            _ => isDark ? AppearancePaletteBuilder.Mix(palette.CardInner, Colors.Black, 0.15) : Colors.White
        };
        var checkBorder = palette.ChromeStyle switch
        {
            OsChromeStyle.Win98Classic => isDark ? Color.FromRgb(0x94, 0xA3, 0xB8) : Color.FromRgb(0x40, 0x40, 0x40),
            OsChromeStyle.AppleLiquidGlass => isDark ? Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x90, 0x64, 0x74, 0x8B),
            OsChromeStyle.KaliXfce => Color.FromArgb(0xAA, palette.Accent.R, palette.Accent.G, palette.Accent.B),
            _ => isDark ? Color.FromArgb(0xB0, 0x94, 0xA3, 0xB8) : Color.FromArgb(0xB0, 0x64, 0x74, 0x8B)
        };
        var checkCheckedBg = palette.ChromeStyle == OsChromeStyle.Win98Classic && !isDark
            ? Colors.White
            : palette.Accent;
        var checkMarkColor = palette.ChromeStyle == OsChromeStyle.Win98Classic && !isDark
            ? Color.FromRgb(0x11, 0x11, 0x11)
            : accentForeground;

        SetBrush(resources, "App.CheckBoxBg", checkBg);
        SetBrush(resources, "App.CheckBoxBorder", checkBorder);
        SetBrush(resources, "App.CheckBoxHoverBorder", vividAccent);
        SetBrush(resources, "App.CheckBoxCheckedBg", checkCheckedBg);
        SetBrush(resources, "App.CheckBoxCheckMarkBrush", checkMarkColor);
        resources["App.CheckBoxCornerRadius"] = new CornerRadius(checkCorner);
        resources["App.CheckBoxBorderThickness"] = palette.HasClassicBevel ? new Thickness(2) : new Thickness(1.5);

        // Override WPF-UI button & text tokens so Light <-> Dark transitions never render black text on dark buttons.
        SetBrush(resources, "AccentFillColorDefaultBrush", palette.Accent);
        SetBrush(resources, "AccentFillColorSecondaryBrush", accentHover);
        SetBrush(resources, "AccentFillColorTertiaryBrush", accentPressed);
        SetBrush(resources, "TextOnAccentFillColorPrimaryBrush", accentForeground);
        SetBrush(resources, "TextOnAccentFillColorSecondaryBrush", Color.FromArgb(0xE0, accentForeground.R, accentForeground.G, accentForeground.B));
        SetBrush(resources, "TextOnAccentFillColorDisabledBrush", Color.FromArgb(0x90, accentForeground.R, accentForeground.G, accentForeground.B));
        SetBrush(resources, "TextOnAccentFillColorSelectedTextBrush", accentForeground);
        SetBrush(resources, "AccentButtonForeground", accentForeground);
        SetBrush(resources, "AccentButtonForegroundPointerOver", accentForeground);
        SetBrush(resources, "AccentButtonForegroundPressed", accentForeground);
        SetBrush(resources, "AccentTextFillColorPrimaryBrush", vividAccent);
        SetBrush(resources, "TextFillColorPrimaryBrush", isDark ? Color.FromArgb(0xFF, 0xF3, 0xF6, 0xFC) : Color.FromArgb(0xFF, 0x11, 0x18, 0x27));
        SetBrush(resources, "TextFillColorSecondaryBrush", isDark ? Color.FromArgb(0xFF, 0x9C, 0xA8, 0xBA) : Color.FromArgb(0xFF, 0x4B, 0x55, 0x63));
        SetBrush(resources, "ControlFillColorDefaultBrush", isDark ? Color.FromArgb(0xFF, 0x2B, 0x31, 0x3D) : Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
        SetBrush(resources, "ControlFillColorSecondaryBrush", isDark ? Color.FromArgb(0xFF, 0x36, 0x3E, 0x4E) : Color.FromArgb(0xFF, 0xF1, 0xF5, 0xF9));
        SetBrush(resources, "ControlFillColorTertiaryBrush", isDark ? Color.FromArgb(0xFF, 0x23, 0x28, 0x33) : Color.FromArgb(0xFF, 0xE2, 0xE8, 0xF0));
        SetBrush(resources, "ControlStrokeColorDefaultBrush", palette.CardBorder);

        SetBrush(resources, "App.GraphStroke", progressColor);
        var graphFill = new LinearGradientBrush(
            Color.FromArgb(isDark ? (byte)0x78 : (byte)0x4D, progressColor.R, progressColor.G, progressColor.B),
            Color.FromArgb(isDark ? (byte)0x0A : (byte)0x06, progressColor.R, progressColor.G, progressColor.B),
            new Point(0, 0),
            new Point(0, 1));
        graphFill.Freeze();
        resources["App.GraphFill"] = graphFill;
        SetBrush(resources, "App.GraphGridLine", isDark ? Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x18, 0x00, 0x00, 0x00));
        SetBrush(resources, "App.SelectionBg", Color.FromArgb(isDark ? (byte)0x45 : (byte)0x2A, vividAccent.R, vividAccent.G, vividAccent.B));

        var baseSize = settings.BaseFontSize;
        resources["App.FontSize.Xs"] = Math.Round(Math.Max(10.0, baseSize - 2.5), 1);
        resources["App.FontSize.Sm"] = Math.Round(Math.Max(11.0, baseSize - 1.5), 1);
        resources["App.FontSize.Body"] = baseSize;
        resources["App.FontSize.Subtitle"] = Math.Round(baseSize + 2.0, 1);
        resources["App.FontSize.Title"] = Math.Round(baseSize + 5.0, 1);
        resources["ControlContentThemeFontSize"] = baseSize;
        resources["App.FontFamily"] = BuildUnicodeFontFamily(settings.FontFamilyName);

        resources["App.CardMaxWidth"] = settings.CardMaxWidth;
        resources["App.CardCornerRadius"] = new CornerRadius(settings.CardCornerRadius);
        resources["App.ButtonCornerRadius"] = new CornerRadius(settings.ButtonCornerRadius);
        resources["App.CardPadding"] = new Thickness(settings.CardPadding);
        resources["App.SidebarWidth"] = new GridLength(settings.SidebarWidth);
        resources["App.RowHeight"] = GetRowHeight(settings.UiDensity);
        resources["App.SectionGap"] = string.Equals(settings.UiDensity, "Compact", StringComparison.OrdinalIgnoreCase)
            ? new Thickness(0, 0, 0, 8)
            : string.Equals(settings.UiDensity, "Spacious", StringComparison.OrdinalIgnoreCase)
                ? new Thickness(0, 0, 0, 16)
                : new Thickness(0, 0, 0, 12);
    }

    internal static Color GetContrastForegroundColor(Color background)
    {
        var r = background.R / 255.0;
        var g = background.G / 255.0;
        var b = background.B / 255.0;
        var luminance = (0.2126 * r) + (0.7152 * g) + (0.0722 * b);
        return luminance >= 0.56
            ? Color.FromArgb(0xFF, 0x11, 0x18, 0x27)
            : Colors.White;
    }

    internal static FontFamily BuildUnicodeFontFamily(string? primaryFont)
    {
        var primary = string.IsNullOrWhiteSpace(primaryFont) ? "Segoe UI" : primaryFont.Trim();
        // Always include broad Windows multilingual fallbacks (Vietnamese, CJK, Japanese, Korean, Thai, Cyrillic, Emoji)
        // so selecting OS Skin fonts like Tahoma/Consolas never renders broken boxes or wrong script glyphs.
        const string fallbackChain =
            "Segoe UI, Segoe UI Variable, Microsoft YaHei UI, Meiryo UI, Malgun Gothic, Leelawadee UI, Segoe UI Emoji, Segoe UI Symbol";
        return new FontFamily($"{primary}, {fallbackChain}");
    }

    internal static Color EnsureHighContrastAccent(Color accent, bool isDark)
    {
        var r = accent.R / 255.0;
        var g = accent.G / 255.0;
        var b = accent.B / 255.0;
        var luminance = (0.2126 * r) + (0.7152 * g) + (0.0722 * b);
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var saturation = max > 0 ? (max - min) / max : 0.0;

        if (isDark)
        {
            // Dark or desaturated accents (e.g. Slate #5D5A58 or dark system accents) disappear on dark #11161F graphs.
            if (saturation < 0.20 && luminance < 0.55)
            {
                return Color.FromRgb(0x38, 0xBD, 0xF8);
            }

            if (luminance < 0.30)
            {
                return AppearancePaletteBuilder.Mix(accent, Color.FromRgb(0x93, 0xC5, 0xFD), 0.52);
            }

            return Color.FromRgb(accent.R, accent.G, accent.B);
        }

        if (saturation < 0.20 && luminance > 0.55)
        {
            return Color.FromRgb(0x25, 0x63, 0xEB);
        }

        if (luminance > 0.62)
        {
            return AppearancePaletteBuilder.Mix(accent, Color.FromRgb(0x1D, 0x4E, 0xD8), 0.65);
        }

        return Color.FromRgb(accent.R, accent.G, accent.B);
    }

    private static string NormalizeOptionalHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return string.Empty;
        }

        var trimmed = hex.Trim();
        if (!trimmed.StartsWith('#'))
        {
            trimmed = "#" + trimmed;
        }

        return AppearancePaletteBuilder.TryParseColor(trimmed, out _)
            ? trimmed.ToUpperInvariant()
            : string.Empty;
    }

    private static string NormalizeHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return "#2563EB";
        }

        var trimmed = hex.Trim();
        if (!trimmed.StartsWith('#'))
        {
            trimmed = "#" + trimmed;
        }

        try
        {
            _ = (Color)ColorConverter.ConvertFromString(trimmed);
            return trimmed.ToUpperInvariant();
        }
        catch (FormatException)
        {
            return "#2563EB";
        }
    }

    public static Brush BuildTitleBarBrush(AppearancePalette palette)
    {
        var start = palette.EffectiveTitleBarStart;
        var end = palette.EffectiveTitleBarEnd;

        if (palette.ChromeStyle is OsChromeStyle.WinXP or OsChromeStyle.WinXPOlive or OsChromeStyle.WinXPRoyale)
        {
            var topHighlight = AppearancePaletteBuilder.Mix(end, Colors.White, 0.28);
            var deepBottom = AppearancePaletteBuilder.Mix(start, Colors.Black, 0.14);
            var xpBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1)
            };
            xpBrush.GradientStops.Add(new GradientStop(topHighlight, 0.0));
            xpBrush.GradientStops.Add(new GradientStop(end, 0.22));
            xpBrush.GradientStops.Add(new GradientStop(start, 0.65));
            xpBrush.GradientStops.Add(new GradientStop(deepBottom, 1.0));
            xpBrush.Freeze();
            return xpBrush;
        }

        if (palette.ChromeStyle == OsChromeStyle.Win7Aero)
        {
            var topGlow = AppearancePaletteBuilder.Mix(end, Colors.White, 0.34);
            var midGlass = AppearancePaletteBuilder.Mix(start, end, 0.55);
            var deepGlass = AppearancePaletteBuilder.Mix(start, Colors.Black, 0.08);
            var aeroBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1)
            };
            aeroBrush.GradientStops.Add(new GradientStop(topGlow, 0.0));
            aeroBrush.GradientStops.Add(new GradientStop(midGlass, 0.46));
            aeroBrush.GradientStops.Add(new GradientStop(start, 0.52));
            aeroBrush.GradientStops.Add(new GradientStop(deepGlass, 1.0));
            aeroBrush.Freeze();
            return aeroBrush;
        }

        if (palette.ChromeStyle == OsChromeStyle.AppleLiquidGlass)
        {
            var topSpecular = AppearancePaletteBuilder.WithAlpha(
                AppearancePaletteBuilder.Mix(start, Colors.White, 0.24),
                0.78);
            var bottomGlass = AppearancePaletteBuilder.WithAlpha(end, 0.66);
            var liquidBrush = new LinearGradientBrush(topSpecular, bottomGlass, new Point(0, 0), new Point(0, 1));
            liquidBrush.Freeze();
            return liquidBrush;
        }

        if (palette.ChromeStyle is OsChromeStyle.IndigoBento or OsChromeStyle.CyanOutline or OsChromeStyle.OrchidSlate)
        {
            var bentoGrad = new LinearGradientBrush(start, end, new Point(0, 0.5), new Point(1, 0.5));
            bentoGrad.Freeze();
            return bentoGrad;
        }

        if (palette.ChromeStyle == OsChromeStyle.Win98Classic)
        {
            var win98Brush = new LinearGradientBrush(start, end, new Point(0, 0.5), new Point(1, 0.5));
            win98Brush.Freeze();
            return win98Brush;
        }

        if (start != end)
        {
            var grad = new LinearGradientBrush(start, end, new Point(0, 0), new Point(0, 1));
            grad.Freeze();
            return grad;
        }

        var solid = new SolidColorBrush(start);
        solid.Freeze();
        return solid;
    }

    private static void SetBrush(ResourceDictionary resources, string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        resources[key] = brush;
    }

    private void UpdateSystemThemeHook()
    {
        var wantHook = string.Equals(_currentSettings.Theme, "System", StringComparison.OrdinalIgnoreCase);
        if (wantHook && !_systemHooked)
        {
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            _systemHooked = true;
        }
        else if (!wantHook && _systemHooked)
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _systemHooked = false;
        }
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General &&
            !string.Equals(_currentSettings.Theme, "System", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (string.Equals(_currentSettings.Theme, "System", StringComparison.OrdinalIgnoreCase))
            {
                ApplyCore();
            }
        });
    }

    public void Dispose()
    {
        if (_systemHooked)
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _systemHooked = false;
        }
    }
}
