using System.Net;
using System.Net.Http;
using System.Text;
using System.Xml.Linq;
using OpenNvrViewer.Core.Playback;
using OpenNvrViewer.Core.Recording;

namespace OpenNvrViewer.Core.Isapi;

public sealed class IsapiException : Exception
{
    public IsapiException(string message) : base(message) { }
}

public sealed class IsapiDeviceInfo
{
    public string DeviceName { get; init; } = "";
    public string Model { get; init; } = "";
    public string SerialNumber { get; init; } = "";
}

public sealed class IsapiChannel
{
    public int ChannelNumber { get; init; }
    public string Name { get; init; } = "";
    public string MainUri { get; init; } = "";
    public string SubUri { get; init; } = "";
}

/// <summary>
/// Minimal Hikvision ISAPI client (HTTP Digest). Used as an automatic fallback when
/// ONVIF is disabled on Hikvision devices, and for the explicit "Hikvision ISAPI" mode.
/// </summary>
public sealed class IsapiClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _base;
    private readonly string _host;
    private readonly int _rtspPort;
    private readonly string _user;
    private readonly string _pass;
    private readonly bool _https;

    public IsapiClient(string host, int httpPort, int rtspPort, bool https, string user, string pass, int timeoutSeconds = 10)
    {
        _host = host;
        _rtspPort = rtspPort > 0 ? rtspPort : 554;
        _user = user ?? "";
        _pass = pass ?? "";
        _https = https;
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
            // ISAPI rarely runs on self-signed HTTPS; accept the device certificate for this local connection.
            handler.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;
        }
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(timeoutSeconds) };
        // Fresh connection per request: avoids 404s from embedded servers that mishandle keep-alive reuse.
        _http.DefaultRequestHeaders.ConnectionClose = true;
    }

    public async Task<IsapiDeviceInfo> GetDeviceInfoAsync(CancellationToken ct = default)
    {
        var doc = await GetXmlAsync("/ISAPI/System/deviceInfo", ct).ConfigureAwait(false)
                  ?? throw new IsapiException("设备不支持 ISAPI（/ISAPI/System/deviceInfo 返回 404）");
        string V(string n) => doc.Descendants().FirstOrDefault(e => e.Name.LocalName == n)?.Value?.Trim() ?? "";
        return new IsapiDeviceInfo { DeviceName = V("deviceName"), Model = V("model"), SerialNumber = V("serialNumber") };
    }

    /// <summary>Enumerate channels (NVR: IP channels, IPC: one channel) and build RTSP URLs.</summary>
    public async Task<List<IsapiChannel>> GetChannelsAsync(CancellationToken ct = default)
    {
        var info = await GetDeviceInfoAsync(ct).ConfigureAwait(false);

        var proxyChannels = new List<(int Id, string Name)>();
        try
        {
            var doc = await GetXmlAsync("/ISAPI/ContentMgmt/InputProxy/channels", ct).ConfigureAwait(false);
            if (doc != null)
            {
                foreach (var ch in doc.Descendants().Where(e => e.Name.LocalName == "InputProxyChannel"))
                {
                    var idStr = ch.Elements().FirstOrDefault(e => e.Name.LocalName == "id")?.Value ?? "";
                    var name = ch.Elements().FirstOrDefault(e => e.Name.LocalName == "name")?.Value ?? "";
                    if (int.TryParse(idStr.Trim(), out var id) && id > 0) proxyChannels.Add((id, name.Trim()));
                }
            }
        }
        catch (IsapiException)
        {
            // not an NVR / no proxy channel list — treat as single camera
        }

        var streamIds = new List<string>();
        try
        {
            var doc = await GetXmlAsync("/ISAPI/Streaming/channels", ct).ConfigureAwait(false);
            if (doc != null)
            {
                foreach (var sc in doc.Descendants().Where(e => e.Name.LocalName == "StreamingChannel"))
                {
                    var idStr = sc.Elements().FirstOrDefault(e => e.Name.LocalName == "id")?.Value?.Trim() ?? "";
                    if (int.TryParse(idStr, out _)) streamIds.Add(idStr);
                }
            }
        }
        catch (IsapiException)
        {
        }

        var channels = new List<IsapiChannel>();
        if (proxyChannels.Count > 0)
        {
            foreach (var (id, name) in proxyChannels.OrderBy(c => c.Id))
            {
                channels.Add(BuildChannel(id, string.IsNullOrWhiteSpace(name) ? $"通道 {id}" : name));
            }
        }
        else
        {
            var name = string.IsNullOrWhiteSpace(info.DeviceName) ? _host : info.DeviceName;
            channels.Add(BuildChannel(1, name));
        }
        return channels;
    }

    private IsapiChannel BuildChannel(int channelNumber, string name)
    {
        return new IsapiChannel
        {
            ChannelNumber = channelNumber,
            Name = name,
            MainUri = $"rtsp://{FormatHost(_host)}:{_rtspPort}/Streaming/Channels/{channelNumber}01",
            SubUri = $"rtsp://{FormatHost(_host)}:{_rtspPort}/Streaming/Channels/{channelNumber}02"
        };
    }

    private static string FormatHost(string host)
        => host.Contains(':') && !host.StartsWith("[") ? $"[{host}]" : host;

    private async Task<XDocument?> GetXmlAsync(string path, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, _base + path);
        req.Headers.TryAddWithoutValidation("Accept", "application/xml");
        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IsapiException("连接设备超时");
        }
        catch (HttpRequestException ex)
        {
            throw new IsapiException($"无法连接设备: {ex.Message}");
        }

        using (resp)
        {
            if (resp.StatusCode == HttpStatusCode.NotFound) return null;
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.Unauthorized)
                throw new IsapiException("用户名或密码错误（401 未授权）");
            if (!resp.IsSuccessStatusCode)
            {
                var msg = text.Length > 160 ? text[..160] : text;
                throw new IsapiException($"ISAPI 请求失败 ({(int)resp.StatusCode}): {msg}");
            }
            try { return XDocument.Parse(text); }
            catch { throw new IsapiException("设备返回了非 XML 响应"); }
        }
    }

    /// <summary>
    /// List recorded video segments of one channel/track between two local times
    /// (POST /ISAPI/ContentMgmt/search, paged until OK / NO MATCHES).
    /// trackId is channel*100 + 1 (main stream) or + 2 (sub stream).
    /// </summary>
    public async Task<List<RecordSegment>> SearchRecordingsAsync(int trackId, DateTime startLocal, DateTime endLocal,
        int maxResults = HikRecordSearch.DefaultMaxResults, int maxPages = 8, CancellationToken ct = default)
    {
        var all = new List<RecordSegment>();
        if (trackId <= 0 || endLocal <= startLocal) return all;
        // Hikvision CMSearch timestamps are interpreted as the recorder's own wall-clock time.
        // Convert any UTC-kind DateTime back to local wall time, but never subtract the UTC offset.
        var startWall = startLocal.Kind == DateTimeKind.Utc ? startLocal.ToLocalTime() : startLocal;
        var endWall = endLocal.Kind == DateTimeKind.Utc ? endLocal.ToLocalTime() : endLocal;
        var searchId = Guid.NewGuid().ToString("B").ToUpperInvariant();
        int position = 0;
        for (int page = 0; page < maxPages; page++)
        {
            var xml = HikRecordSearch.BuildRequestXml(trackId, startWall, endWall, searchId, position, maxResults);
            var text = await PostXmlAsync("/ISAPI/ContentMgmt/search", xml, ct).ConfigureAwait(false);
            if (text == null) throw new IsapiException("设备不支持录像检索（/ISAPI/ContentMgmt/search 返回 404）");
            var res = HikRecordSearch.Parse(text);
            if (!res.Ok && res.Segments.Count == 0) break;
            all.AddRange(res.Segments);
            if (!res.More || res.Count <= 0) break;
            position += res.Count;
        }
        return HikRecordSearch.Merge(all);
    }

    private async Task<string?> PostXmlAsync(string path, string xml, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, _base + path)
        {
            Content = new StringContent(xml, Encoding.UTF8, "application/xml")
        };
        req.Headers.TryAddWithoutValidation("Accept", "application/xml");
        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IsapiException("连接设备超时");
        }
        catch (HttpRequestException ex)
        {
            throw new IsapiException($"无法连接设备: {ex.Message}");
        }

        using (resp)
        {
            if (resp.StatusCode == HttpStatusCode.NotFound) return null;
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.Unauthorized)
                throw new IsapiException("用户名或密码错误（401 未授权）");
            if (!resp.IsSuccessStatusCode)
            {
                var msg = text.Length > 160 ? text[..160] : text;
                throw new IsapiException($"ISAPI 请求失败 ({(int)resp.StatusCode}): {msg}");
            }
            return text;
        }
    }

    /// <summary>
    /// Download a recording interval through Hikvision's native ISAPI download endpoint
    /// (POST /ISAPI/ContentMgmt/download with a playbackURI). The recorder returns a private
    /// header followed by MPEG-PS; any leading header is stripped so the saved .mpg starts at
    /// the first MPEG-PS pack header. Returns the number of video payload bytes written.
    /// <paramref name="progress"/> is called with (bytesWritten, totalBytes; -1 when unknown).
    /// </summary>
    public async Task<long> DownloadRecordingAsync(string playbackUri, string destinationPath,
        Action<long, long>? progress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(playbackUri))
            throw new IsapiException("下载地址为空");

        var handler = new HttpClientHandler
        {
            Credentials = new NetworkCredential(_user, _pass),
            PreAuthenticate = false,
            AllowAutoRedirect = false
        };
        if (_https)
            handler.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;
        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.ConnectionClose = true;

        var dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var temp = destinationPath + ".part";
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, _base + "/ISAPI/ContentMgmt/download")
            {
                Content = new StringContent(HikRecordSearch.BuildDownloadXml(playbackUri), Encoding.UTF8, "application/xml")
            };
            req.Headers.TryAddWithoutValidation("Accept", "application/xml, application/octet-stream, */*");

            HttpResponseMessage resp;
            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                connectCts.CancelAfter(TimeSpan.FromSeconds(15));
                try
                {
                    resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, connectCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new IsapiException("连接设备超时");
                }
                catch (HttpRequestException ex)
                {
                    throw new IsapiException($"无法连接设备: {ex.Message}");
                }
            }

            using (resp)
            {
                if (resp.StatusCode == HttpStatusCode.Unauthorized)
                    throw new IsapiException("用户名或密码错误（401 未授权）");
                var mediaType = resp.Content.Headers.ContentType?.MediaType ?? "";
                if (!resp.IsSuccessStatusCode)
                {
                    var err = "";
                    try { err = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false); } catch { }
                    if (err.Length > 240) err = err[..240];
                    throw new IsapiException($"NVR 拒绝下载 ({(int)resp.StatusCode}): {err}".TrimEnd(':', ' '));
                }
                if (mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ||
                    mediaType.Contains("xml", StringComparison.OrdinalIgnoreCase))
                {
                    var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    if (text.Length > 240) text = text[..240];
                    throw new IsapiException($"NVR 未返回录像流: {text}");
                }

                long contentLength = resp.Content.Headers.ContentLength ?? -1;
                await using var input = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None,
                    65536, FileOptions.Asynchronous | FileOptions.SequentialScan);

                // Read enough to see past Hikvision's private header (normally 64 bytes) and locate
                // the first standard MPEG-PS pack header; everything before it is discarded.
                var head = new byte[1024];
                int have = 0;
                while (have < head.Length)
                {
                    int n = await input.ReadAsync(head.AsMemory(have, head.Length - have), ct).ConfigureAwait(false);
                    if (n <= 0) break;
                    have += n;
                }
                if (have == 0)
                    throw new IsapiException("设备返回了空录像流（所选时段可能没有录像）");
                int skip = ClipFileFormat.FindPsStart(head.AsSpan(0, have));
                int payload = have - skip;
                if (payload > 0)
                    await output.WriteAsync(head.AsMemory(skip, payload), ct).ConfigureAwait(false);

                long written = Math.Max(0, payload);
                long total = contentLength > 0 ? Math.Max(0, contentLength - skip) : -1;
                long lastReport = Environment.TickCount64;
                progress?.Invoke(written, total);

                var buf = new byte[65536];
                while (true)
                {
                    int n = await input.ReadAsync(buf.AsMemory(0, buf.Length), ct).ConfigureAwait(false);
                    if (n <= 0) break;
                    await output.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    written += n;
                    long now = Environment.TickCount64;
                    if (now - lastReport >= 150)
                    {
                        lastReport = now;
                        progress?.Invoke(written, total);
                    }
                }
                await output.FlushAsync(ct).ConfigureAwait(false);
                if (written <= 0)
                    throw new IsapiException("设备返回了空录像流（所选时段可能没有录像）");
                if (contentLength > 0 && written < contentLength - skip - 1024)
                    throw new IsapiException("下载中断：录像流不完整，请重试");
                progress?.Invoke(written, total);
                output.Close();
                File.Move(temp, destinationPath, true);
                return written;
            }
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            throw;
        }
    }

    public void Dispose() => _http.Dispose();
}
