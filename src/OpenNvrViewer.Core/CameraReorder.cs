namespace OpenNvrViewer.Core;

/// <summary>Manual drag-and-drop ordering for live mosaic tiles.</summary>
public static class CameraReorder
{
    /// <summary>
    /// Moves <paramref name="sourceId"/> into the slot currently occupied by
    /// <paramref name="targetId"/> inside the selected directory. Cameras outside the directory
    /// keep their relative positions in the global order.
    /// </summary>
    public static bool MoveToSlot(AppData data, string? groupId, string sourceId, string targetId)
    {
        if (string.IsNullOrEmpty(sourceId) || string.IsNullOrEmpty(targetId) || sourceId == targetId)
            return false;

        var dir = CameraSelection.CamerasInGroup(data, groupId).Select(c => c.Camera).ToList();
        int srcIdx = dir.FindIndex(c => c.Id == sourceId);
        int dstIdx = dir.FindIndex(c => c.Id == targetId);
        if (srcIdx < 0 || dstIdx < 0) return false;

        var src = dir[srcIdx];
        dir.RemoveAt(srcIdx);
        // Dropping onto the tile that occupied slot N must land the dragged camera at slot N,
        // not before it (inserting before the target after removal shifts the result one slot up).
        int insertAt = Math.Min(dstIdx, dir.Count);
        dir.Insert(insertAt, src);

        var dirIds = new HashSet<string>(dir.Select(c => c.Id));
        var all = data.Devices.SelectMany(d => d.Cameras).OrderBy(c => c.Order).ToList();
        var slots = new List<int>();
        for (int i = 0; i < all.Count; i++)
            if (dirIds.Contains(all[i].Id)) slots.Add(i);
        if (slots.Count != dir.Count) return false;

        for (int i = 0; i < slots.Count; i++) all[slots[i]] = dir[i];
        for (int i = 0; i < all.Count; i++) all[i].Order = i;
        foreach (var d in data.Devices)
            d.Cameras = d.Cameras.OrderBy(c => c.Order).ToList();
        return true;
    }
}
