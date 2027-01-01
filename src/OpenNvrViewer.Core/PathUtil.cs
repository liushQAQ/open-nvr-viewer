using System.Text;

namespace OpenNvrViewer.Core;

public static class PathUtil
{
    private static readonly char[] Invalid = Path.GetInvalidFileNameChars();

    /// <summary>Sanitize a string for use as a Windows file/folder name.</summary>
    public static string SafeName(string? name, int maxLength = 60)
    {
        if (string.IsNullOrWhiteSpace(name)) return "unnamed";
        var sb = new StringBuilder();
        foreach (var ch in name.Trim())
        {
            if (ch < 32 || Array.IndexOf(Invalid, ch) >= 0) sb.Append('_');
            else if (ch == '.' || ch == ' ') sb.Append(ch);
            else sb.Append(ch);
        }
        var s = sb.ToString().Trim().TrimEnd('.');
        if (s.Length == 0) s = "unnamed";
        if (s.Length > maxLength) s = s[..maxLength].Trim();
        // Reserved device names (CON, NUL, ...) are simply prefixed.
        var upper = s.ToUpperInvariant();
        var reserved = new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };
        if (reserved.Contains(upper)) s = "_" + s;
        return s;
    }
}
