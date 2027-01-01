using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace OpenNvrViewer.Core.Dahua;

public sealed class DahuaException : Exception
{
    public DahuaException(string message) : base(message) { }
}

public sealed class DahuaDeviceInfo
{
    /// <summary>Device type reported by the recorder: NVR, DVR, HCVR, IPC ...</summary>
    public string DeviceType { get; init; } = "";
    public string DeviceName { get; init; } = "";
    public string SerialNumber { get; init; } = "";
    public string SoftwareVersion { get; init; } = "";
}

public sealed class DahuaChannel
{
    public int ChannelNumber { get; init; }
    public string Name { get; init; } = "";
    public string MainUri { get; init; } = "";
    public string SubUri { get; init; } = "";
}

/// <summary>
/// Minimal Dahua (大华) recorder CGI client over HTTP Digest. Enumerates NVR/DVR channels
/// (ChannelTitle) and builds the standard /cam/realmonitor RTSP URLs for each channel.
/// </summary>
public sealed class DahuaClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _base;
    private readonly string _host;
    private readonly int _rtspPort;

    public DahuaClient(string host, int httpPort, int rtspPort, bool https, string user, string pass, int timeoutSeconds = 10)
    {
        _host = host;
        _rtspPort = rtspPort > 0 ? rtspPort : 554;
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
            // Dahua devices normally serve self-signed certificates on the LAN.
            handler.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;
        }
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(timeoutSeconds) };
        // Fresh connection per request: avoids 404s from devices that mishandle keep-alive reuse.
        _http.DefaultRequestHeaders.ConnectionClose = true;
    }

    public async Task<DahuaDeviceInfo> GetDeviceInfoAsync(CancellationToken ct = default)
    {
        var type = await GetValueAsync("/cgi-bin/magicBox.cgi?action=getDeviceType", "type", ct).ConfigureAwait(false);
        var name = await GetValueAsync("/cgi-bin/magicBox.cgi?action=getMachineName", "name", ct).ConfigureAwait(false);
        var sn = await GetValueAsync("/cgi-bin/magicBox.cgi?action=getSerialNo", "sn", ct).ConfigureAwait(false);
        var ver = await GetValueAsync("/cgi-bin/magicBox.cgi?action=getSoftwareVersion", "version", ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(type) && string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(sn))
            throw new DahuaException("设备不支持大华 CGI（magicBox.cgi 无响应）");
        return new DahuaDeviceInfo { DeviceType = type, DeviceName = name, SerialNumber = sn, SoftwareVersion = ver };
    }

    /// <summary>Enumerate channels (NVR/DVR: one per camera, IPC: single channel) and build RTSP URLs.</summary>
    public async Task<List<DahuaChannel>> GetChannelsAsync(CancellationToken ct = default)
    {
        var info = await GetDeviceInfoAsync(ct).ConfigureAwait(false);
        var text = await GetTextAsync("/cgi-bin/configManager.cgi?action=getConfig&name=ChannelTitle", ct).ConfigureAwait(false);

        var titles = ParseChannelTitles(text ?? "");
        if (titles.Count > 0)
        {
            return titles
                .OrderBy(t => t.Index)
                .Select(t => BuildChannel(t.Index + 1, string.IsNullOrWhiteSpace(t.Name) ? $"通道 {t.Index + 1}" : t.Name))
                .ToList();
        }

        // Camera (or NVR without per-channel titles): fall back to a single channel for IPC.
        var isCamera = info.DeviceType.Contains("IPC", StringComparison.OrdinalIgnoreCase)
                       || info.DeviceType.Contains("CAM", StringComparison.OrdinalIgnoreCase);
        if (isCamera)
        {
            var name = string.IsNullOrWhiteSpace(info.DeviceName) ? _host : info.DeviceName;
            return new List<DahuaChannel> { BuildChannel(1, name) };
        }

        throw new DahuaException("无法获取通道列表（请确认设备为大华 NVR/DVR 且已开启 CGI）");
    }

    private DahuaChannel BuildChannel(int channelNumber, string name) => new()
    {
        ChannelNumber = channelNumber,
        Name = name,
        MainUri = BuildRtspUri(_host, _rtspPort, channelNumber, false),
        SubUri = BuildRtspUri(_host, _rtspPort, channelNumber, true)
    };

    public static string BuildRtspUri(string host, int rtspPort, int channel, bool sub)
    {
        var hostPart = host.Contains(':') && !host.StartsWith("[") ? $"[{host}]" : host;
        var port = rtspPort > 0 ? rtspPort : 554;
        return $"rtsp://{hostPart}:{port}/cam/realmonitor?channel={channel}&subtype={(sub ? 1 : 0)}";
    }

    /// <summary>Parse CGI "key=value" lines into a dictionary (first '=' splits, trim both sides).</summary>
    public static Dictionary<string, string> ParseKeyValues(string? text)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(text)) return d;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimEnd('\r');
            if (line.Length == 0) continue;
            var idx = line.IndexOf('=');
            if (idx <= 0) continue;
            d[line[..idx].Trim()] = line[(idx + 1)..].Trim();
        }
        return d;
    }

    private static readonly Regex ChannelTitleRegex =
        new(@"ChannelTitle\[(\d+)\]\.Name=(.*)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Parse lines like "table.ChannelTitle[0].Name=入口" into (index, decoded name) pairs.</summary>
    public static List<(int Index, string Name)> ParseChannelTitles(string? text)
    {
        var list = new List<(int, string)>();
        if (string.IsNullOrWhiteSpace(text)) return list;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimEnd('\r');
            var m = ChannelTitleRegex.Match(line);
            if (!m.Success) continue;
            if (!int.TryParse(m.Groups[1].Value, out var idx)) continue;
            var name = m.Groups[2].Value.Trim();
            if (name.Contains('%'))
            {
                try { name = Uri.UnescapeDataString(name); } catch { /* keep raw */ }
            }
            list.Add((idx, name));
        }
        return list;
    }

    private async Task<string> GetValueAsync(string path, string key, CancellationToken ct)
    {
        var text = await GetTextAsync(path, ct).ConfigureAwait(false);
        if (text == null) return "";
        var kv = ParseKeyValues(text);
        if (kv.TryGetValue(key, out var v)) return v;
        // Some firmware wraps the payload: "result=...&type=NVR" or returns bare value.
        var firstLine = text.Split('\n')[0].Trim();
        return firstLine.Contains('=') ? "" : firstLine;
    }

    private async Task<string?> GetTextAsync(string path, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, _base + path);
        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new DahuaException("连接设备超时");
        }
        catch (HttpRequestException ex)
        {
            throw new DahuaException($"无法连接设备: {ex.Message}");
        }

        using (resp)
        {
            if (resp.StatusCode == HttpStatusCode.NotFound) return null;
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.Unauthorized)
                throw new DahuaException("用户名或密码错误（401 未授权）");
            if (!resp.IsSuccessStatusCode)
            {
                var msg = text.Length > 160 ? text[..160] : text;
                throw new DahuaException($"大华 CGI 请求失败 ({(int)resp.StatusCode}): {msg}");
            }
            return text;
        }
    }

    public void Dispose() => _http.Dispose();
}
