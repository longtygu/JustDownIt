using System.Diagnostics;
using System.IO;
using System.Windows;
using JustDownIt.Core.Models;
using JustDownIt.Desktop.ViewModels;
using JustDownIt.Desktop.Views;
using Microsoft.Extensions.DependencyInjection;

namespace JustDownIt.Desktop.Services;

public sealed class WindowNavigator : IWindowNavigator
{
    private readonly IServiceProvider _services;
    private TaskbarMiniWidgetWindow? _miniWidgetWindow;
    private DropZoneWindow? _dropZoneWindow;

    public WindowNavigator(IServiceProvider services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
    }

    public void ShowMainWindow()
    {
        var main = _services.GetRequiredService<MainWindow>();
        if (!main.IsVisible)
        {
            main.Show();
        }

        if (main.WindowState == WindowState.Minimized)
        {
            main.WindowState = WindowState.Normal;
        }

        main.Activate();
        if (!main.IsActive)
        {
            var wasTopmost = main.Topmost;
            main.Topmost = true;
            main.Topmost = wasTopmost;
            main.Activate();
        }
    }

    public void ShowAddDownloadDialog(string? prefilledUrl = null)
    {
        var vm = _services.GetRequiredService<AddDownloadViewModel>();
        if (!string.IsNullOrWhiteSpace(prefilledUrl))
        {
            vm.Url = prefilledUrl;
        }

        var dialog = new AddDownloadDialog(vm, _services.GetRequiredService<ThemeManagerService>())
        {
            Owner = GetVisibleOwner()
        };
        dialog.ShowDialog();
    }

    public void ShowMediaDownloadDialog(string? prefilledUrl = null)
    {
        var vm = _services.GetRequiredService<MediaDownloadViewModel>();
        if (!string.IsNullOrWhiteSpace(prefilledUrl))
        {
            vm.Url = prefilledUrl;
        }

        vm.DownloadsListChanged += (_, _) => _ = _services.GetRequiredService<MainViewModel>().LoadAsync();
        vm.MinimizeToMainRequested += (_, _) => ShowMainWindow();

        var dialog = new MediaDownloadDialog(vm, _services.GetRequiredService<ThemeManagerService>())
        {
            Owner = GetVisibleOwner()
        };
        dialog.Show();
        dialog.Activate();
    }

    public void ShowMediaDownloadDialog(BrowserMediaDownloadRequestedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var vm = _services.GetRequiredService<MediaDownloadViewModel>();
        vm.InitializeFromBrowser(args);
        vm.DownloadsListChanged += (_, _) => _ = _services.GetRequiredService<MainViewModel>().LoadAsync();
        vm.MinimizeToMainRequested += (_, _) => ShowMainWindow();

        var dialog = new MediaDownloadDialog(vm, _services.GetRequiredService<ThemeManagerService>())
        {
            Owner = GetVisibleOwner(),
            Topmost = GetVisibleOwner() is null
        };
        dialog.Loaded += (_, _) => _ = vm.ProbeCommand.ExecuteAsync(null);
        dialog.Show();
        dialog.Activate();
    }

    public void ShowMediaConverterWindow(IReadOnlyList<string>? initialFilePaths = null)
    {
        var vm = _services.GetRequiredService<MediaConverterViewModel>();
        if (initialFilePaths is { Count: > 0 })
        {
            vm.AddFiles(initialFilePaths);
        }

        var window = new MediaConverterWindow(vm, _services.GetRequiredService<ThemeManagerService>())
        {
            Owner = GetVisibleOwner()
        };
        window.Show();
        window.Activate();
    }

    public void ShowTorrentSelectionDialog(string? prefilledSource = null)
    {
        var vm = _services.GetRequiredService<TorrentSelectionViewModel>();
        if (!string.IsNullOrWhiteSpace(prefilledSource))
        {
            vm.SourceInput = prefilledSource;
        }

        var dialog = new TorrentSelectionDialog(vm, _services.GetRequiredService<ThemeManagerService>())
        {
            Owner = GetVisibleOwner()
        };
        dialog.ShowDialog();
    }

    public void ShowTorrentFilesDialog(string downloadId, string displayName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(downloadId);
        var vm = _services.GetRequiredService<TorrentSelectionViewModel>();
        var dialog = new TorrentSelectionDialog(vm, _services.GetRequiredService<ThemeManagerService>())
        {
            Owner = GetVisibleOwner()
        };
        dialog.Loaded += (_, _) => _ = vm.LoadExistingTorrentFilesAsync(downloadId, displayName);
        dialog.ShowDialog();
    }

    public void ShowBatchDownloadDialog()
    {
        var vm = _services.GetRequiredService<BatchDownloadViewModel>();
        var dialog = new BatchDownloadDialog(vm, _services.GetRequiredService<ThemeManagerService>())
        {
            Owner = GetVisibleOwner()
        };
        dialog.ShowDialog();
    }

    public void ShowQueueManagerWindow()
    {
        var vm = _services.GetRequiredService<QueueManagerViewModel>();
        var window = new QueueManagerWindow(vm, _services.GetRequiredService<ThemeManagerService>())
        {
            Owner = GetVisibleOwner()
        };
        window.ShowDialog();
    }

