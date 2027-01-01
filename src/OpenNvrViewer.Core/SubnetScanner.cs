using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using OpenNvrViewer.Core.Dahua;

namespace OpenNvrViewer.Core;

/// <summary>One host found by the subnet scanner with everything fingerprinted about it.</summary>
public sealed class ScanResult
{
    public string Ip { get; set; } = "";
    public List<int> OpenPorts { get; } = new();

    /// <summary>Primary HTTP(S) port used for ONVIF / ISAPI / Dahua CGI.</summary>
    public int HttpPort { get; set; }
    public bool HttpHttps { get; set; }
    /// <summary>RTSP port (0 = not detected).</summary>
    public int RtspPort { get; set; }

    public string HttpServer { get; set; } = "";
    public string HttpRealm { get; set; } = "";
    public string HttpTitle { get; set; } = "";
    public string RtspServer { get; set; } = "";
    public string RtspPublic { get; set; } = "";

    public bool Onvif { get; set; }
    public bool Isapi { get; set; }
    public bool Dahua { get; set; }

    public string Name { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string Model { get; set; } = "";

    /// <summary>Number of channels/cameras reported (0 = unknown, needs credentials).</summary>
    public int Channels { get; set; }

    /// <summary>nvr | ipc | "" (unknown).</summary>
    public string Kind { get; set; } = "";

    /// <summary>Best protocol to use when adding: onvif | isapi | dahua | "" (only RTSP/HTTP open).</summary>
    public string Protocol { get; set; } = "";

    /// <summary>True when the supplied credentials were accepted and the device was fully probed.</summary>
    public bool AuthOk { get; set; }

    /// <summary>True when the HTTP port returned any real HTTP response (not just a TCP accept).</summary>
    public bool HttpResponded { get; set; }
}

/// <summary>
/// Active subnet scanner: finds NVRs / cameras by probing common ports, then fingerprints
/// ONVIF, Hikvision ISAPI, Dahua CGI and RTSP without needing credentials. When a username
/// is supplied it also validates credentials and enumerates channels (NVR channel list).
/// </summary>
public static class SubnetScanner
{
    public static readonly int[] DefaultPorts = { 80, 443, 554, 8000, 8080, 8443, 37777, 34567 };
    private static readonly int[] HttpPortOrder = { 80, 8080, 443, 8443 };

    public const int MaxHosts = 2048;
    public const int DefaultConcurrency = 48;

    // ------------------------------------------------------------------
    // Target range parsing
    // ------------------------------------------------------------------

    /// <summary>
    /// Parse an IP list / CIDR / range expression into individual IPv4 addresses.
    /// Accepted: "10.0.0.5", "192.168.1.0/24", "192.168.1.1-254", "192.168.1.1-192.168.1.100",
    /// several entries separated by comma/space/semicolon.
    /// </summary>
    public static List<string> ParseTargets(string? text, out string error)
    {
        error = "";
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "请输入 IP 或网段";
            return result;
        }

        var tokens = text.Split(new[] { ',', ';', '，', '；', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var seen = new HashSet<uint>();
        foreach (var tok in tokens)
        {
            if (!TryParseToken(tok, out var ips, out var err))
            {
                error = $"{tok}: {err}";
                return new List<string>();
            }
            foreach (var ip in ips)
            {
                if (seen.Add(ip)) result.Add(UIntToIp(ip));
                if (result.Count > MaxHosts)
                {
                    error = $"范围过大（最多 {MaxHosts} 个地址）";
                    return new List<string>();
                }
            }
        }

        result.Sort((a, b) => ToUInt(IPAddress.Parse(a)).CompareTo(ToUInt(IPAddress.Parse(b))));
        return result;
    }

    private static bool TryParseToken(string token, out List<uint> ips, out string error)
    {
        ips = new List<uint>();
        error = "";
        token = token.Trim();

        if (token.Contains('/'))
        {
            var parts = token.Split('/');
            if (parts.Length != 2 || !TryParseIPv4(parts[0], out var ip) || !int.TryParse(parts[1], out var prefix) || prefix < 0 || prefix > 32)
            {
                error = "无效的 CIDR";
                return false;
            }
            uint mask = prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);
            uint network = ip & mask;
            uint broadcast = network | ~mask;
            uint start = network, end = broadcast;
            if (prefix <= 30)
            {
                start = network + 1;
                end = broadcast - 1;
            }
            for (uint v = start; ; v++)
            {
                ips.Add(v);
                if (v == end || ips.Count > MaxHosts) break;
            }
            if (ips.Count > MaxHosts) { error = $"范围过大（最多 {MaxHosts} 个地址）"; return false; }
            return ips.Count > 0;
        }

        if (token.Contains('-') || token.Contains('~'))
        {
            var parts = Regex.Split(token, "[-~]");
            if (parts.Length != 2 || !TryParseIPv4(parts[0], out var start))
            {
                error = "无效的地址范围";
                return false;
            }
            var right = parts[1].Trim();
            uint end;
            if (!right.Contains('.'))
            {
                // Short form "192.168.1.1-254": the end is in the same /24 as the start.
                if (!byte.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out var lastOctet))
                {
                    error = "无效的地址范围";
                    return false;
                }
                end = (start & 0xFFFFFF00) | lastOctet;
            }
            else if (!TryParseIPv4(right, out end))
            {
                error = "无效的地址范围";
                return false;
            }
            if (end < start)
            {
                error = "结束地址小于开始地址";
                return false;
            }
            if (end - start + 1 > MaxHosts)
            {
                error = $"范围过大（最多 {MaxHosts} 个地址）";
                return false;
            }
            for (uint v = start; v <= end; v++) ips.Add(v);
            return true;
        }

