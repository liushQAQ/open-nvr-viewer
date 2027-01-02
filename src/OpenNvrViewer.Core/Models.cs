using System.Text.Json.Serialization;

namespace OpenNvrViewer.Core;

/// <summary>Global application settings, persisted as JSON in config.json.</summary>
public sealed class AppSettings
{
    public string Language { get; set; } = "zh";

    /// <summary>Folder where live/playback snapshots (JPEG) are written. Empty = default.</summary>
    public string SnapshotFolder { get; set; } = "";

    /// <summary>Root folder for local recordings. Empty = default.</summary>
    public string RecordingRoot { get; set; } = "";

    /// <summary>Length of one recorded segment, in minutes (1-120).</summary>
    public int SegmentMinutes { get; set; } = 10;

    /// <summary>Delete recordings older than this many days. 0 = keep forever.</summary>
    public int RetentionDays { get; set; } = 7;

    /// <summary>Maximum storage in GB for the recording folder. 0 = unlimited.</summary>
    public double MaxStorageGb { get; set; } = 0;

    /// <summary>Optional explicit path to ffmpeg.exe. Empty = auto-detect.</summary>
    public string FfmpegPath { get; set; } = "";

    public bool StartWithWindows { get; set; }
    public bool AlwaysOnTop { get; set; }
    public bool MinimizeToTray { get; set; } = true;

    /// <summary>0 = auto, otherwise fixed mosaic column count (2-5).</summary>
    public int MosaicColumns { get; set; } = 0;

    /// <summary>Tiles per mosaic page: 0 = all on one page, otherwise 4, 9, 16 or 25.</summary>
    public int MosaicPageSize { get; set; } = 16;

    /// <summary>Default stream when opening a camera: true = sub stream, false = main stream.</summary>
    public bool PreferSubStream { get; set; } = true;

    /// <summary>Optional: when single/focused view opens, temporarily switch that one stream to main. Default off to keep bandwidth unchanged.</summary>
    public bool AutoMainOnSingle { get; set; }

    /// <summary>How many live tiles start playing automatically at once (1-25). Extra tiles stay paused until clicked.</summary>
    public int MaxLiveStreams { get; set; } = 9;

    public int Volume { get; set; } = 0;

    /// <summary>Check the public update manifest when the app starts.</summary>
    public bool AutoCheckUpdate { get; set; } = true;

    /// <summary>Download a newer release automatically after it is found.</summary>
    public bool AutoDownloadUpdate { get; set; } = true;

    /// <summary>Optional custom version.json URL. Empty = built-in public GitHub manifests.</summary>
    public string UpdateManifestUrl { get; set; } = "";

    /// <summary>Selected live-view directory (CameraGroup.Id). Empty = show all cameras.</summary>
    public string LiveGroupId { get; set; } = "";

    /// <summary>Per-directory live layout memory keyed by CameraGroup.Id ("" = All).</summary>
    public Dictionary<string, LiveLayoutState> LiveLayouts { get; set; } = new();

    /// <summary>Last used polling plan (PollPlan.Id).</summary>
    public string ActivePollPlanId { get; set; } = "";

    /// <summary>Polling (tour) interval in seconds (5-3600). Kept for compatibility; plans store their own.</summary>
    public int PollSeconds { get; set; } = 15;

    /// <summary>Cameras shown per screen while polling: 1 (single), 4, 6, 9 or 16. Kept for compatibility.</summary>
    public int PollPageSize { get; set; } = 4;

    /// <summary>Ids of the cameras included in polling. Kept for compatibility; migrated into PollPlans.</summary>
    public List<string> PollCameraIds { get; set; } = new();

    [JsonIgnore]
    public string EffectiveSnapshotFolder => string.IsNullOrWhiteSpace(SnapshotFolder)
        ? Path.Combine(SafeFolder(Environment.SpecialFolder.MyPictures), "OpenNvrViewer", "Snapshots")
        : SnapshotFolder;

    [JsonIgnore]
    public string EffectiveRecordingRoot => string.IsNullOrWhiteSpace(RecordingRoot)
        ? Path.Combine(SafeFolder(Environment.SpecialFolder.MyVideos), "OpenNvrViewer", "Recordings")
        : RecordingRoot;

    private static string SafeFolder(Environment.SpecialFolder folder)
    {
        var p = Environment.GetFolderPath(folder);
        if (string.IsNullOrWhiteSpace(p)) p = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(p)) p = Path.GetTempPath();
        return p;
    }
}

