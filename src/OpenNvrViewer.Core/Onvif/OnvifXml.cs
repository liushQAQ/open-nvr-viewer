using System.Xml.Linq;

namespace OpenNvrViewer.Core.Onvif;

public sealed record OnvifDeviceInfo(string Manufacturer, string Model, string FirmwareVersion, string SerialNumber, string HardwareId);

public sealed record OnvifProfile(
    string Token,
    string Name,
    string Encoding,
    int Width,
    int Height,
    string SourceToken,
    string SourceName);

/// <summary>Namespace-tolerant parsing helpers for ONVIF SOAP responses (pure, unit-testable).</summary>
public static class OnvifXml
{
    public static string? Local(XElement? parent, string localName)
        => parent?.Descendants().FirstOrDefault(e => e.Name.LocalName == localName)?.Value;

    public static XElement? FirstLocal(XElement? parent, string localName)
        => parent?.Descendants().FirstOrDefault(e => e.Name.LocalName == localName);

    public static OnvifDeviceInfo ParseDeviceInformation(XDocument doc)
    {
        var r = FirstLocal(doc.Root, "GetDeviceInformationResponse");
        if (r == null) return new OnvifDeviceInfo("", "", "", "", "");
        string V(string n) => Local(r, n) ?? "";
        return new OnvifDeviceInfo(V("Manufacturer"), V("Model"), V("FirmwareVersion"), V("SerialNumber"), V("HardwareId"));
    }

    public static List<OnvifProfile> ParseProfiles(XDocument doc)
    {
        var result = new List<OnvifProfile>();
        foreach (var p in doc.Descendants().Where(e => e.Name.LocalName == "Profiles"))
        {
            var token = p.Attribute("token")?.Value ?? "";
            if (string.IsNullOrEmpty(token)) continue;

            var name = p.Elements().FirstOrDefault(e => e.Name.LocalName == "Name")?.Value?.Trim() ?? "";
            var encNode = FirstLocal(p, "VideoEncoderConfiguration");
            var encoding = Local(encNode, "Encoding") ?? "";
            int w = 0, h = 0;
            var resNode = FirstLocal(encNode, "Resolution");
            if (resNode != null)
            {
                int.TryParse(Local(resNode, "Width"), out w);
                int.TryParse(Local(resNode, "Height"), out h);
            }
            var srcNode = FirstLocal(p, "VideoSourceConfiguration");
            var srcToken = Local(srcNode, "SourceToken") ?? "";
            var srcName = srcNode?.Elements().FirstOrDefault(e => e.Name.LocalName == "Name")?.Value?.Trim() ?? "";
            result.Add(new OnvifProfile(token, name, encoding, w, h, srcToken, srcName));
        }
        return result;
    }

    public static string? ParseStreamUri(XDocument doc)
    {
        var m = FirstLocal(doc.Root, "MediaUri");
        if (m == null) return null;
        var uri = Local(m, "Uri");
        return string.IsNullOrWhiteSpace(uri) ? null : uri.Trim();
    }

    public static string? ParseMediaXAddr(XDocument doc)
    {
        var media = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Media");
        var xaddr = media?.Elements().FirstOrDefault(e => e.Name.LocalName == "XAddr")?.Value;
        return string.IsNullOrWhiteSpace(xaddr) ? null : xaddr.Trim();
    }

    public static string? ParseSnapshotUri(XDocument doc)
    {
        var m = FirstLocal(doc.Root, "MediaUri");
        var uri = Local(m, "Uri");
        return string.IsNullOrWhiteSpace(uri) ? null : uri.Trim();
    }

    /// <summary>Extract a human-readable SOAP fault message, or null if the document is not a fault.</summary>
    public static string? ParseFault(XDocument doc)
    {
        var fault = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Fault");
        if (fault == null) return null;
        var reason = fault.Descendants().FirstOrDefault(e => e.Name.LocalName == "Text")?.Value
                     ?? fault.Descendants().FirstOrDefault(e => e.Name.LocalName == "faultstring")?.Value
                     ?? fault.Value;
        return string.IsNullOrWhiteSpace(reason) ? "ONVIF fault" : reason.Trim();
    }

    public static string? ParseFaultFromText(string text)
    {
        try
        {
            return ParseFault(XDocument.Parse(text));
        }
        catch
        {
            return null;
        }
    }
}
