using System.Globalization;
using System.Security;
using System.Text;
using System.Xml.Linq;
using OpenNvrViewer.Core.Playback;

namespace OpenNvrViewer.Core.Isapi;

/// <summary>One page of results returned by POST /ISAPI/ContentMgmt/search.</summary>
public sealed class HikSearchPage
{
    public bool Ok { get; init; }
    public string Status { get; init; } = "";
    public bool More { get; init; }
    public int Count { get; init; }
    public List<RecordSegment> Segments { get; init; } = new();
}

/// <summary>
/// Builds and parses Hikvision ISAPI recording-search requests
/// (POST /ISAPI/ContentMgmt/search, CMSearchDescription → CMSearchResult).
/// </summary>
public static class HikRecordSearch
{
    public const int DefaultMaxResults = 100;

    /// <summary>
    /// Build the CMSearchDescription XML for one channel/track and a device-local time span.
    /// Hikvision NVRs interpret the "Z" timestamps in CMSearch as the recorder's own wall-clock
    /// time (CST+8), not as UTC, so the values are formatted as-is without timezone conversion.
    /// </summary>
    public static string BuildRequestXml(int trackId, DateTime startLocal, DateTime endLocal, string searchId, int position = 0, int maxResults = DefaultMaxResults)
    {
        var s = startLocal.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var e = endLocal.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var sid = SecurityElement.Escape(searchId);
        var sb = new StringBuilder(640);
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.Append("<CMSearchDescription version=\"1.0\" xmlns=\"http://www.isapi.org/ver20/XMLSchema\">");
        sb.Append("<searchID>").Append(sid).Append("</searchID>");
        sb.Append("<trackList><trackID>").Append(trackId.ToString(CultureInfo.InvariantCulture)).Append("</trackID></trackList>");
        sb.Append("<timeSpanList><timeSpan><startTime>").Append(s).Append("</startTime><endTime>").Append(e).Append("</endTime></timeSpan></timeSpanList>");
        sb.Append("<maxResults>").Append(maxResults.ToString(CultureInfo.InvariantCulture)).Append("</maxResults>");
        sb.Append("<searchResultPostion>").Append(Math.Max(0, position).ToString(CultureInfo.InvariantCulture)).Append("</searchResultPostion>");
        sb.Append("<metadataList><metadataDescriptor>//recordType.meta.std-cgi.com</metadataDescriptor></metadataList>");
        sb.Append("</CMSearchDescription>");
        return sb.ToString();
    }

    /// <summary>Build the POST body for /ISAPI/ContentMgmt/download (a single playbackURI).</summary>
    public static string BuildDownloadXml(string playbackUri)
    {
        var uri = SecurityElement.Escape(playbackUri ?? "");
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
               "<downloadRequest version=\"1.0\" xmlns=\"http://www.isapi.org/ver20/XMLSchema\">" +
               $"<playbackURI>{uri}</playbackURI></downloadRequest>";
    }

    /// <summary>Parse a CMSearchResult response. Segment times are local wall-clock times as reported by
    /// the recorder (same convention as the camera OSD), so they are NOT shifted by the PC's
    /// timezone offset.
    /// </summary>
    public static HikSearchPage Parse(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return new HikSearchPage { Ok = false, Status = "" };
        XDocument doc;
        try { doc = XDocument.Parse(xml); }
        catch { return new HikSearchPage { Ok = false, Status = "INVALID XML" }; }

        string Val(XElement parent, string name)
            => parent.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value?.Trim() ?? "";

        var root = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "CMSearchResult");
        if (root == null) return new HikSearchPage { Ok = false, Status = "NO RESULT" };

        var status = Val(root, "responseStatusStrg");
        var ok = string.Equals(Val(root, "responseStatus"), "true", StringComparison.OrdinalIgnoreCase);
        var count = int.TryParse(Val(root, "numOfMatches"), out var n) ? n : 0;
        var more = string.Equals(status, "MORE", StringComparison.OrdinalIgnoreCase);

        var list = new List<RecordSegment>();
        var matchList = root.Elements().FirstOrDefault(e => e.Name.LocalName == "matchList");
        if (matchList != null)
        {
            foreach (var item in matchList.Elements().Where(e => e.Name.LocalName == "searchMatchItem"))
            {
                var span = item.Elements().FirstOrDefault(e => e.Name.LocalName == "timeSpan");
                if (span == null) continue;
                if (!TryParseDeviceWallTime(Val(span, "startTime"), out var sLocal)) continue;
                if (!TryParseDeviceWallTime(Val(span, "endTime"), out var eLocal)) continue;
                var desc = item.Elements().FirstOrDefault(e => e.Name.LocalName == "mediaSegmentDescriptor");
                var uri = desc != null ? Val(desc, "playbackURI") : "";
                list.Add(new RecordSegment
                {
                    Start = sLocal,
                    End = eLocal,
                    PlaybackUri = uri
                });
            }
        }
        list.Sort((a, b) => a.Start.CompareTo(b.Start));
        return new HikSearchPage { Ok = ok, Status = status, More = more, Count = count, Segments = Merge(list) };
    }

    /// <summary>Merge overlapping / contiguous fragments (NVRs sometimes return one item per file chunk).</summary>
    public static List<RecordSegment> Merge(List<RecordSegment> segments)
    {
        var merged = new List<RecordSegment>();
        foreach (var seg in segments.OrderBy(s => s.Start))
        {
            if (seg.End <= seg.Start) continue;
            if (merged.Count > 0 && seg.Start <= merged[^1].End.AddSeconds(1))
            {
                var prev = merged[^1];
                if (seg.End > prev.End)
                {
                    merged[^1] = new RecordSegment { Start = prev.Start, End = seg.End, PlaybackUri = prev.PlaybackUri };
                }
            }
            else
            {
                merged.Add(seg);
            }
        }
        return merged;
    }

    private static bool TryParseDeviceWallTime(string s, out DateTime local)
    {
        local = default;
        if (string.IsNullOrWhiteSpace(s)) return false;
        var t = s.Trim();
        if (t.EndsWith("Z", StringComparison.OrdinalIgnoreCase)) t = t[..^1];
        if (!DateTime.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.None, out local)) return false;
        local = DateTime.SpecifyKind(local, DateTimeKind.Local);
        return true;
    }
}
