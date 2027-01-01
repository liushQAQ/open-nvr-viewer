using OpenNvrViewer.Core.Dahua;
using OpenNvrViewer.Core.Isapi;
using OpenNvrViewer.Core.Onvif;
using OpenNvrViewer.Core.Uniview;

namespace OpenNvrViewer.Core;

public sealed class DeviceProbeResult
{
    public string Manufacturer { get; set; } = "";
    public string Model { get; set; } = "";
    public string FirmwareVersion { get; set; } = "";
    public string SerialNumber { get; set; } = "";

    /// <summary>Which protocol actually worked: onvif | isapi | dahua | manual.</summary>
    public string ModeUsed { get; set; } = "onvif";

    /// <summary>Detected device kind: nvr (recorder) | ipc (camera) | "" (unknown).</summary>
    public string Kind { get; set; } = "";

    public List<CameraConfig> Cameras { get; set; } = new();

    /// <summary>Set when a certificate fingerprint was pinned/observed over HTTPS.</summary>
    public string? ObservedFingerprint { get; set; }

    /// <summary>Non-fatal note (e.g. automatic ISAPI fallback).</summary>
    public string Note { get; set; } = "";
}

/// <summary>Connects to a device using the configured mode and returns its cameras.</summary>
public static class DeviceConnector
{
    public static Task<DeviceProbeResult> ProbeAsync(DeviceConfig device, string password, CancellationToken ct = default, int timeoutSeconds = 10)
    {
        if (device.Mode == "manual") return ProbeManualAsync(device, ct);
        if (device.Mode == "isapi") return ProbeIsapiAsync(device, password, "isapi", ct, timeoutSeconds);
        if (device.Mode == "dahua") return ProbeDahuaAsync(device, password, "dahua", "", ct, timeoutSeconds);
        return ProbeOnvifWithFallbackAsync(device, password, ct, timeoutSeconds);
    }

    private static Task<DeviceProbeResult> ProbeManualAsync(DeviceConfig device, CancellationToken ct)
    {
        if (!RtspUrl.LooksLikeRtsp(device.ManualMainUri))
            throw new InvalidOperationException("请填写以 rtsp:// 开头的 RTSP 地址");
        var name = string.IsNullOrWhiteSpace(device.Name) ? "手动摄像头" : device.Name.Trim();
        var cam = new CameraConfig
        {
            Name = name,
            OriginalName = name,
            ProfileToken = "manual",
            MainUri = RtspUrl.StripCredentials(device.ManualMainUri),
            SubUri = RtspUrl.StripCredentials(device.ManualSubUri),
            StreamSource = "manual"
        };
        return Task.FromResult(new DeviceProbeResult
        {
            Manufacturer = "Manual",
            Model = "RTSP",
            ModeUsed = "manual",
            Kind = "ipc",
            Cameras = new List<CameraConfig> { cam }
        });
    }

    private static async Task<DeviceProbeResult> ProbeOnvifWithFallbackAsync(DeviceConfig device, string password, CancellationToken ct, int timeoutSeconds)
    {
        string onvifError;
        try
        {
            return await ProbeOnvifAsync(device, password, ct, timeoutSeconds).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            onvifError = ex.Message;
        }

        // Automatic ISAPI fallback for Hikvision equipment with ONVIF disabled.
        string isapiError;
        try
        {
            var r = await ProbeIsapiAsync(device, password, "isapi", ct, timeoutSeconds).ConfigureAwait(false);
            r.Note = "ONVIF 不可用，已自动切换为海康 ISAPI";
            return r;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            isapiError = ex.Message;
        }

        // Automatic Dahua CGI fallback for Dahua / non-Hikvision recorders with ONVIF disabled.
        try
        {
            var r = await ProbeDahuaAsync(device, password, "dahua", "ONVIF 不可用，已自动切换为大华 CGI", ct, timeoutSeconds).ConfigureAwait(false);
            return r;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException($"ONVIF 失败：{onvifError}；ISAPI 回退失败：{isapiError}；大华 CGI 回退失败：{ex.Message}");
        }
    }

