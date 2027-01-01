namespace OpenNvrViewer.Core;

/// <summary>
/// Picks the live stream for the current presentation. Mosaic tiles stay on the sub stream
/// (when available) to keep multi-view bandwidth low; single-camera fullscreen only keeps one
/// stream alive, so it always prefers the main stream for maximum picture quality.
/// </summary>
public static class LiveStreamPolicy
{
    public static bool WantSubStream(CameraConfig camera, bool preferSubStream, bool autoMainOnSingle, bool highQualityView, bool fullscreenFocus)
    {
        bool wantSub = preferSubStream && !string.IsNullOrWhiteSpace(camera.SubUri);
        if (string.IsNullOrWhiteSpace(camera.MainUri)) return wantSub;
        if (fullscreenFocus) return false;
        if (highQualityView && autoMainOnSingle) return false;
        return wantSub;
    }
}
