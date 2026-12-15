using System.IO;
using System.Windows;
using JustDownIt.Desktop.Controls;
using JustDownIt.Desktop.Services;
using JustDownIt.Desktop.ViewModels;
using Microsoft.Win32;

namespace JustDownIt.Desktop.Views;

public partial class MediaConverterWindow : AppFluentWindow
{
    private readonly MediaConverterViewModel _viewModel;
    private readonly ThemeManagerService _themeManager;

    public MediaConverterWindow(MediaConverterViewModel viewModel, ThemeManagerService themeManager)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _themeManager = themeManager;
        DataContext = _viewModel;
        SourceInitialized += (_, _) => _themeManager.ApplyToWindow(this);
        Closed += (_, _) => _viewModel.Dispose();
    }

    private void OnAddFilesClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Chọn tệp Video / Âm thanh cần chuyển đổi",
            Multiselect = true,
            Filter = "Tất cả tệp đa phương tiện|*.mp4;*.mkv;*.webm;*.mov;*.avi;*.flv;*.ts;*.m4v;*.wmv;*.mp3;*.m4a;*.flac;*.wav;*.opus;*.ogg;*.aac;*.wma|Tệp Video|*.mp4;*.mkv;*.webm;*.mov;*.avi;*.flv;*.ts;*.m4v;*.wmv|Tệp Âm thanh|*.mp3;*.m4a;*.flac;*.wav;*.opus;*.ogg;*.aac;*.wma|Tất cả tệp (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) == true && dialog.FileNames.Length > 0)
        {
            _viewModel.AddFiles(dialog.FileNames);
        }
    }

    private void OnBrowseOutputClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Chọn thư mục lưu tệp sau khi chuyển đổi",
            InitialDirectory = Directory.Exists(_viewModel.OutputDirectory)
                ? _viewModel.OutputDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)
        };
        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            _viewModel.OutputDirectory = dialog.FolderName;
            _viewModel.UseSourceFolder = false;
        }
    }

    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnWindowDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            _viewModel.AddFiles(files);
        }
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e) => Close();
}