    public void ShowCategoryRulesWindow()
    {
        var vm = _services.GetRequiredService<CategoryRulesViewModel>();
        var window = new CategoryRulesWindow(vm, _services.GetRequiredService<ThemeManagerService>())
        {
            Owner = GetVisibleOwner()
        };
        window.ShowDialog();
    }

    public void ShowPowerCountdownDialog(PostCompletionAction action)
    {
        if (action == PostCompletionAction.None)
        {
            return;
        }

        var vm = _services.GetRequiredService<PowerCountdownViewModel>();
        var dialog = new PowerCountdownDialog(vm, action, _services.GetRequiredService<ThemeManagerService>());
        dialog.ShowDialog();
    }

    public void ShowSettingsWindow() => ShowSettingsWindow(initialTabIndex: 1);

    public void ShowSettingsWindow(int initialTabIndex)
    {
        var vm = _services.GetRequiredService<SettingsViewModel>();
        vm.SelectedTabIndex = Math.Clamp(initialTabIndex, 0, 7);

        var window = new SettingsWindow(vm, _services.GetRequiredService<ThemeManagerService>())
        {
            Owner = GetVisibleOwner()
        };
        window.ShowDialog();
    }

    public void ShowDonateDialog()
    {
        var vm = _services.GetRequiredService<DonateViewModel>();
        var window = new DonateWindow(vm, _services.GetRequiredService<ThemeManagerService>());
        var activeOwner = Application.Current?.Windows
            .OfType<Window>()
            .FirstOrDefault(w => w.IsActive && w.IsVisible)
            ?? GetVisibleOwner();

        if (activeOwner is not null && !ReferenceEquals(activeOwner, window))
        {
            window.Owner = activeOwner;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        window.ShowDialog();
    }

    public void ShowTaskDetailsWindow(string downloadId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(downloadId);
        var vm = _services.GetRequiredService<TaskDetailsViewModel>();
        var window = new TaskDetailsWindow(vm, downloadId, _services.GetRequiredService<ThemeManagerService>())
        {
            Owner = GetVisibleOwner()
        };
        window.Show();
    }

    public bool ShowRefreshAddressDialog(string downloadId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(downloadId);
        var vm = _services.GetRequiredService<RefreshAddressViewModel>();
        var dialog = new RefreshAddressDialog(vm, downloadId, _services.GetRequiredService<ThemeManagerService>())
        {
            Owner = GetVisibleOwner()
        };
        return dialog.ShowDialog() == true;
    }

    public void ShowBrowserDownloadPopup(BrowserDownloadInterceptedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var vm = _services.GetRequiredService<BrowserDownloadPopupViewModel>();
        var window = new BrowserDownloadPopupWindow(vm, _services.GetRequiredService<ThemeManagerService>());
        vm.CloseRequested += (_, confirmed) =>
        {
            if (confirmed)
            {
                _ = _services.GetRequiredService<MainViewModel>().LoadAsync();
            }
        };

        window.Show();
        window.Activate();
        _ = vm.InitializeAsync(args);
    }

    public void SetMiniWidgetVisible(bool visible)
    {
        if (visible)
        {
            _miniWidgetWindow ??= _services.GetRequiredService<TaskbarMiniWidgetWindow>();
            if (!_miniWidgetWindow.IsVisible)
            {
                _miniWidgetWindow.Show();
            }
        }
        else if (_miniWidgetWindow is not null && _miniWidgetWindow.IsVisible)
        {
            _miniWidgetWindow.Hide();
        }
    }

    public void SetDropZoneVisible(bool visible)
    {
        if (visible)
        {
            _dropZoneWindow ??= _services.GetRequiredService<DropZoneWindow>();
            if (!_dropZoneWindow.IsVisible)
            {
                _dropZoneWindow.Show();
            }
        }
        else if (_dropZoneWindow is not null && _dropZoneWindow.IsVisible)
        {
            _dropZoneWindow.Hide();
        }
    }

    public void CloseAuxiliaryWindows()
    {
        if (_miniWidgetWindow is not null)
        {
            _miniWidgetWindow.Close();
            _miniWidgetWindow = null;
        }

        if (_dropZoneWindow is not null)
        {
            _dropZoneWindow.Close();
            _dropZoneWindow = null;
        }
    }

    public void RequestExitApplication()
    {
        if (Application.Current is App app)
        {
            app.ShutdownApplication();
            return;
        }

        CloseAuxiliaryWindows();
        Application.Current?.Shutdown();
    }

    public void OpenFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return;
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = filePath,
            UseShellExecute = true
        });
    }

    public void OpenContainingFolder(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        if (File.Exists(filePath))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{filePath}\"",
                UseShellExecute = true
            });
            return;
        }

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true
            });
        }
    }

    private static Window? GetVisibleOwner()
    {
        var main = Application.Current?.MainWindow;
        return main is not null && main.IsVisible ? main : null;
    }
}
