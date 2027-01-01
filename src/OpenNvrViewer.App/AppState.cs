using System.IO;
using OpenNvrViewer.Core;
using OpenNvrViewer.Core.Recording;
using OpenNvrViewer.Core.Util;

namespace OpenNvrViewer;

/// <summary>Process-wide shared services and helpers.</summary>
public static class AppState
{
    public static SettingsStore Store { get; private set; } = null!;
    public static RecordingService Recorder { get; private set; } = null!;
    public static MainWindow? Main { get; set; }
    public static string? SelectedCameraId { get; set; }

    public static event Action? CamerasChanged;
    public static event Action<string?>? SelectionChanged;
    public static event Action<string>? ToastRequested;
    public static event Action? RecordingRootChanged;
    public static event Action? StreamPreferenceChanged;

    public static AppSettings Settings => Store.Data.Settings;
    public static AppData Data => Store.Data;

    public static string FfmpegPath => ToolLocator.FindFfmpeg(Settings.FfmpegPath) ?? "";
    public static string FfprobePath => ToolLocator.FindFfprobe(FfmpegPath) ?? "";
    public static string RecordingRoot => Settings.EffectiveRecordingRoot;
    public static string SnapshotFolder => Settings.EffectiveSnapshotFolder;

    public static void Init(string? dataDir)
    {
        Store = new SettingsStore(dataDir);
        Store.Load();
        Strings.Language = string.Equals(Settings.Language, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "zh";
        Recorder = new RecordingService
        {
            Root = RecordingRoot,
            SegmentSeconds = Settings.SegmentMinutes * 60,
            FfmpegPath = FfmpegPath
        };
    }

    public static void ApplySettings()
    {
        var oldRoot = Recorder.Root;
        Recorder.Root = RecordingRoot;
        Recorder.SegmentSeconds = Settings.SegmentMinutes * 60;
        Recorder.FfmpegPath = FfmpegPath;
        if (!string.Equals(oldRoot, Recorder.Root, StringComparison.OrdinalIgnoreCase))
            RecordingRootChanged?.Invoke();
    }

    public static IEnumerable<CameraRef> AllCameras() =>
        Store.Data.Devices.SelectMany(d => d.Cameras.Select(c => new CameraRef { Device = d, Camera = c }));

    public static CameraRef? FindCamera(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        foreach (var d in Store.Data.Devices)
        {
            foreach (var c in d.Cameras)
            {
                if (c.Id == id) return new CameraRef { Device = d, Camera = c };
            }
        }
        return null;
    }

    public static DeviceConfig? FindDeviceOf(CameraConfig cam)
        => Store.Data.Devices.FirstOrDefault(d => d.Cameras.Contains(cam));

    /// <summary>Build the RTSP URL (with credentials) for a camera.</summary>
    public static string ResolveRtsp(CameraRef cr, bool sub)
    {
        var cam = cr.Camera;
        var uri = sub && !string.IsNullOrWhiteSpace(cam.SubUri) ? cam.SubUri : cam.MainUri;
        if (string.IsNullOrWhiteSpace(uri)) uri = cam.SubUri;
        var pass = CredentialProtector.Unprotect(cr.Device.ProtectedPassword);
        return RtspUrl.WithCredentials(uri, cr.Device.Username, pass);
    }

    public static void SetSelectedCamera(string? id)
    {
        if (SelectedCameraId == id) return;
        SelectedCameraId = id;
        SelectionChanged?.Invoke(id);
    }

    public static void Save()
    {
        try { Store.Save(); } catch { }
    }

    public static void RaiseCamerasChanged() => CamerasChanged?.Invoke();
    public static void RaiseStreamPreferenceChanged() => StreamPreferenceChanged?.Invoke();
    public static void Toast(string msg) => ToastRequested?.Invoke(msg);
}
