using JustDownIt.Core.Models;

namespace JustDownIt.Desktop.Services;

public interface IWindowNavigator
{
    void ShowMainWindow();
    void ShowAddDownloadDialog(string? prefilledUrl = null);
    void ShowMediaDownloadDialog(string? prefilledUrl = null);
    void ShowMediaDownloadDialog(BrowserMediaDownloadRequestedEventArgs args) => ShowMediaDownloadDialog(args.Url);
    void ShowMediaConverterWindow(IReadOnlyList<string>? initialFilePaths = null) { }
    void ShowTorrentSelectionDialog(string? prefilledSource = null);
    void ShowTorrentFilesDialog(string downloadId, string displayName) { }
    void ShowBatchDownloadDialog();
    void ShowQueueManagerWindow();
    void ShowCategoryRulesWindow();
    void ShowPowerCountdownDialog(PostCompletionAction action);
    void ShowSettingsWindow();
    void ShowSettingsWindow(int initialTabIndex) => ShowSettingsWindow();
    void ShowDonateDialog() { }
    void ShowTaskDetailsWindow(string downloadId);
    bool ShowRefreshAddressDialog(string downloadId) => false;
    void ShowBrowserDownloadPopup(BrowserDownloadInterceptedEventArgs args);
    void SetMiniWidgetVisible(bool visible);
    void SetDropZoneVisible(bool visible);
    void CloseAuxiliaryWindows();
    void RequestExitApplication();
    void OpenFile(string filePath);
    void OpenContainingFolder(string filePath);
}
