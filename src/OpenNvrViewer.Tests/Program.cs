using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using OpenNvrViewer.Core;
using OpenNvrViewer.Core.Dahua;
using OpenNvrViewer.Core.Isapi;
using OpenNvrViewer.Core.Onvif;
using OpenNvrViewer.Core.Playback;
using OpenNvrViewer.Core.Recording;
using OpenNvrViewer.Core.Uniview;
using OpenNvrViewer.Core.Util;

namespace OpenNvrViewer.Tests;

internal static class Program
{
    private static int _pass, _fail;
    private static readonly List<string> Failures = new();

    private static async Task<int> Main(string[] args)
    {
        bool integration = args.Contains("--integration");
        string? mediamtx = null;
        for (int i = 0; i < args.Length; i++)
            if (args[i] == "--mediamtx" && i + 1 < args.Length) mediamtx = args[i + 1];

        Run("RtspUrl", TestRtspUrl);
        Run("CredentialProtector", TestCredential);
        Run("OnvifXml", TestOnvifXml);
        Run("WsDiscoveryXml", TestDiscoveryXml);
        Run("SettingsMerge", TestSettingsMerge);
        Run("CatalogAndRetention", TestCatalogRetention);
        Run("DiscoveryRange", TestDiscoveryRange);
        Run("InferKind", TestInferKind);
        Run("DahuaParsing", TestDahuaParsing);
        Run("PollingPlanner", TestPollingPlanner);
        Run("PollingQuality", TestPollingQuality);
        Run("GroupsAndPlans", TestGroupsAndPlans);
        Run("LiveLayoutsAndFavorites", TestLiveLayoutsAndFavorites);
        Run("LiveStreamPolicy", TestLiveStreamPolicy);
        Run("CameraReorder", TestCameraReorder);
        Run("UniviewNames", TestUniviewNames);
        Run("PlaybackUrls", TestPlaybackUrls);
        Run("UpdateManifest", TestUpdateManifest);
        await RunAsync("UpdateDownloadExtract", TestUpdateDownloadExtractAsync);
        await RunAsync("MockOnvifAndIsapi", TestMockProtocols);
        await RunAsync("FakeOpen", TestFakeOpenAsync);
        await RunAsync("MockDahua", TestMockDahua);
        if (integration) await RunAsync("Integration", () => TestIntegrationAsync(mediamtx));

        Console.WriteLine($"==== RESULT: PASS={_pass} FAIL={_fail} ====");
        foreach (var f in Failures) Console.WriteLine("  FAILED: " + f);
        return _fail == 0 ? 0 : 1;
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            _pass++;
            Console.WriteLine($"PASS  {name}");
        }
        catch (Exception ex)
        {
            _fail++;
            Failures.Add($"{name}: {ex.Message}");
            Console.WriteLine($"FAIL  {name}: {ex.Message}");
        }
    }

    private static async Task RunAsync(string name, Func<Task> test)
    {
        try
        {
            await test();
            _pass++;
            Console.WriteLine($"PASS  {name}");
        }
        catch (Exception ex)
        {
            _fail++;
            Failures.Add($"{name}: {ex.Message}");
            Console.WriteLine($"FAIL  {name}: {ex.Message}");
        }
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new Exception(msg);
    }

    private static void Eq<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{what}: expected [{expected}] got [{actual}]");
    }

    // ------------------------------------------------------------------
    private static void TestUpdateManifest()
    {
        var sha = new string('a', 64);
        var json = "{\"version\":\"1.5.0\",\"notes\":\"fix\",\"url\":\"https://example.com/app.zip\",\"sha256\":\"" + sha + "\",\"page\":\"https://example.com/releases\"}";
        var info = UpdateChecker.ParseManifest(json);
        Assert(info != null, "valid manifest rejected");
        Eq("1.5.0", info!.Version, "manifest version");
        Eq(sha, info.Sha256, "manifest sha");
        Eq("fix", info.Notes, "manifest notes");

        Assert(UpdateChecker.ParseManifest("{\"version\":\"1.5.0\"}") == null, "missing fields accepted");
        Assert(UpdateChecker.ParseManifest(json.Replace(sha, "bad")) == null, "bad sha accepted");
        Assert(UpdateChecker.ParseManifest(json.Replace("https://example.com/app.zip", "http://evil.example/app.zip")) == null, "non-https package accepted");

        var withMirrors = json.TrimEnd('}') + ",\"mirrors\":[\"https://cdn.example.com/app.zip\",\"http://evil.example.com/app.zip\",\"https://example.com/app.zip\",\"https://cdn.example.com/app.zip\"]}";
        var mirrored = UpdateChecker.ParseManifest(withMirrors);
        Assert(mirrored != null, "manifest with mirrors rejected");
        Eq(1, mirrored!.Mirrors.Count, "only allowed unique mirrors kept");
        Eq(2, mirrored.CandidateUrls.Count, "primary + one mirror");

        Assert(UpdateChecker.IsNewer("1.4.7", "1.4.6"), "1.4.7 should be newer than 1.4.6");
        Assert(UpdateChecker.IsNewer("v1.4.10", "1.4.9"), "numeric compare 10 > 9");
        Assert(!UpdateChecker.IsNewer("1.4.6", "1.4.6.0"), "same version with trailing zero");
        Eq(0, UpdateChecker.CompareVersions("v1.4.7", "1.4.7"), "compare v-prefix");
        Assert(UpdateChecker.IsAllowedUrl("https://github.com/a/b"), "https URL should be allowed");
        Assert(UpdateChecker.IsAllowedUrl("http://127.0.0.1:8080/version.json"), "loopback HTTP should be allowed");
        Assert(!UpdateChecker.IsAllowedUrl("http://example.com/version.json"), "remote HTTP should be rejected");
    }

    private static async Task TestUpdateDownloadExtractAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "OpenNvrViewer-test-" + Guid.NewGuid().ToString("N"), "updates");
        Directory.CreateDirectory(root);
        try
        {
            var payload = Encoding.UTF8.GetBytes("fake-update-package-content");
            var sha = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
            using (var http = new HttpClient(new BytesHandler(payload)))
            {
                var zip = Path.Combine(root, "pkg.zip");
                await UpdateChecker.DownloadVerifiedAsync(http, "http://127.0.0.1/pkg.zip", zip, sha);
                Assert(File.Exists(zip), "download missing");
                Eq(sha, UpdateChecker.Sha256File(zip), "downloaded hash");

                bool bad = false;
                try { await UpdateChecker.DownloadVerifiedAsync(http, "http://127.0.0.1/pkg2.zip", Path.Combine(root, "bad.zip"), new string('0', 64)); }
                catch (UpdateCheckException) { bad = true; }
                Assert(bad, "bad hash should fail");
                Assert(!File.Exists(Path.Combine(root, "bad.zip")), "bad package must not be left in place");
                Assert(!File.Exists(Path.Combine(root, "bad.zip.part")), "bad partial package must be cleaned up");
            }
            using (var http = new HttpClient(new BytesHandler(payload, "bad-mirror")))
            {
                var mirrorZip = Path.Combine(root, "mirror.zip");
                await UpdateChecker.DownloadVerifiedAsync(http,
                    new[] { "http://127.0.0.1/bad-mirror.zip", "http://127.0.0.1/pkg.zip" }, mirrorZip, sha);
                Assert(File.Exists(mirrorZip), "mirror fallback download missing");
                Eq(sha, UpdateChecker.Sha256File(mirrorZip), "mirror fallback hash");
            }

            // Build a real zip with the exe marker and a nested file, then extract through UpdateChecker.
            var zipPath = Path.Combine(root, "release.zip");
            using (var fs = File.Create(zipPath))
            using (var z = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                void Add(string name, string text)
                {
                    var e = z.CreateEntry(name);
                    using var w = new StreamWriter(e.Open());
                    w.Write(text);
                }
                Add("OpenNvrViewer.exe", "exe");
                Add("libvlc/readme.txt", "nested");
            }
            var zipSha = UpdateChecker.Sha256File(zipPath);
            var stage = Path.Combine(root, "stage");
            UpdateChecker.ExtractPackage(zipPath, zipSha, stage);
            Assert(File.Exists(Path.Combine(stage, "OpenNvrViewer.exe")), "exe not extracted");
            Assert(File.Exists(Path.Combine(stage, "libvlc", "readme.txt")), "nested file not extracted");

            var evilZip = Path.Combine(root, "evil.zip");
            using (var fs = File.Create(evilZip))
            using (var z = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                var e = z.CreateEntry("../evil.txt");
                using var w = new StreamWriter(e.Open());
                w.Write("bad");
            }
            bool blocked = false;
            try { UpdateChecker.ExtractPackage(evilZip, UpdateChecker.Sha256File(evilZip), Path.Combine(root, "stage2")); }
            catch (UpdateCheckException) { blocked = true; }
            Assert(blocked, "zip-slip entry should be rejected");
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(root)!, true); } catch { }
        }
    }

    private sealed class BytesHandler : HttpMessageHandler
    {
        private readonly byte[] _bytes;
        private readonly string? _failContains;
        public BytesHandler(byte[] bytes, string? failContains = null) { _bytes = bytes; _failContains = failContains; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (_failContains != null && request.RequestUri != null &&
                request.RequestUri.ToString().Contains(_failContains, StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_bytes) };
            resp.Content.Headers.ContentLength = _bytes.Length;
            return Task.FromResult(resp);
        }
    }

    private static void TestRtspUrl()
    {
        var u = RtspUrl.WithCredentials("rtsp://192.0.2.64:554/Streaming/Channels/101?transportmode=unicast", "admin", "p@ss:w/rd");
        Assert(u.Contains("admin:"), "username missing: " + u);
        Assert(u.EndsWith("/Streaming/Channels/101?transportmode=unicast"), "path changed: " + u);
        Assert(!u.Contains("p@ss"), "password not escaped: " + u);

        var stripped = RtspUrl.StripCredentials(u);
        Assert(!stripped.Contains("admin"), "credentials not stripped: " + stripped);
        Assert(stripped.Contains("192.0.2.64:554/Streaming/Channels/101"), "host/path lost: " + stripped);

        var clean = RtspUrl.SplitCredentials("rtsp://user1:pw2@192.0.2.5:554/Streaming/Channels/101", out var user, out var pass);
        Eq("user1", user, "split user");
        Eq("pw2", pass, "split pass");
        Assert(clean.StartsWith("rtsp://192.0.2.5:554/"), "split clean url: " + clean);
        Assert(!clean.Contains("user1"), "split clean still has user");

        Assert(RtspUrl.LooksLikeRtsp("rtsp://x/y"), "rtsp scheme");
        Assert(!RtspUrl.LooksLikeRtsp("http://x/y"), "http is not rtsp");

        var noScheme = RtspUrl.WithCredentials("192.0.2.1:554/1", "u", "p");
        Assert(noScheme.StartsWith("rtsp://"), "scheme not added: " + noScheme);
    }

    private static void TestCredential()
    {
        var enc = CredentialProtector.Protect("S3cret!密码");
        Assert(enc.Length > 0, "protect returned empty");
        Assert(enc != "S3cret!密码", "not encrypted");
        Eq("S3cret!密码", CredentialProtector.Unprotect(enc), "roundtrip");
        Eq("", CredentialProtector.Unprotect("not-base64!!"), "garbage input");
        Eq("", CredentialProtector.Protect(""), "empty protect");
    }

    private static void TestOnvifXml()
    {
        var xml = """
        <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope">
          <s:Body>
            <tds:GetDeviceInformationResponse xmlns:tds="http://www.onvif.org/ver10/device/wsdl">
              <tds:Manufacturer>HIKVISION</tds:Manufacturer>
              <tds:Model>DS-7608NXI</tds:Model>
              <tds:FirmwareVersion>V4.0</tds:FirmwareVersion>
              <tds:SerialNumber>SN12345</tds:SerialNumber>
              <tds:HardwareId>88</tds:HardwareId>
            </tds:GetDeviceInformationResponse>
          </s:Body>
        </s:Envelope>
        """;
        var info = OnvifXml.ParseDeviceInformation(XDocument.Parse(xml));
        Eq("HIKVISION", info.Manufacturer, "manufacturer");
        Eq("DS-7608NXI", info.Model, "model");
        Eq("SN12345", info.SerialNumber, "serial");

        var profilesXml = """
        <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope">
          <s:Body>
            <trt:GetProfilesResponse xmlns:trt="http://www.onvif.org/ver10/media/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema">
              <trt:Profiles token="Profile_1">
                <tt:Name>mainStream</tt:Name>
                <tt:VideoSourceConfiguration token="VSC_1">
                  <tt:Name>Channel 1</tt:Name>
                  <tt:SourceToken>VSC_1</tt:SourceToken>
                </tt:VideoSourceConfiguration>
                <tt:VideoEncoderConfiguration token="VEC_1">
                  <tt:Encoding>H264</tt:Encoding>
                  <tt:Resolution><tt:Width>1920</tt:Width><tt:Height>1080</tt:Height></tt:Resolution>
                </tt:VideoEncoderConfiguration>
              </trt:Profiles>
              <trt:Profiles token="Profile_2">
                <tt:Name>subStream</tt:Name>
                <tt:VideoSourceConfiguration token="VSC_1">
                  <tt:Name>Channel 1</tt:Name>
                  <tt:SourceToken>VSC_1</tt:SourceToken>
                </tt:VideoSourceConfiguration>
                <tt:VideoEncoderConfiguration token="VEC_2">
                  <tt:Encoding>H265</tt:Encoding>
                  <tt:Resolution><tt:Width>640</tt:Width><tt:Height>360</tt:Height></tt:Resolution>
                </tt:VideoEncoderConfiguration>
              </trt:Profiles>
            </trt:GetProfilesResponse>
          </s:Body>
        </s:Envelope>
        """;
        var profiles = OnvifXml.ParseProfiles(XDocument.Parse(profilesXml));
        Eq(2, profiles.Count, "profile count");
        Eq("Profile_1", profiles[0].Token, "token");
        Eq(1920, profiles[0].Width, "width");
        Eq("VSC_1", profiles[0].SourceToken, "source token");
        Eq("Channel 1", profiles[0].SourceName, "source name");

        var uriXml = """
        <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body>
          <trt:GetStreamUriResponse xmlns:trt="http://www.onvif.org/ver10/media/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema">
            <trt:MediaUri><tt:Uri>rtsp://192.0.2.64:554/Streaming/Channels/101?transportmode=unicast</tt:Uri></trt:MediaUri>
          </trt:GetStreamUriResponse>
        </s:Body></s:Envelope>
        """;
        Eq("rtsp://192.0.2.64:554/Streaming/Channels/101?transportmode=unicast",
            OnvifXml.ParseStreamUri(XDocument.Parse(uriXml)), "stream uri");

        var capsXml = """
        <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body>
          <tds:GetCapabilitiesResponse xmlns:tds="http://www.onvif.org/ver10/device/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema">
            <tds:Capabilities><tt:Media><tt:XAddr>http://192.0.2.64/onvif/Media</tt:XAddr></tt:Media></tds:Capabilities>
          </tds:GetCapabilitiesResponse>
        </s:Body></s:Envelope>
        """;
        Eq("http://192.0.2.64/onvif/Media", OnvifXml.ParseMediaXAddr(XDocument.Parse(capsXml)), "media xaddr");

        var faultXml = """
        <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body>
          <s:Fault><s:Reason><s:Text xml:lang="en">ter:NotAuthorized</s:Text></s:Reason></s:Fault>
        </s:Body></s:Envelope>
        """;
        Assert(OnvifXml.ParseFault(XDocument.Parse(faultXml)) == "ter:NotAuthorized", "fault parse");
    }

    private static void TestDiscoveryXml()
    {
        var probe = WsDiscovery.BuildProbe();
        Assert(probe.Contains("Probe") && probe.Contains("NetworkVideoTransmitter"), "probe xml");

        var xml = """
        <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:a="http://schemas.xmlsoap.org/ws/2004/08/addressing" xmlns:d="http://schemas.xmlsoap.org/ws/2005/04/discovery" xmlns:dn="http://www.onvif.org/ver10/network/wsdl">
          <s:Body>
            <d:ProbeMatches>
              <d:ProbeMatch>
                <a:EndpointReference><a:Address>urn:uuid:12345678-1234-1234-1234-123456789012</a:Address></a:EndpointReference>
                <d:Types>dn:NetworkVideoTransmitter</d:Types>
                <d:Scopes>onvif://www.onvif.org/type/video_encoder onvif://www.onvif.org/name/Hikvision_Cam onvif://www.onvif.org/hardware/DS-2CD</d:Scopes>
                <d:XAddrs>http://192.0.2.64/onvif/device_service</d:XAddrs>
              </d:ProbeMatch>
            </d:ProbeMatches>
          </s:Body>
        </s:Envelope>
        """;
        var list = WsDiscovery.ParseProbeMatches(xml);
        Eq(1, list.Count, "probe match count");
        Eq("192.0.2.64", list[0].Host, "host");
        Eq(80, list[0].HttpPort, "port");
        Eq("Hikvision Cam", list[0].Name, "name");
        Assert(!list[0].UsesHttps, "https flag");

        Eq("My Camera", WsDiscovery.ExtractName("onvif://www.onvif.org/name/My_Camera"), "extract name");
    }

    private static void TestSettingsMerge()
    {
        var existing = new List<CameraConfig>
        {
            new() { Id = "aaa111", Name = "东南角", ProfileToken = "Profile_1", MainUri = "rtsp://h/1", RecordFolder = "东南角_aaa111", AutoRecord = true, ExcludeFromMosaic = true, Order = 0 }
        };
        var fetched = new List<CameraConfig>
        {
            new() { Name = "mainStream", OriginalName = "mainStream", ProfileToken = "Profile_1", MainUri = "rtsp://h/1new", SubUri = "rtsp://h/2new", StreamSource = "onvif" },
            new() { Name = "通道2", OriginalName = "通道2", ProfileToken = "Profile_3", MainUri = "rtsp://h/3", StreamSource = "onvif" }
        };
        var merged = SettingsStore.MergeCameras(existing, fetched);
        Eq(2, merged.Count, "merged count");
        Eq("aaa111", merged[0].Id, "preserved id");
        Eq("东南角", merged[0].Name, "preserved name");
        Eq("rtsp://h/1new", merged[0].MainUri, "updated main uri");
        Eq("rtsp://h/2new", merged[0].SubUri, "updated sub uri");
        Assert(merged[0].AutoRecord && merged[0].ExcludeFromMosaic, "flags preserved");
        Eq("东南角_aaa111", merged[0].RecordFolder, "record folder preserved");
        Assert(merged[1].RecordFolder.Length > 0, "new camera record folder assigned");

        var dir = Path.Combine(Path.GetTempPath(), "opennvr-store-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(dir);
            store.Load();
            store.Data.Settings.Language = "en";
            store.Data.Settings.SegmentMinutes = 500;
            var dev = new DeviceConfig { Name = "测试NVR", Host = "192.0.2.100", Cameras = merged };
            dev.ProtectedPassword = CredentialProtector.Protect("pw");
            store.Data.Devices.Add(dev);
            store.Save();

            var store2 = new SettingsStore(dir);
            store2.Load();
            Eq(1, store2.Data.Devices.Count, "reloaded device count");
            Eq("测试NVR", store2.Data.Devices[0].Name, "reloaded name");
            Eq(120, store2.Data.Settings.SegmentMinutes, "segment clamped to 120");
            Eq("pw", CredentialProtector.Unprotect(store2.Data.Devices[0].ProtectedPassword), "reloaded password");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }

        Eq("a_b_c", PathUtil.SafeName("a:b*c"), "safe name");
        Assert(PathUtil.SafeName("CON") != "CON", "reserved name");
    }

    private static void TestPlaybackUrls()
    {
        var tz = TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 31, 20, 0, 0));
        bool chinaTz = tz == TimeSpan.FromHours(8);

        // ---------- protocol + channel detection ----------
        var unv = new CameraRef
        {
            Device = new DeviceConfig { Host = "192.0.2.40", RtspPort = 554, Mode = "onvif" },
            Camera = new CameraConfig { Name = "摄像机 05", MainUri = "rtsp://192.0.2.40:554/unicast/c5/s0/live", StreamSource = "onvif" }
        };
        Eq(PlaybackProtocol.Uniview, NvrPlayback.Detect(unv), "uniview protocol");
        Eq(5, NvrPlayback.ChannelOf(unv), "uniview channel");
        Eq(5, NvrPlayback.UniviewChannel("/unicast/c5/s0/live"), "uniview channel parse");

        var unvSub = new CameraRef
        {
            Device = new DeviceConfig { Host = "192.0.2.42", Mode = "onvif" },
            Camera = new CameraConfig { Name = "测试通道 12", MainUri = "rtsp://h/unicast/c12/s1/live" }
        };
        Eq(12, NvrPlayback.ChannelOf(unvSub), "uniview channel from sub stream uri");

        var hik = new CameraRef
        {
            Device = new DeviceConfig { Host = "192.0.2.43", RtspPort = 554, Mode = "isapi" },
            Camera = new CameraConfig { Name = "测试通道 3", ProfileToken = "3", MainUri = "rtsp://192.0.2.43:554/Streaming/Channels/301", StreamSource = "isapi" }
        };
        Eq(PlaybackProtocol.Hikvision, NvrPlayback.Detect(hik), "hik protocol");
        Eq(3, NvrPlayback.ChannelOf(hik), "hik channel from numeric token");
        Eq(14, NvrPlayback.HikChannelFromToken("14"), "hik token 14");
        Eq(12, NvrPlayback.HikChannelFromUri("rtsp://x/Streaming/Channels/1202"), "hik channel 12 from 1202");
        Eq(1, NvrPlayback.HikChannelFromUri("rtsp://x/Streaming/Channels/101"), "hik channel 1 from 101");
        Eq(101, NvrPlayback.HikTrackId(1, false), "hik track main");
        Eq(302, NvrPlayback.HikTrackId(3, true), "hik track sub");

        var hikOnvif = new CameraRef
        {
            Device = new DeviceConfig { Host = "10.0.0.5", Mode = "onvif" },
            Camera = new CameraConfig { Name = "ipc", ProfileToken = "token:1/2/3", MainUri = "rtsp://10.0.0.5/Streaming/Channels/1201" }
        };
        Eq(PlaybackProtocol.Hikvision, NvrPlayback.Detect(hikOnvif), "hik detected via streaming uri");
        Eq(12, NvrPlayback.ChannelOf(hikOnvif), "hik channel via streaming uri");

        var dahua = new CameraRef
        {
            Device = new DeviceConfig { Host = "10.0.0.9", RtspPort = 554, Mode = "dahua" },
            Camera = new CameraConfig { Name = "前门", ProfileToken = "4", MainUri = "rtsp://10.0.0.9:554/cam/realmonitor?channel=4&subtype=0" }
        };
        Eq(PlaybackProtocol.Dahua, NvrPlayback.Detect(dahua), "dahua protocol");
        Eq(4, NvrPlayback.ChannelOf(dahua), "dahua channel");

        var manual = new CameraRef
        {
            Device = new DeviceConfig { Host = "10.0.0.10", Mode = "manual" },
            Camera = new CameraConfig { Name = "custom", ProfileToken = "manual", MainUri = "rtsp://10.0.0.10/live/1", StreamSource = "manual" }
        };
        Eq(PlaybackProtocol.Unsupported, NvrPlayback.Detect(manual), "manual unsupported");
        Eq("", NvrPlayback.BuildUrl(manual, DateTime.Now, DateTime.Now.AddMinutes(1)), "unsupported has no url");

        // ---------- Hikvision: device-local wall-clock timestamps with "Z" suffix, track = ch*100 + stream ----------
        var start = new DateTime(2026, 12, 31, 20, 0, 0, DateTimeKind.Local);
        var end = new DateTime(2026, 12, 31, 20, 5, 0, DateTimeKind.Local);
        var hikUrl = NvrPlayback.BuildHikUrl("192.0.2.43", 554, 3, false, start, end);
        Assert(hikUrl.StartsWith("rtsp://192.0.2.43:554/Streaming/tracks/301/?starttime="), "hik url prefix: " + hikUrl);
        Assert(hikUrl.Contains("&endtime="), "hik url endtime");
        Assert(hikUrl.EndsWith("Z"), "hik url ends with Z: " + hikUrl);
        Assert(NvrPlayback.BuildHikUrl("h", 554, 3, true, start, end).Contains("/Streaming/tracks/302/?"), "hik sub track 302");
        Eq("rtsp://192.0.2.43:554/Streaming/tracks/301/?starttime=20261231T200000Z&endtime=20261231T200500Z", hikUrl, "hik url keeps device wall-clock time");

        // ---------- Uniview: unix epoch seconds ----------
        var unvUrl = NvrPlayback.BuildUniviewUrl("192.0.2.40", 554, 5, start, end);
        long b = new DateTimeOffset(start).ToUnixTimeSeconds();
        if (chinaTz)
        {
            Eq(1798718400L, b, "2026-12-31 20:00 CST epoch");
            Eq("rtsp://192.0.2.40:554/c5/b1798718400/e1798718700/replay/", unvUrl, "uniview url");
        }
        Eq($"rtsp://192.0.2.40:554/c5/b{b}/e{b + 300}/replay/", unvUrl, "uniview url (dynamic)");

        // ---------- Dahua: device-local wall clock ----------
        Eq("rtsp://10.0.0.9:554/cam/playback?channel=4&subtype=0&starttime=2026_12_31_20_00_00&endtime=2026_12_31_20_05_00",
            NvrPlayback.BuildDahuaUrl("10.0.0.9", 554, 4, false, start, end), "dahua url");
        Assert(NvrPlayback.BuildDahuaUrl("h", 554, 4, true, start, end).Contains("subtype=1"), "dahua sub stream");

        // ---------- ISAPI record search request ----------
        var req = HikRecordSearch.BuildRequestXml(101, new DateTime(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 12, 31, 14, 0, 0, DateTimeKind.Utc), "{GUID}", 0, 100);
        Assert(req.Contains("<trackID>101</trackID>"), "search xml track: " + req);
        Assert(req.Contains("<startTime>2026-12-30T00:00:00Z</startTime>"), "search xml start");
        Assert(req.Contains("<endTime>2026-12-31T14:00:00Z</endTime>"), "search xml end");
        Assert(req.Contains("<searchResultPostion>0</searchResultPostion>"), "search xml position (vendor spelling)");
        Assert(req.Contains("<maxResults>100</maxResults>"), "search xml maxResults");

        // ---------- ISAPI record search response ----------
        const string xml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <CMSearchResult version="2.0" xmlns="http://www.isapi.org/ver20/XMLSchema">
          <searchID>{1}</searchID>
          <responseStatus>true</responseStatus>
          <responseStatusStrg>OK</responseStatusStrg>
          <numOfMatches>3</numOfMatches>
          <matchList>
            <searchMatchItem>
              <timeSpan><startTime>2026-12-30T23:08:54Z</startTime><endTime>2026-12-31T00:08:50Z</endTime></timeSpan>
              <mediaSegmentDescriptor><contentType>video</contentType>
                <playbackURI>rtsp://192.0.2.43:554/Streaming/tracks/101/?starttime=20261230T230854Z&amp;endtime=20261231T000850Z&amp;name=a</playbackURI>
              </mediaSegmentDescriptor>
            </searchMatchItem>
            <searchMatchItem>
              <timeSpan><startTime>2026-12-31T00:08:50Z</startTime><endTime>2026-12-31T04:00:00Z</endTime></timeSpan>
              <mediaSegmentDescriptor><playbackURI>rtsp://x/a</playbackURI></mediaSegmentDescriptor>
            </searchMatchItem>
            <searchMatchItem>
              <timeSpan><startTime>2026-12-31T05:00:00Z</startTime><endTime>2026-12-31T06:30:00Z</endTime></timeSpan>
              <mediaSegmentDescriptor><playbackURI>rtsp://x/b</playbackURI></mediaSegmentDescriptor>
            </searchMatchItem>
          </matchList>
        </CMSearchResult>
        """;
        var page = HikRecordSearch.Parse(xml);
        Assert(page.Ok, "search result ok");
        Eq("OK", page.Status, "search status");
        Eq(3, page.Count, "search numOfMatches");
        Eq(2, page.Segments.Count, "contiguous items merged");
        Eq(new DateTime(2026, 12, 30, 23, 8, 54), page.Segments[0].Start, "segment start kept as device wall-clock time");
        Eq(new DateTime(2026, 12, 31, 4, 0, 0), page.Segments[0].End, "merged segment end kept as device wall-clock time");
        Assert(page.Segments[0].PlaybackUri.Contains("&endtime="), "playback uri entity decoded");
        Eq(90.0, Math.Round(page.Segments[1].DurationSeconds / 60.0), "second segment minutes");

        var dlXml = HikRecordSearch.BuildDownloadXml("rtsp://192.0.2.43:554/Streaming/tracks/301/?starttime=20261231T200000Z&endtime=20261231T200500Z");
        Assert(dlXml.Contains("<playbackURI>rtsp://192.0.2.43:554/Streaming/tracks/301/?starttime=20261231T200000Z&amp;endtime=20261231T200500Z</playbackURI>"), "download request xml escapes uri");
        Assert(dlXml.Contains("downloadRequest"), "download request root");

        var psHeader = new byte[70];
        psHeader[0] = 0x00; psHeader[3] = 0x40;
        psHeader[64] = 0x00; psHeader[65] = 0x00; psHeader[66] = 0x01; psHeader[67] = 0xBA;
        Eq(64, OpenNvrViewer.Core.Recording.ClipFileFormat.FindPsStart(psHeader), "skip hik private header to PS start");
        var psPlain = new byte[] { 0x00, 0x00, 0x01, 0xBA, 0x44 };
        Eq(0, OpenNvrViewer.Core.Recording.ClipFileFormat.FindPsStart(psPlain), "plain PS starts at zero");
        var notPs = new byte[] { 0x47, 0x40, 0x00, 0x10 };
        Eq(0, OpenNvrViewer.Core.Recording.ClipFileFormat.FindPsStart(notPs), "non-PS data kept untouched");

        var more = HikRecordSearch.Parse("<CMSearchResult><responseStatus>true</responseStatus><responseStatusStrg>MORE</responseStatusStrg><numOfMatches>100</numOfMatches><matchList></matchList></CMSearchResult>");
        Assert(more.Ok && more.More, "MORE page flags");
        Eq(100, more.Count, "MORE page count");
        var none = HikRecordSearch.Parse("<CMSearchResult><responseStatus>true</responseStatus><responseStatusStrg>NO MATCHES</responseStatusStrg><numOfMatches>0</numOfMatches></CMSearchResult>");
        Assert(none.Ok && !none.More && none.Segments.Count == 0, "NO MATCHES page");
        Assert(!HikRecordSearch.Parse("<html>error</html>").Ok, "foreign xml rejected");
        Assert(!HikRecordSearch.Parse("not xml").Ok, "garbage rejected");
        Assert(!HikRecordSearch.Parse("").Ok, "empty rejected");
    }

    private static void TestUniviewNames()
    {
        const string json = """
        {"Response":{"ResponseCode":0,"Data":{"Nums":3,"DetailInfos":[
          {"ID":1,"Name":"测试通道 1","Status":1},
          {"ID":14,"Name":"测试通道 14","Status":1},
          {"ID":15,"Name":"","Status":1}
        ]}}}
        """;
        var names = UniviewClient.ParseChannelNames(json);
        Eq(2, names.Count, "parsed channel names");
        Eq("测试通道 1", names[1], "channel 1 name");
        Eq("测试通道 14", names[14], "channel 14 name");
        Assert(!names.ContainsKey(15), "blank name skipped");
        Eq(0, UniviewClient.ParseChannelNames("404 Not Found").Count, "non-json ignored");
        Eq(0, UniviewClient.ParseChannelNames("").Count, "empty ignored");

        const string daily = """
        {"Response":{"ResponseCode":0,"StatusCode":0,"Data":{"Num":31,"DailyStatus":[0,2,2,1,0,3,2,2,2,2,2,2,2,2,2,2,2,2,2,2,2,2,2,2,2,2,2,2,2,2,2]}}}
        """;
        var statuses = UniviewClient.ParseDailyRecordingStatus(daily);
        Assert(statuses != null && statuses.Length == 31, "daily status parsed");
        Eq(0, statuses![0], "day 1 none");
        Eq(2, statuses[1], "day 2 scheduled");
        Eq(1, statuses[3], "day 4 event");
        Eq(3, statuses[5], "day 6 query failed");
        Assert(UniviewClient.ParseDailyRecordingStatus("{\"Response\":{\"StatusCode\":65535,\"Data\":{}}}") == null, "error ignored");
        Assert(UniviewClient.ParseDailyRecordingStatus("not json") == null, "garbage ignored");

        Eq(5, UniviewClient.ChannelFromProfileToken("token:17/0/5/1/5/s0"), "token ch 5");
        Eq(15, UniviewClient.ChannelFromProfileToken("token:17/0/15/1/15/s1"), "token ch 15");
        Eq(0, UniviewClient.ChannelFromProfileToken("Profile_1"), "token unknown");
        Eq(5, UniviewClient.ChannelFromSourceName("00500"), "source 00500");
        Eq(15, UniviewClient.ChannelFromSourceName("01500"), "source 01500");
        Eq(0, UniviewClient.ChannelFromSourceName("Camera 01"), "source non-numeric");
        Assert(UniviewClient.IsZeroChannelProfileToken("token:16/0/0/3/1/s0"), "zero-channel token detected");
        Assert(!UniviewClient.IsZeroChannelProfileToken("token:17/0/1/1/1/s0"), "real channel token kept");
        Assert(!UniviewClient.IsZeroChannelProfileToken("Profile_1"), "foreign token not zero-channel");

        // Re-probe: a camera still carrying the device's own (code) name adopts the real channel title;
        // a camera the user renamed keeps the custom name.
        var existing = new List<CameraConfig>
        {
            new() { Id = "c1", Name = "00500", OriginalName = "00500", ProfileToken = "token:17/0/5/1/5/s0", MainUri = "rtsp://n/5" },
            new() { Id = "c2", Name = "大门", OriginalName = "00500", ProfileToken = "token:17/0/6/1/6/s0", MainUri = "rtsp://n/6" }
        };
        var fetched = new List<CameraConfig>
        {
            new() { Name = "测试机 5", OriginalName = "测试机 5", ProfileToken = "token:17/0/5/1/5/s0", MainUri = "rtsp://n/5" },
            new() { Name = "测试机 6", OriginalName = "测试机 6", ProfileToken = "token:17/0/6/1/6/s0", MainUri = "rtsp://n/6" }
        };
        var merged = SettingsStore.MergeCameras(existing, fetched);
        Eq("测试机 5", merged[0].Name, "default-named camera takes new channel title");
        Eq("测试机 5", merged[0].OriginalName, "original name updated");
        Eq("c1", merged[0].Id, "id preserved");
        Eq("大门", merged[1].Name, "custom name kept");
        Eq("测试机 6", merged[1].OriginalName, "original name refreshed for custom-named camera");
    }

    private static void TestCatalogRetention()
    {
        var dir = Path.Combine(Path.GetTempPath(), "opennvr-cat-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(dir, "rec");
        Directory.CreateDirectory(root);
        try
        {
            var camDir = Path.Combine(root, "cam1");
            Directory.CreateDirectory(camDir);

            DateTime now = DateTime.Now;
            string name1 = now.AddDays(-30).ToString("yyyyMMdd_HHmmss") + ".mkv";
            string name2 = now.AddDays(-1).ToString("yyyyMMdd_HHmmss") + ".mkv";
            string name3 = now.AddHours(-2).ToString("yyyyMMdd_HHmmss") + ".mkv";
            string f1 = Path.Combine(camDir, name1);
            string f2 = Path.Combine(camDir, name2);
            string f3 = Path.Combine(camDir, name3);
            File.WriteAllBytes(f1, new byte[1_000_000]);
            File.WriteAllBytes(f2, new byte[1_000_000]);
            File.WriteAllBytes(f3, new byte[1_000_000]);
            File.SetLastWriteTimeUtc(f1, DateTime.UtcNow.AddDays(-30));
            File.SetLastWriteTimeUtc(f2, DateTime.UtcNow.AddDays(-1));
            File.SetLastWriteTimeUtc(f3, DateTime.UtcNow.AddHours(-2));

            Assert(RecordingCatalog.ParseStartTime(name1) != null, "parse start time");
            Assert(RecordingCatalog.ParseStartTime("junk.mkv") == null, "reject junk name");
            Eq("01:00", RecordingCatalog.FormatDuration(60), "format duration");
            Eq("01:01:01", RecordingCatalog.FormatDuration(3661), "format long duration");

            var cat = new RecordingCatalog(root);
            var items = cat.Scan();
            Eq(3, items.Count, "catalog count");
            Assert(items[0].StartTime >= items[1].StartTime, "sorted desc");

            // age purge: only f1 older than 7 days
            int del = RetentionService.Purge(root, 7, 0);
            Eq(1, del, "age purge deleted");
            Assert(!File.Exists(f1) && File.Exists(f2) && File.Exists(f3), "age purge files");

            // size quota: cap ~1.5 MB => f2 (older) deleted, f3 stays
            del = RetentionService.Purge(root, 0, 1.5 / 1024.0);
            Eq(1, del, "quota purge deleted");
            Assert(!File.Exists(f2) && File.Exists(f3), "quota purge files");
            Assert(RetentionService.GetTotalSize(root) == 1_000_000, "total size");
            Eq(1, RetentionService.CountFiles(root), "count");

            // active files (modified <90s) are skipped
            File.WriteAllBytes(Path.Combine(camDir, "x.tmp"), new byte[10]);
            var fresh = Path.Combine(camDir, "20260101_000000.mkv");
            File.WriteAllBytes(fresh, new byte[100]);
            Eq(0, RetentionService.Purge(root, 1, 0), "fresh file skipped");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // ------------------------------------------------------------------
    private static int GetFreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static async Task TestMockProtocols()
    {
        int port = GetFreePort();
        bool failOnvif = false;
        string? lastOnvifBody = null;

        var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();

        var serverTask = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync(); }
                catch { break; }
                try
                {
                    string path = ctx.Request.Url!.AbsolutePath;
                    string body = "";
                    if (ctx.Request.HasEntityBody)
                    {
                        using var sr = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                        body = await sr.ReadToEndAsync();
                    }
                    string resp = "";
                    if (path.StartsWith("/onvif/", StringComparison.OrdinalIgnoreCase))
                    {
                        lastOnvifBody = body;
                        if (failOnvif)
                        {
                            resp = SoapFault("ter:ActionNotSupported");
                        }
                        else if (body.Contains("GetSystemDateAndTime"))
                        {
                            resp = """<s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body><tds:GetSystemDateAndTimeResponse xmlns:tds="http://www.onvif.org/ver10/device/wsdl"><tds:SystemDateAndTime><tt:DateTimeType xmlns:tt="http://www.onvif.org/ver10/schema">Manual</tt:DateTimeType></tds:SystemDateAndTime></tds:GetSystemDateAndTimeResponse></s:Body></s:Envelope>""";
                        }
                        else if (body.Contains("GetDeviceInformation"))
                        {
                            resp = """<s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body><tds:GetDeviceInformationResponse xmlns:tds="http://www.onvif.org/ver10/device/wsdl"><tds:Manufacturer>MockCam</tds:Manufacturer><tds:Model>MC-1</tds:Model><tds:FirmwareVersion>1.0</tds:FirmwareVersion><tds:SerialNumber>SN1</tds:SerialNumber><tds:HardwareId>1</tds:HardwareId></tds:GetDeviceInformationResponse></s:Body></s:Envelope>""";
                        }
                        else if (body.Contains("GetCapabilities"))
                        {
                            resp = $"""<s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body><tds:GetCapabilitiesResponse xmlns:tds="http://www.onvif.org/ver10/device/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema"><tds:Capabilities><tt:Media><tt:XAddr>http://127.0.0.1:{port}/onvif/Media</tt:XAddr></tt:Media></tds:Capabilities></tds:GetCapabilitiesResponse></s:Body></s:Envelope>""";
                        }
                        else if (body.Contains("GetProfiles"))
                        {
                            resp = """
                            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body>
                            <trt:GetProfilesResponse xmlns:trt="http://www.onvif.org/ver10/media/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema">
                              <trt:Profiles token="Profile_1"><tt:Name>mainStream</tt:Name>
                                <tt:VideoSourceConfiguration token="VSC_1"><tt:Name>前门摄像头</tt:Name><tt:SourceToken>VSC_1</tt:SourceToken></tt:VideoSourceConfiguration>
                                <tt:VideoEncoderConfiguration token="VEC_1"><tt:Encoding>H264</tt:Encoding><tt:Resolution><tt:Width>1920</tt:Width><tt:Height>1080</tt:Height></tt:Resolution></tt:VideoEncoderConfiguration>
                              </trt:Profiles>
                              <trt:Profiles token="Profile_2"><tt:Name>subStream</tt:Name>
                                <tt:VideoSourceConfiguration token="VSC_1"><tt:Name>前门摄像头</tt:Name><tt:SourceToken>VSC_1</tt:SourceToken></tt:VideoSourceConfiguration>
                                <tt:VideoEncoderConfiguration token="VEC_2"><tt:Encoding>H264</tt:Encoding><tt:Resolution><tt:Width>640</tt:Width><tt:Height>360</tt:Height></tt:Resolution></tt:VideoEncoderConfiguration>
                              </trt:Profiles>
                            </trt:GetProfilesResponse></s:Body></s:Envelope>
                            """;
                        }
                        else if (body.Contains("GetStreamUri"))
                        {
                            var isSub = body.Contains("Profile_2");
                            var uri = isSub ? "rtsp://127.0.0.1:8554/Streaming/Channels/102" : "rtsp://127.0.0.1:8554/Streaming/Channels/101";
                            resp = $"""<s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body><trt:GetStreamUriResponse xmlns:trt="http://www.onvif.org/ver10/media/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema"><trt:MediaUri><tt:Uri>{uri}</tt:Uri></trt:MediaUri></trt:GetStreamUriResponse></s:Body></s:Envelope>""";
                        }
                    }
                    else if (path.Equals("/ISAPI/System/deviceInfo", StringComparison.OrdinalIgnoreCase))
                    {
                        resp = "<DeviceInfo xmlns=\"http://www.hikvision.com/ver20/XMLSchema\"><deviceName>Mock IPC</deviceName><model>DS-2CD</model><serialNumber>SN-ISAPI</serialNumber></DeviceInfo>";
                    }
                    else if (path.Contains("/ISAPI/ContentMgmt/InputProxy/channels", StringComparison.OrdinalIgnoreCase))
                    {
                        resp = "<InputProxyChannelList xmlns=\"http://www.hikvision.com/ver20/XMLSchema\"><InputProxyChannel><id>1</id><name>入口</name></InputProxyChannel><InputProxyChannel><id>2</id><name>出口</name></InputProxyChannel></InputProxyChannelList>";
                    }
                    else if (path.Contains("/ISAPI/Streaming/channels", StringComparison.OrdinalIgnoreCase))
                    {
                        resp = "<StreamingChannelList xmlns=\"http://www.hikvision.com/ver20/XMLSchema\"><StreamingChannel><id>101</id></StreamingChannel><StreamingChannel><id>102</id></StreamingChannel><StreamingChannel><id>201</id></StreamingChannel><StreamingChannel><id>202</id></StreamingChannel></StreamingChannelList>";
                    }
                    else
                    {
                        ctx.Response.StatusCode = 404;
                        ctx.Response.Close();
                        continue;
                    }

                    var bytes = Encoding.UTF8.GetBytes(resp);
                    ctx.Response.ContentType = path.StartsWith("/onvif/") ? "application/soap+xml; charset=utf-8" : "application/xml; charset=utf-8";
                    ctx.Response.ContentLength64 = bytes.Length;
                    await ctx.Response.OutputStream.WriteAsync(bytes);
                    ctx.Response.Close();
                }
                catch
                {
                    try { ctx.Response.Abort(); } catch { }
                }
            }
        });

        try
        {
            // --- ONVIF ---
            var dev = new DeviceConfig { Name = "Mock", Host = "127.0.0.1", HttpPort = port, Username = "admin", Mode = "onvif" };
            var result = await DeviceConnector.ProbeAsync(dev, "secret");
            Eq("onvif", result.ModeUsed, "onvif mode used");
            Eq("MockCam", result.Manufacturer, "onvif manufacturer");
            Eq(1, result.Cameras.Count, "onvif camera count (grouped by source)");
            Eq("前门摄像头", result.Cameras[0].Name, "camera name from source");
            Eq("rtsp://127.0.0.1:8554/Streaming/Channels/101", result.Cameras[0].MainUri, "main uri");
            Eq("rtsp://127.0.0.1:8554/Streaming/Channels/102", result.Cameras[0].SubUri, "sub uri");
            Assert(lastOnvifBody != null && lastOnvifBody.Contains("UsernameToken") && lastOnvifBody.Contains("PasswordDigest"), "WS-Security header missing");

            // --- ISAPI (explicit mode) ---
            var devIsapi = new DeviceConfig { Name = "MockNVR", Host = "127.0.0.1", HttpPort = port, RtspPort = 554, Username = "admin", Mode = "isapi" };
            var r2 = await DeviceConnector.ProbeAsync(devIsapi, "secret");
            Eq("isapi", r2.ModeUsed, "isapi mode");
            Eq(2, r2.Cameras.Count, "isapi channel count");
            Eq("入口", r2.Cameras[0].Name, "isapi channel 1 name");
            Eq("rtsp://127.0.0.1:554/Streaming/Channels/101", r2.Cameras[0].MainUri, "isapi main");
            Eq("rtsp://127.0.0.1:554/Streaming/Channels/102", r2.Cameras[0].SubUri, "isapi sub");
            Eq("rtsp://127.0.0.1:554/Streaming/Channels/201", r2.Cameras[1].MainUri, "isapi ch2 main");

            // --- ONVIF fails -> automatic ISAPI fallback ---
            failOnvif = true;
            var devFallback = new DeviceConfig { Name = "MockFallback", Host = "127.0.0.1", HttpPort = port, Username = "admin", Mode = "onvif" };
            var r3 = await DeviceConnector.ProbeAsync(devFallback, "secret");
            Eq("isapi", r3.ModeUsed, "fallback mode");
            Assert(r3.Note.Contains("ISAPI"), "fallback note");
            Eq(2, r3.Cameras.Count, "fallback camera count");

            // --- manual mode ---
            var devManual = new DeviceConfig
            {
                Name = "Manual cam",
                Mode = "manual",
                ManualMainUri = "rtsp://10.1.1.1:554/live/main",
                ManualSubUri = "rtsp://10.1.1.1:554/live/sub"
            };
            var r4 = await DeviceConnector.ProbeAsync(devManual, "");
            Eq("manual", r4.ModeUsed, "manual mode");
            Eq("rtsp://10.1.1.1:554/live/main", r4.Cameras[0].MainUri, "manual main");

            // --- ISAPI single-camera fallback path (no proxy channel list -> 404) ---
            var single = new DeviceConfig { Name = "MockIPC", Host = "127.0.0.1", HttpPort = port, Username = "admin", Mode = "isapi" };
            using (var isapi = new IsapiClient("127.0.0.1", port, 554, false, "admin", "secret"))
            {
                var info = await isapi.GetDeviceInfoAsync();
                Eq("Mock IPC", info.DeviceName, "isapi device name");
            }

            // --- subnet scanner against the same mock (unauthenticated fingerprint + credentialed probe) ---
            failOnvif = false;
            var scanAnon = await SubnetScanner.ScanHostAsync("127.0.0.1", new[] { port }, "", "", 450, CancellationToken.None);
            Assert(scanAnon != null, "scanner should find the open mock port");
            Assert(scanAnon!.Onvif && scanAnon.Isapi, "scanner should detect ONVIF and ISAPI");
            Eq("onvif", scanAnon.Protocol, "scanner protocol without credentials");
            Eq(port, scanAnon.HttpPort, "scanner http port");
            Eq(0, scanAnon.Channels, "scanner channels without credentials");

            var scanAuth = await SubnetScanner.ScanHostAsync("127.0.0.1", new[] { port }, "admin", "secret", 450, CancellationToken.None);
            Assert(scanAuth != null && scanAuth.AuthOk, "scanner credentialed probe");
            Eq("onvif", scanAuth!.Protocol, "scanner protocol");
            Eq(1, scanAuth.Channels, "scanner channel count");
            Eq("ipc", scanAuth.Kind, "scanner kind");
            Eq("MockCam", scanAuth.Manufacturer, "scanner manufacturer");
            Eq("MC-1", scanAuth.Model, "scanner model");

            // closed port -> null
            int closedPort = GetFreePort();
            var scanNone = await SubnetScanner.ScanHostAsync("127.0.0.1", new[] { closedPort }, "", "", 300, CancellationToken.None);
            Assert(scanNone == null, "closed port should yield null");
        }
        finally
        {
            try { listener.Stop(); listener.Close(); } catch { }
            try { await serverTask; } catch { }
        }
    }

    private static string SoapFault(string reason) =>
        $"""<s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body><s:Fault><s:Code><s:Value>s:Receiver</s:Value></s:Code><s:Reason><s:Text xml:lang="en">{reason}</s:Text></s:Reason></s:Fault></s:Body></s:Envelope>""";

    // ------------------------------------------------------------------
    // v1.1: subnet range parsing, kind inference, Dahua CGI, polling planner
    // ------------------------------------------------------------------
    private static void TestDiscoveryRange()
    {
        var ips = SubnetScanner.ParseTargets("192.168.10.0/30", out var err);
        Eq("", err, "cidr error");
        Eq(2, ips.Count, "/30 usable hosts");
        Eq("192.168.10.1", ips[0], "/30 first host");
        Eq("192.168.10.2", ips[1], "/30 last host");

        ips = SubnetScanner.ParseTargets("192.168.10.1-4", out err);
        Eq("", err, "short range error");
        Eq(4, ips.Count, "short range count");
        Eq("192.168.10.1", ips[0], "short range first");
        Eq("192.168.10.4", ips[3], "short range last");

        ips = SubnetScanner.ParseTargets("192.168.10.10, 192.168.10.9；192.168.10.1-2", out err);
        Eq("", err, "mixed list error");
        Eq(4, ips.Count, "mixed list count");
        Eq("192.168.10.1", ips[0], "sorted first");
        Eq("192.168.10.10", ips[3], "sorted last");

        ips = SubnetScanner.ParseTargets("192.168.10.5-192.168.10.7", out err);
        Eq("", err, "explicit range error");
        Eq(3, ips.Count, "explicit range count");
        Eq("192.168.10.7", ips[2], "explicit range last");

        // duplicates collapse
        ips = SubnetScanner.ParseTargets("192.168.10.1 192.168.10.1 192.168.10.2", out err);
        Eq(2, ips.Count, "dedup");

        SubnetScanner.ParseTargets("192.168.10.0/16", out err);
        Assert(err.Length > 0, "oversize range must error");
        SubnetScanner.ParseTargets("not-an-ip", out err);
        Assert(err.Length > 0, "bad token must error");
        SubnetScanner.ParseTargets("", out err);
        Assert(err.Length > 0, "empty input must error");
        SubnetScanner.ParseTargets("192.168.10.9-3", out err);
        Assert(err.Length > 0, "reversed short range must error");

        Assert(SubnetScanner.TryParseIPv4("192.168.1.20", out var v), "ipv4 parse");
        Eq("192.168.1.20", SubnetScanner.UIntToIp(v), "ipv4 roundtrip");
        Assert(!SubnetScanner.TryParseIPv4("192.168.1.256", out _), "reject 256");

        Eq("router", SubnetScanner.ExtractRealm("Digest realm=\"router\", qop=\"auth\""), "realm");
        Eq("登录", SubnetScanner.ExtractTitle("<html><head><title> 登录 </title></head></html>"), "title");
        Eq("nvr", SubnetScanner.InferKindFromBanners("", "Hikvision NVR", "", ""), "banner nvr");
        Eq("ipc", SubnetScanner.InferKindFromBanners("", "lighttpd", "IP Camera Web", ""), "banner ipc");
        Eq("nvr", SubnetScanner.InferKindFromBanners("DS-7616NXI", "", "", ""), "banner model nvr");
        Eq("", SubnetScanner.InferKindFromBanners("", "nginx", "Welcome", ""), "banner unknown");

        // virtual adapters / fake-IP TUN ranges are ignored when suggesting the LAN range
        Assert(SubnetScanner.IsVirtualAdapter("Meta", "Meta Tunnel"), "meta adapter is virtual");
        Assert(SubnetScanner.IsVirtualAdapter("Tailscale", "Tailscale Tunnel"), "tailscale adapter is virtual");
        Assert(!SubnetScanner.IsVirtualAdapter("以太网", "Realtek PCIe GbE Family Controller"), "physical adapter is not virtual");
        Assert(SubnetScanner.IsVirtualAddress(IPAddress.Parse("198.18.0.1")), "198.18 fake-IP range");
        Assert(SubnetScanner.IsVirtualAddress(IPAddress.Parse("100.64.0.1")), "tailscale CGNAT range");
        Assert(!SubnetScanner.IsVirtualAddress(IPAddress.Parse("192.168.1.50")), "normal LAN address");
    }

    /// <summary>
    /// A port that accepts TCP but never answers HTTP/RTSP (e.g. Clash TUN fake "open" ports
    /// on an unreachable host) must NOT be reported as a discovered device.
    /// </summary>
    private static async Task TestFakeOpenAsync()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var held = new List<TcpClient>();
        var acceptTask = Task.Run(async () =>
        {
            try
            {
                while (true) held.Add(await listener.AcceptTcpClientAsync());
            }
            catch { }
        });
        try
        {
            var sw = Stopwatch.StartNew();
            var scan = await SubnetScanner.ScanHostAsync("127.0.0.1", new[] { port }, "", "", 400, CancellationToken.None);
            Assert(scan == null, "silent TCP accept must not be reported as a device");
            Assert(sw.Elapsed.TotalSeconds < 8, "silent probe should give up quickly: " + sw.Elapsed.TotalSeconds.ToString("0.0") + "s");
        }
        finally
        {
            listener.Stop();
            foreach (var c in held) { try { c.Close(); } catch { } }
            try { await acceptTask; } catch { }
        }
    }

    private static void TestInferKind()
    {
        Eq("nvr", DeviceConnector.InferKind("Hikvision", "DS-7616NXI", "", 8), "hik nvr model");
        Eq("ipc", DeviceConnector.InferKind("Hikvision", "DS-2CD2143", "", 1), "hik ipc model");
        Eq("nvr", DeviceConnector.InferKind("Hikvision", "iDS-7208HQHI", "", 1), "hik ids nvr model");
        Eq("nvr", DeviceConnector.InferKind("Dahua", "HCVR5108HS", "HCVR5108HS", 8), "dahua hcvr multi channel");
        Eq("ipc", DeviceConnector.InferKind("Dahua", "IPC-HFW2439", "IPC-HFW2439", 1), "dahua ipc");
        Eq("nvr", DeviceConnector.InferKind("Dahua", "XVR", "", 1), "dvr keyword");
        Eq("nvr", DeviceConnector.InferKind("", "Generic", "", 4), "multi channel = nvr");
        Eq("", DeviceConnector.InferKind("", "Generic", "", 1), "unknown single channel");
        Eq("ipc", DeviceConnector.InferKind("MockCam", "MC-1", "", 1), "manufacturer single channel = ipc");
    }

    private static void TestDahuaParsing()
    {
        var kv = DahuaClient.ParseKeyValues("type=HCVR5108HS\r\nname=Front & Back\nbroken line\n");
        Eq("HCVR5108HS", kv["type"], "kv type");
        Eq("Front & Back", kv["name"], "kv name");

        var titles = DahuaClient.ParseChannelTitles("table.ChannelTitle[0].Name=Front%20Door\r\ntable.ChannelTitle[1].Name=后门\nnot a title\n");
        Eq(2, titles.Count, "channel title count");
        Eq(0, titles[0].Index, "title index 0");
        Eq("Front Door", titles[0].Name, "percent-decoded name");
        Eq("后门", titles[1].Name, "raw chinese name");

        Eq("rtsp://192.0.2.10:554/cam/realmonitor?channel=3&subtype=0", DahuaClient.BuildRtspUri("192.0.2.10", 554, 3, false), "dahua main uri");
        Eq("rtsp://192.0.2.10:554/cam/realmonitor?channel=3&subtype=1", DahuaClient.BuildRtspUri("192.0.2.10", 0, 3, true), "dahua sub uri default port");
    }

    private static void TestPollingPlanner()
    {
        var items = Enumerable.Range(1, 10).ToList();
        var pages = PollingPlanner.BuildPages(items, 4);
        Eq(3, pages.Count, "page count");
        Eq(4, pages[0].Count, "page 0 size");
        Eq(4, pages[1].Count, "page 1 size");
        Eq(2, pages[2].Count, "last page size");
        Eq(1, pages[0][0], "order kept first");
        Eq(10, pages[2][1], "order kept last");
        Eq(0, PollingPlanner.BuildPages(new List<int>(), 4).Count, "empty items");

        Eq((1, 1), PollingPlanner.GridFor(1), "grid 1");
        Eq((2, 2), PollingPlanner.GridFor(4), "grid 4");
        Eq((3, 2), PollingPlanner.GridFor(6), "grid 6");
        Eq((3, 3), PollingPlanner.GridFor(9), "grid 9");
        Eq((4, 4), PollingPlanner.GridFor(16), "grid 16");
        Eq(4, PollingPlanner.NormalizePageSize(7), "normalize invalid");
        Eq(16, PollingPlanner.NormalizePageSize(16), "normalize valid");

        var dir = Path.Combine(Path.GetTempPath(), "opennvr-poll-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(dir);
            store.Load();
            store.Data.Settings.PollSeconds = 1;
            store.Data.Settings.PollPageSize = 7;
            store.Data.Settings.PollCameraIds = new List<string> { "a", "a", " ", "b" };
            store.Save();
            var store2 = new SettingsStore(dir);
            store2.Load();
            Eq(5, store2.Data.Settings.PollSeconds, "poll seconds clamped to 5");
            Eq(4, store2.Data.Settings.PollPageSize, "poll page size normalized");
            Eq(2, store2.Data.Settings.PollCameraIds.Count, "poll camera ids deduped");
            store2.Data.Settings.PollSeconds = 99999;
            store2.Save();
            var store3 = new SettingsStore(dir);
            store3.Load();
            Eq(3600, store3.Data.Settings.PollSeconds, "poll seconds clamped to 3600");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void TestGroupsAndPlans()
    {
        var d1 = new DeviceConfig { Id = "dev1", Name = "NVR1" };
        d1.Cameras.Add(new CameraConfig { Id = "c1", Order = 0 });
        d1.Cameras.Add(new CameraConfig { Id = "c2", Order = 1 });
        var d2 = new DeviceConfig { Id = "dev2", Name = "NVR2" };
        d2.Cameras.Add(new CameraConfig { Id = "c3", Order = 2 });
        var data = new AppData { Devices = new List<DeviceConfig> { d1, d2 } };
        var group = new CameraGroup { Id = "g1", Name = "前门", DeviceIds = new List<string> { "dev1" }, CameraIds = new List<string> { "c3" } };
        data.Groups.Add(group);

        var ids = CameraSelection.ResolveCameraIds(group, data.Devices);
        Eq(3, ids.Count, "group resolves whole device + single camera");
        Assert(ids.Contains("c1") && ids.Contains("c2") && ids.Contains("c3"), "group resolved ids");
        Eq(3, CameraSelection.CamerasInGroup(data, "g1").Count, "CamerasInGroup count");
        Eq(3, CameraSelection.CamerasInGroup(data, "").Count, "empty group id = all cameras");
        Eq(3, CameraSelection.CamerasInGroup(data, "missing").Count, "missing group = all cameras");
        Eq(9, new AppSettings().MaxLiveStreams, "default max live streams");

        var dir = Path.Combine(Path.GetTempPath(), "opennvr-groups-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(dir);
            store.Load();
            store.Data.Settings.PollCameraIds = new List<string> { "c1" };
            store.Data.Settings.PollSeconds = 30;
            store.Data.Settings.PollPageSize = 9;
            store.Data.Settings.MaxLiveStreams = 99;
            store.Data.Settings.LiveGroupId = "nope";
            store.Data.Groups.Add(new CameraGroup { Name = "G", CameraIds = new List<string> { "c1", "c1", " " } });
            store.Save();
            var store2 = new SettingsStore(dir);
            store2.Load();
            Eq(25, store2.Data.Settings.MaxLiveStreams, "max live clamped to 25");
            Eq("", store2.Data.Settings.LiveGroupId, "stale live group id cleared");
            Eq(1, store2.Data.Groups.Count, "group persisted");
            Eq(1, store2.Data.Groups[0].CameraIds.Count, "group cameras deduped");
            Eq(1, store2.Data.PollPlans.Count, "legacy poll settings migrated to a plan");
            Eq("方案 A", store2.Data.PollPlans[0].Name, "migrated plan name");
            Eq(30, store2.Data.PollPlans[0].IntervalSeconds, "migrated plan interval");
            Eq(9, store2.Data.PollPlans[0].PageSize, "migrated plan page size");
            Eq(1, store2.Data.PollPlans[0].CameraIds.Count, "migrated plan cameras");
            Eq(PollingQuality.Auto, store2.Data.PollPlans[0].Quality, "migrated plan defaults to auto quality");

            store2.Data.PollPlans.Add(new PollPlan
            {
                Name = "B",
                CameraIds = new List<string> { "c2", "c2" },
                IntervalSeconds = 1,
                PageSize = 5,
                Quality = 9
            });
            store2.Save();
            var store3 = new SettingsStore(dir);
            store3.Load();
            Eq(2, store3.Data.PollPlans.Count, "two plans persisted");
            Eq(5, store3.Data.PollPlans[1].IntervalSeconds, "plan interval clamped to 5");
            Eq(4, store3.Data.PollPlans[1].PageSize, "plan page size normalized");
            Eq(PollingQuality.Auto, store3.Data.PollPlans[1].Quality, "invalid plan quality falls back to auto");
            Eq(1, store3.Data.PollPlans[1].CameraIds.Count, "plan cameras deduped");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void TestLiveLayoutsAndFavorites()
    {
        Assert(!new AppSettings().AutoMainOnSingle, "auto main on single must default off");
        Assert(new AppSettings().PreferSubStream, "sub stream must remain default");

        var dir = Path.Combine(Path.GetTempPath(), "opennvr-layouts-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(dir);
            store.Load();
            var d = new DeviceConfig { Id = "d1", Name = "NVR1" };
            d.Cameras.Add(new CameraConfig { Id = "c1", Order = 0, Favorite = true });
            store.Data.Devices.Add(d);
            store.Data.Groups.Add(new CameraGroup { Id = "g1", Name = "东区", CameraIds = new List<string> { "c1" } });
            store.Data.Settings.LiveLayouts["g1"] = new LiveLayoutState
            {
                Columns = 4, PageSize = 16, Mode = 1, PageIndex = 3, SelectedCameraId = "c1"
            };
            store.Data.Settings.LiveLayouts[""] = new LiveLayoutState { Columns = 9, PageSize = 5 };
            store.Data.Settings.LiveLayouts["stale"] = new LiveLayoutState { Columns = 2 };
            store.Data.Settings.AutoMainOnSingle = true;
            store.Save();

            var store2 = new SettingsStore(dir);
            store2.Load();
            var saved = store2.Data.Settings.LiveLayouts["g1"];
            Eq(4, saved.Columns, "saved columns");
            Eq(16, saved.PageSize, "saved page size");
            Eq(1, saved.Mode, "saved view mode");
            Eq(3, saved.PageIndex, "saved page index");
            Eq("c1", saved.SelectedCameraId, "saved selected camera");
            Assert(store2.Data.Settings.LiveLayouts.ContainsKey(""), "all-cameras layout kept");
            Assert(!store2.Data.Settings.LiveLayouts.ContainsKey("stale"), "stale group layout pruned");
            var sanitized = store2.Data.Settings.LiveLayouts[""];
            Eq(0, sanitized.Columns, "invalid columns fall back to auto");
            Eq(16, sanitized.PageSize, "invalid page size falls back to 16");
            Assert(store2.Data.Devices[0].Cameras[0].Favorite, "favorite persisted");
            Assert(store2.Data.Settings.AutoMainOnSingle, "auto main setting persisted");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void TestLiveStreamPolicy()
    {
        var cam = new CameraConfig { MainUri = "rtsp://nvr/main", SubUri = "rtsp://nvr/sub" };
        // Mosaic keeps the low-bandwidth sub stream by default.
        Assert(LiveStreamPolicy.WantSubStream(cam, true, false, false, false), "mosaic defaults to sub");
        // Single view follows the opt-in setting.
        Assert(LiveStreamPolicy.WantSubStream(cam, true, false, true, false), "single view with auto-main off stays sub");
        Assert(!LiveStreamPolicy.WantSubStream(cam, true, true, true, false), "single view with auto-main on uses main");
        Assert(LiveStreamPolicy.WantSubStream(cam, true, true, false, false), "mosaic ignores single-view auto-main");
        // Fullscreen focus always switches to main, even when auto-main is off.
        Assert(!LiveStreamPolicy.WantSubStream(cam, true, false, false, true), "fullscreen forces main even when setting off");
        Assert(!LiveStreamPolicy.WantSubStream(cam, true, true, true, true), "fullscreen uses main");
        // Fall back to sub when main is missing, and never use sub when disabled or absent.
        var mainOnly = new CameraConfig { MainUri = "rtsp://nvr/main" };
        Assert(!LiveStreamPolicy.WantSubStream(mainOnly, true, false, false, true), "fullscreen main-only camera stays main");
        var subOnly = new CameraConfig { SubUri = "rtsp://nvr/sub" };
        Assert(LiveStreamPolicy.WantSubStream(subOnly, true, false, false, true), "fullscreen falls back to sub when main missing");
        Assert(!LiveStreamPolicy.WantSubStream(cam, false, false, false, true), "prefer-main setting never uses sub");
    }

    private static void TestPollingQuality()
    {
        // Auto: big 1/4-way tiles use main; dense 6/9/16-way grids stay on sub to save bandwidth.
        Assert(PollingQuality.UseMainStream(PollingQuality.Auto, 1), "auto 1-way uses main");
        Assert(PollingQuality.UseMainStream(PollingQuality.Auto, 4), "auto 4-way uses main");
        Assert(!PollingQuality.UseMainStream(PollingQuality.Auto, 6), "auto 6-way stays sub");
        Assert(!PollingQuality.UseMainStream(PollingQuality.Auto, 9), "auto 9-way stays sub");
        Assert(!PollingQuality.UseMainStream(PollingQuality.Auto, 16), "auto 16-way stays sub");
        // Explicit choices apply to every page size.
        foreach (int ps in new[] { 1, 4, 6, 9, 16 })
        {
            Assert(PollingQuality.UseMainStream(PollingQuality.High, ps), $"high {ps}-way uses main");
            Assert(!PollingQuality.UseMainStream(PollingQuality.Low, ps), $"low {ps}-way stays sub");
        }
        Eq(PollingQuality.Auto, PollingQuality.Normalize(-1), "invalid quality normalized to auto");
        Eq(PollingQuality.Auto, PollingQuality.Normalize(99), "out-of-range quality normalized to auto");
        Eq(PollingQuality.High, PollingQuality.Normalize(1), "high quality kept");
        Eq(PollingQuality.Low, PollingQuality.Normalize(2), "low quality kept");
        // Old configs without the Quality property keep the default (auto).
        var old = System.Text.Json.JsonSerializer.Deserialize<PollPlan>("{\"Name\":\"旧方案\",\"PageSize\":4}");
        Assert(old != null && old.Quality == PollingQuality.Auto, "old plan without Quality defaults to auto");
        Eq(PollingQuality.Auto, new PollPlan().Quality, "new plan defaults to auto quality");
    }

    private static void TestCameraReorder()
    {
        var d1 = new DeviceConfig { Id = "dev1", Name = "NVR1" };
        d1.Cameras.Add(new CameraConfig { Id = "a", Order = 0 });
        d1.Cameras.Add(new CameraConfig { Id = "b", Order = 1 });
        d1.Cameras.Add(new CameraConfig { Id = "c", Order = 2 });
        var d2 = new DeviceConfig { Id = "dev2", Name = "NVR2" };
        d2.Cameras.Add(new CameraConfig { Id = "x", Order = 3 });
        d2.Cameras.Add(new CameraConfig { Id = "y", Order = 4 });
        var data = new AppData { Devices = new List<DeviceConfig> { d1, d2 } };
        string Order() => string.Join("", data.Devices.SelectMany(d => d.Cameras).OrderBy(c => c.Order).Select(c => c.Id));

        // Drag first tile onto the third tile's slot: lands third, target shifts up one.
        Assert(CameraReorder.MoveToSlot(data, "", "a", "c"), "reorder move forward");
        Eq("bcaxy", Order(), "drag first onto third slot");
        // Drag last-of-directory onto first tile: lands first.
        Assert(CameraReorder.MoveToSlot(data, "", "c", "b"), "reorder move backward");
        Eq("cbaxy", Order(), "drag later onto first slot");
        // Drag onto itself / unknown id is a no-op.
        Assert(!CameraReorder.MoveToSlot(data, "", "c", "c"), "self drop ignored");
        Assert(!CameraReorder.MoveToSlot(data, "", "c", "missing"), "unknown target ignored");
        Eq("cbaxy", Order(), "no-op drops keep order");

        // Only cameras inside a directory move; other directory slots stay in place.
        data.Groups.Add(new CameraGroup { Id = "g1", Name = "G1", CameraIds = new List<string> { "a", "b", "y" } });
        Assert(CameraReorder.MoveToSlot(data, "g1", "a", "y"), "group reorder");
        var inGroup = CameraSelection.CamerasInGroup(data, "g1").Select(c => c.Camera.Id).ToList();
        Eq("bya", string.Join("", inGroup), "group-relative order after drag");
        var all = data.Devices.SelectMany(d => d.Cameras).OrderBy(c => c.Order).Select(c => c.Id).ToList();
        Eq("c", all[0], "outside camera at first global slot preserved");
        Eq("x", all[3], "outside camera at later global slot preserved");
        Eq(5, all.Count, "all cameras preserved");
    }

    /// <summary>Mock Dahua CGI device: NVR with 3 channels; /onvif and /ISAPI answer 404.</summary>
    private static async Task TestMockDahua()
    {
        int port = GetFreePort();
        var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();

        var serverTask = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync(); }
                catch { break; }
                try
                {
                    string path = ctx.Request.Url!.AbsolutePath;
                    string query = ctx.Request.Url!.Query;
                    string resp = "";
                    if (path.Equals("/cgi-bin/magicBox.cgi", StringComparison.OrdinalIgnoreCase))
                    {
                        if (query.Contains("getDeviceType")) resp = "type=HCVR5108HS\n";
                        else if (query.Contains("getMachineName")) resp = "name=NVR-Unit\n";
                        else if (query.Contains("getSerialNo")) resp = "sn=SN-DH-1\n";
                        else if (query.Contains("getSoftwareVersion")) resp = "version=4.001\n";
                        else { ctx.Response.StatusCode = 404; ctx.Response.Close(); continue; }
                    }
                    else if (path.Equals("/cgi-bin/configManager.cgi", StringComparison.OrdinalIgnoreCase) && query.Contains("ChannelTitle"))
                    {
                        resp = "table.ChannelTitle[0].Name=前门\ntable.ChannelTitle[1].Name=后门\ntable.ChannelTitle[2].Name=停车场\n";
                    }
                    else
                    {
                        ctx.Response.StatusCode = 404;
                        ctx.Response.Close();
                        continue;
                    }
                    var bytes = Encoding.UTF8.GetBytes(resp);
                    ctx.Response.ContentType = "text/plain; charset=utf-8";
                    ctx.Response.ContentLength64 = bytes.Length;
                    await ctx.Response.OutputStream.WriteAsync(bytes);
                    ctx.Response.Close();
                }
                catch
                {
                    try { ctx.Response.Abort(); } catch { }
                }
            }
        });

        try
        {
            // --- DahuaClient directly (simulates Digest/proxy auth accepted by the mock) ---
            using (var dc = new DahuaClient("127.0.0.1", port, 554, false, "admin", "pw"))
            {
                var info = await dc.GetDeviceInfoAsync();
                Eq("HCVR5108HS", info.DeviceType, "dahua device type");
                Eq("NVR-Unit", info.DeviceName, "dahua device name");
                Eq("SN-DH-1", info.SerialNumber, "dahua serial");
                Eq("4.001", info.SoftwareVersion, "dahua version");

                var channels = await dc.GetChannelsAsync();
                Eq(3, channels.Count, "dahua channel count");
                Eq("前门", channels[0].Name, "channel 1 name");
                Eq("停车场", channels[2].Name, "channel 3 name");
                Eq("rtsp://127.0.0.1:554/cam/realmonitor?channel=1&subtype=0", channels[0].MainUri, "channel 1 main");
                Eq("rtsp://127.0.0.1:554/cam/realmonitor?channel=1&subtype=1", channels[0].SubUri, "channel 1 sub");
                Eq("rtsp://127.0.0.1:554/cam/realmonitor?channel=3&subtype=0", channels[2].MainUri, "channel 3 main");
            }

            // --- DeviceConnector explicit dahua mode ---
            var dev = new DeviceConfig { Name = "MockDahua", Host = "127.0.0.1", HttpPort = port, RtspPort = 554, Username = "admin", Mode = "dahua" };
            var r = await DeviceConnector.ProbeAsync(dev, "pw", default, 5);
            Eq("dahua", r.ModeUsed, "dahua mode used");
            Eq("Dahua", r.Manufacturer, "dahua manufacturer");
            Assert(r.Model.Contains("HCVR5108HS"), "dahua model: " + r.Model);
            Eq("nvr", r.Kind, "dahua nvr kind");
            Eq(3, r.Cameras.Count, "dahua camera count");
            Eq("后门", r.Cameras[1].Name, "dahua camera 2 name");
            Eq("rtsp://127.0.0.1:554/cam/realmonitor?channel=2&subtype=0", r.Cameras[1].MainUri, "dahua camera 2 main");
            Eq("3", r.Cameras[2].ProfileToken, "dahua profile token = channel");

            // --- ONVIF fails, ISAPI fails -> automatic Dahua CGI fallback ---
            var devAuto = new DeviceConfig { Name = "MockDahuaAuto", Host = "127.0.0.1", HttpPort = port, RtspPort = 554, Username = "admin", Mode = "onvif" };
            var r2 = await DeviceConnector.ProbeAsync(devAuto, "pw", default, 4);
            Eq("dahua", r2.ModeUsed, "dahua fallback mode");
            Assert(r2.Note.Contains("CGI"), "dahua fallback note: " + r2.Note);
            Eq(3, r2.Cameras.Count, "dahua fallback cameras");

            // --- subnet scanner against the Dahua mock ---
            var scan = await SubnetScanner.ScanHostAsync("127.0.0.1", new[] { port }, "", "", 450, CancellationToken.None);
            Assert(scan != null && scan.Dahua, "scanner detects Dahua CGI");
            Assert(!scan!.Onvif && !scan.Isapi, "scanner should not report ONVIF/ISAPI");
            Eq("dahua", scan.Protocol, "scanner dahua protocol");
            Eq("HCVR5108HS", scan.Model, "scanner model from magicBox");

            var scanAuth = await SubnetScanner.ScanHostAsync("127.0.0.1", new[] { port }, "admin", "pw", 450, CancellationToken.None);
            Assert(scanAuth != null && scanAuth.AuthOk, "scanner dahua credentialed probe");
            Eq("dahua", scanAuth!.Protocol, "scanner dahua protocol with creds");
            Eq(3, scanAuth.Channels, "scanner dahua channels");
            Eq("nvr", scanAuth.Kind, "scanner dahua kind");
            Eq("Dahua", scanAuth.Manufacturer, "scanner dahua manufacturer");
        }
        finally
        {
            try { listener.Stop(); listener.Close(); } catch { }
            try { await serverTask; } catch { }
        }
    }

    // ------------------------------------------------------------------
    private static async Task TestIntegrationAsync(string? mediamtxPath)
    {
        var ffmpeg = ToolLocator.FindFfmpeg(null);
        var ffprobe = ToolLocator.FindFfprobe(ffmpeg);
        Assert(ffmpeg != null, "ffmpeg not found in PATH");
        Assert(ffprobe != null, "ffprobe not found in PATH");
        Assert(!string.IsNullOrEmpty(mediamtxPath) && File.Exists(mediamtxPath), "mediamtx.exe not provided (--mediamtx)");

        int rtspPort = GetFreePort();
        string work = Path.Combine(Path.GetTempPath(), "opennvr-it-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        var mtxConfig = Path.Combine(work, "mediamtx.yml");
        File.WriteAllText(mtxConfig, $"""
            logLevel: warn
            api: false
            rtsp: true
            rtspTransports: [tcp]
            rtspAddress: 127.0.0.1:{rtspPort}
            rtmp: false
            hls: false
            webrtc: false
            srt: false
            paths:
              all_others:
            """);

        Process? mtx = null, pub = null;
        try
        {
            mtx = Process.Start(new ProcessStartInfo
            {
                FileName = mediamtxPath!,
                ArgumentList = { mtxConfig },
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = work
            });
            await Task.Delay(1500);
            Assert(mtx != null && !mtx.HasExited, "mediamtx exited early");

            var url = $"rtsp://127.0.0.1:{rtspPort}/test";
            var psi = new ProcessStartInfo
            {
                FileName = ffmpeg!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var a in new[]
                     {
                         "-hide_banner", "-loglevel", "error", "-re",
                         "-f", "lavfi", "-i", "testsrc=size=640x360:rate=15",
                         "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=44100",
                         "-c:v", "libx264", "-preset", "ultrafast", "-tune", "zerolatency", "-pix_fmt", "yuv420p", "-g", "15",
                         "-c:a", "aac", "-f", "rtsp", "-rtsp_transport", "tcp", url
                     })
                psi.ArgumentList.Add(a);
            pub = Process.Start(psi);
            await Task.Delay(3000);
            Assert(pub != null && !pub.HasExited, "ffmpeg publisher exited early");

            // ---- RecordingService ----
            // SegmentSeconds is clamped to 10 s minimum; the segment muxer splits on keyframes,
            // so the first segment can be shorter than the nominal length (the cut lands on the
            // next keyframe after the 10 s mark). Wait until ffmpeg has actually started the 2nd file.
            var root = Path.Combine(work, "rec");
            using var svc = new RecordingService { FfmpegPath = ffmpeg!, Root = root, SegmentSeconds = 10 };
            var cam = new CameraConfig { Id = "cam0001", Name = "测试摄像头", RecordFolder = "cam_test" };
            var states = new List<string>();
            svc.Changed += () => { lock (states) states.Add("changed"); };
            svc.Start(cam, url);
            var camDir = Path.Combine(root, "cam_test");
            var waitSeg = Stopwatch.StartNew();
            while (waitSeg.Elapsed < TimeSpan.FromSeconds(30))
            {
                await Task.Delay(500);
                if (Directory.Exists(camDir) && Directory.GetFiles(camDir, "*.mkv").Length >= 2) break;
            }
            await Task.Delay(1500);
            Assert(svc.IsRecording(cam.Id), "should still be recording");
            await svc.StopAsync(cam.Id);
            Assert(!svc.IsRecording(cam.Id), "stopped");

            var files = Directory.GetFiles(camDir, "*.mkv");
            Assert(files.Length >= 2, $"expected >=2 segments, got {files.Length}");
            Assert(files.All(f => new FileInfo(f).Length > 1000), "segment files empty");

            var cat = new RecordingCatalog(root);
            var items = cat.Scan();
            Assert(items.Count == files.Length, "catalog count equals files");
            bool changed = await cat.FillDurationsAsync(items, ffprobe!);
            Assert(changed, "durations filled");
            // The very first segment may be a partial keyframe slice; every other one must be full.
            foreach (var it in items) Assert(it.DurationSeconds > 0.2, "segment duration too short: " + it.Path);
            var fullSegments = items.Where(i => i.DurationSeconds > 5).ToList();
            Assert(fullSegments.Count >= 1, "expected at least one full segment");
            double total = items.Sum(i => i.DurationSeconds);
            Assert(total >= 6, "total recorded duration too short: " + total);

            // ---- ExportService (clip 1s from a full segment) ----
            var src = fullSegments.OrderBy(i => i.StartTime).First().Path;
            var clip = Path.Combine(work, "clip.mp4");
            await ExportService.ExportClipAsync(ffmpeg!, ffprobe!, src, 0, 1, clip);
            Assert(File.Exists(clip) && new FileInfo(clip).Length > 1000, "clip not created");
            var clipDur = await Ffprobe.GetDurationAsync(ffprobe!, clip);
            Assert(clipDur > 0.4 && clipDur < 2.5, "clip duration unexpected: " + clipDur);

            // ---- SaveCopy ----
            var copy = Path.Combine(work, "copy.mkv");
            await ExportService.SaveCopyAsync(src, copy);
            Assert(File.Exists(copy) && new FileInfo(copy).Length == new FileInfo(src).Length, "copy mismatch");

            // ---- Retention (fresh files skipped, then age purge works) ----
            Eq(0, RetentionService.Purge(root, 1, 0), "fresh recordings should be skipped");
            foreach (var f in files) File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-30));
            int deleted = RetentionService.Purge(root, 7, 0);
            Eq(files.Length, deleted, "age purge after backdating");
            Eq(0, Directory.GetFiles(Path.Combine(root, "cam_test"), "*.mkv").Length, "files deleted");
        }
        finally
        {
            try { if (pub != null && !pub.HasExited) pub.Kill(true); } catch { }
            try { if (mtx != null && !mtx.HasExited) mtx.Kill(true); } catch { }
            await Task.Delay(300);
            try { Directory.Delete(work, true); } catch { }
        }
    }
}
