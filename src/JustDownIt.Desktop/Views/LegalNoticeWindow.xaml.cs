using System.Windows;
using JustDownIt.Desktop.Controls;
using JustDownIt.Desktop.Services;
using Wpf.Ui.Controls;

namespace JustDownIt.Desktop.Views;

public partial class LegalNoticeWindow : AppFluentWindow
{
    private readonly ThemeManagerService _themeManager;

    public LegalNoticeWindow(ThemeManagerService themeManager)
    {
        InitializeComponent();
        _themeManager = themeManager;
        SourceInitialized += (_, _) => _themeManager.ApplyToWindow(this);
        SelectDocument("DISCLAIMER");
    }

    private void OnSelectDocClicked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string key)
        {
            SelectDocument(key);
        }
    }

    private void SelectDocument(string key)
    {
        DocumentViewerBox.Text = LegalDocumentsProvider.LoadDocument(key);
        DocumentViewerBox.ScrollToHome();

        BtnDisclaimer.Appearance = key == "DISCLAIMER" ? ControlAppearance.Primary : ControlAppearance.Secondary;
        BtnPrivacy.Appearance = key == "PRIVACY" ? ControlAppearance.Primary : ControlAppearance.Secondary;
        BtnLicense.Appearance = key == "LICENSE" ? ControlAppearance.Primary : ControlAppearance.Secondary;
        BtnSecurity.Appearance = key == "SECURITY" ? ControlAppearance.Primary : ControlAppearance.Secondary;
        BtnThirdParty.Appearance = key == "THIRD_PARTY" ? ControlAppearance.Primary : ControlAppearance.Secondary;
    }

    private void OnAcceptClicked(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void OnDeclineClicked(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
