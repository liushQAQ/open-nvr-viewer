using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;

namespace OpenNvrViewer.Core.Onvif;

public sealed class DiscoveredDevice
{
    public string Endpoint { get; set; } = "";
    public string Address { get; set; } = "";
    public List<string> XAddrs { get; set; } = new();
    public string Name { get; set; } = "";
    public string Scopes { get; set; } = "";

    /// <summary>First usable http(s) XAddr (host[:port]).</summary>
    public string PrimaryXAddr => XAddrs.FirstOrDefault() ?? "";

    public string Host
    {
        get
        {
            var x = PrimaryXAddr;
            if (Uri.TryCreate(x, UriKind.Absolute, out var u)) return u.Host;
            if (Uri.TryCreate(Address, UriKind.Absolute, out var u2)) return u2.Host;
            return "";
        }
    }

    public int HttpPort
    {
        get
        {
            if (Uri.TryCreate(PrimaryXAddr, UriKind.Absolute, out var u)) return u.Port;
            return 80;
        }
    }

    public bool UsesHttps => PrimaryXAddr.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
}

/// <summary>ONVIF WS-Discovery client (UDP multicast 239.255.255.250:3702, Probe).</summary>
public static class WsDiscovery
{
    private static readonly IPAddress MulticastAddress = IPAddress.Parse("239.255.255.250");
    private const int MulticastPort = 3702;

    public static async Task<List<DiscoveredDevice>> DiscoverAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        var results = new Dictionary<string, DiscoveredDevice>(StringComparer.OrdinalIgnoreCase);
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        udp.EnableBroadcast = true;

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                if (!ni.SupportsMulticast) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    try { udp.JoinMulticastGroup(MulticastAddress, ua.Address); }
                    catch { /* interface may not support multicast; ignore */ }
                }
            }
        }
        catch
        {
            // fall back to default interface
        }

        var probe = Encoding.UTF8.GetBytes(BuildProbe());
        var target = new IPEndPoint(MulticastAddress, MulticastPort);
        try { await udp.SendAsync(probe, probe.Length, target).ConfigureAwait(false); } catch { /* no network */ }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        // send a second probe halfway to improve discovery reliability on lossy Wi-Fi
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(800, timeout.TotalMilliseconds / 2)), cts.Token);
                await udp.SendAsync(probe, probe.Length, target).ConfigureAwait(false);
            }
            catch { }
        }, cts.Token);

        while (!cts.IsCancellationRequested)
        {
            UdpReceiveResult res;
            try
            {
                res = await udp.ReceiveAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException)
            {
                continue;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            try
            {
                var text = Encoding.UTF8.GetString(res.Buffer);
                foreach (var d in ParseProbeMatches(text, res.RemoteEndPoint.Address.ToString()))
                {
                    var key = !string.IsNullOrEmpty(d.Address) ? d.Address : d.PrimaryXAddr;
                    if (string.IsNullOrEmpty(key)) key = d.Endpoint;
                    if (!string.IsNullOrEmpty(key) && !results.ContainsKey(key)) results[key] = d;
                }
            }
            catch
            {
                // ignore malformed packets
            }
        }

        return results.Values.ToList();
    }

    public static string BuildProbe()
    {
        var msgId = "uuid:" + Guid.NewGuid().ToString();
        XNamespace s = "http://www.w3.org/2003/05/soap-envelope";
        XNamespace a = "http://schemas.xmlsoap.org/ws/2004/08/addressing";
        XNamespace d = "http://schemas.xmlsoap.org/ws/2005/04/discovery";
        XNamespace dn = "http://www.onvif.org/ver10/network/wsdl";

        var doc = new XDocument(
            new XElement(s + "Envelope",
                new XAttribute(XNamespace.Xmlns + "s", s.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "a", a.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "d", d.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "dn", dn.NamespaceName),
                new XElement(s + "Header",
                    new XElement(a + "MessageID", msgId),
                    new XElement(a + "To", new XAttribute(s + "mustUnderstand", "true"), "urn:schemas-xmlsoap-org:ws:2005:04:discovery"),
                    new XElement(a + "Action", new XAttribute(s + "mustUnderstand", "true"), "http://schemas.xmlsoap.org/ws/2005/04/discovery/Probe")),
                new XElement(s + "Body",
                    new XElement(d + "Probe",
                        new XElement(d + "Types", "dn:NetworkVideoTransmitter")))));
        return doc.ToString(SaveOptions.DisableFormatting);
    }

    public static List<DiscoveredDevice> ParseProbeMatches(string xml, string? senderIp = null)
    {
        var list = new List<DiscoveredDevice>();
        XDocument doc;
        try { doc = XDocument.Parse(xml); } catch { return list; }

        foreach (var pm in doc.Descendants().Where(e => e.Name.LocalName == "ProbeMatch"))
        {
            var d = new DiscoveredDevice();
            var epRef = pm.Elements().FirstOrDefault(e => e.Name.LocalName == "EndpointReference");
            d.Address = epRef?.Elements().FirstOrDefault(e => e.Name.LocalName == "Address")?.Value?.Trim() ?? "";
            var xaddrs = pm.Elements().FirstOrDefault(e => e.Name.LocalName == "XAddrs")?.Value?.Trim() ?? "";
            d.XAddrs = xaddrs.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            d.Scopes = pm.Elements().FirstOrDefault(e => e.Name.LocalName == "Scopes")?.Value?.Trim() ?? "";
            d.Name = ExtractName(d.Scopes);
            if (string.IsNullOrEmpty(d.Name))
            {
                var first = d.XAddrs.FirstOrDefault();
                if (first != null && Uri.TryCreate(first, UriKind.Absolute, out var u)) d.Name = u.Host;
            }
            if (string.IsNullOrEmpty(d.PrimaryXAddr) && !string.IsNullOrEmpty(senderIp)) d.XAddrs.Add($"http://{senderIp}/onvif/device_service");
            list.Add(d);
        }
        return list;
    }

    /// <summary>Extract the ONVIF scope name (onvif://www.onvif.org/name/xxx) if present.</summary>
    public static string ExtractName(string? scopes)
    {
        if (string.IsNullOrWhiteSpace(scopes)) return "";
        foreach (var token in scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var marker = "/name/";
            var idx = token.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                var raw = token[(idx + marker.Length)..];
                try { return Uri.UnescapeDataString(raw).Replace('_', ' ').Trim(); }
                catch { return raw.Replace('_', ' ').Trim(); }
            }
        }
        foreach (var token in scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var marker = "/hardware/";
            var idx = token.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                var raw = token[(idx + marker.Length)..];
                try { return Uri.UnescapeDataString(raw).Replace('_', ' ').Trim(); }
                catch { return raw; }
            }
        }
        return "";
    }
}
