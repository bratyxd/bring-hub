using BringHub.Core;

namespace BringHub.ViewModels;

public sealed class InstalledSdkViewModel : ViewModelBase
{
    private bool _confirmingUninstall;

    public InstalledSdkInfo Info { get; }
    public string Tag => Info.Tag;
    public string Version => Info.Version;
    public string SdkPath => Info.SdkPath;
    public string EditorExePath => Info.EditorExePath;
    public string PackerExePath => Info.PackerExePath;
    public bool HasSdk => Info.HasSdk;
    public bool HasEditor => Info.HasEditor;
    public bool HasPacker => Info.HasPacker;
    public bool CanBuildEditor => Info.HasSdk && !Info.HasEditor && Info.HasEditorSource;
    public string SizeText => SdkInstallService.FormatByteSize(Info.SizeBytes);

    public string SdkBadgeText => HasSdk ? "SDK ✓" : "SDK Missing";
    public string EditorBadgeText => HasEditor ? "Editor ✓" : "Editor Missing";
    public string PackerBadgeText => "Packer ✓";

    public bool ConfirmingUninstall
    {
        get => _confirmingUninstall;
        set
        {
            if (SetProperty(ref _confirmingUninstall, value))
            {
                OnPropertyChanged(nameof(UninstallButtonText));
            }
        }
    }

    public string UninstallButtonText => _confirmingUninstall ? "Confirm Uninstall" : "Uninstall";

    public InstalledSdkViewModel(InstalledSdkInfo info)
    {
        Info = info;
    }
}
