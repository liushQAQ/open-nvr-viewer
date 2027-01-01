using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using OpenNvrViewer.Core;

namespace OpenNvrViewer.Services;

public enum UpdateState
{
    Idle,
    Checking,
    UpToDate,
    Available,
    Downloading,
    Ready,
    Installing,
    Error
}

/// <summary>
/// App-wide update state: checks the public version.json, optionally auto-downloads and
/// verifies the new package in the background, then hands off to the PowerShell helper.
/// </summary>
public sealed class AppUpdater
{
    public static AppUpdater Instance { get; } = new();

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _checkGate = new(1, 1);
    private readonly object _sync = new();
    private readonly string _currentVersion;
    private Task? _downloadTask;
    private string _preparedVersion = "";

    public UpdateState State { get; private set; } = UpdateState.Idle;
    public UpdateInfo? Latest { get; private set; }
    public double Progress { get; private set; }
    public string StatusText { get; private set; } = "";

    public string CurrentVersion => _currentVersion;
    public bool HasUpdate => Latest != null && UpdateChecker.IsNewer(Latest.Version, _currentVersion);

    public event Action? Changed;

    private AppUpdater()
    {
        _currentVersion = ResolveCurrentVersion();
        _http = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All
        })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    private static string ResolveCurrentVersion()
    {
        var v = typeof(AppUpdater).Assembly.GetName().Version;
        if (v == null) return "0";
        var s = $"{v.Major}.{v.Minor}.{v.Build}";
        if (v.Revision > 0) s += $".{v.Revision}";
        return s;
    }

    public List<string> BuildManifestUrls()
    {
        var urls = new List<string>();
        var custom = (AppState.Settings.UpdateManifestUrl ?? "").Trim();
        if (custom.Length > 0) urls.Add(custom);
        urls.AddRange(UpdateChecker.DefaultManifestUrls);
        return urls;
    }

    /// <summary>Fetch the manifest; when a newer version exists optionally starts downloading it.</summary>
    public async Task<UpdateInfo?> CheckAsync()
    {
        if (!await _checkGate.WaitAsync(0)) return Latest;
        try
        {
            State = UpdateState.Checking;
            StatusText = Strings.T("set.checking");
            Progress = 0;
            FireChanged();

            var info = await UpdateChecker.FetchLatestAsync(_http, BuildManifestUrls());
            if (UpdateChecker.IsNewer(info.Version, _currentVersion))
            {
                lock (_sync)
                {
                    Latest = info;
                    State = UpdateState.Available;
                    StatusText = Strings.T("set.available", info.Version, _currentVersion);
                }
                FireChanged();
                if (AppState.Settings.AutoDownloadUpdate)
                    _ = SafeStartDownloadAsync();
                return info;
            }

            lock (_sync)
            {
                Latest = null;
                State = UpdateState.UpToDate;
                StatusText = Strings.T("set.upToDate", _currentVersion);
            }
            FireChanged();
            return null;
        }
        catch (Exception ex)
        {
            lock (_sync)
            {
                State = UpdateState.Error;
                StatusText = Strings.T("set.checkFailed", ex.Message);
            }
            FireChanged();
            throw;
        }
        finally
        {
            _checkGate.Release();
        }
    }

    private async Task SafeStartDownloadAsync()
    {
        try { await EnsureDownloadedAsync(); }
        catch { /* state + status already updated */ }
    }

    public Task EnsureDownloadedAsync()
    {
        lock (_sync)
        {
            if (Latest == null) throw new UpdateCheckException("尚未检测到新版本");
            if (State == UpdateState.Ready && _preparedVersion == Latest.Version) return Task.CompletedTask;
            if (_downloadTask != null && !_downloadTask.IsCompleted) return _downloadTask;
            _downloadTask = DownloadCoreAsync(Latest);
            return _downloadTask;
        }
    }

    private async Task DownloadCoreAsync(UpdateInfo info)
    {
        lock (_sync)
        {
            State = UpdateState.Downloading;
            Progress = 0;
            StatusText = Strings.T("set.downloading", info.Version, 0);
        }
        FireChanged();
        try
        {
            var dir = Path.Combine(UpdateInstaller.UpdatesRoot, info.Version);
            Directory.CreateDirectory(dir);
            var zipPath = UpdateInstaller.ZipPath(info.Version);
            var progress = new Progress<double>(p =>
            {
                var pct = (int)Math.Round(Math.Clamp(p, 0, 1) * 100);
                lock (_sync)
                {
                    Progress = p;
                    StatusText = Strings.T("set.downloading", info.Version, pct);
                }
                FireChanged();
            });
            await UpdateChecker.DownloadVerifiedAsync(_http, info.CandidateUrls, zipPath, info.Sha256, progress);

            var stageDir = UpdateInstaller.StageDir(info.Version);
            await Task.Run(() => UpdateChecker.ExtractPackage(zipPath, info.Sha256, stageDir));
            // Package is verified and extracted; drop the zip so only the staged files remain.
            try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }

            lock (_sync)
            {
                _preparedVersion = info.Version;
                Progress = 1;
                State = UpdateState.Ready;
                StatusText = Strings.T("set.ready", info.Version);
            }
            FireChanged();
        }
        catch (Exception ex)
        {
            lock (_sync)
            {
                if (State != UpdateState.Error)
                {
                    State = UpdateState.Error;
                    StatusText = Strings.T("set.updateFailed", ex.Message);
                }
            }
            FireChanged();
            throw;
        }
    }

    /// <summary>Ensure the update is downloaded and verified, then launch the replace-and-restart helper.</summary>
    public async Task InstallAndRestartAsync()
    {
        var info = Latest;
        if (info == null) throw new UpdateCheckException("尚未检测到新版本");
        if (State != UpdateState.Ready) await EnsureDownloadedAsync();
        lock (_sync)
        {
            State = UpdateState.Installing;
            StatusText = Strings.T("set.installing");
        }
        FireChanged();
        try
        {
            UpdateInstaller.LaunchHelper(info, UpdateInstaller.StageDir(info.Version));
        }
        catch (Exception ex)
        {
            lock (_sync)
            {
                State = UpdateState.Error;
                StatusText = Strings.T("set.updateFailed", ex.Message);
            }
            FireChanged();
            throw;
        }
    }

    public void OpenReleasePage()
    {
        var page = Latest?.ReleasePage ?? UpdateChecker.DefaultReleasePage;
        try { Process.Start(new ProcessStartInfo { FileName = page, UseShellExecute = true }); }
        catch { }
    }

    private void FireChanged()
    {
        var app = System.Windows.Application.Current;
        if (app != null && !app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(new Action(() => Changed?.Invoke()));
            return;
        }
        Changed?.Invoke();
    }
}
