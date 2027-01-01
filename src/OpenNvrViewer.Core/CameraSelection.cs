namespace OpenNvrViewer.Core;

/// <summary>Resolves user-defined camera directories (CameraGroup) into concrete cameras.</summary>
public static class CameraSelection
{
    /// <summary>Camera ids covered by a directory: all cameras of DeviceIds plus individually listed CameraIds.</summary>
    public static HashSet<string> ResolveCameraIds(CameraGroup group, IEnumerable<DeviceConfig> devices)
    {
        var result = new HashSet<string>();
        var deviceIds = new HashSet<string>(group.DeviceIds ?? new List<string>());
        foreach (var d in devices)
        {
            if (!deviceIds.Contains(d.Id)) continue;
            foreach (var c in d.Cameras) result.Add(c.Id);
        }
        foreach (var id in group.CameraIds ?? new List<string>())
        {
            if (!string.IsNullOrWhiteSpace(id)) result.Add(id);
        }
        return result;
    }

    /// <summary>All cameras of the given devices in configuration order.</summary>
    public static List<CameraRef> CamerasInGroup(AppData data, string? groupId)
    {
        var all = data.Devices.SelectMany(d => d.Cameras.Select(c => new CameraRef { Device = d, Camera = c }))
            .OrderBy(c => c.Camera.Order)
            .ToList();
        if (string.IsNullOrEmpty(groupId)) return all;
        var g = data.Groups.FirstOrDefault(x => x.Id == groupId);
        if (g == null) return all;
        var ids = ResolveCameraIds(g, data.Devices);
        return all.Where(c => ids.Contains(c.Camera.Id)).ToList();
    }
}
