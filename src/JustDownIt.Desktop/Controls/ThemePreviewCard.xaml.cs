using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using JustDownIt.Desktop.Services;

namespace JustDownIt.Desktop.Controls;

public sealed record ThemePreviewSnapshot(
    string DisplayName,
    string Description,
    string ChromeBadgeLabel,
    string ModeLabel,
    string FontFamilyName,
    double CardCornerRadius,
    double ButtonCornerRadius,
    bool IsDark,
    AppearancePalette Palette,
    Brush? WindowBgOverride = null,
    Brush? TabAreaBgOverride = null,
    Brush? TitleBarBgOverride = null,
    Brush? CardBgOverride = null,
    Color? TitleBarTextOverride = null);

public partial class ThemePreviewCard : UserControl
{
    public static readonly DependencyProperty PreviewDataProperty = DependencyProperty.Register(
        nameof(PreviewData),
        typeof(ThemePreviewSnapshot),
        typeof(ThemePreviewCard),
        new PropertyMetadata(null, OnPreviewDataChanged));

    public ThemePreviewCard()
    {
        InitializeComponent();
    }

    public ThemePreviewSnapshot? PreviewData
    {
        get => (ThemePreviewSnapshot?)GetValue(PreviewDataProperty);
        set => SetValue(PreviewDataProperty, value);
    }

