using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace OpenNvrViewer.Core.Onvif;

public sealed class OnvifException : Exception
{
    public OnvifException(string message) : base(message) { }
    public OnvifException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// Minimal ONVIF client (Device + Media services) implemented over SOAP 1.2 with
/// WS-Security UsernameToken digest. Only reads device info, profiles and stream URIs.
/// </summary>
public sealed class OnvifClient : IDisposable
{
    private static readonly XNamespace Soap12 = "http://www.w3.org/2003/05/soap-envelope";
    private static readonly XNamespace Wsse = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
    private static readonly XNamespace Wsu = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";
    private static readonly XNamespace Tds = "http://www.onvif.org/ver10/device/wsdl";
    private static readonly XNamespace Trt = "http://www.onvif.org/ver10/media/wsdl";
    private static readonly XNamespace Tt = "http://www.onvif.org/ver10/schema";

    private readonly HttpClient _http;
    private readonly Uri _deviceService;
    private readonly string _user;
    private readonly string _pass;
    private string? _pinnedFingerprint;
    private readonly Action<string>? _onFirstPin;

    public string? ObservedFingerprint { get; private set; }

    public OnvifClient(string host, int port, bool https, string user, string pass,
        string? pinnedFingerprint, Action<string>? onFirstPin = null, int timeoutSeconds = 10)
    {
        _user = user ?? "";
        _pass = pass ?? "";
        _pinnedFingerprint = string.IsNullOrWhiteSpace(pinnedFingerprint) ? null : pinnedFingerprint!.Trim().Replace(":", "");
        _onFirstPin = onFirstPin;

        var scheme = https ? "https" : "http";
        var hostPart = host.Contains(':') && !host.StartsWith("[") ? $"[{host}]" : host;
        _deviceService = new Uri($"{scheme}://{hostPart}:{port}/onvif/device_service");

        var handler = new HttpClientHandler
        {
            Credentials = new NetworkCredential(_user, _pass),
            PreAuthenticate = false,
            AllowAutoRedirect = false
        };
        if (https)
        {
            handler.ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
            {
                if (cert == null) return false;
                string fp;
                try
                {
                    using var cert2 = new System.Security.Cryptography.X509Certificates.X509Certificate2(cert);
                    fp = Convert.ToHexString(SHA256.HashData(cert2.RawData));
                }
                catch
                {
                    return false;
                }
                ObservedFingerprint = fp;
                if (_pinnedFingerprint != null)
                    return string.Equals(fp, _pinnedFingerprint, StringComparison.OrdinalIgnoreCase);
                // TOFU: first connection pins the certificate.
                _pinnedFingerprint = fp;
                _onFirstPin?.Invoke(fp);
                return true;
            };
        }

        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(timeoutSeconds) };
        // Some embedded ONVIF stacks return 404 when a SOAP call reuses a keep-alive connection;
        // use a fresh connection per call (SOAP config calls are few and cheap).
        _http.DefaultRequestHeaders.ConnectionClose = true;
    }

    public string DeviceServiceUrl => _deviceService.ToString();

    public async Task<OnvifDeviceInfo> GetDeviceInformationAsync(CancellationToken ct = default)
    {
        var body = new XElement(Tds + "GetDeviceInformation",
            new XAttribute(XNamespace.Xmlns + "tds", Tds.NamespaceName));
        var doc = await CallAsync(_deviceService, body, ct).ConfigureAwait(false);
        return OnvifXml.ParseDeviceInformation(doc);
    }

    /// <summary>Resolve the media service XAddr from GetCapabilities; falls back to /onvif/Media.</summary>
    public async Task<Uri> GetMediaServiceUriAsync(CancellationToken ct = default)
    {
        try
        {
            var body = new XElement(Tds + "GetCapabilities",
                new XAttribute(XNamespace.Xmlns + "tds", Tds.NamespaceName),
                new XElement(Tds + "Category", "Media"));
            var doc = await CallAsync(_deviceService, body, ct).ConfigureAwait(false);
            var xaddr = OnvifXml.ParseMediaXAddr(doc);
            if (!string.IsNullOrWhiteSpace(xaddr) && Uri.TryCreate(xaddr, UriKind.Absolute, out var u))
                return u;
        }
        catch (OnvifException)
        {
            // fall through to conventional path
        }
        var baseUri = new Uri(_deviceService.GetLeftPart(UriPartial.Authority));
        return new Uri(baseUri, "/onvif/Media");
    }

