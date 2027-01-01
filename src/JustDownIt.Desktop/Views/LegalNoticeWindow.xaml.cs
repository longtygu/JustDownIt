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
        ClampToWorkArea();
        SourceInitialized += (_, _) => _themeManager.ApplyToWindow(this);
        SelectDocument(LegalDocumentsProvider.DisclaimerKey);
    }

    private void ClampToWorkArea()
    {
        var workArea = SystemParameters.WorkArea;
        if (workArea.Width > 0 && workArea.Height > 0)
        {
            var maxW = Math.Max(480, workArea.Width - 40);
            var maxH = Math.Max(420, workArea.Height - 40);
            Width = Math.Min(780, maxW);
            Height = Math.Min(640, maxH);
            MinWidth = Math.Min(640, maxW);
            MinHeight = Math.Min(520, maxH);
        }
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

        BtnDisclaimer.Appearance = key == LegalDocumentsProvider.DisclaimerKey ? ControlAppearance.Primary : ControlAppearance.Secondary;
        BtnPrivacy.Appearance = key == LegalDocumentsProvider.PrivacyKey ? ControlAppearance.Primary : ControlAppearance.Secondary;
        BtnLicense.Appearance = key == LegalDocumentsProvider.LicenseKey ? ControlAppearance.Primary : ControlAppearance.Secondary;
        BtnSecurity.Appearance = key == LegalDocumentsProvider.SecurityKey ? ControlAppearance.Primary : ControlAppearance.Secondary;
        BtnThirdParty.Appearance = key == LegalDocumentsProvider.ThirdPartyKey ? ControlAppearance.Primary : ControlAppearance.Secondary;
        BtnNotice.Appearance = key == LegalDocumentsProvider.NoticeKey ? ControlAppearance.Primary : ControlAppearance.Secondary;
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
