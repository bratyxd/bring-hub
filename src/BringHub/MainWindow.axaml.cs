using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using BringHub.Core;
using BringHub.ViewModels;

namespace BringHub;

public partial class MainWindow : Window
{
    private MainWindowViewModel Vm => (MainWindowViewModel)DataContext!;

    public MainWindow()
    {
        InitializeComponent();
        KeyDown += OnWindowKeyDown;
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5)
        {
            Vm.RefreshAll();
            e.Handled = true;
        }
        else if (e.Key == Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Control) && Vm.IsProjectsTab)
        {
            ProjectSearchBox.Focus();
            e.Handled = true;
        }
    }

    private void OnNavProjectsClick(object? sender, RoutedEventArgs e) => Vm.SelectTab(HubTab.Projects);
    private void OnNavInstallsClick(object? sender, RoutedEventArgs e) => Vm.SelectTab(HubTab.Installs);
    private void OnNavSettingsClick(object? sender, RoutedEventArgs e) => Vm.SelectTab(HubTab.Settings);

    private void OnDismissStatusClick(object? sender, RoutedEventArgs e) => Vm.DismissStatus();
    private void OnDismissPendingClick(object? sender, RoutedEventArgs e) => Vm.DismissPendingLaunch();
    private void OnCancelActiveOperationClick(object? sender, RoutedEventArgs e) => Vm.CancelActiveOperation();
    private void OnRefreshClick(object? sender, RoutedEventArgs e) => Vm.RefreshAll();

    private async void OnInstallAndOpenPendingClick(object? sender, RoutedEventArgs e)
    {
        await Vm.InstallAndOpenPendingAsync();
    }

    private void OnOpenPendingFallbackClick(object? sender, RoutedEventArgs e)
    {
        Vm.OpenPendingWithFallback();
    }

    private async void OnNewProjectClick(object? sender, RoutedEventArgs e)
    {
        var dialog = new NewProjectDialog(Vm.DefaultProjectsDir, Vm.GetInstalledSdksSnapshot());
        ScaffoldResult? created = await dialog.ShowDialog<ScaffoldResult?>(this);
        if (created != null)
        {
            Vm.AddNewlyCreatedProject(created);
        }
    }

    private async void OnAddBprojClick(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select a Bring Engine Project (.bproj)",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Bring Engine Project")
                {
                    Patterns = ["*.bproj"],
                },
            ],
        });

        if (files.Count > 0)
        {
            string? path = files[0].TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                Vm.AddProjectFromPath(path);
            }
        }
    }

    private async void OnScanFolderClick(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select Folder to Scan for Bring Engine Projects",
            AllowMultiple = false,
        });

        if (folders.Count > 0)
        {
            string? localPath = folders[0].TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(localPath))
            {
                Vm.ScanFolder(localPath);
            }
        }
    }

    private void OnToggleFavoriteClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ProjectCardViewModel card })
        {
            Vm.ToggleFavorite(card);
        }
    }

    private void OnCreateBprojClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ProjectCardViewModel card })
        {
            Vm.CreateBprojForLegacy(card);
        }
    }

    private void OnOpenEditorClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ProjectCardViewModel card })
        {
            Vm.OpenEditor(card);
        }
    }

    private void OnPlayGameClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ProjectCardViewModel card })
        {
            Vm.PlayGame(card);
        }
    }

    private void OnOpenProjectFolderClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ProjectCardViewModel card })
        {
            Vm.OpenProjectFolder(card);
        }
    }

    private void OnRemoveProjectClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ProjectCardViewModel card })
        {
            Vm.RemoveProject(card);
        }
    }

    private void OnOpenSdkRootClick(object? sender, RoutedEventArgs e)
    {
        Vm.OpenSdkRootFolder();
    }

    private async void OnRefreshReleasesClick(object? sender, RoutedEventArgs e)
    {
        await Vm.RefreshRemoteReleasesAsync();
    }

    private async void OnBuildEditorClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: InstalledSdkViewModel sdk })
        {
            await Vm.BuildEditorAsync(sdk);
        }
    }

    private void OnOpenSdkFolderClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: InstalledSdkViewModel sdk })
        {
            Vm.OpenSdkFolder(sdk);
        }
    }

    private void OnUninstallSdkClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: InstalledSdkViewModel sdk })
        {
            Vm.RequestOrConfirmUninstall(sdk);
        }
    }

    private async void OnInstallReleaseClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: RemoteReleaseViewModel release })
        {
            await Vm.InstallReleaseAsync(release);
        }
    }

    private void OnRegisterBprojClick(object? sender, RoutedEventArgs e)
    {
        Vm.RegisterBprojAssociation();
    }

    private void OnInstallSelfClick(object? sender, RoutedEventArgs e)
    {
        Vm.InstallSelfToHubDir();
    }

    private async void OnBrowseDefaultProjectsClick(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose Default Projects Directory",
            AllowMultiple = false,
        });

        if (folders.Count > 0)
        {
            string? localPath = folders[0].TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(localPath))
            {
                Vm.DefaultProjectsDir = localPath;
            }
        }
    }

    private void OnSaveSettingsClick(object? sender, RoutedEventArgs e)
    {
        Vm.SaveSettings();
    }
}
