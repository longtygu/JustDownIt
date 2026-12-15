using System.IO;
using System.Windows;
using JustDownIt.Desktop.Controls;
using JustDownIt.Desktop.Services;
using JustDownIt.Desktop.ViewModels;
using Microsoft.Win32;

namespace JustDownIt.Desktop.Views;

public partial class MediaDownloadDialog : AppFluentWindow
{
    private readonly MediaDownloadViewModel _viewModel;

    public MediaDownloadDialog(MediaDownloadViewModel viewModel, ThemeManagerService themeManager)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = _viewModel;

        _viewModel.CloseRequested += OnCloseRequested;
        SourceInitialized += (_, _) => themeManager.ApplyToWindow(this);
        Closing += (_, _) => _viewModel.DetachActiveDownloadOnClose();
        Closed += (_, _) =>
        {
            _viewModel.CloseRequested -= OnCloseRequested;
            _viewModel.Dispose();
        };
    }

    private void OnBrowseFolderClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            InitialDirectory = Directory.Exists(_viewModel.SaveDirectory)
                ? _viewModel.SaveDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            _viewModel.SaveDirectory = dialog.FolderName;
        }
    }

    private void OnCloseRequested(object? sender, bool accepted)
    {
        void ApplyClose()
        {
            try
            {
                DialogResult = accepted;
            }
            catch (InvalidOperationException)
            {
                // Window not shown modally or already closing.
            }

            Close();
        }

        if (Dispatcher.CheckAccess())
        {
            ApplyClose();
        }
        else
        {
            _ = Dispatcher.BeginInvoke(ApplyClose);
        }
    }
}
