using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JustDownIt.Core.Engine;
using JustDownIt.Core.Models;
using JustDownIt.Desktop.Controls;
using JustDownIt.Desktop.Services;
using JustDownIt.Desktop.ViewModels;
using Xunit;

namespace JustDownIt.Tests.Polish;

public sealed class OsThemeStudioTests
{
    private static readonly string[] NewV2ThemeIds =
        ["BraunTactile", "IndigoBento", "CyanOutline", "PlumSunset", "ObsidianCobalt", "OrchidSlate"];
    [Fact]
    public void BuiltInPresets_ContainsAll31OsAndStyleThemesWithDistinctChromes()
    {
        var presets = AppearancePaletteBuilder.BuiltInPresets;
        Assert.Equal(31, presets.Count);
        Assert.Equal(31, presets.Select(static p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var osSkins = presets.Where(static p => p.Category == "OS Skin").ToList();
        var styles = presets.Where(static p => p.Category == "Style").ToList();
        Assert.Equal(15, osSkins.Count);
        Assert.Equal(16, styles.Count);

        // Verify 6 newly backported V2 tactile/bento/glass style themes
        Assert.Equal(OsChromeStyle.BraunTactile, AppearancePaletteBuilder.ResolvePreset("BraunTactile").ChromeStyle);
        Assert.Equal(OsChromeStyle.IndigoBento, AppearancePaletteBuilder.ResolvePreset("IndigoBento").ChromeStyle);
        Assert.Equal(OsChromeStyle.CyanOutline, AppearancePaletteBuilder.ResolvePreset("CyanOutline").ChromeStyle);
        Assert.Equal(OsChromeStyle.PlumSunset, AppearancePaletteBuilder.ResolvePreset("PlumSunset").ChromeStyle);
        Assert.Equal(OsChromeStyle.ObsidianCobalt, AppearancePaletteBuilder.ResolvePreset("ObsidianCobalt").ChromeStyle);
        Assert.Equal(OsChromeStyle.OrchidSlate, AppearancePaletteBuilder.ResolvePreset("OrchidSlate").ChromeStyle);

        // Verify authentic OS chrome assignments
        Assert.Equal(OsChromeStyle.Win10Fluent, AppearancePaletteBuilder.ResolvePreset("Win10").ChromeStyle);
        Assert.Equal(OsChromeStyle.WinXP, AppearancePaletteBuilder.ResolvePreset("WinXP").ChromeStyle);
        Assert.Equal(OsChromeStyle.WinXPOlive, AppearancePaletteBuilder.ResolvePreset("WinXPOlive").ChromeStyle);
        Assert.Equal(OsChromeStyle.WinXPRoyale, AppearancePaletteBuilder.ResolvePreset("WinXPRoyale").ChromeStyle);
        Assert.Equal(OsChromeStyle.Win7Aero, AppearancePaletteBuilder.ResolvePreset("Aero").ChromeStyle);
        Assert.Equal(OsChromeStyle.Win8Metro, AppearancePaletteBuilder.ResolvePreset("Win8Metro").ChromeStyle);
        Assert.Equal(OsChromeStyle.Win98Classic, AppearancePaletteBuilder.ResolvePreset("Win98Classic").ChromeStyle);
        Assert.Equal(OsChromeStyle.MacOsAqua, AppearancePaletteBuilder.ResolvePreset("MacOsAqua").ChromeStyle);
        Assert.Equal(OsChromeStyle.MacOsGraphite, AppearancePaletteBuilder.ResolvePreset("MacOsGraphite").ChromeStyle);
        Assert.Equal(OsChromeStyle.AppleLiquidGlass, AppearancePaletteBuilder.ResolvePreset("AppleLiquidGlass").ChromeStyle);
        Assert.Equal(OsChromeStyle.GnomeAdwaita, AppearancePaletteBuilder.ResolvePreset("Adwaita").ChromeStyle);
        Assert.Equal(OsChromeStyle.KdeBreeze, AppearancePaletteBuilder.ResolvePreset("Breeze").ChromeStyle);
        Assert.Equal(OsChromeStyle.UbuntuYaru, AppearancePaletteBuilder.ResolvePreset("UbuntuYaru").ChromeStyle);
        Assert.Equal(OsChromeStyle.KaliXfce, AppearancePaletteBuilder.ResolvePreset("KaliLinux").ChromeStyle);

        // Verify razor-sharp 0px corners on Win8 Metro and Win98 Classic survive NormalizeAppearance
        var metroNorm = ThemeManagerService.NormalizeAppearance(new PortableSettings
        {
            ThemePreset = "Win8Metro",
            CardCornerRadius = 0,
            ButtonCornerRadius = 0
        });
        Assert.Equal(0.0, metroNorm.CardCornerRadius);
        Assert.Equal(0.0, metroNorm.ButtonCornerRadius);

        // Every preset builds valid Light & Dark palettes + TitleBar brushes cleanly
        foreach (var preset in presets)
        {
            foreach (var isDark in new[] { true, false })
            {
                var palette = AppearancePaletteBuilder.Build(isDark, preset.AccentHex, 1.0, "None", 1.0, 0.08, themePreset: preset.Id);
                var brush = ThemeManagerService.BuildTitleBarBrush(palette);
                Assert.NotNull(brush);
                Assert.True(brush.IsFrozen);
            }
        }
    }

    [Fact]
    public void ExternalThemeImporter_ParsesBase16YamlAndPywalJson()
    {
        var base16Yaml = """
            scheme: "Gruvbox Dark Medium"
            author: "Dawid Kurek"
            base00: "282828"
            base01: "3c3836"
            base05: "d5c4a1"
            base0B: "b8bb26"
            base0D: "83a598"
            """;

        var b16 = ExternalThemeImporter.ParseFileContent("gruvbox.yaml", base16Yaml);
        Assert.Equal("Gruvbox Dark Medium", b16.Name);
        Assert.Equal("Dark", b16.ThemeMode);
        Assert.Equal("#282828", b16.CustomSurfaceColorHex);
        Assert.Equal("#3C3836", b16.CustomCardColorHex);
        Assert.Equal("#83A598", b16.AccentColorHex);
        Assert.Equal("#B8BB26", b16.CustomProgressColorHex);

        var pywalJson = """
            {
              "wallpaper": "C:\\Wallpapers\\sunset.jpg",
              "special": { "background": "#f8f4ec", "foreground": "#1e1a16" },
              "colors": { "color2": "#2f9e44", "color4": "#1971c2" }
            }
            """;

        var wal = ExternalThemeImporter.ParseFileContent("colors.json", pywalJson);
        Assert.Equal("Light", wal.ThemeMode);
        Assert.Equal("#F8F4EC", wal.CustomSurfaceColorHex);
        Assert.Equal("#1971C2", wal.AccentColorHex);
        Assert.Equal("#2F9E44", wal.CustomProgressColorHex);
    }

    [Fact]
    public void SettingsViewModel_ComboBoxPresetAndCategoryFilterUpdateLivePreviewAndRenderOnSta()
    {
        Exception? staEx = null;
        var thread = new Thread(() =>
        {
            try
            {
                var tmpDir = Path.Combine(Path.GetTempPath(), "jdi-ostheme-test-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tmpDir);
                try
                {
                    var settings = new PortableSettings();
                    var store = new PortableSettingsStore(Path.Combine(tmpDir, "config.json"));
                    using var themeManager = new ThemeManagerService();
                    using var vm = new SettingsViewModel(
                        settings,
                        store,
                        new TokenBucketBandwidthLimiter(),
                        themeManager,
                        new FakeStartupRegistry(),
                        new FakeClipboardMonitor());

                    Assert.Equal(31, vm.FilteredThemePresets.Count);
                    Assert.NotNull(vm.LiveThemePreview);

                    // Filter to OS skins only (15)
                    vm.SetThemeCategoryFilterCommand.Execute("OS Skin");
                    Assert.Equal(15, vm.FilteredThemePresets.Count);

                    // Filter to Styles (16 styles; currently-selected OS Skin stays pinned so ComboBox stays valid)
                    vm.SetThemeCategoryFilterCommand.Execute("Style");
                    Assert.Equal(16, vm.FilteredThemePresets.Count(static p => p.Category == "Style"));
                    foreach (var newId in NewV2ThemeIds)
                    {
                        vm.SelectedThemePreset = newId;
                        Assert.NotNull(vm.LiveThemePreview);
                        var card = new ThemePreviewCard { PreviewData = vm.LiveThemePreview };
                        Assert.NotNull(card.PreviewData);
                    }

                    vm.SetThemeCategoryFilterCommand.Execute("All");
                    Assert.Equal(31, vm.FilteredThemePresets.Count);

                    // Selecting Apple Liquid Glass activates translucent Acrylic glass & updates LiveThemePreview cleanly
                    vm.SelectedThemePreset = "AppleLiquidGlass";
                    Assert.Equal(OsChromeStyle.AppleLiquidGlass, vm.LiveThemePreview!.Palette.ChromeStyle);
                    Assert.Equal("Acrylic", vm.SelectedBackdrop);
                    Assert.Equal(22, vm.WindowTransparencyPercent);
                    var previewGlass = new ThemePreviewCard { PreviewData = vm.LiveThemePreview };
                    Assert.NotNull(previewGlass.PreviewData);

                    // Selecting Windows 10 & Kali Linux updates LiveThemePreview cleanly
                    vm.SelectedThemePreset = "Win10";
                    Assert.Equal(OsChromeStyle.Win10Fluent, vm.LiveThemePreview!.Palette.ChromeStyle);
                    var previewWin10 = new ThemePreviewCard { PreviewData = vm.LiveThemePreview };
                    Assert.NotNull(previewWin10.PreviewData);

                    vm.SelectedThemePreset = "KaliLinux";
                    Assert.Equal(OsChromeStyle.KaliXfce, vm.LiveThemePreview!.Palette.ChromeStyle);
                    var previewKali = new ThemePreviewCard { PreviewData = vm.LiveThemePreview };
                    Assert.NotNull(previewKali.PreviewData);

                    // Selecting macOS Aqua via ComboBox property updates LiveThemePreview immediately
                    vm.SelectedThemePreset = "MacOsAqua";
                    Assert.NotNull(vm.LiveThemePreview);
                    Assert.Equal(OsChromeStyle.MacOsAqua, vm.LiveThemePreview!.Palette.ChromeStyle);
                    Assert.Equal("Light", vm.SelectedTheme);

                    // Selecting Windows XP Luna Blue switches font to Tahoma and Chrome to WinXP
                    vm.SelectedThemePreset = "WinXP";
                    Assert.Equal(OsChromeStyle.WinXP, vm.LiveThemePreview!.Palette.ChromeStyle);
                    Assert.Equal("Tahoma", vm.SelectedFontFamily);

                    // Instantiate ThemePreviewCard & ThemedTitleBar on STA thread and bind snapshot cleanly
                    var previewCard = new ThemePreviewCard { PreviewData = vm.LiveThemePreview };
                    Assert.NotNull(previewCard.PreviewData);

                    var titleBar = new ThemedTitleBar { Title = "JustDownIt" };
                    titleBar.ApplyChromeStyle();
                }
                finally
                {
                    try { Directory.Delete(tmpDir, recursive: true); } catch { }
                }
            }
            catch (Exception ex)
            {
                staEx = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "STA theme studio test timed out.");
        if (staEx is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(staEx).Throw();
        }
    }

    private sealed class FakeStartupRegistry : IStartupRegistryService
    {
        public bool IsEnabled() => false;
        public void SetEnabled(bool enabled, string executablePath) { }
    }

    private sealed class FakeClipboardMonitor : JustDownIt.Core.Abstractions.IClipboardMonitorService
    {
        public bool IsMonitoring => false;
        public event EventHandler<ClipboardUrlDetectedEventArgs>? UrlsDetected { add { } remove { } }
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
    }
}
