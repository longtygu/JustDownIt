using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using JustDownIt.Desktop.Services;

namespace JustDownIt.Desktop.Controls;

public partial class ThemedTitleBar : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title),
        typeof(string),
        typeof(ThemedTitleBar),
        new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty ShowMaximizeProperty = DependencyProperty.Register(
        nameof(ShowMaximize),
        typeof(bool),
        typeof(ThemedTitleBar),
        new PropertyMetadata(true, OnButtonFlagsChanged));

    public static readonly DependencyProperty ShowMinimizeProperty = DependencyProperty.Register(
        nameof(ShowMinimize),
        typeof(bool),
        typeof(ThemedTitleBar),
        new PropertyMetadata(true, OnButtonFlagsChanged));

    public static readonly DependencyProperty ShowIconProperty = DependencyProperty.Register(
        nameof(ShowIcon),
        typeof(bool),
        typeof(ThemedTitleBar),
        new PropertyMetadata(true, OnButtonFlagsChanged));

    public static readonly DependencyProperty UpdateBannerTextProperty = DependencyProperty.Register(
        nameof(UpdateBannerText),
        typeof(string),
        typeof(ThemedTitleBar),
        new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty UpdateBannerTooltipProperty = DependencyProperty.Register(
        nameof(UpdateBannerTooltip),
        typeof(string),
        typeof(ThemedTitleBar),
        new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty IsUpdateBannerVisibleProperty = DependencyProperty.Register(
        nameof(IsUpdateBannerVisible),
        typeof(bool),
        typeof(ThemedTitleBar),
        new PropertyMetadata(false));

    public static readonly DependencyProperty UpdateBannerCommandProperty = DependencyProperty.Register(
        nameof(UpdateBannerCommand),
        typeof(ICommand),
        typeof(ThemedTitleBar),
        new PropertyMetadata(null));

    public ThemedTitleBar()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public bool ShowMaximize
    {
        get => (bool)GetValue(ShowMaximizeProperty);
        set => SetValue(ShowMaximizeProperty, value);
    }

    public bool ShowMinimize
    {
        get => (bool)GetValue(ShowMinimizeProperty);
        set => SetValue(ShowMinimizeProperty, value);
    }

    public bool ShowIcon
    {
        get => (bool)GetValue(ShowIconProperty);
        set => SetValue(ShowIconProperty, value);
    }

    public string UpdateBannerText
    {
        get => (string)GetValue(UpdateBannerTextProperty);
        set => SetValue(UpdateBannerTextProperty, value);
    }

    public string UpdateBannerTooltip
    {
        get => (string)GetValue(UpdateBannerTooltipProperty);
        set => SetValue(UpdateBannerTooltipProperty, value);
    }

    public bool IsUpdateBannerVisible
    {
        get => (bool)GetValue(IsUpdateBannerVisibleProperty);
        set => SetValue(IsUpdateBannerVisibleProperty, value);
    }

    public ICommand? UpdateBannerCommand
    {
        get => (ICommand?)GetValue(UpdateBannerCommandProperty);
        set => SetValue(UpdateBannerCommandProperty, value);
    }

    private void OnUpdateBannerPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // Keep click from triggering BarContainer's DragMove handler.
        e.Handled = false;
    }

    private static void OnButtonFlagsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ThemedTitleBar bar)
        {
            bar.ApplyChromeStyle();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ThemeManagerService.GlobalAppearanceChanged += OnGlobalAppearanceChanged;
        ApplyChromeStyle();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ThemeManagerService.GlobalAppearanceChanged -= OnGlobalAppearanceChanged;
    }

    private void OnGlobalAppearanceChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess())
        {
            ApplyChromeStyle();
        }
        else
        {
            _ = Dispatcher.BeginInvoke(ApplyChromeStyle);
        }
    }

    public void ApplyChromeStyle()
    {
        var chrome = OsChromeStyle.Fluent;
        if (Application.Current?.Resources["App.ChromeStyle"] is OsChromeStyle current)
        {
            chrome = current;
        }

        MacTrafficCluster.Visibility = Visibility.Collapsed;
        StandardButtonsCluster.Visibility = Visibility.Collapsed;
        XpButtonsCluster.Visibility = Visibility.Collapsed;
        AeroButtonsCluster.Visibility = Visibility.Collapsed;
        Win98ButtonsCluster.Visibility = Visibility.Collapsed;
        LinuxButtonsCluster.Visibility = Visibility.Collapsed;
        KaliButtonsCluster.Visibility = Visibility.Collapsed;

        AppIconImg.Visibility = ShowIcon ? Visibility.Visible : Visibility.Collapsed;
        BarContainer.BorderThickness = chrome is OsChromeStyle.KdeBreeze or OsChromeStyle.KaliXfce
            ? new Thickness(0, 0, 0, 2)
            : new Thickness(0, 0, 0, 1);

        // Authentic subtle title text shadow on glossy Windows XP title bars
        TitleText.Effect = chrome is OsChromeStyle.WinXP or OsChromeStyle.WinXPOlive or OsChromeStyle.WinXPRoyale
            ? new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 2.5,
                ShadowDepth = 1,
                Direction = 315,
                Opacity = 0.55
            }
            : null;

        // Authentic 46px flat caption width for Windows 10 / 8 vs 42px for Windows 11 Fluent / KDE
        var stdBtnWidth = chrome is OsChromeStyle.Win10Fluent or OsChromeStyle.Win8Metro ? 46.0 : 42.0;
        StdMinBtn.Width = stdBtnWidth;
        StdMaxBtn.Width = stdBtnWidth;
        StdCloseBtn.Width = stdBtnWidth;

        var minVis = ShowMinimize ? Visibility.Visible : Visibility.Collapsed;
        var maxVis = ShowMaximize ? Visibility.Visible : Visibility.Collapsed;

        switch (chrome)
        {
            case OsChromeStyle.MacOsAqua:
            case OsChromeStyle.MacOsGraphite:
            case OsChromeStyle.AppleLiquidGlass:
            case OsChromeStyle.PlumSunset:
                MacTrafficCluster.Visibility = Visibility.Visible;
                MacMinBtn.Visibility = minVis;
                MacMaxBtn.Visibility = maxVis;
                TitleCluster.HorizontalAlignment = HorizontalAlignment.Center;
                TitleCluster.Margin = new Thickness(72, 0, 72, 0);

                if (chrome == OsChromeStyle.MacOsGraphite)
                {
                    MacCloseBtn.Background = new SolidColorBrush(Color.FromRgb(0x7E, 0x84, 0x8F));
                    MacMinBtn.Background = new SolidColorBrush(Color.FromRgb(0x95, 0x9B, 0xA6));
                    MacMaxBtn.Background = new SolidColorBrush(Color.FromRgb(0x6D, 0x73, 0x7E));
                }
                else if (chrome == OsChromeStyle.AppleLiquidGlass)
                {
                    MacCloseBtn.Background = new SolidColorBrush(Color.FromArgb(0xE8, 0xFF, 0x5F, 0x57));
                    MacMinBtn.Background = new SolidColorBrush(Color.FromArgb(0xE8, 0xFE, 0xBC, 0x2E));
                    MacMaxBtn.Background = new SolidColorBrush(Color.FromArgb(0xE8, 0x28, 0xC8, 0x40));
                }
                else
                {
                    MacCloseBtn.Background = new SolidColorBrush(Color.FromRgb(0xFF, 0x5F, 0x56));
                    MacMinBtn.Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xBD, 0x2E));
                    MacMaxBtn.Background = new SolidColorBrush(Color.FromRgb(0x27, 0xC9, 0x3F));
                }
                break;

            case OsChromeStyle.WinXP:
            case OsChromeStyle.WinXPOlive:
            case OsChromeStyle.WinXPRoyale:
                XpButtonsCluster.Visibility = Visibility.Visible;
                XpMinBtn.Visibility = minVis;
                XpMaxBtn.Visibility = maxVis;
                TitleCluster.HorizontalAlignment = HorizontalAlignment.Left;
                TitleCluster.Margin = new Thickness(12, 0, 100, 0);

                var xpBtnColor = chrome == OsChromeStyle.WinXPOlive
                    ? Color.FromRgb(0x88, 0x9E, 0x58)
                    : chrome == OsChromeStyle.WinXPRoyale
                        ? Color.FromRgb(0x25, 0x62, 0xC7)
                        : Color.FromRgb(0x2B, 0x74, 0xE8);
                var xpCloseColor = chrome == OsChromeStyle.WinXPOlive
                    ? Color.FromRgb(0xE0, 0x53, 0x2C)
                    : Color.FromRgb(0xDC, 0x45, 0x28);
                XpMinBtn.Background = new SolidColorBrush(xpBtnColor);
                XpMaxBtn.Background = new SolidColorBrush(xpBtnColor);
                XpCloseBtn.Background = new SolidColorBrush(xpCloseColor);
                break;

            case OsChromeStyle.Win7Aero:
                AeroButtonsCluster.Visibility = Visibility.Visible;
                AeroMinBtn.Visibility = minVis;
                AeroMaxBtn.Visibility = maxVis;
                TitleCluster.HorizontalAlignment = HorizontalAlignment.Left;
                TitleCluster.Margin = new Thickness(12, 0, 125, 0);
                break;

            case OsChromeStyle.Win98Classic:
                Win98ButtonsCluster.Visibility = Visibility.Visible;
                Win98MinBtn.Visibility = minVis;
                Win98MaxBtn.Visibility = maxVis;
                TitleCluster.HorizontalAlignment = HorizontalAlignment.Left;
                TitleCluster.Margin = new Thickness(10, 0, 90, 0);
                break;

            case OsChromeStyle.GnomeAdwaita:
            case OsChromeStyle.UbuntuYaru:
                LinuxButtonsCluster.Visibility = Visibility.Visible;
                LinuxMinBtn.Visibility = minVis;
                LinuxMaxBtn.Visibility = maxVis;
                TitleCluster.HorizontalAlignment = HorizontalAlignment.Center;
                TitleCluster.Margin = new Thickness(90, 0, 90, 0);
                if (chrome == OsChromeStyle.UbuntuYaru)
                {
                    LinuxCloseBtn.Background = new SolidColorBrush(Color.FromRgb(0xE9, 0x54, 0x20));
                    LinuxCloseBtn.Foreground = Brushes.White;
                }
                else
                {
                    LinuxCloseBtn.SetResourceReference(BackgroundProperty, "App.LinuxBtnBg");
                    LinuxCloseBtn.SetResourceReference(ForegroundProperty, "App.TitleBarText");
                }
                break;

            case OsChromeStyle.KaliXfce:
                KaliButtonsCluster.Visibility = Visibility.Visible;
                KaliMinBtn.Visibility = minVis;
                KaliMaxBtn.Visibility = maxVis;
                TitleCluster.HorizontalAlignment = HorizontalAlignment.Left;
                TitleCluster.Margin = new Thickness(12, 0, 110, 0);
                break;

            default:
                StandardButtonsCluster.Visibility = Visibility.Visible;
                StdMinBtn.Visibility = minVis;
                StdMaxBtn.Visibility = maxVis;
                TitleCluster.HorizontalAlignment = HorizontalAlignment.Left;
                TitleCluster.Margin = new Thickness(12, 0, 140, 0);
                break;
        }
    }

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || IsInsideButton(e.OriginalSource as DependencyObject))
        {
            return;
        }

        var win = Window.GetWindow(this);
        if (win is null)
        {
            return;
        }

        if (e.ClickCount == 2 && ShowMaximize)
        {
            ToggleMaximize(win);
            return;
        }

        try
        {
            win.DragMove();
        }
        catch (InvalidOperationException)
        {
            // Ignore when mouse button already released.
        }
    }

    private void OnMinimizeClicked(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is { } win)
        {
            win.WindowState = WindowState.Minimized;
        }
    }

    private void OnMaximizeClicked(object sender, RoutedEventArgs e)
    {
        if (ShowMaximize && Window.GetWindow(this) is { } win)
        {
            ToggleMaximize(win);
        }
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        Window.GetWindow(this)?.Close();
    }

    private static bool IsInsideButton(DependencyObject? source)
    {
        var current = source;
        while (current is not null)
        {
            if (current is Button)
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private static void ToggleMaximize(Window win)
    {
        win.WindowState = win.WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }
}