        if (TryParseIPv4(token, out var single))
        {
            ips.Add(single);
            return true;
        }

        error = "无效的 IPv4 地址";
        return false;
    }

    public static bool TryParseIPv4(string? s, out uint value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(s)) return false;
        var parts = s.Trim().Split('.');
        if (parts.Length != 4) return false;
        foreach (var p in parts)
        {
            if (p.Length == 0 || p.Length > 3) return false;
            if (!byte.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var b)) return false;
            value = (value << 8) | b;
        }
        return true;
    }

    public static uint ToUInt(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
    }

    public static string UIntToIp(uint v)
        => $"{(v >> 24) & 0xFF}.{(v >> 16) & 0xFF}.{(v >> 8) & 0xFF}.{v & 0xFF}";

    /// <summary>CIDR strings of the active IPv4 interfaces (LAN subnets), physical LAN adapters first.</summary>
    public static List<string> DetectLocalCidrs()
    {
        var withGateway = new List<string>();
        var others = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                if (IsVirtualAdapter(ni.Name, ni.Description)) continue;
                var props = ni.GetIPProperties();
                bool hasGateway = false;
                foreach (var gw in props.GatewayAddresses)
                {
                    if (gw.Address.AddressFamily == AddressFamily.InterNetwork && !gw.Address.Equals(IPAddress.Any))
                    {
                        hasGateway = true;
                        break;
                    }
                }
                foreach (var ua in props.UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (IsVirtualAddress(ua.Address)) continue;
                    int prefix = ua.PrefixLength;
                    if (prefix <= 0 || prefix > 32) prefix = 24;
                    uint ip = ToUInt(ua.Address);
                    uint mask = prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);
                    var cidr = $"{UIntToIp(ip & mask)}/{prefix}";
                    var target = hasGateway ? withGateway : others;
                    if (!target.Contains(cidr)) target.Add(cidr);
                }
            }
        }
        catch
        {
            // no usable network interfaces
        }
        withGateway.AddRange(others);
        return withGateway;
    }

    /// <summary>
    /// Names / descriptions of VPN, tunnel and hypervisor virtual adapters that should not be
    /// suggested as the LAN scan range (Clash Meta TUN, Tailscale, WireGuard, VM bridges ...).
    /// </summary>
    public static bool IsVirtualAdapter(string? name, string? description)
    {
        var text = $"{name} {description}".ToUpperInvariant();
        string[] keys =
        {
            "META", "TAILSCALE", "ZEROTIER", "WIREGUARD", "OPENVPN", "WINTUN", "TAP-WINDOWS", "TUN ",
            "VMWARE", "VIRTUALBOX", "VBOX", "HYPER-V", "VETHERNET", "LOOPBACK", "BLUETOOTH", "PANGP", "ANYCONNECT"
        };
        foreach (var k in keys)
            if (text.Contains(k)) return true;
        return false;
    }

    /// <summary>Addresses that are never a real LAN subnet: benchmark/fake-IP range, CGNAT/Tailscale, link-local.</summary>
    public static bool IsVirtualAddress(IPAddress address)
    {
        var b = address.GetAddressBytes();
        if (b.Length != 4) return true;
        if (b[0] == 169 && b[1] == 254) return true;          // link-local
        if (b[0] == 198 && (b[1] == 18 || b[1] == 19)) return true; // 198.18.0.0/15 fake-IP (TUN DNS)
        if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return true;  // 100.64.0.0/10 CGNAT / Tailscale
        return false;
    }

    /// <summary>Default scan range shown in the dialog: first local subnet, else 192.168.1.0/24.</summary>
    public static string SuggestRange()
    {
        var c = DetectLocalCidrs();
        return c.Count > 0 ? c[0] : "192.168.1.0/24";
    }

    // ------------------------------------------------------------------
    // Scanning
    // ------------------------------------------------------------------

    /// <summary>Scan all hosts (bounded concurrency) and report each host that answered.</summary>
    public static async Task<List<ScanResult>> ScanAsync(
        IEnumerable<string> ips,
        string? username,
        string? password,
        IReadOnlyList<int>? ports = null,
        Action<ScanResult>? onFound = null,
        Action<int, int>? onProgress = null,
        CancellationToken ct = default)
    {
        var targets = ips.ToList();
        var portList = ports ?? DefaultPorts;
        var results = new List<ScanResult>();
        int done = 0;
        using var sem = new SemaphoreSlim(DefaultConcurrency);

        var tasks = targets.Select(async ip =>
        {
            await sem.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ScanResult? r = null;
                try
                {
                    r = await ScanHostAsync(ip, portList, username ?? "", password ?? "", 450, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    r = null;
                }

                if (r != null)
                {
                    lock (results) results.Add(r);
                    onFound?.Invoke(r);
                }
            }
            finally
            {
                sem.Release();
                int d = Interlocked.Increment(ref done);
                onProgress?.Invoke(d, targets.Count);
            }
        }).ToList();

        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // return whatever finished before cancellation
        }
        return results;
    }

    /// <summary>Probe one host and return its fingerprint, or null when no probed port is open.</summary>
    public static async Task<ScanResult?> ScanHostAsync(
        string ip,
        IReadOnlyList<int> ports,
        string username,
        string password,
        int connectTimeoutMs = 450,
        CancellationToken ct = default)
    {
        var openChecks = await Task.WhenAll(ports.Select(async p =>
            (Port: p, Open: await IsTcpOpenAsync(ip, p, connectTimeoutMs, ct).ConfigureAwait(false)))).ConfigureAwait(false);
        var openPorts = openChecks.Where(x => x.Open).Select(x => x.Port).OrderBy(p => p).ToList();
        if (openPorts.Count == 0) return null;

        var r = new ScanResult { Ip = ip };
        var verifiedPorts = new List<int>();

        // --- RTSP fingerprint (OPTIONS) ---
        int rtspPort = openPorts.Contains(554) ? 554 : openPorts.Contains(8554) ? 8554 : 0;
        if (rtspPort > 0)
        {
            var (server, pub, isRtsp) = await RtspOptionsAsync(ip, rtspPort, ct).ConfigureAwait(false);
            if (isRtsp)
            {
                r.RtspPort = rtspPort;
                r.RtspServer = server;
                r.RtspPublic = pub;
                verifiedPorts.Add(rtspPort);
            }
        }

        // --- HTTP fingerprint ---
        int httpPort = HttpPortOrder.FirstOrDefault(p => openPorts.Contains(p));
        if (httpPort == 0)
        {
            // Custom web ports: try any open port that is not a known RTSP / SDK port.
            httpPort = openPorts.FirstOrDefault(p => p != 554 && p != 8554 && p != 37777 && p != 34567 && p != 8000);
        }
        if (httpPort > 0 && !verifiedPorts.Contains(httpPort))
        {
            bool https = httpPort == 443 || httpPort == 8443;
            var probe = new ScanResult();
            await HttpFingerprintAsync(probe, ip, httpPort, https, ct).ConfigureAwait(false);
            if (probe.HttpResponded)
            {
                r.HttpPort = httpPort;
                r.HttpHttps = https;
                r.HttpServer = probe.HttpServer;
                r.HttpRealm = probe.HttpRealm;
                r.HttpTitle = probe.HttpTitle;
                r.Onvif = probe.Onvif;
                r.Isapi = probe.Isapi;
                r.Dahua = probe.Dahua;
                r.Model = probe.Model;
                verifiedPorts.Add(httpPort);
            }
        }

        // Nothing actually answered: a bare TCP accept is not a device. This also filters
        // fake "port open" results produced by proxy TUN adapters (Clash Meta / Tailscale)
        // that accept every connection locally while the host is unreachable.
        if (verifiedPorts.Count == 0) return null;
        r.OpenPorts.AddRange(verifiedPorts.Distinct().OrderBy(p => p));

        // --- credential probe: validate login + enumerate cameras/channels ---
        if (!string.IsNullOrEmpty(username) && (r.Onvif || r.Isapi || r.Dahua) && r.HttpPort > 0)
        {
            var dev = new DeviceConfig
            {
                Name = ip,
                Host = ip,
                HttpPort = r.HttpPort,
                RtspPort = r.RtspPort > 0 ? r.RtspPort : 554,
                UseHttps = r.HttpHttps,
                Username = username,
                Mode = r.Onvif ? "onvif" : r.Isapi ? "isapi" : "dahua"
            };
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(12));
                var res = await DeviceConnector.ProbeAsync(dev, password, cts.Token, 4).ConfigureAwait(false);
                r.AuthOk = true;
                r.Protocol = res.ModeUsed;
                if (res.ModeUsed == "onvif") r.Onvif = true;
                if (res.ModeUsed == "isapi") r.Isapi = true;
                if (res.ModeUsed == "dahua") r.Dahua = true;
                r.Manufacturer = res.Manufacturer;
                r.Model = res.Model;
                r.Channels = res.Cameras.Count;
                r.Kind = res.Kind;
                if (string.IsNullOrWhiteSpace(r.Name))
                    r.Name = string.IsNullOrWhiteSpace(res.Model) ? res.Manufacturer : res.Model;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // wrong credentials or unsupported: keep the unauthenticated fingerprint
            }
        }

        if (string.IsNullOrEmpty(r.Protocol))
            r.Protocol = r.Onvif ? "onvif" : r.Isapi ? "isapi" : r.Dahua ? "dahua" : "";
        if (string.IsNullOrEmpty(r.Kind))
            r.Kind = InferKindFromBanners(r.HttpRealm, r.HttpServer, r.HttpTitle, r.RtspServer);
        if (string.IsNullOrEmpty(r.Name))
            r.Name = !string.IsNullOrEmpty(r.Model) ? r.Model : r.HttpTitle;
        return r;
    }

    // ------------------------------------------------------------------
    // Low level probes
    // ------------------------------------------------------------------

    private static async Task<bool> IsTcpOpenAsync(string ip, int port, int timeoutMs, CancellationToken ct)
    {
        using var tcp = new TcpClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);
        try
        {
            await tcp.ConnectAsync(ip, port, cts.Token).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<(string Server, string Public, bool IsRtsp)> RtspOptionsAsync(string ip, int port, CancellationToken ct)
    {
        using var tcp = new TcpClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(1500);
        try
        {
            await tcp.ConnectAsync(ip, port, cts.Token).ConfigureAwait(false);
            using var stream = tcp.GetStream();
            var req = Encoding.ASCII.GetBytes($"OPTIONS rtsp://{ip}:{port}/ RTSP/1.0\r\nCSeq: 1\r\nUser-Agent: OpenNvrViewer\r\n\r\n");
            await stream.WriteAsync(req, cts.Token).ConfigureAwait(false);
            var buf = new byte[4096];
            int n = await stream.ReadAsync(buf, cts.Token).ConfigureAwait(false);
            if (n <= 0) return ("", "", false);
            var text = Encoding.ASCII.GetString(buf, 0, n);
            if (!text.StartsWith("RTSP/", StringComparison.OrdinalIgnoreCase)) return ("", "", false);
            return (ExtractHeaderLine(text, "Server"), ExtractHeaderLine(text, "Public"), true);
        }
        catch
        {
            return ("", "", false);
        }
    }

    private static async Task HttpFingerprintAsync(ScanResult r, string ip, int port, bool https, CancellationToken ct)
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        if (https) handler.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(1.6) };
        // Some embedded NVR web servers answer 404 when a request reuses a keep-alive connection
        // (e.g. ONVIF POST after GET /), so always use a fresh connection for fingerprint probes.
        http.DefaultRequestHeaders.ConnectionClose = true;
        var baseUrl = $"{(https ? "https" : "http")}://{ip}:{port}";

        // Web banner
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/");
            using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
            r.HttpResponded = true;
            r.HttpServer = Header(resp, "Server");
            r.HttpRealm = ExtractRealm(Header(resp, "WWW-Authenticate"));
            if (resp.IsSuccessStatusCode)
            {
                var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                r.HttpTitle = ExtractTitle(body);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { }

        // ONVIF: unauthenticated GetSystemDateAndTime is allowed by the ONVIF specification.
        try
        {
            const string soap = """<s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body><tds:GetSystemDateAndTime xmlns:tds="http://www.onvif.org/ver10/device/wsdl"/></s:Body></s:Envelope>""";
            using var content = new StringContent(soap, Encoding.UTF8, "application/soap+xml");
            using var resp = await http.PostAsync(baseUrl + "/onvif/device_service", content, ct).ConfigureAwait(false);
            r.HttpResponded = true;
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (text.Contains("Envelope", StringComparison.OrdinalIgnoreCase)
                && (text.Contains("GetSystemDateAndTime", StringComparison.OrdinalIgnoreCase)
                    || text.Contains("Fault", StringComparison.OrdinalIgnoreCase)))
                r.Onvif = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { }

        // Nothing came back on either request: the TCP accept was fake (TUN/proxy) or the service
        // is dead. Stop here instead of waiting on the remaining probes for every port.
        if (!r.HttpResponded) return;

        // Hikvision ISAPI: 200 (no auth) or 401 (endpoint exists, asks for Digest).
        try
        {
            using var resp = await http.GetAsync(baseUrl + "/ISAPI/System/deviceInfo", ct).ConfigureAwait(false);
            int code = (int)resp.StatusCode;
            if (code == 200) r.Isapi = true;
            else if (code == 401)
            {
                r.Isapi = true;
                if (r.HttpRealm.Length == 0) r.HttpRealm = ExtractRealm(Header(resp, "WWW-Authenticate"));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { }

        // Dahua CGI: 200 (device type) or 401 (endpoint exists).
        try
        {
            using var resp = await http.GetAsync(baseUrl + "/cgi-bin/magicBox.cgi?action=getDeviceType", ct).ConfigureAwait(false);
            int code = (int)resp.StatusCode;
            if (code == 200)
            {
                r.Dahua = true;
                var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var kv = DahuaClient.ParseKeyValues(text);
                if (kv.TryGetValue("type", out var t) && !string.IsNullOrWhiteSpace(t) && string.IsNullOrEmpty(r.Model))
                    r.Model = t.Trim();
            }
            else if (code == 401)
            {
                r.Dahua = true;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { }
    }

    private static string Header(HttpResponseMessage resp, string name)
        => resp.Headers.TryGetValues(name, out var values) ? string.Join(", ", values) : "";

    private static string ExtractHeaderLine(string text, string name)
    {
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase))
                return line[(name.Length + 1)..].Trim();
        }
        return "";
    }

    public static string ExtractRealm(string? wwwAuthenticate)
    {
        if (string.IsNullOrWhiteSpace(wwwAuthenticate)) return "";
        var m = Regex.Match(wwwAuthenticate, "realm\\s*=\\s*\"([^\"]*)\"", RegexOptions.IgnoreCase);
        if (!m.Success) m = Regex.Match(wwwAuthenticate, "realm\\s*=\\s*([^,\\s]+)", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }

    private static readonly Regex TitleRegex = new("<title[^>]*>(.*?)</title>", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline);

    public static string ExtractTitle(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";
        var m = TitleRegex.Match(html);
        if (!m.Success) return "";
        var t = WebUtility.HtmlDecode(m.Groups[1].Value).Replace("\r", " ").Replace("\n", " ").Trim();
        return t.Length > 60 ? t[..60] : t;
    }

    /// <summary>Guess NVR vs camera purely from banners/realms (no credentials needed).</summary>
    public static string InferKindFromBanners(string? realm, string? httpServer, string? title, string? rtspServer)
    {
        var text = $"{realm} {httpServer} {title} {rtspServer}".ToUpperInvariant();
        if (text.Contains("NVR") || text.Contains("DVR") || text.Contains("XVR") || text.Contains("录像机") || text.Contains("刻录"))
            return "nvr";
        if (text.Contains("IPC") || text.Contains("IP CAMERA") || text.Contains("IPCAM") || text.Contains("CAMERA") || text.Contains("摄像机"))
            return "ipc";
        // Hikvision realms often carry the model: DS-76xx/77xx/86xx/96xx = recorder, DS-2xxx = camera.
        var m = Regex.Match(text, @"DS-\d+[A-Z0-9\-]*");
        if (m.Success)
        {
            var mm = m.Value;
            if (mm.StartsWith("DS-7") || mm.StartsWith("DS-8") || mm.StartsWith("DS-9")) return "nvr";
            if (mm.StartsWith("DS-2")) return "ipc";
        }
        return "";
    }
}
