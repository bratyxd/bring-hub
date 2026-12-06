using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using BringHub.Core;

namespace BringHub;

public partial class NewProjectDialog : Window
{
    private readonly List<InstalledSdkInfo> _usableSdks;

    public NewProjectDialog()
        : this(BringPaths.Default.DefaultProjectsDir, [])
    {
    }

    public NewProjectDialog(string defaultProjectsDir, IReadOnlyList<InstalledSdkInfo> installedSdks)
    {
        InitializeComponent();

        _usableSdks = installedSdks.Where(static s => s.HasSdk).ToList();
        LocationBox.Text = defaultProjectsDir;
        ProjectNameBox.Text = "My Bring Game";

        if (_usableSdks.Count > 0)
        {
            VersionCombo.ItemsSource = _usableSdks.Select(static s => s.Tag).ToList();
            VersionCombo.SelectedIndex = 0;
        }
        else
        {
            VersionCombo.ItemsSource = new[] { "No SDK installed" };
            VersionCombo.SelectedIndex = 0;
            VersionCombo.IsEnabled = false;
            CreateButton.IsEnabled = false;
            ShowError("No Bring Engine SDK is installed yet. Install a release in the Installs tab first.");
        }

        UpdatePreview();
    }

    private void OnInputsChanged(object? sender, TextChangedEventArgs e)
    {
        UpdatePreview();
        if (_usableSdks.Count > 0)
        {
            ErrorBanner.IsVisible = false;
        }
    }

    private void UpdatePreview()
    {
        string rawName = ProjectNameBox.Text?.Trim() ?? string.Empty;
        string parent = LocationBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(rawName) || string.IsNullOrWhiteSpace(parent))
        {
            PreviewPathText.Text = string.Empty;
            return;
        }

        string kebab = ProjectScaffoldService.ToKebabCase(rawName);
        string pascal = ProjectScaffoldService.ToPascalIdentifier(rawName);
        string fullDir = Path.Combine(parent, kebab);
        PreviewPathText.Text = $"Creates {fullDir}  ({pascal}.bproj)";
    }

    private async void OnBrowseLocationClick(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose Parent Directory for New Project",
            AllowMultiple = false,
        });

        if (folders.Count > 0)
        {
            string? localPath = folders[0].TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(localPath))
            {
                LocationBox.Text = localPath;
                UpdatePreview();
            }
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        Close(null);
    }

    private void OnCreateClick(object? sender, RoutedEventArgs e)
    {
        if (_usableSdks.Count == 0)
        {
            ShowError("Install a Bring Engine SDK in the Installs tab before creating a project.");
            return;
        }

        string name = ProjectNameBox.Text?.Trim() ?? string.Empty;
        string parentDir = LocationBox.Text?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(name))
        {
            ShowError("Please enter a project name.");
            return;
        }

        if (string.IsNullOrWhiteSpace(parentDir))
        {
            ShowError("Please choose a parent folder.");
            return;
        }

        int sdkIdx = Math.Clamp(VersionCombo.SelectedIndex, 0, _usableSdks.Count - 1);
        InstalledSdkInfo selectedSdk = _usableSdks[sdkIdx];

        string workspace = (WorkspaceCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "level";

        try
        {
            ScaffoldResult created = ProjectScaffoldService.CreateNewProject(
                parentDir,
                name,
                selectedSdk.Tag,
                selectedSdk.SdkPath,
                workspace);
            Close(created);
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorBanner.IsVisible = true;
    }
}
