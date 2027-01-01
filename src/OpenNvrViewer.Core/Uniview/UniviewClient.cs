using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace OpenNvrViewer.Core.Uniview;

/// <summary>
/// Minimal Uniview (ULUCU / UNV) NVR LAPI client (HTTP Digest + JSON).
/// Uniview's ONVIF profiles only carry channel codes ("00500"); the real channel names
/// set on the NVR are exposed by LAPI at /LAPI/V1.0/Channels/System/ChannelDetailInfos.
/// </summary>
public sealed class UniviewClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _base;

    public UniviewClient(string host, int httpPort, bool https, string user, string pass, int timeoutSeconds = 10)
    {
        var scheme = https ? "https" : "http";
        var hostPart = host.Contains(':') && !host.StartsWith("[") ? $"[{host}]" : host;
        _base = $"{scheme}://{hostPart}:{httpPort}";

        var handler = new HttpClientHandler
        {
            Credentials = new NetworkCredential(user ?? "", pass ?? ""),
            PreAuthenticate = false,
            AllowAutoRedirect = false
        };
        if (https)
        {
            // LAPI runs on the recorder's own web port; accept its (usually self-signed) certificate on the LAN.
            handler.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;
        }
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(timeoutSeconds) };
        _http.DefaultRequestHeaders.ConnectionClose = true;
    }

    /// <summary>Channel number → channel name as configured on the NVR.</summary>
    public async Task<Dictionary<int, string>> GetChannelNamesAsync(CancellationToken ct = default)
    {
        HttpResponseMessage resp;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, _base + "/LAPI/V1.0/Channels/System/ChannelDetailInfos");
            resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return new Dictionary<int, string>();
        }
        catch (HttpRequestException)
        {
            return new Dictionary<int, string>();
        }

        using (resp)
        {
            if (!resp.IsSuccessStatusCode) return new Dictionary<int, string>();
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseChannelNames(text);
        }
    }

    /// <summary>
    /// Per-day recording availability for one month: Response.Data.DailyStatus[day-1].
    /// Uniview values: 0 = no recording, 1 = event recording, 2 = scheduled recording, 3 = query failed.
    /// Returns null when the recorder does not support the endpoint or the request fails.
    /// </summary>
    public async Task<int[]?> GetDailyRecordingStatusAsync(int channel, int year, int month, CancellationToken ct = default)
    {
        if (channel <= 0 || year < 2000 || year > 2100 || month < 1 || month > 12) return null;
        var url = _base + $"/LAPI/V1.0/Channels/{channel}/Media/Video/Streams/0/Records/DailyDistribution?Year={year}&Month={month}";
        HttpResponseMessage resp;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (HttpRequestException)
        {
            return null;
        }

        using (resp)
        {
            if (!resp.IsSuccessStatusCode) return null;
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseDailyRecordingStatus(text);
        }
    }

    /// <summary>Parse Response.Data.DailyStatus from the daily distribution endpoint.</summary>
    public static int[]? ParseDailyRecordingStatus(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!doc.RootElement.TryGetProperty("Response", out var response) || response.ValueKind != JsonValueKind.Object) return null;
            if (response.TryGetProperty("StatusCode", out var sc) && sc.TryGetInt32(out var code) && code != 0) return null;
            if (!response.TryGetProperty("Data", out var data) || data.ValueKind != JsonValueKind.Object) return null;
            if (!data.TryGetProperty("DailyStatus", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
            var list = new List<int>();
            foreach (var item in arr.EnumerateArray())
                list.Add(item.TryGetInt32(out var v) ? v : 3);
            return list.Count > 0 ? list.ToArray() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Parse ChannelDetailInfos JSON: Response.Data.DetailInfos[] → { ID, Name }.</summary>
    public static Dictionary<int, string> ParseChannelNames(string? json)
    {
        var map = new Dictionary<int, string>();
        if (string.IsNullOrWhiteSpace(json)) return map;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return map;
            if (!doc.RootElement.TryGetProperty("Response", out var response) || response.ValueKind != JsonValueKind.Object) return map;
            if (!response.TryGetProperty("Data", out var data) || data.ValueKind != JsonValueKind.Object) return map;
            if (!data.TryGetProperty("DetailInfos", out var infos) || infos.ValueKind != JsonValueKind.Array) return map;

            foreach (var ch in infos.EnumerateArray())
            {
                if (ch.ValueKind != JsonValueKind.Object) continue;
                if (!ch.TryGetProperty("ID", out var idEl) || !idEl.TryGetInt32(out var id) || id <= 0) continue;
                var name = ch.TryGetProperty("Name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
                    ? (nameEl.GetString() ?? "").Trim()
                    : "";
                if (name.Length > 0) map[id] = name;
            }
        }
        catch (JsonException)
        {
            // Not JSON (e.g. a 404 HTML page from another brand) — no names available.
        }
        return map;
    }

    /// <summary>Channel number from a Uniview ONVIF profile token: "token:17/0/5/1/5/s0" → 5.</summary>
    public static int ChannelFromProfileToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return 0;
        var t = token.Trim();
        var colon = t.IndexOf(':');
        if (colon >= 0) t = t[(colon + 1)..];
        var parts = t.Split('/');
        if (parts.Length >= 3 && int.TryParse(parts[2], out var ch) && ch > 0) return ch;
        return 0;
    }

    /// <summary>Channel number from a Uniview ONVIF display name: "00500" → 5, "01500" → 15.</summary>
    public static int ChannelFromSourceName(string? sourceName)
    {
        if (string.IsNullOrWhiteSpace(sourceName)) return 0;
        var s = sourceName.Trim();
        if (s.Length == 0 || !s.All(char.IsDigit)) return 0;
        if (!int.TryParse(s, out var n) || n <= 0) return 0;
        if (s.Length >= 3 && s.EndsWith("00", StringComparison.Ordinal))
        {
            var ch = n / 100;
            if (ch > 0) return ch;
        }
        return 0;
    }

    /// <summary>
    /// True for the recorder's virtual zero-channel stream (channel number 0), e.g. "token:16/0/0/3/1/s0"
    /// (RTSP /unicast/c0/...). It is the NVR's multi-view composite, not a camera.
    /// </summary>
    public static bool IsZeroChannelProfileToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        var t = token.Trim();
        if (!t.StartsWith("token:", StringComparison.OrdinalIgnoreCase)) return false;
        var parts = t[6..].Split('/');
        return parts.Length >= 3 && parts[2].Trim() == "0";
    }

    public void Dispose() => _http.Dispose();
}