    public async Task<List<OnvifProfile>> GetProfilesAsync(Uri mediaUri, CancellationToken ct = default)
    {
        var body = new XElement(Trt + "GetProfiles",
            new XAttribute(XNamespace.Xmlns + "trt", Trt.NamespaceName));
        var doc = await CallAsync(mediaUri, body, ct).ConfigureAwait(false);
        return OnvifXml.ParseProfiles(doc);
    }

    public async Task<string> GetStreamUriAsync(Uri mediaUri, string profileToken, CancellationToken ct = default)
    {
        var body = new XElement(Trt + "GetStreamUri",
            new XAttribute(XNamespace.Xmlns + "trt", Trt.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "tt", Tt.NamespaceName),
            new XElement(Trt + "StreamSetup",
                new XElement(Tt + "Stream", "RTP-Unicast"),
                new XElement(Tt + "Transport",
                    new XElement(Tt + "Protocol", "RTSP"))),
            new XElement(Trt + "ProfileToken", profileToken));
        var doc = await CallAsync(mediaUri, body, ct).ConfigureAwait(false);
        var uri = OnvifXml.ParseStreamUri(doc);
        if (string.IsNullOrWhiteSpace(uri))
            throw new OnvifException($"设备未返回码流地址（Profile: {profileToken}）");
        return uri;
    }

    private async Task<XDocument> CallAsync(Uri url, XElement body, CancellationToken ct)
    {
        var envelope = BuildEnvelope(body);
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Content = new StringContent(envelope, Encoding.UTF8, "application/soap+xml");

        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new OnvifException("连接设备超时");
        }
        catch (HttpRequestException ex)
        {
            throw new OnvifException($"无法连接设备: {ex.Message}", ex);
        }

        using (resp)
        {
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            XDocument? doc = null;
            try { doc = XDocument.Parse(text); } catch { }
            if (doc != null)
            {
                var fault = OnvifXml.ParseFault(doc);
                if (fault != null) throw new OnvifException(fault);
            }
            if (!resp.IsSuccessStatusCode)
            {
                var snippet = text.Length > 200 ? text[..200] : text;
                throw new OnvifException($"ONVIF 请求失败 ({(int)resp.StatusCode} {resp.ReasonPhrase}): {snippet}");
            }
            if (doc == null) throw new OnvifException("设备返回了非 XML 响应");
            return doc;
        }
    }

    private string BuildEnvelope(XElement body)
    {
        XElement? header = null;
        if (!string.IsNullOrEmpty(_user))
        {
            var nonce = RandomNumberGenerator.GetBytes(16);
            var created = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
            var digestInput = new byte[nonce.Length + Encoding.UTF8.GetByteCount(created) + Encoding.UTF8.GetByteCount(_pass)];
            Buffer.BlockCopy(nonce, 0, digestInput, 0, nonce.Length);
            Buffer.BlockCopy(Encoding.UTF8.GetBytes(created), 0, digestInput, nonce.Length, Encoding.UTF8.GetByteCount(created));
            Buffer.BlockCopy(Encoding.UTF8.GetBytes(_pass), 0, digestInput, nonce.Length + Encoding.UTF8.GetByteCount(created), Encoding.UTF8.GetByteCount(_pass));
            var digest = Convert.ToBase64String(SHA1.HashData(digestInput));

            header = new XElement(Soap12 + "Header",
                new XElement(Wsse + "Security",
                    new XAttribute(XNamespace.Xmlns + "wsse", Wsse.NamespaceName),
                    new XAttribute(XNamespace.Xmlns + "wsu", Wsu.NamespaceName),
                    new XElement(Wsse + "UsernameToken",
                        new XElement(Wsse + "Username", _user),
                        new XElement(Wsse + "Password",
                            new XAttribute("Type", "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-username-token-profile-1.0#PasswordDigest"),
                            digest),
                        new XElement(Wsse + "Nonce",
                            new XAttribute("EncodingType", "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-soap-message-security-1.0#Base64Binary"),
                            Convert.ToBase64String(nonce)),
                        new XElement(Wsu + "Created", created))));
        }

        var env = new XElement(Soap12 + "Envelope",
            new XAttribute(XNamespace.Xmlns + "s", Soap12.NamespaceName));
        if (header != null) env.Add(header);
        env.Add(new XElement(Soap12 + "Body", body));
        return env.ToString(SaveOptions.DisableFormatting);
    }

    public void Dispose() => _http.Dispose();
}
