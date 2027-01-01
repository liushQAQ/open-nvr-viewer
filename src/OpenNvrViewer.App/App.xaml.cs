using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace OpenNvrViewer;

public partial class App : Application
{
    private Mutex? _mutex;
    private string? _resolvedDataDir;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnMainWindowClose;

        string? dataDir = null;
        bool startMinimized = false;
        for (int i = 0; i < e.Args.Length; i++)
        {
            if (e.Args[i] == "--data-dir" && i + 1 < e.Args.Length) dataDir = e.Args[++i];
            else if (e.Args[i] == "--minimized") startMinimized = true;
        }
        _resolvedDataDir = dataDir;

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            LogCrash("AppDomain", args.ExceptionObject as Exception);

        _mutex = new Mutex(true, "Local\\OpenNvrViewer.SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show(Strings.T("app.title") + " 已经在运行。", Strings.T("app.title"),
                MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnUnhandled;

        try
        {
            AppState.Init(dataDir);
            _resolvedDataDir = AppState.Store.DataDir;
            var mw = new MainWindow(AppState.Store);
            MainWindow = mw;
            mw.Show();
            if (startMinimized) mw.HideToTray();
        }
        catch (Exception ex)
        {
            LogCrash("Startup", ex);
            MessageBox.Show("启动失败：" + ex.Message, Strings.T("app.title"), MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        }
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogCrash("Dispatcher", e.Exception);
        try
        {
            AppState.Toast("异常：" + e.Exception.Message);
        }
        catch { }
        e.Handled = true;
    }

    /// <summary>Append unexpected errors to crash.log inside the data directory (local only, never uploaded).</summary>
    private void LogCrash(string source, Exception? ex)
    {
        if (ex == null) return;
        try
        {
            var dir = AppState.Store?.DataDir;
            if (string.IsNullOrEmpty(dir)) dir = _resolvedDataDir;
            if (string.IsNullOrEmpty(dir))
            {
                var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrWhiteSpace(root)) return;
                dir = Path.Combine(root, "OpenNvrViewer");
            }
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {source}: {ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // logging must never throw
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { AppState.Recorder?.Dispose(); } catch { }
        VlcEngine.Shutdown();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
