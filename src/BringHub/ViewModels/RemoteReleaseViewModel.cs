using System.Globalization;
using BringHub.Core;

namespace BringHub.ViewModels;

public sealed class RemoteReleaseViewModel : ViewModelBase
{
    public RemoteReleaseInfo Release { get; }
    public string Tag => Release.Tag;
    public string Name => Release.Name;
    public string PublishedText => Release.PublishedAt.HasValue
        ? Release.PublishedAt.Value.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        : "Unknown date";
    public bool HasPrebuiltEditor => !string.IsNullOrWhiteSpace(Release.EditorZipUrl);
    public bool HasSdkZip => !string.IsNullOrWhiteSpace(Release.SdkZipUrl);
    public bool IsSdkInstalled { get; }
    public bool IsEditorInstalled { get; }
    public bool IsFullyInstalled => IsSdkInstalled && IsEditorInstalled;

    public string EditorModeBadge => HasPrebuiltEditor ? "Prebuilt Editor" : "Source Build Fallback";
    public string ActionLabel
    {
        get
        {
            if (IsFullyInstalled)
            {
                return "Reinstall";
            }

            if (IsSdkInstalled && !IsEditorInstalled)
            {
                return HasPrebuiltEditor ? "Install Editor" : "Build Editor";
            }

            return HasPrebuiltEditor ? "Install SDK + Editor" : "Install SDK + Build Editor";
        }
    }

    public bool CanInstall => HasSdkZip || HasPrebuiltEditor;

    public RemoteReleaseViewModel(RemoteReleaseInfo release, InstalledSdkInfo? installed)
    {
        Release = release;
        IsSdkInstalled = installed?.HasSdk ?? false;
        IsEditorInstalled = installed?.HasEditor ?? false;
    }
}