    private static async Task<DeviceProbeResult> ProbeOnvifAsync(DeviceConfig device, string password, CancellationToken ct, int timeoutSeconds)
    {
        string? observed = null;
        using var client = new OnvifClient(device.Host, device.HttpPort, device.UseHttps,
            device.Username, password, device.CertFingerprint, fp => observed = fp, timeoutSeconds);

        var info = await client.GetDeviceInformationAsync(ct).ConfigureAwait(false);
        var mediaUri = await client.GetMediaServiceUriAsync(ct).ConfigureAwait(false);
        var profiles = await client.GetProfilesAsync(mediaUri, ct).ConfigureAwait(false);
        if (profiles.Count == 0) throw new OnvifException("设备未返回任何 ONVIF Profile");

        // Resolve stream URIs for every profile.
        var uris = new Dictionary<string, string>();
        foreach (var p in profiles)
        {
            try
            {
                uris[p.Token] = await client.GetStreamUriAsync(mediaUri, p.Token, ct).ConfigureAwait(false);
            }
            catch (OnvifException)
            {
                // Some profiles (e.g. metadata-only) have no stream; skip them.
            }
        }

        // Group profiles that share the same video source (one physical camera may expose main + sub;
        // an NVR exposes one video source per channel).
        var groups = profiles
            .Where(p => uris.ContainsKey(p.Token))
            .GroupBy(p => string.IsNullOrEmpty(p.SourceToken) ? p.Token : p.SourceToken)
            .ToList();

        var cameras = new List<CameraConfig>();
        foreach (var g in groups)
        {
            var list = g.ToList();
            var main = list.OrderByDescending(p => (long)p.Width * p.Height).ThenByDescending(p => p.Token).First();
            var sub = list.OrderBy(p => (long)p.Width * p.Height).ThenBy(p => p.Token).First();
            if (sub.Token == main.Token) sub = null;

            var name = !string.IsNullOrWhiteSpace(g.Key) && !g.Key.StartsWith("Profile", StringComparison.OrdinalIgnoreCase)
                ? (list.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p.SourceName))?.SourceName ?? "")
                : "";
            if (string.IsNullOrWhiteSpace(name)) name = main.Name;
            if (string.IsNullOrWhiteSpace(name)) name = main.SourceName;
            if (string.IsNullOrWhiteSpace(name)) name = main.Token;

