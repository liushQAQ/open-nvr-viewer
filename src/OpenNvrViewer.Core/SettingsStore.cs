using System.Text.Json;

namespace OpenNvrViewer.Core;

/// <summary>Loads and atomically saves config.json inside the data directory.</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public string DataDir { get; }
    public string ConfigPath => Path.Combine(DataDir, "config.json");
    public AppData Data { get; private set; } = new();

    public SettingsStore(string? dataDir = null)
    {
        DataDir = string.IsNullOrWhiteSpace(dataDir) ? DefaultDataDir() : dataDir!;
        Directory.CreateDirectory(DataDir);
    }

    public static string DefaultDataDir()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(root)) root = AppContext.BaseDirectory;
        return Path.Combine(root, "OpenNvrViewer");
    }

    public void Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                Data = JsonSerializer.Deserialize<AppData>(json, JsonOptions) ?? new AppData();
            }
            else
            {
                Data = new AppData();
            }
        }
        catch
        {
            // Corrupt config: keep a backup, start fresh.
            try { File.Copy(ConfigPath, ConfigPath + ".corrupt", true); } catch { }
            Data = new AppData();
        }

        Data.Settings ??= new AppSettings();
        Data.Devices ??= new List<DeviceConfig>();
        Data.Groups ??= new List<CameraGroup>();
        Data.PollPlans ??= new List<PollPlan>();
        Normalize(Data);
    }

    public void Save()
    {
        Normalize(Data);
        Directory.CreateDirectory(DataDir);
        var json = JsonSerializer.Serialize(Data, JsonOptions);
        var tmp = ConfigPath + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, ConfigPath, true);
    }

    private static void Normalize(AppData data)
    {
        var s = data.Settings;
        if (s.SegmentMinutes < 1) s.SegmentMinutes = 1;
        if (s.SegmentMinutes > 120) s.SegmentMinutes = 120;
        if (s.RetentionDays < 0) s.RetentionDays = 0;
        if (s.MaxStorageGb < 0) s.MaxStorageGb = 0;
        if (s.MosaicColumns != 0 && (s.MosaicColumns < 2 || s.MosaicColumns > 5)) s.MosaicColumns = 0;
        if (s.Volume < 0) s.Volume = 0;
        if (s.Volume > 100) s.Volume = 100;
        if (s.PollSeconds < 5) s.PollSeconds = 5;
        if (s.PollSeconds > 3600) s.PollSeconds = 3600;
        if (s.PollPageSize is not (1 or 4 or 6 or 9 or 16)) s.PollPageSize = 4;
        s.PollCameraIds ??= new List<string>();
        s.PollCameraIds = s.PollCameraIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToList();
        if (s.MaxLiveStreams < 1) s.MaxLiveStreams = 1;
        if (s.MaxLiveStreams > 25) s.MaxLiveStreams = 25;
        s.LiveGroupId ??= "";
        s.ActivePollPlanId ??= "";
        s.UpdateManifestUrl ??= "";
        s.LiveLayouts ??= new Dictionary<string, LiveLayoutState>();

        // Directories (camera groups)
        data.Groups = data.Groups ?? new List<CameraGroup>();
        var groupIds = new HashSet<string>();
        foreach (var g in data.Groups)
        {
            if (string.IsNullOrWhiteSpace(g.Id) || !groupIds.Add(g.Id)) { g.Id = Guid.NewGuid().ToString("N"); groupIds.Add(g.Id); }
            g.Name ??= "";
            g.DeviceIds = (g.DeviceIds ?? new List<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            g.CameraIds = (g.CameraIds ?? new List<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
        }
        if (!string.IsNullOrEmpty(s.LiveGroupId) && !data.Groups.Any(g => g.Id == s.LiveGroupId)) s.LiveGroupId = "";

        // Per-directory layout memory: drop stale directory keys and clamp values.
        foreach (var key in s.LiveLayouts.Keys.ToList())
        {
            if (!string.IsNullOrEmpty(key) && !groupIds.Contains(key)) { s.LiveLayouts.Remove(key); continue; }
            var st = s.LiveLayouts[key] ?? new LiveLayoutState();
            if (st.Columns != 0 && (st.Columns < 2 || st.Columns > 5)) st.Columns = 0;
            if (st.PageSize is not (0 or 4 or 9 or 16 or 25)) st.PageSize = 16;
            if (st.Mode is not (0 or 1)) st.Mode = 0;
            if (st.PageIndex < 0) st.PageIndex = 0;
            st.SelectedCameraId ??= "";
            s.LiveLayouts[key] = st;
        }

        // Polling plans
        data.PollPlans = data.PollPlans ?? new List<PollPlan>();
        var planIds = new HashSet<string>();
        foreach (var p in data.PollPlans)
        {
            if (string.IsNullOrWhiteSpace(p.Id) || !planIds.Add(p.Id)) { p.Id = Guid.NewGuid().ToString("N"); planIds.Add(p.Id); }
            p.Name ??= "";
            p.CameraIds = (p.CameraIds ?? new List<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            if (p.IntervalSeconds < 5) p.IntervalSeconds = 5;
            if (p.IntervalSeconds > 3600) p.IntervalSeconds = 3600;
            p.PageSize = PollingPlanner.NormalizePageSize(p.PageSize);
            p.Quality = PollingQuality.Normalize(p.Quality);
        }
        // Legacy single-plan settings migrate into the first PollPlan.
        if (data.PollPlans.Count == 0 && s.PollCameraIds.Count > 0)
        {
            data.PollPlans.Add(new PollPlan
            {
                Name = "方案 A",
                CameraIds = s.PollCameraIds.ToList(),
                IntervalSeconds = s.PollSeconds,
                PageSize = s.PollPageSize
            });
        }
        if (!string.IsNullOrEmpty(s.ActivePollPlanId) && !data.PollPlans.Any(p => p.Id == s.ActivePollPlanId))
            s.ActivePollPlanId = "";

        foreach (var d in data.Devices)
        {
            if (d.Cameras == null) d.Cameras = new List<CameraConfig>();
            if (d.HttpPort <= 0) d.HttpPort = 80;
            if (d.RtspPort <= 0) d.RtspPort = 554;
            d.Cameras = d.Cameras.OrderBy(c => c.Order).ToList();
            for (int i = 0; i < d.Cameras.Count; i++)
            {
                d.Cameras[i].Order = i;
                if (string.IsNullOrEmpty(d.Cameras[i].RecordFolder))
                    d.Cameras[i].RecordFolder = MakeRecordFolder(d.Cameras[i]);
            }
        }
    }

    /// <summary>Build a filesystem-safe, unique recording folder name for a camera.</summary>
    public static string MakeRecordFolder(CameraConfig cam)
    {
        var baseName = PathUtil.SafeName(string.IsNullOrWhiteSpace(cam.Name) ? "camera" : cam.Name, 40);
        var suffix = cam.Id.Length >= 6 ? cam.Id[..6] : cam.Id;
        return $"{baseName}_{suffix}";
    }

    /// <summary>Merge freshly discovered cameras with existing ones, preserving ids, names and flags.</summary>
    public static List<CameraConfig> MergeCameras(IEnumerable<CameraConfig> existing, IEnumerable<CameraConfig> fetched)
    {
        var old = existing.ToList();
        var result = new List<CameraConfig>();
        int order = 0;
        foreach (var f in fetched)
        {
            var match = old.FirstOrDefault(o =>
                (!string.IsNullOrEmpty(f.ProfileToken) && o.ProfileToken == f.ProfileToken) ||
                (!string.IsNullOrEmpty(f.MainUri) && o.MainUri == f.MainUri));

            if (match != null)
            {
                // A camera still carrying its device-provided name follows a newly fetched name
                // (e.g. Uniview channel codes → real channel titles); manual renames are kept.
                var hadDeviceName = !string.IsNullOrEmpty(match.OriginalName)
                    && string.Equals(match.Name, match.OriginalName, StringComparison.Ordinal);
                match.ProfileToken = string.IsNullOrEmpty(f.ProfileToken) ? match.ProfileToken : f.ProfileToken;
                match.MainUri = f.MainUri;
                match.SubUri = f.SubUri;
                match.StreamSource = f.StreamSource;
                match.OriginalName = f.OriginalName;
                if (string.IsNullOrWhiteSpace(match.Name) || hadDeviceName) match.Name = f.Name;
                match.Order = order++;
                result.Add(match);
            }
            else
            {
                f.Order = order++;
                if (string.IsNullOrWhiteSpace(f.Name)) f.Name = f.OriginalName;
                if (string.IsNullOrEmpty(f.RecordFolder)) f.RecordFolder = MakeRecordFolder(f);
                result.Add(f);
            }
        }
        return result;
    }
}