/// <summary>Remembered live-view layout for one directory.</summary>
public sealed class LiveLayoutState
{
    /// <summary>0 = auto, otherwise 2-5 columns.</summary>
    public int Columns { get; set; }

    /// <summary>0 = all on one page, otherwise 4/9/16/25.</summary>
    public int PageSize { get; set; } = 16;

    /// <summary>0 = mosaic, 1 = single camera.</summary>
    public int Mode { get; set; }

    /// <summary>Last mosaic page index (0-based).</summary>
    public int PageIndex { get; set; }

    /// <summary>Last selected camera id while viewing this directory.</summary>
    public string SelectedCameraId { get; set; } = "";
}

/// <summary>A single camera / stream profile discovered on a device.</summary>
public sealed class CameraConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>User-visible name (editable).</summary>
    public string Name { get; set; } = "";

    /// <summary>Pinned as a favourite (sorted first in camera pickers).</summary>
    public bool Favorite { get; set; }

    /// <summary>Name reported by the device (used for "reset name").</summary>
    public string OriginalName { get; set; } = "";

    /// <summary>ONVIF profile token (or ISAPI channel token).</summary>
    public string ProfileToken { get; set; } = "";

    /// <summary>Main stream URI WITHOUT credentials.</summary>
    public string MainUri { get; set; } = "";

    /// <summary>Sub stream URI WITHOUT credentials (optional).</summary>
    public string SubUri { get; set; } = "";

    /// <summary>onvif | isapi | dahua | manual</summary>
    public string StreamSource { get; set; } = "onvif";

    public int Order { get; set; }

    /// <summary>Hide this camera from the mosaic (still selectable in single view).</summary>
    public bool ExcludeFromMosaic { get; set; }

    /// <summary>Start recording automatically when the application starts.</summary>
    public bool AutoRecord { get; set; }

    /// <summary>Per-camera recording folder name (relative to recording root). Assigned once, never changed.</summary>
    public string RecordFolder { get; set; } = "";
}

/// <summary>An NVR / DVR / IP camera device entry.</summary>
public sealed class DeviceConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Host { get; set; } = "";
    public int HttpPort { get; set; } = 80;
    public int RtspPort { get; set; } = 554;
    public bool UseHttps { get; set; }
    public string Username { get; set; } = "";

    /// <summary>DPAPI-protected password (Base64). Never stored in plain text.</summary>
    public string ProtectedPassword { get; set; } = "";

    /// <summary>onvif | isapi | dahua | manual</summary>
    public string Mode { get; set; } = "onvif";

    /// <summary>Device kind detected during probing: nvr | ipc | "" (unknown).</summary>
    public string Kind { get; set; } = "";

    /// <summary>TOFU pinned SHA-256 certificate fingerprint for HTTPS.</summary>
    public string CertFingerprint { get; set; } = "";

    /// <summary>Used only in manual RTSP mode (credentials already stripped and moved to Username/ProtectedPassword).</summary>
    public string ManualMainUri { get; set; } = "";
    public string ManualSubUri { get; set; } = "";

    public List<CameraConfig> Cameras { get; set; } = new();

    [JsonIgnore]
    public string DisplayAddress => $"{Host}:{HttpPort}";
}

/// <summary>A user-defined live-view directory: a named subset of cameras (whole NVRs and/or single channels).</summary>
public sealed class CameraGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";

    /// <summary>Devices whose cameras are all included in this directory.</summary>
    public List<string> DeviceIds { get; set; } = new();

    /// <summary>Individually included camera ids (used when only part of a device is selected).</summary>
    public List<string> CameraIds { get; set; } = new();
}

/// <summary>A user-defined polling (tour) plan: name, camera selection, interval and cameras per screen.</summary>
public sealed class PollPlan
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public List<string> CameraIds { get; set; } = new();
    public int IntervalSeconds { get; set; } = 15;
    public int PageSize { get; set; } = 4;

    /// <summary>0 = auto (main for 1/4-way pages, sub for 6/9/16-way), 1 = always main, 2 = always sub.</summary>
    public int Quality { get; set; } = PollingQuality.Auto;
}

/// <summary>Root persisted document.</summary>
public sealed class AppData
{
    public AppSettings Settings { get; set; } = new();
    public List<DeviceConfig> Devices { get; set; } = new();
    public List<CameraGroup> Groups { get; set; } = new();
    public List<PollPlan> PollPlans { get; set; } = new();
}

/// <summary>Flat view of a camera with its owning device (not persisted).</summary>
public sealed class CameraRef
{
    public required DeviceConfig Device { get; init; }
    public required CameraConfig Camera { get; init; }
}
