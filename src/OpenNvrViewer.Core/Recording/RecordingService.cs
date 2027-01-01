using System.Diagnostics;
using OpenNvrViewer.Core.Util;

namespace OpenNvrViewer.Core.Recording;

/// <summary>
/// Records RTSP streams to disk with ffmpeg (-c copy, no re-encode) using the segment muxer.
/// One ffmpeg process per camera; restarts automatically after failures with backoff.
/// </summary>
public sealed class RecordingService : IDisposable
{
    private sealed class Job
    {
        public required CameraConfig Camera;
        public required string RtspUrl;
        public string OutputDir = "";
        public Process? Process;
        public CancellationTokenSource Cts = new();
        public string LastError = "";
        public DateTime StartedAt;
        public Task? Loop;
        public bool Stopping;
    }

    private readonly object _lock = new();
    private readonly Dictionary<string, Job> _jobs = new();
    private string _ffmpeg = "";
    private string _root = "";

    /// <summary>Raised (from any thread) when recording state changes.</summary>
    public event Action? Changed;

    public string FfmpegPath
    {
        get { lock (_lock) return _ffmpeg; }
        set { lock (_lock) _ffmpeg = value ?? ""; }
    }

    public string Root
    {
        get { lock (_lock) return _root; }
        set { lock (_lock) _root = value ?? ""; }
    }

    private int _segmentSeconds = 600;
    public int SegmentSeconds
    {
        get => Volatile.Read(ref _segmentSeconds);
        set => Volatile.Write(ref _segmentSeconds, Math.Clamp(value, 10, 7200));
    }

    public bool IsRecording(string cameraId)
    {
        lock (_lock) return _jobs.ContainsKey(cameraId);
    }

    public string GetLastError(string cameraId)
    {
        lock (_lock) return _jobs.TryGetValue(cameraId, out var j) ? j.LastError : "";
    }

    public List<string> ActiveCameraIds
    {
        get { lock (_lock) return _jobs.Keys.ToList(); }
    }

    /// <summary>Start recording a camera. Throws with a user-readable message on configuration errors.</summary>
    public void Start(CameraConfig camera, string rtspUrlWithCredentials)
    {
        string ffmpeg, root;
        lock (_lock) { ffmpeg = _ffmpeg; root = _root; }

        if (string.IsNullOrWhiteSpace(ffmpeg) || !File.Exists(ffmpeg))
            throw new InvalidOperationException("未找到 ffmpeg.exe，请先在「设置」中指定 FFmpeg 路径");
        if (string.IsNullOrWhiteSpace(root))
            throw new InvalidOperationException("未设置录像保存目录");
        if (!RtspUrl.LooksLikeRtsp(rtspUrlWithCredentials))
            throw new InvalidOperationException("该摄像头没有可用的 RTSP 码流地址");
        if (string.IsNullOrEmpty(camera.RecordFolder)) camera.RecordFolder = SettingsStore.MakeRecordFolder(camera);
        var outputDir = Path.Combine(root, camera.RecordFolder);

        lock (_lock)
        {
            if (_jobs.ContainsKey(camera.Id)) return;
        }

        // If a previous instance crashed or was force-killed, its ffmpeg child may still be writing
        // into this folder. Clean it up so two processes never record the same camera at once.
        KillOrphanedFfmpeg(outputDir);

        lock (_lock)
        {
            if (_jobs.ContainsKey(camera.Id)) return;
            var job = new Job
            {
                Camera = camera,
                RtspUrl = rtspUrlWithCredentials,
                OutputDir = outputDir
            };
            _jobs[camera.Id] = job;
            Directory.CreateDirectory(job.OutputDir);
            job.Loop = Task.Run(() => SuperviseAsync(job));
        }
        Changed?.Invoke();
    }