    private static void OnPreviewDataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ThemePreviewCard card && e.NewValue is ThemePreviewSnapshot snap)
        {
            card.RenderPreview(snap);
        }
    }

    private void RenderPreview(ThemePreviewSnapshot snap)
    {
        var p = snap.Palette;
        var font = new FontFamily(string.IsNullOrWhiteSpace(snap.FontFamilyName) ? "Segoe UI" : snap.FontFamilyName);
        MiniWindowFrame.SetValue(TextBlock.FontFamilyProperty, font);

        Brush winSurf = snap.WindowBgOverride ?? new SolidColorBrush(Color.FromArgb(255, p.WindowSurface.R, p.WindowSurface.G, p.WindowSurface.B));
        Brush panel = snap.TabAreaBgOverride ?? new SolidColorBrush(Color.FromArgb(255, p.Panel.R, p.Panel.G, p.Panel.B));
        Brush card = snap.CardBgOverride ?? new SolidColorBrush(Color.FromArgb(255, p.Card.R, p.Card.G, p.Card.B));
        var cardInner = new SolidColorBrush(Color.FromArgb(255, p.CardInner.R, p.CardInner.G, p.CardInner.B));
        var border = new SolidColorBrush(p.CardBorder);
        var accent = new SolidColorBrush(p.Accent);
        var progress = new SolidColorBrush(p.EffectiveProgressFill);
        var titleBg = snap.TitleBarBgOverride ?? ThemeManagerService.BuildTitleBarBrush(p);
        var titleText = new SolidColorBrush(snap.TitleBarTextOverride ?? p.EffectiveTitleBarText);
        var textPrimary = new SolidColorBrush(snap.IsDark ? Color.FromRgb(0xF3, 0xF6, 0xFC) : Color.FromRgb(0x11, 0x18, 0x27));
        var textSecondary = new SolidColorBrush(snap.IsDark ? Color.FromRgb(0x9C, 0xA8, 0xBA) : Color.FromRgb(0x4B, 0x55, 0x63));

        ChromeBadgeText.Text = snap.ChromeBadgeLabel;

        var frameRadius = p.ChromeStyle is OsChromeStyle.Win8Metro or OsChromeStyle.Win98Classic or OsChromeStyle.Win10Fluent
            ? 0.0
            : Math.Min(10.0, Math.Max(4.0, snap.CardCornerRadius));
        var cardRad = new CornerRadius(Math.Min(10.0, snap.CardCornerRadius));
        var btnRad = new CornerRadius(Math.Min(8.0, snap.ButtonCornerRadius));

        MiniWindowFrame.Background = winSurf;
        MiniWindowFrame.BorderBrush = p.ChromeStyle switch
        {
            OsChromeStyle.Win98Classic => new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80)),
            OsChromeStyle.Win10Fluent or OsChromeStyle.KaliXfce => accent,
            OsChromeStyle.AppleLiquidGlass => new SolidColorBrush(Color.FromArgb(snap.IsDark ? (byte)0x55 : (byte)0xCC, 0xFF, 0xFF, 0xFF)),
            _ => border
        };
        MiniWindowFrame.BorderThickness = p.HasClassicBevel ? new Thickness(2) : new Thickness(1);
        MiniWindowFrame.CornerRadius = new CornerRadius(frameRadius);

        MiniTitleBar.Background = titleBg;
        MiniTitleBar.BorderBrush = p.ChromeStyle is OsChromeStyle.KdeBreeze or OsChromeStyle.KaliXfce ? accent : border;
        MiniTitleBar.BorderThickness = p.ChromeStyle is OsChromeStyle.KdeBreeze or OsChromeStyle.KaliXfce
            ? new Thickness(0, 0, 0, 2)
            : new Thickness(0, 0, 0, 1);
        MiniTitleText.Foreground = titleText;
        MiniGloss.Visibility = p.HasGlossHighlight ? Visibility.Visible : Visibility.Collapsed;

        // Reset all chrome button clusters
        MiniMacDots.Visibility = Visibility.Collapsed;
        MiniStdBtns.Visibility = Visibility.Collapsed;
        MiniXpBtns.Visibility = Visibility.Collapsed;
        MiniAeroBtns.Visibility = Visibility.Collapsed;
        MiniWin98Btns.Visibility = Visibility.Collapsed;
        MiniLinuxBtns.Visibility = Visibility.Collapsed;
        MiniKaliBtns.Visibility = Visibility.Collapsed;

        switch (p.ChromeStyle)
        {
            case OsChromeStyle.MacOsAqua:
            case OsChromeStyle.MacOsGraphite:
            case OsChromeStyle.AppleLiquidGlass:
            case OsChromeStyle.PlumSunset:
                MiniMacDots.Visibility = Visibility.Visible;
                MiniTitleCluster.HorizontalAlignment = HorizontalAlignment.Center;
                if (p.ChromeStyle == OsChromeStyle.MacOsGraphite)
                {
                    MiniMacDot1.Fill = new SolidColorBrush(Color.FromRgb(0x7E, 0x84, 0x8F));
                    MiniMacDot2.Fill = new SolidColorBrush(Color.FromRgb(0x95, 0x9B, 0xA6));
                    MiniMacDot3.Fill = new SolidColorBrush(Color.FromRgb(0x6D, 0x73, 0x7E));
                }
                else
                {
                    MiniMacDot1.Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0x5F, 0x56));
                    MiniMacDot2.Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0xBD, 0x2E));
                    MiniMacDot3.Fill = new SolidColorBrush(Color.FromRgb(0x27, 0xC9, 0x3F));
                }
                break;

            case OsChromeStyle.WinXP:
            case OsChromeStyle.WinXPOlive:
            case OsChromeStyle.WinXPRoyale:
                MiniXpBtns.Visibility = Visibility.Visible;
                MiniTitleCluster.HorizontalAlignment = HorizontalAlignment.Left;
                var xpBtn = new SolidColorBrush(p.ChromeStyle == OsChromeStyle.WinXPOlive
                    ? Color.FromRgb(0x88, 0x9E, 0x58)
                    : p.ChromeStyle == OsChromeStyle.WinXPRoyale
                        ? Color.FromRgb(0x25, 0x62, 0xC7)
                        : Color.FromRgb(0x2B, 0x74, 0xE8));
                var xpClose = new SolidColorBrush(p.ChromeStyle == OsChromeStyle.WinXPOlive
                    ? Color.FromRgb(0xE0, 0x53, 0x2C)
                    : Color.FromRgb(0xDC, 0x45, 0x28));
                MiniXpMin.Background = xpBtn;
                MiniXpMax.Background = xpBtn;
                MiniXpClose.Background = xpClose;
                break;

            case OsChromeStyle.Win7Aero:
                MiniAeroBtns.Visibility = Visibility.Visible;
                MiniTitleCluster.HorizontalAlignment = HorizontalAlignment.Left;
                MiniAeroMin.Foreground = titleText;
                MiniAeroMax.Foreground = titleText;
                break;

            case OsChromeStyle.Win98Classic:
                MiniWin98Btns.Visibility = Visibility.Visible;
                MiniTitleCluster.HorizontalAlignment = HorizontalAlignment.Left;
                break;

            case OsChromeStyle.GnomeAdwaita:
            case OsChromeStyle.UbuntuYaru:
                MiniLinuxBtns.Visibility = Visibility.Visible;
                MiniTitleCluster.HorizontalAlignment = HorizontalAlignment.Center;
                var linuxIsLight = ThemeManagerService.GetContrastForegroundColor(p.EffectiveTitleBarStart) != Colors.White;
                MiniLinuxMin.Background = new SolidColorBrush(linuxIsLight
                    ? Color.FromArgb(0x1C, 0x00, 0x00, 0x00)
                    : Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF));
                MiniLinuxMinText.Foreground = titleText;
                if (p.ChromeStyle == OsChromeStyle.UbuntuYaru)
                {
                    MiniLinuxClose.Background = new SolidColorBrush(Color.FromRgb(0xE9, 0x54, 0x20));
                    MiniLinuxCloseText.Foreground = Brushes.White;
                }
                else
                {
                    MiniLinuxClose.Background = new SolidColorBrush(linuxIsLight
                        ? Color.FromArgb(0x22, 0x00, 0x00, 0x00)
                        : Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF));
                    MiniLinuxCloseText.Foreground = titleText;
                }
                break;

            case OsChromeStyle.KaliXfce:
                MiniKaliBtns.Visibility = Visibility.Visible;
                MiniTitleCluster.HorizontalAlignment = HorizontalAlignment.Left;
                MiniKaliMinText.Foreground = titleText;
                MiniKaliMaxText.Foreground = titleText;
                break;

            default:
                MiniStdBtns.Visibility = Visibility.Visible;
                MiniTitleCluster.HorizontalAlignment = HorizontalAlignment.Left;
                MiniStdMin.Foreground = titleText;
                MiniStdMax.Foreground = titleText;
                MiniStdClose.Foreground = titleText;
                break;
        }

        MiniToolbar.Background = panel;
        MiniToolbar.BorderBrush = border;
        MiniAddBtn.Background = accent;
        MiniAddBtn.CornerRadius = btnRad;
        MiniAddBtnText.Foreground = new SolidColorBrush(ThemeManagerService.GetContrastForegroundColor(p.Accent));
        MiniStartBtn.CornerRadius = btnRad;
        MiniPauseBtn.CornerRadius = btnRad;
        MiniSearchBox.Background = card;
        MiniSearchBox.BorderBrush = border;
        MiniSearchBox.CornerRadius = btnRad;
        MiniSearchText.Foreground = textSecondary;
        MiniSettingsPill.Background = card;
        MiniSettingsPill.BorderBrush = border;
        MiniSettingsPill.CornerRadius = btnRad;
        MiniSettingsLabel.Foreground = textPrimary;

        MiniSidebar.Background = panel;
        MiniSidebar.BorderBrush = border;
        MiniNavActive.Background = new SolidColorBrush(Color.FromArgb(snap.IsDark ? (byte)0x42 : (byte)0x26, p.Accent.R, p.Accent.G, p.Accent.B));
        MiniNavActive.CornerRadius = btnRad;
        MiniNavActiveText.Foreground = textPrimary;
        MiniNavItem1.Foreground = textSecondary;
        MiniNavItem2.Foreground = textSecondary;
        MiniNavItem3.Foreground = textSecondary;

        MiniCard1.Background = card;
        MiniCard1.BorderBrush = border;
        MiniCard1.CornerRadius = cardRad;
        MiniFile1.Foreground = textPrimary;
        MiniSpeed1.Foreground = progress;
        MiniSub1.Foreground = textSecondary;

        MiniProgressTrack.Background = cardInner;
        MiniProgressTrack.CornerRadius = new CornerRadius(Math.Min(4.5, snap.ButtonCornerRadius));
        MiniProgressFill.Background = progress;
        MiniProgressFill.CornerRadius = new CornerRadius(Math.Min(4.5, snap.ButtonCornerRadius));

        MiniCard2.Background = card;
        MiniCard2.BorderBrush = border;
        MiniCard2.CornerRadius = cardRad;
        MiniFile2.Foreground = textPrimary;
        MiniSub2.Foreground = textSecondary;

        MiniStatusBar.Background = panel;
        MiniStatusBar.BorderBrush = border;
        MiniStatusLeft.Foreground = textSecondary;
        MiniStatusRight.Foreground = progress;

        SummaryText.Text = $"{snap.DisplayName} ({snap.ModeLabel}) · Font: {snap.FontFamilyName} · Bo góc: {snap.CardCornerRadius:0}px/{snap.ButtonCornerRadius:0}px — {snap.Description}";
    }
}