            cameras.Add(new CameraConfig
            {
                Name = name.Trim(),
                OriginalName = name.Trim(),
                ProfileToken = main.Token,
                MainUri = RtspUrl.StripCredentials(uris[main.Token]),
                SubUri = sub != null && uris.TryGetValue(sub.Token, out var subUri) ? RtspUrl.StripCredentials(subUri) : "",
                StreamSource = "onvif"
            });
        }

        if (cameras.Count == 0) throw new OnvifException("设备未返回可用的码流地址");

        // Uniview recorders only expose channel codes ("00500") over ONVIF; pull the real channel
        // names set on the NVR from its LAPI channel table whenever the device answers it.
        await TryApplyUniviewChannelNamesAsync(device, password, cameras, ct, timeoutSeconds).ConfigureAwait(false);
        MakeNamesUnique(cameras);

        return new DeviceProbeResult
        {
            Manufacturer = info.Manufacturer,
            Model = info.Model,
            FirmwareVersion = info.FirmwareVersion,
            SerialNumber = info.SerialNumber,
            ModeUsed = "onvif",
            Kind = InferKind(info.Manufacturer, info.Model, "", cameras.Count),
            Cameras = cameras,
            ObservedFingerprint = observed ?? client.ObservedFingerprint
        };
    }

    private static async Task<DeviceProbeResult> ProbeIsapiAsync(DeviceConfig device, string password, string modeUsed, CancellationToken ct, int timeoutSeconds)
    {
        using var isapi = new IsapiClient(device.Host, device.HttpPort, device.RtspPort, device.UseHttps,
            device.Username, password, timeoutSeconds);
        var info = await isapi.GetDeviceInfoAsync(ct).ConfigureAwait(false);
        var channels = await isapi.GetChannelsAsync(ct).ConfigureAwait(false);
        if (channels.Count == 0) throw new IsapiException("未找到任何通道");

        var cameras = channels.Select(ch => new CameraConfig
        {
            Name = ch.Name,
            OriginalName = ch.Name,
            ProfileToken = ch.ChannelNumber.ToString(),
            MainUri = ch.MainUri,
            SubUri = ch.SubUri,
            StreamSource = "isapi"
        }).ToList();
        MakeNamesUnique(cameras);

        return new DeviceProbeResult
        {
            Manufacturer = "Hikvision",
            Model = info.Model,
            SerialNumber = info.SerialNumber,
            ModeUsed = modeUsed,
            Kind = InferKind("Hikvision", info.Model, "", cameras.Count),
            Cameras = cameras,
            Note = modeUsed == "isapi" ? "海康 ISAPI 模式" : ""
        };
    }

    private static async Task<DeviceProbeResult> ProbeDahuaAsync(DeviceConfig device, string password, string modeUsed, string note, CancellationToken ct, int timeoutSeconds)
    {
        using var dahua = new DahuaClient(device.Host, device.HttpPort, device.RtspPort, device.UseHttps,
            device.Username, password, timeoutSeconds);
        var info = await dahua.GetDeviceInfoAsync(ct).ConfigureAwait(false);
        var channels = await dahua.GetChannelsAsync(ct).ConfigureAwait(false);
        if (channels.Count == 0) throw new DahuaException("未找到任何通道");

        var cameras = channels.Select(ch => new CameraConfig
        {
            Name = ch.Name,
            OriginalName = ch.Name,
            ProfileToken = ch.ChannelNumber.ToString(),
            MainUri = ch.MainUri,
            SubUri = ch.SubUri,
            StreamSource = "dahua"
        }).ToList();
        MakeNamesUnique(cameras);

        var model = string.IsNullOrWhiteSpace(info.DeviceType) ? "NVR/DVR" : info.DeviceType;
        var displayName = string.IsNullOrWhiteSpace(info.DeviceName) ? "" : info.DeviceName;
        return new DeviceProbeResult
        {
            Manufacturer = "Dahua",
            Model = displayName.Length > 0 ? $"{model} ({displayName})" : model,
            FirmwareVersion = info.SoftwareVersion,
            SerialNumber = info.SerialNumber,
            ModeUsed = modeUsed,
            Kind = InferKind("Dahua", model, info.DeviceType, cameras.Count),
            Cameras = cameras,
            Note = string.IsNullOrWhiteSpace(note) ? "大华 CGI 模式" : note
        };
    }

    /// <summary>
    /// Decide whether a device is a recorder (NVR/DVR) or a single camera from what the
    /// protocols reported: number of streams, model keywords and manufacturer.
    /// </summary>
    public static string InferKind(string? manufacturer, string? model, string? deviceType, int cameraCount)
    {
        if (cameraCount > 1) return "nvr";

        var m = (model ?? "").Trim().ToUpperInvariant();
        var all = $"{manufacturer} {model} {deviceType}".ToUpperInvariant();

        if (all.Contains("NVR") || all.Contains("DVR") || all.Contains("XVR") || all.Contains("HCVR")
            || all.Contains("RECORDER") || all.Contains("录像机") || all.Contains("刻录"))
            return "nvr";

        if (all.Contains("IPC") || all.Contains("IP CAMERA") || all.Contains("CAMERA") || all.Contains("摄像"))
            return "ipc";

        // Hikvision model naming: DS-2xxx = camera, DS-7/8/9xxx (and iDS-7/8/9) = recorder.
        var bare = m.StartsWith("IDS-", StringComparison.Ordinal) ? m[3..].TrimStart('-') : m;
        if (bare.StartsWith("DS-", StringComparison.Ordinal)) bare = bare[3..];
        if (bare.Length > 0 && (bare[0] == '7' || bare[0] == '8' || bare[0] == '9'))
            return "nvr";
        if (bare.StartsWith("2", StringComparison.Ordinal)) return "ipc";

        if (cameraCount == 1 && !string.IsNullOrWhiteSpace(manufacturer)
            && !string.Equals(manufacturer, "Manual", StringComparison.OrdinalIgnoreCase))
            return "ipc";

        return "";
    }

    /// <summary>
    /// Replace ONVIF channel codes with the real channel names configured on a Uniview NVR.
    /// Silent no-op for every other brand (LAPI call just fails / returns no channel table).
    /// </summary>
    private static async Task TryApplyUniviewChannelNamesAsync(DeviceConfig device, string password,
        List<CameraConfig> cameras, CancellationToken ct, int timeoutSeconds)
    {
        Dictionary<int, string> names;
        try
        {
            using var unv = new UniviewClient(device.Host, device.HttpPort, device.UseHttps,
                device.Username, password, Math.Min(timeoutSeconds, 6));
            names = await unv.GetChannelNamesAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return;
        }
        if (names.Count == 0) return;

        // The recorder's virtual zero-channel stream (c0) shows up as an extra ONVIF profile with no
        // name; it is not a camera, so drop it instead of listing a raw "token:…" entry.
        cameras.RemoveAll(c => UniviewClient.IsZeroChannelProfileToken(c.ProfileToken));

        foreach (var c in cameras)
        {
            var ch = UniviewClient.ChannelFromProfileToken(c.ProfileToken);
            if (ch <= 0) ch = UniviewClient.ChannelFromSourceName(c.OriginalName);
            if (ch <= 0) ch = UniviewClient.ChannelFromSourceName(c.Name);
            if (ch > 0 && names.TryGetValue(ch, out var real) && !string.IsNullOrWhiteSpace(real))
            {
                c.Name = real;
                c.OriginalName = real;
            }
        }
    }

    private static void MakeNamesUnique(List<CameraConfig> cameras)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in cameras)
        {
            if (string.IsNullOrWhiteSpace(c.Name)) c.Name = "Camera";
            if (!counts.TryGetValue(c.Name, out var n))
            {
                counts[c.Name] = 1;
            }
            else
            {
                n++;
                counts[c.Name] = n;
                c.Name = $"{c.Name} ({n})";
            }
            c.OriginalName = string.IsNullOrWhiteSpace(c.OriginalName) ? c.Name : c.OriginalName;
        }
    }
}
