using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using OpenNvrViewer.Core;

namespace OpenNvrViewer.Services;

/// <summary>
/// Stages and applies a downloaded update. Applying exits the running app; a short PowerShell
/// helper waits for the process to exit, copies the staged files over the install folder
/// (without deleting user data), then relaunches the exe.
/// </summary>
public static class UpdateInstaller
{
    public static string UpdatesRoot => Path.Combine(AppState.Store.DataDir, "updates");

    public static string StageDir(string version) => Path.Combine(UpdatesRoot, version, "stage");

    public static string ZipPath(string version) => Path.Combine(UpdatesRoot, version, $"OpenNvrViewer-{version}-win-x64.zip");

    public static void EnsureWritable(string installDir)
    {
        try
        {
            Directory.CreateDirectory(installDir);
            var probe = Path.Combine(installDir, ".open-nvr-update-test");
            File.WriteAllText(probe, "test");
            File.Delete(probe);
        }
        catch (Exception ex)
        {
            throw new UpdateCheckException("安装目录不可写，请把程序放到可写目录，或以管理员身份运行后再更新（" + ex.Message + "）");
        }
    }

    public static void LaunchHelper(UpdateInfo info, string stageDir)
    {
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
            exePath = Path.Combine(AppContext.BaseDirectory, "OpenNvrViewer.exe");
        var installDir = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        EnsureWritable(installDir);
        if (!File.Exists(Path.Combine(stageDir, "OpenNvrViewer.exe")))
            throw new UpdateCheckException("更新暂存文件不完整，请重新检测更新");

        Directory.CreateDirectory(UpdatesRoot);
        var scriptPath = Path.Combine(UpdatesRoot, "apply-update.ps1");
        var jobPath = Path.Combine(UpdatesRoot, "update-job.json");
        var logPath = Path.Combine(UpdatesRoot, "update.log");
        File.WriteAllText(scriptPath, HelperScript, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var args = new List<string>();
        if (!string.IsNullOrWhiteSpace(AppState.Store.DataDir))
        {
            args.Add("--data-dir");
            args.Add(Path.GetFullPath(AppState.Store.DataDir));
        }
        var job = new UpdateJob
        {
            Pid = Environment.ProcessId,
            Stage = Path.GetFullPath(stageDir),
            Dest = installDir,
            Exe = exePath,
            Args = args,
            Log = logPath
        };
        File.WriteAllText(jobPath, JsonSerializer.Serialize(job), new UTF8Encoding(false));

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\" -JobPath \"{jobPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = UpdatesRoot
        };
        var proc = Process.Start(psi) ?? throw new UpdateCheckException("无法启动更新程序");
        _ = proc;
    }

    private sealed class UpdateJob
    {
        public int Pid { get; set; }
        public string Stage { get; set; } = "";
        public string Dest { get; set; } = "";
        public string Exe { get; set; } = "";
        public List<string> Args { get; set; } = new();
        public string Log { get; set; } = "";
    }

    private const string HelperScript = """
param(
    [Parameter(Mandatory=$true)][string]$JobPath
)
$ErrorActionPreference = 'Stop'
$script:LogPath = ''
function Write-Log([string]$msg) {
    if ($script:LogPath) {
        try { Add-Content -LiteralPath $script:LogPath -Value ("[" + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + "] " + $msg) -Encoding UTF8 } catch { }
    }
}
$job = $null
try {
    $job = Get-Content -LiteralPath $JobPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $script:LogPath = [string]$job.log
    Write-Log ("waiting for pid " + $job.pid)
    $deadline = (Get-Date).AddSeconds(90)
    while ((Get-Process -Id ([int]$job.pid) -ErrorAction SilentlyContinue) -and ((Get-Date) -lt $deadline)) {
        Start-Sleep -Milliseconds 300
    }
    Write-Log ("copy " + $job.stage + " -> " + $job.dest)
    $rc = 0
    if (Get-Command robocopy.exe -ErrorAction SilentlyContinue) {
        & robocopy.exe $job.stage $job.dest /E /COPY:DAT /R:3 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
        $rc = $LASTEXITCODE
    } else {
        Copy-Item -Path (Join-Path $job.stage '*') -Destination $job.dest -Recurse -Force
    }
    if ($rc -ge 8) { throw ("robocopy failed with exit code " + $rc) }
    if (-not (Test-Path -LiteralPath $job.exe)) { throw ("target exe missing: " + $job.exe) }
    Write-Log "copy ok"
} catch {
    Write-Log ("update failed: " + $_.Exception.Message)
    try { Set-Content -LiteralPath (Join-Path $env:TEMP 'OpenNvrViewer-update-error.txt') -Value $_.Exception.Message -Encoding UTF8 } catch { }
}
try {
    if ($job -and (Test-Path -LiteralPath $job.exe)) {
        $argLine = ''
        if ($job.args) {
            $parts = @()
            foreach ($a in @($job.args)) {
                $s = [string]$a
                if ($s -match '[\s"]') { $parts += ('"' + ($s -replace '"', '\"') + '"') } else { $parts += $s }
            }
            $argLine = ($parts -join ' ')
        }
        if ($argLine) { Start-Process -FilePath $job.exe -ArgumentList $argLine }
        else { Start-Process -FilePath $job.exe }
        Write-Log "restarted"
        # Remove the downloaded package + staging folder after restart; retry in case a
        # scanner or the old process still holds a handle for a moment.
        Start-Sleep -Milliseconds 1200
        $verDir = Split-Path -Parent $job.stage
        for ($i = 0; $i -lt 6; $i++) {
            try {
                if (Test-Path -LiteralPath $verDir) {
                    Remove-Item -LiteralPath $verDir -Recurse -Force -ErrorAction Stop
                }
                Write-Log "cleanup ok"
                break
            } catch {
                Write-Log ("cleanup retry " + ($i + 1) + ": " + $_.Exception.Message)
                Start-Sleep -Milliseconds 900
            }
        }
    }
} catch {
    Write-Log ("restart failed: " + $_.Exception.Message)
}
""";
}
