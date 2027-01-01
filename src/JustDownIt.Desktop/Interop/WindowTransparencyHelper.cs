using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using JustDownIt.Desktop.Localization;
using JustDownIt.Desktop.Services;
using Microsoft.Win32;

namespace JustDownIt.Desktop.Interop;

/// <summary>
/// Applies true per-pixel alpha transparency (1%–70%) cleanly across Windows 10 (19041+) and Windows 11,
/// with optional DWM blur / acrylic / Mica / Tabbed backdrop composition when enabled in Windows settings.
/// </summary>
public static partial class WindowTransparencyHelper
{
    private const int GwlExStyle = -20;
    private const nint WsExLayered = 0x00080000;

    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;
    private const int DwmwaSystemBackdropType = 38;
    private const int DwmwaMicaEffect = 1029;

    private const int DwmsbtNone = 1;
    private const int DwmsbtMainWindow = 2;
    private const int DwmsbtTransientWindow = 3;
    private const int DwmsbtTabbedWindow = 4;

    private const int WcaAccentPolicy = 19;
    private const int AccentDisabled = 0;
    private const int AccentEnableBlurBehind = 3;
    private const int AccentEnableAcrylicBlurBehind = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int CxLeftWidth;
        public int CxRightWidth;
        public int CyTopHeight;
        public int CyBottomHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public uint GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public nint Data;
        public int SizeOfData;
    }

    public static int OsBuild => Environment.OSVersion.Version.Build;
    public static bool IsWindows11OrGreater => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
    public static bool SupportsSystemBackdropAttribute => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621);
    public static bool SupportsAcrylicAccent => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17134);

    public static bool IsWindowsTransparencyEffectsEnabled()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("EnableTransparency") is int intVal)
            {
                return intVal != 0;
            }
        }
        catch
        {
            // Default true if inaccessible.
        }

        return true;
    }

    public static string NormalizeBackdropName(string? backdropType)
    {
        if (string.Equals(backdropType, "Auto", StringComparison.OrdinalIgnoreCase))
        {
            return IsWindows11OrGreater ? "Mica" : "None";
        }

        if (string.Equals(backdropType, "Blur", StringComparison.OrdinalIgnoreCase)) return "Blur";
        if (string.Equals(backdropType, "Acrylic", StringComparison.OrdinalIgnoreCase)) return "Acrylic";
        if (string.Equals(backdropType, "Mica", StringComparison.OrdinalIgnoreCase)) return "Mica";
        if (string.Equals(backdropType, "Tabbed", StringComparison.OrdinalIgnoreCase)) return "Tabbed";
        return "None";
    }

    public static string Apply(
        Window window,
        AppearancePalette palette,
        string? backdropType,
        bool isDarkMode,
        bool forceOpaque = false,
        int backdropBlurStrength = 60,
        Brush? windowBackgroundOverride = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(palette);

        var blurPct = Math.Clamp(backdropBlurStrength, 0, 100);
        var requested = NormalizeBackdropName(backdropType);
        var normalizedBackdrop = forceOpaque || blurPct == 0 ? "None" : requested;
        var s = palette.WindowSurface;
        var solidSurface = Color.FromRgb(s.R, s.G, s.B);
        var transparencyPct = forceOpaque
            ? 0
            : Math.Clamp((int)Math.Round((1.0 - (s.A / 255.0)) * 100.0), 0, 70);

        if (windowBackgroundOverride is not null)
        {
            window.Background = windowBackgroundOverride;
        }
        else
        {
            var bgBrush = new SolidColorBrush(forceOpaque ? solidSurface : s);
            bgBrush.Freeze();
            window.Background = bgBrush;
        }

        EnsurePerPixelChrome(window);

        var isPerPixel = window.AllowsTransparency;
        var winTransparencyOn = IsWindowsTransparencyEffectsEnabled();
        var description = DescribeEffectiveMaterial(requested, normalizedBackdrop, forceOpaque, transparencyPct, blurPct, winTransparencyOn);

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == nint.Zero)
        {
            void OnSourceInitialized(object? sender, EventArgs args)
            {
                window.SourceInitialized -= OnSourceInitialized;
                var readyHwnd = new WindowInteropHelper(window).Handle;
                if (readyHwnd != nint.Zero)
                {
                    ApplyNative(readyHwnd, palette, normalizedBackdrop, isDarkMode, forceOpaque, solidSurface, isPerPixel, blurPct);
                }
            }

            window.SourceInitialized += OnSourceInitialized;
            return description;
        }

        ApplyNative(hwnd, palette, normalizedBackdrop, isDarkMode, forceOpaque, solidSurface, isPerPixel, blurPct);
        return description;
    }

    public static void EnsurePerPixelChrome(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (!window.AllowsTransparency)
        {
            EnsureExtendedFrameChrome(window);
            return;
        }

        var existing = WindowChrome.GetWindowChrome(window);
        var targetGlass = new Thickness(0);
        var resizeBorder = window.WindowState != WindowState.Maximized &&
                           window.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip
            ? new Thickness(6)
            : default;

        if (existing is not null &&
            existing.GlassFrameThickness == targetGlass &&
            existing.ResizeBorderThickness == resizeBorder &&
            existing.CaptionHeight == 0)
        {
            return;
        }

        WindowChrome.SetWindowChrome(
            window,
            new WindowChrome
            {
                CaptionHeight = 0,
                CornerRadius = default,
                GlassFrameThickness = targetGlass,
                ResizeBorderThickness = resizeBorder,
                UseAeroCaptionButtons = false
            });
    }

    public static void EnsureExtendedFrameChrome(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (window.AllowsTransparency)
        {
            EnsurePerPixelChrome(window);
            return;
        }

        var existing = WindowChrome.GetWindowChrome(window);
        var targetGlass = new Thickness(-1);
        if (existing is not null && existing.GlassFrameThickness == targetGlass)
        {
            return;
        }

        var resizeBorder = window.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip
            ? new Thickness(4)
            : default;

        WindowChrome.SetWindowChrome(
            window,
            new WindowChrome
            {
                CaptionHeight = 0,
                CornerRadius = default,
                GlassFrameThickness = targetGlass,
                ResizeBorderThickness = resizeBorder,
                UseAeroCaptionButtons = false
            });
    }

    private static unsafe void ApplyNative(
        nint hwnd,
        AppearancePalette palette,
        string normalizedBackdrop,
        bool isDarkMode,
        bool forceOpaque,
        Color solidSurface,
        bool isPerPixel,
        int blurStrength)
    {
        if (isPerPixel)
        {
            try
            {
                var source = HwndSource.FromHwnd(hwnd);
                if (source?.CompositionTarget is not null)
                {
                    source.CompositionTarget.BackgroundColor = Colors.Transparent;
                }
            }
            catch
            {
                // Ignore transient HWND disposal.
            }

            ApplyDarkModeFrame(hwnd, isDarkMode);
            if (IsWindows11OrGreater)
            {
                SetDwmIntAttribute(hwnd, DwmwaWindowCornerPreference, DwmwcpRound);
            }

            ApplyPerPixelAccent(hwnd, palette, forceOpaque || blurStrength <= 0 ? "None" : normalizedBackdrop, blurStrength);
            return;
        }

        try
        {
            var margins = new Margins
            {
                CxLeftWidth = -1,
                CxRightWidth = -1,
                CyTopHeight = -1,
                CyBottomHeight = -1
            };
            _ = DwmExtendFrameIntoClientArea(hwnd, &margins);
        }
        catch
        {
            // Ignore safely on restricted hosts.
        }

        try
        {
            var source = HwndSource.FromHwnd(hwnd);
            if (source?.CompositionTarget is not null)
            {
                source.CompositionTarget.BackgroundColor = forceOpaque ? solidSurface : Colors.Transparent;
            }
        }
        catch
        {
            // Ignore transient HWND disposal.
        }

        ClearLayeredStyleIfPresent(hwnd);
        ApplyDarkModeFrame(hwnd, isDarkMode);
        if (IsWindows11OrGreater)
        {
            SetDwmIntAttribute(hwnd, DwmwaWindowCornerPreference, DwmwcpRound);
        }

        ApplyMaterial(hwnd, palette, forceOpaque || blurStrength <= 0 ? "None" : normalizedBackdrop, blurStrength);
    }

    private static uint ComputeAcrylicAbgrTint(AppearancePalette palette, int blurStrength, uint maxAlpha = 210)
    {
        var clamped = Math.Clamp(blurStrength, 1, 100);
        var tintAlpha = (uint)Math.Clamp((int)Math.Round(6 + ((clamped / 100.0) * (maxAlpha - 6))), 6, (int)maxAlpha);
        var surface = palette.WindowSurface;
        return (tintAlpha << 24)
            | ((uint)surface.B << 16)
            | ((uint)surface.G << 8)
            | surface.R;
    }

    private static void ApplyPerPixelAccent(
        nint hwnd,
        AppearancePalette palette,
        string normalizedBackdrop,
        int blurStrength)
    {
        if (string.Equals(normalizedBackdrop, "None", StringComparison.OrdinalIgnoreCase) ||
            blurStrength <= 0 ||
            !IsWindowsTransparencyEffectsEnabled())
        {
            SetAccentPolicy(hwnd, AccentDisabled, 0);
            return;
        }

        if (SupportsAcrylicAccent &&
            (string.Equals(normalizedBackdrop, "Acrylic", StringComparison.OrdinalIgnoreCase) ||
             (string.Equals(normalizedBackdrop, "Blur", StringComparison.OrdinalIgnoreCase) && blurStrength >= 25)))
        {
            var maxAlpha = string.Equals(normalizedBackdrop, "Acrylic", StringComparison.OrdinalIgnoreCase) ? 210u : 150u;
            SetAccentPolicy(hwnd, AccentEnableAcrylicBlurBehind, ComputeAcrylicAbgrTint(palette, blurStrength, maxAlpha));
            return;
        }

        SetAccentPolicy(hwnd, AccentEnableBlurBehind, 0);
    }

    private static void ClearLayeredStyleIfPresent(nint hwnd)
    {
        try
        {
            var style = GetWindowLongPtrCompat(hwnd);
            if ((style & WsExLayered) != 0)
            {
                _ = SetWindowLongPtrCompat(hwnd, style & ~WsExLayered);
            }
        }
        catch
        {
            // Ignore safely.
        }
    }

    private static void ApplyDarkModeFrame(nint hwnd, bool isDarkMode)
    {
        if (OsBuild < 17763)
        {
            return;
        }

        var attr = OsBuild >= 18985 ? DwmwaUseImmersiveDarkMode : DwmwaUseImmersiveDarkModeBefore20H1;
        SetDwmIntAttribute(hwnd, attr, isDarkMode ? 1 : 0);
    }

    private static void ApplyMaterial(
        nint hwnd,
        AppearancePalette palette,
        string normalizedBackdrop,
        int blurStrength)
    {
        if (string.Equals(normalizedBackdrop, "None", StringComparison.OrdinalIgnoreCase) || blurStrength <= 0)
        {
            SetAccentPolicy(hwnd, AccentDisabled, 0);
            if (SupportsSystemBackdropAttribute)
            {
                SetDwmIntAttribute(hwnd, DwmwaSystemBackdropType, DwmsbtNone);
            }
            else if (IsWindows11OrGreater)
            {
                SetDwmIntAttribute(hwnd, DwmwaMicaEffect, 0);
            }

            return;
        }

        if (SupportsSystemBackdropAttribute)
        {
            switch (normalizedBackdrop)
            {
                case "Mica":
                    SetAccentPolicy(hwnd, AccentDisabled, 0);
                    SetDwmIntAttribute(hwnd, DwmwaSystemBackdropType, DwmsbtMainWindow);
                    break;
                case "Acrylic":
                    SetAccentPolicy(hwnd, AccentDisabled, 0);
                    SetDwmIntAttribute(hwnd, DwmwaSystemBackdropType, DwmsbtTransientWindow);
                    break;
                case "Tabbed":
                    SetAccentPolicy(hwnd, AccentDisabled, 0);
                    SetDwmIntAttribute(hwnd, DwmwaSystemBackdropType, DwmsbtTabbedWindow);
                    break;
                default:
                    SetDwmIntAttribute(hwnd, DwmwaSystemBackdropType, DwmsbtNone);
                    if (SupportsAcrylicAccent && blurStrength >= 25)
                    {
                        SetAccentPolicy(hwnd, AccentEnableAcrylicBlurBehind, ComputeAcrylicAbgrTint(palette, blurStrength, 150u));
                    }
                    else
                    {
                        SetAccentPolicy(hwnd, AccentEnableBlurBehind, 0);
                    }
                    break;
            }

            return;
        }

        if (IsWindows11OrGreater && string.Equals(normalizedBackdrop, "Mica", StringComparison.OrdinalIgnoreCase))
        {
            SetAccentPolicy(hwnd, AccentDisabled, 0);
            SetDwmIntAttribute(hwnd, DwmwaMicaEffect, 1);
            return;
        }

        if (IsWindows11OrGreater)
        {
            SetDwmIntAttribute(hwnd, DwmwaMicaEffect, 0);
        }

        if (string.Equals(normalizedBackdrop, "Acrylic", StringComparison.OrdinalIgnoreCase) && SupportsAcrylicAccent)
        {
            SetAccentPolicy(hwnd, AccentEnableAcrylicBlurBehind, ComputeAcrylicAbgrTint(palette, blurStrength, 210u));
            return;
        }

        SetAccentPolicy(hwnd, AccentEnableBlurBehind, 0);
    }

    private static unsafe void SetDwmIntAttribute(nint hwnd, int attribute, int value)
    {
        try
        {
            _ = DwmSetWindowAttribute(hwnd, attribute, &value, sizeof(int));
        }
        catch
        {
            // Ignore safely on older builds.
        }
    }

    private static unsafe void SetAccentPolicy(nint hwnd, int accentState, uint gradientColor)
    {
        try
        {
            var policy = new AccentPolicy
            {
                AccentState = accentState,
                AccentFlags = accentState == AccentDisabled ? 0 : 2,
                GradientColor = gradientColor,
                AnimationId = 0
            };

            var data = new WindowCompositionAttributeData
            {
                Attribute = WcaAccentPolicy,
                SizeOfData = sizeof(AccentPolicy),
                Data = (nint)(&policy)
            };

            _ = SetWindowCompositionAttribute(hwnd, &data);
        }
        catch
        {
            // Ignore safely when unsupported.
        }
    }

    private static string DescribeEffectiveMaterial(
        string requested,
        string normalizedBackdrop,
        bool forceOpaque,
        int transparencyPct,
        int blurPct,
        bool winTransparencyOn)
    {
        var loc = LocalizationManager.Instance;
        var buildText = OsBuild.ToString(CultureInfo.InvariantCulture);

        if (forceOpaque)
        {
            var note = !string.Equals(requested, "None", StringComparison.OrdinalIgnoreCase)
                ? loc.Format("Material_OpaqueDisabledNote", requested)
                : string.Empty;
            return loc.Format("Material_Solid", note, buildText);
        }

        if (string.Equals(normalizedBackdrop, "None", StringComparison.OrdinalIgnoreCase))
        {
            return loc.Format("Material_PureGlass", transparencyPct, buildText);
        }

        if (!winTransparencyOn)
        {
            return loc.Format("Material_WinTransparencyOff", transparencyPct, normalizedBackdrop, buildText);
        }

        var label = normalizedBackdrop switch
        {
            "Acrylic" when SupportsAcrylicAccent => $"Acrylic ({blurPct}%)",
            "Mica" => IsWindows11OrGreater ? $"Mica / Blur ({blurPct}%)" : $"Mica → Blur ({blurPct}%)",
            "Tabbed" => IsWindows11OrGreater ? $"Mica Alt / Blur ({blurPct}%)" : $"Mica Alt → Blur ({blurPct}%)",
            _ => $"Blur ({blurPct}%)"
        };

        return loc.Format("Material_Combined", label, transparencyPct, buildText);
    }

    private static nint GetWindowLongPtrCompat(nint hwnd) =>
        nint.Size == 8 ? GetWindowLongPtr64(hwnd, GwlExStyle) : GetWindowLong32(hwnd, GwlExStyle);

    private static nint SetWindowLongPtrCompat(nint hwnd, nint newStyle) =>
        nint.Size == 8 ? SetWindowLongPtr64(hwnd, GwlExStyle, newStyle) : SetWindowLong32(hwnd, GwlExStyle, newStyle);

    [LibraryImport("dwmapi.dll")]
    private static unsafe partial int DwmExtendFrameIntoClientArea(nint hWnd, Margins* pMarInset);

    [LibraryImport("dwmapi.dll")]
    private static unsafe partial int DwmSetWindowAttribute(nint hwnd, int dwAttribute, void* pvAttribute, int cbAttribute);

    [LibraryImport("user32.dll")]
    private static unsafe partial int SetWindowCompositionAttribute(nint hwnd, WindowCompositionAttributeData* data);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static partial nint GetWindowLongPtr64(nint hwnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static partial nint GetWindowLong32(nint hwnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static partial nint SetWindowLongPtr64(nint hwnd, int nIndex, nint dwNewLong);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static partial nint SetWindowLong32(nint hwnd, int nIndex, nint dwNewLong);
}