    /// <summary>Kill stale ffmpeg recording processes (from a crashed instance) writing into the given folder.</summary>
    private void KillOrphanedFfmpeg(string outputDir)
    {
        HashSet<int> active = new();
        lock (_lock)
        {
            foreach (var j in _jobs.Values)
            {
                try { if (j.Process != null && !j.Process.HasExited) active.Add(j.Process.Id); } catch { }
            }
        }
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(
                "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'ffmpeg.exe'");
            foreach (System.Management.ManagementBaseObject mo in searcher.Get())
            {
                var cmd = mo["CommandLine"] as string;
                if (string.IsNullOrEmpty(cmd)) continue;
                if (!cmd.Contains("-f segment", StringComparison.OrdinalIgnoreCase)) continue;
                if (!cmd.Contains(outputDir, StringComparison.OrdinalIgnoreCase)) continue;
                int pid = Convert.ToInt32(mo["ProcessId"]);
                if (pid == Environment.ProcessId || active.Contains(pid)) continue;
                try { using var p = Process.GetProcessById(pid); p.Kill(true); } catch { }
            }
        }
        catch
        {
            // WMI unavailable: ignore, stale process will simply be left alone
        }
    }

    public async Task StopAsync(string cameraId)
    {
        Job? job;
        lock (_lock)
        {
            if (!_jobs.TryGetValue(cameraId, out job)) return;
            job.Stopping = true;
        }

        try
        {
            var proc = job.Process;
            if (proc != null && !proc.HasExited)
            {
                try
                {
                    await proc.StandardInput.WriteLineAsync("q").ConfigureAwait(false);
                    await proc.StandardInput.FlushAsync().ConfigureAwait(false);
                }
                catch
                {
                    // stdin may already be closed
                }
                try
                {
                    using var cts = new CancellationTokenSource(4000);
                    await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                }
                catch
                {
                    // will be killed below
                }
            }
        }
        finally
        {
            try { job.Cts.Cancel(); } catch { }
            try { if (job.Loop != null) await job.Loop.ConfigureAwait(false); } catch { }
            lock (_lock) _jobs.Remove(cameraId);
            job.Cts.Dispose();
            Changed?.Invoke();
        }
    }

    public async Task StopAllAsync()
    {
        List<string> ids;
        lock (_lock) ids = _jobs.Keys.ToList();
        foreach (var id in ids) await StopAsync(id).ConfigureAwait(false);
    }

    private async Task SuperviseAsync(Job job)
    {
        int failures = 0;
        while (!job.Cts.IsCancellationRequested)
        {
            var pattern = Path.Combine(job.OutputDir, "%Y%m%d_%H%M%S.mkv");
            var psi = new ProcessStartInfo
            {
                FileName = FfmpegPath,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var a in new[]
                     {
                         "-hide_banner", "-loglevel", "error",
                         "-rtsp_transport", "tcp",
                         "-i", job.RtspUrl,
                         "-map", "0:v:0", "-map", "0:a:0?",
                         "-c", "copy",
                         "-f", "segment",
                         "-segment_time", SegmentSeconds.ToString(),
                         "-reset_timestamps", "1",
                         "-strftime", "1",
                         pattern
                     })
            {
                psi.ArgumentList.Add(a);
            }

            Process? p = null;
            try
            {
                p = new Process { StartInfo = psi };
                if (!p.Start()) throw new InvalidOperationException("ffmpeg 启动失败");
                job.Process = p;
                job.StartedAt = DateTime.Now;
                job.LastError = "";
                Changed?.Invoke();

                var errStream = p.StandardError;
                _ = p.StandardOutput.ReadToEndAsync();
                var errReader = Task.Run(async () =>
                {
                    try
                    {
                        while (await errStream.ReadLineAsync().ConfigureAwait(false) is { } line)
                        {
                            if (!string.IsNullOrWhiteSpace(line)) job.LastError = line.Trim();
                        }
                    }
                    catch { }
                });

                try
                {
                    await p.WaitForExitAsync(job.Cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // stopping: fall through to cleanup
                }
            }
            catch (Exception ex)
            {
                job.LastError = ex.Message;
            }
            finally
            {
                if (p != null)
                {
                    try { if (!p.HasExited) p.Kill(true); } catch { }
                    try { p.Dispose(); } catch { }
                }
                job.Process = null;
                Changed?.Invoke();
            }

            if (job.Cts.IsCancellationRequested || job.Stopping) break;

            failures++;
            try
            {
                await Task.Delay(Math.Min(30000, 3000 * failures), job.Cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public void Dispose()
    {
        try
        {
            StopAllAsync().GetAwaiter().GetResult();
        }
        catch
        {
            // best effort on shutdown
        }
    }
}
