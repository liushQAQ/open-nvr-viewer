namespace OpenNvrViewer.Core;

/// <summary>Helpers for building RTSP URLs with credentials and stripping them for storage.</summary>
public static class RtspUrl
{
    /// <summary>Insert/override user info in an RTSP URL.</summary>
    public static string WithCredentials(string uri, string? user, string? password)
    {
        if (string.IsNullOrWhiteSpace(uri)) return "";
        uri = uri.Trim();
        if (!uri.Contains("://")) uri = "rtsp://" + uri;
        if (string.IsNullOrEmpty(user)) return uri;

        try
        {
            var b = new UriBuilder(uri)
            {
                UserName = Uri.EscapeDataString(user),
                Password = Uri.EscapeDataString(password ?? "")
            };
            return b.Uri.ToString();
        }
        catch
        {
            return uri;
        }
    }

    /// <summary>Remove user info from a URI for safe storage.</summary>
    public static string StripCredentials(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri)) return "";
        var s = uri.Trim();
        if (!s.Contains("://")) return s;
        try
        {
            var u = new Uri(s);
            var b = new UriBuilder(u) { UserName = "", Password = "" };
            return b.Uri.ToString();
        }
        catch
        {
            return s;
        }
    }

    /// <summary>Split embedded user:pass@ from a URI. Returns the clean URI; username/password are outputs.</summary>
    public static string SplitCredentials(string? uri, out string username, out string password)
    {
        username = "";
        password = "";
        if (string.IsNullOrWhiteSpace(uri)) return "";
        var s = uri.Trim();
        if (!s.Contains("://")) s = "rtsp://" + s;
        try
        {
            var u = new Uri(s);
            var ui = u.UserInfo;
            if (!string.IsNullOrEmpty(ui))
            {
                var idx = ui.IndexOf(':');
                if (idx >= 0)
                {
                    username = Uri.UnescapeDataString(ui[..idx]);
                    password = Uri.UnescapeDataString(ui[(idx + 1)..]);
                }
                else
                {
                    username = Uri.UnescapeDataString(ui);
                }
            }
            var b = new UriBuilder(u) { UserName = "", Password = "" };
            return b.Uri.ToString();
        }
        catch
        {
            return s;
        }
    }

    public static bool LooksLikeRtsp(string? uri)
        => !string.IsNullOrWhiteSpace(uri) &&
           (uri.TrimStart().StartsWith("rtsp://", StringComparison.OrdinalIgnoreCase) ||
            uri.TrimStart().StartsWith("rtsps://", StringComparison.OrdinalIgnoreCase));
}
