using System.Collections.ObjectModel;
using System.Globalization;
using BringHub.Core;

namespace BringHub.ViewModels;

public sealed class ProjectCardViewModel : ViewModelBase
{
    private readonly Action<ProjectCardViewModel, string> _onVersionChanged;
    private bool _suppressVersionChange;
    private bool _favorite;
    private string _selectedVersionTag;
    private string? _bprojPath;
    private string _lastOpenedText;
    private bool _hasGameExe;
    private string? _gameExePath;

    public string Name { get; }
    public string ProjectDir { get; }
    public BringProjectManifest Manifest { get; }
    public ObservableCollection<string> AvailableVersionTags { get; }

    public string? BprojPath
    {
        get => _bprojPath;
        private set
        {
            if (SetProperty(ref _bprojPath, value))
            {
                OnPropertyChanged(nameof(IsLegacy));
                OnPropertyChanged(nameof(HasBproj));
            }
        }
    }

    public bool IsLegacy => string.IsNullOrWhiteSpace(_bprojPath);
    public bool HasBproj => !IsLegacy;

    public bool Favorite
    {
        get => _favorite;
        set
        {
            if (SetProperty(ref _favorite, value))
            {
                OnPropertyChanged(nameof(FavoriteGlyph));
            }
        }
    }

    public string FavoriteGlyph => _favorite ? "★" : "☆";

    public string SelectedVersionTag
    {
        get => _selectedVersionTag;
        set
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            if (SetProperty(ref _selectedVersionTag, value) && !_suppressVersionChange)
            {
                _onVersionChanged(this, value);
            }
        }
    }

    public bool HasGameExe
    {
        get => _hasGameExe;
        private set
        {
            if (SetProperty(ref _hasGameExe, value))
            {
                OnPropertyChanged(nameof(PlayToolTip));
            }
        }
    }

    public string? GameExePath
    {
        get => _gameExePath;
        private set
        {
            if (SetProperty(ref _gameExePath, value))
            {
                OnPropertyChanged(nameof(PlayToolTip));
            }
        }
    }

    public string PlayToolTip => HasGameExe
        ? $"Launch {GameExePath}"
        : "Publish or build game executable into dist/ to enable Play";

    public string LastOpenedText
    {
        get => _lastOpenedText;
        set => SetProperty(ref _lastOpenedText, value);
    }

    public DateTimeOffset? LastOpenedUtc { get; set; }

    public ProjectCardViewModel(
        HubProjectEntry entry,
        BringProjectManifest manifest,
        IReadOnlyList<string> installedTags,
        Action<ProjectCardViewModel, string> onVersionChanged)
    {
        _onVersionChanged = onVersionChanged;
        Name = string.IsNullOrWhiteSpace(manifest.Name) ? entry.Name : manifest.Name;
        ProjectDir = entry.ProjectDir;
        Manifest = manifest;
        _bprojPath = entry.BprojPath;
        _favorite = entry.Favorite;
        LastOpenedUtc = entry.LastOpenedUtc;
        _lastOpenedText = FormatRelativeTime(entry.LastOpenedUtc);

        string? detectedExe = BringProjectManifest.DetectGameExe(entry.ProjectDir, manifest);
        _gameExePath = detectedExe;
        _hasGameExe = !string.IsNullOrWhiteSpace(detectedExe);

        string currentTag = BringProjectManifest.FormatTag(
            !string.IsNullOrWhiteSpace(manifest.EngineVersion) ? manifest.EngineVersion : entry.EngineVersion);

        AvailableVersionTags = [];
        foreach (string tag in installedTags)
        {
            if (!AvailableVersionTags.Contains(tag, StringComparer.OrdinalIgnoreCase))
            {
                AvailableVersionTags.Add(tag);
            }
        }

        if (!string.IsNullOrWhiteSpace(currentTag) &&
            !AvailableVersionTags.Contains(currentTag, StringComparer.OrdinalIgnoreCase))
        {
            AvailableVersionTags.Insert(0, currentTag);
        }

        if (AvailableVersionTags.Count == 0)
        {
            AvailableVersionTags.Add("Unset");
        }

        _suppressVersionChange = true;
        _selectedVersionTag = !string.IsNullOrWhiteSpace(currentTag)
            ? currentTag
            : AvailableVersionTags[0];
        _suppressVersionChange = false;
    }

    public void UpdateBprojCreated(string newBprojPath)
    {
        BprojPath = newBprojPath;
    }

    public void SetSelectedVersionSilently(string tag)
    {
        _suppressVersionChange = true;
        if (!AvailableVersionTags.Contains(tag, StringComparer.OrdinalIgnoreCase))
        {
            AvailableVersionTags.Insert(0, tag);
        }

        SelectedVersionTag = tag;
        _suppressVersionChange = false;
    }

    public void RefreshGameExe()
    {
        string? detected = BringProjectManifest.DetectGameExe(ProjectDir, Manifest);
        GameExePath = detected;
        HasGameExe = !string.IsNullOrWhiteSpace(detected);
    }

    public static string FormatRelativeTime(DateTimeOffset? utc)
    {
        if (!utc.HasValue)
        {
            return "Never opened";
        }

        TimeSpan delta = DateTimeOffset.UtcNow - utc.Value;
        if (delta.TotalMinutes < 1)
        {
            return "Opened just now";
        }

        if (delta.TotalHours < 1)
        {
            return $"Opened {(int)delta.TotalMinutes}m ago";
        }

        if (delta.TotalDays < 1)
        {
            return $"Opened {(int)delta.TotalHours}h ago";
        }

        if (delta.TotalDays < 30)
        {
            return $"Opened {(int)delta.TotalDays}d ago";
        }

        return $"Opened {utc.Value.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
    }
}
