using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using OpenNvrViewer.Services;

namespace OpenNvrViewer.Views;

/// <summary>Settings: snapshot folder, playback limits, system integration, language. (Live viewing only – no recording.)</summary>
public sealed class SettingsPage : UserControl, IPage
{
    private readonly ComboBox _cmbLang = new();
    private readonly TextBox _tbSnap = new();
    private readonly TextBox _tbVolume = new();
    private readonly TextBox _tbMaxLive = new();
    private readonly CheckBox _chkAutostart = new() { Content = Strings.T("set.autostart") };
    private readonly CheckBox _chkTopmost = new() { Content = Strings.T("set.topmost") };
    private readonly CheckBox _chkTray = new() { Content = Strings.T("set.tray") };
    private readonly CheckBox _chkSub = new() { Content = Strings.T("set.preferSub") };
    private readonly CheckBox _chkAutoMain = new() { Content = Strings.T("set.autoMain") };
    private readonly CheckBox _chkAutoCheck = new() { Content = Strings.T("set.autoCheck") };
    private readonly CheckBox _chkAutoDownload = new() { Content = Strings.T("set.autoDownload") };
    private readonly TextBox _tbUpdateManifest = new();
    private readonly TextBlock _updateStatus = new();
    private readonly ProgressBar _updateProgress = new();
    private readonly Button _btnCheckUpdate;
    private readonly Button _btnInstallUpdate;
    private readonly Button _btnUpdatePage;
    private readonly TextBlock _saved = new();
    private bool _loading;

    public SettingsPage()
    {
        var panel = new StackPanel { Margin = new Thickness(20, 16, 20, 20), MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left };
        var scroll = new ScrollViewer
        {
            Content = panel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Content = scroll;

        // ---------- language ----------
        panel.Children.Add(SectionTitle(Strings.T("set.language")));
        _cmbLang.Width = 200;
        _cmbLang.Items.Add(new ComboBoxItem { Content = "中文", Tag = "zh" });
        _cmbLang.Items.Add(new ComboBoxItem { Content = "English", Tag = "en" });
        var langRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        langRow.Children.Add(_cmbLang);
        panel.Children.Add(langRow);

        // ---------- storage (snapshots only) ----------
        panel.Children.Add(SectionTitle(Strings.T("set.storage")));

        var snapPanel = DirPicker(_tbSnap, () => PickFolder(_tbSnap));
        panel.Children.Add(Field(Strings.T("set.snapshotDir"), snapPanel));

        var dirButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        var btnOpenSnap = Ui.Btn(Strings.T("set.openSnap"));
        btnOpenSnap.Click += (_, _) => OpenFolder(AppState.SnapshotFolder);
        dirButtons.Children.Add(btnOpenSnap);
        panel.Children.Add(dirButtons);

        // ---------- system ----------
        panel.Children.Add(SectionTitle(Strings.T("set.system")));
        foreach (var c in new[] { _chkAutostart, _chkTopmost, _chkTray, _chkSub, _chkAutoMain })
        {
            c.Margin = new Thickness(0, 0, 0, 8);
            panel.Children.Add(c);
        }

        var hotkey = Ui.Txt(Strings.T("set.hotkey", "Ctrl + Alt + K"), 12, "MutedBrush");
        hotkey.Margin = new Thickness(0, 0, 0, 12);
        panel.Children.Add(hotkey);

        _tbVolume.Width = 100;
        _tbVolume.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(Field(Strings.T("set.volume"), _tbVolume));

        _tbMaxLive.Width = 100;
        _tbMaxLive.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(Field(Strings.T("set.maxLive"), _tbMaxLive));

        // ---------- save ----------
        var saveRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var btnSave = Ui.Btn(Strings.T("set.save"), "AccentButton");
        btnSave.Padding = new Thickness(18, 7, 18, 7);
        btnSave.Click += (_, _) => Save();
        _saved.Margin = new Thickness(12, 0, 0, 0);
        _saved.Foreground = Ui.Res("OkBrush");
        saveRow.Children.Add(btnSave);
        saveRow.Children.Add(_saved);
        panel.Children.Add(saveRow);

        // ---------- software updates ----------
        panel.Children.Add(SectionTitle(Strings.T("set.update")));
        var currentVersion = Ui.Txt(Strings.T("set.currentVersion", AppUpdater.Instance.CurrentVersion), 12, "MutedBrush");
        currentVersion.Margin = new Thickness(0, 0, 0, 10);
        panel.Children.Add(currentVersion);

        foreach (var c in new[] { _chkAutoCheck, _chkAutoDownload })
        {
            c.Margin = new Thickness(0, 0, 0, 8);
            panel.Children.Add(c);
        }
        _chkAutoCheck.Checked += (_, _) => SaveUpdatePrefs();
        _chkAutoCheck.Unchecked += (_, _) => SaveUpdatePrefs();
        _chkAutoDownload.Checked += (_, _) => SaveUpdatePrefs();
        _chkAutoDownload.Unchecked += (_, _) => SaveUpdatePrefs();

        _tbUpdateManifest.Margin = new Thickness(0, 0, 0, 10);
        panel.Children.Add(Field(Strings.T("set.updateManifest"), _tbUpdateManifest));

        _updateStatus.FontSize = 12;
        _updateStatus.Foreground = Ui.Res("MutedBrush");
        _updateStatus.TextWrapping = TextWrapping.Wrap;
        _updateStatus.Margin = new Thickness(0, 0, 0, 6);
        panel.Children.Add(_updateStatus);

        _updateProgress.Height = 6;
        _updateProgress.Margin = new Thickness(0, 0, 0, 10);
        _updateProgress.Visibility = Visibility.Collapsed;
        panel.Children.Add(_updateProgress);

        var updateButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        _btnCheckUpdate = Ui.Btn(Strings.T("set.checkUpdate"));
        _btnCheckUpdate.Click += async (_, _) => await CheckUpdateAsync();
        _btnCheckUpdate.Margin = new Thickness(0, 0, 8, 0);
        _btnInstallUpdate = Ui.Btn(Strings.T("set.installUpdate"), "AccentButton");
        _btnInstallUpdate.Click += async (_, _) => await InstallUpdateAsync();
        _btnInstallUpdate.Margin = new Thickness(0, 0, 8, 0);
        _btnInstallUpdate.Visibility = Visibility.Collapsed;
        _btnUpdatePage = Ui.Btn(Strings.T("set.releasePage"));
        _btnUpdatePage.Click += (_, _) => AppUpdater.Instance.OpenReleasePage();
        updateButtons.Children.Add(_btnCheckUpdate);
        updateButtons.Children.Add(_btnInstallUpdate);
        updateButtons.Children.Add(_btnUpdatePage);
        panel.Children.Add(updateButtons);

        Unloaded += (_, _) => AppUpdater.Instance.Changed -= OnUpdaterChanged;
        Loaded += (_, _) =>
        {
            AppUpdater.Instance.Changed -= OnUpdaterChanged;
            AppUpdater.Instance.Changed += OnUpdaterChanged;
        };
        RefreshUpdateUi();
    }

    private void OnUpdaterChanged()
    {
        if (Dispatcher.CheckAccess()) RefreshUpdateUi();
        else Dispatcher.BeginInvoke(new Action(RefreshUpdateUi));
    }

    private void SaveUpdatePrefs()
    {
        if (_loading) return;
        var s = AppState.Settings;
        s.AutoCheckUpdate = _chkAutoCheck.IsChecked == true;
        s.AutoDownloadUpdate = _chkAutoDownload.IsChecked == true;
        s.UpdateManifestUrl = _tbUpdateManifest.Text.Trim();
        try { AppState.Save(); } catch { }
    }

    private async Task CheckUpdateAsync()
    {
        SaveUpdatePrefs();
        try
        {
            await AppUpdater.Instance.CheckAsync();
        }
        catch (Exception ex)
        {
            _updateStatus.Text = Strings.T("set.checkFailed", ex.Message);
        }
        RefreshUpdateUi();
    }

    private async Task InstallUpdateAsync()
    {
        try
        {
            await AppUpdater.Instance.InstallAndRestartAsync();
            AppState.Main?.CloseForUpdate();
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), Strings.T("set.updateFailed", ex.Message), Strings.T("app.title"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
            RefreshUpdateUi();
        }
    }

    private void RefreshUpdateUi()
    {
        var up = AppUpdater.Instance;
        if (up.State == UpdateState.Downloading && up.Latest != null)
        {
            var pct = (int)Math.Round(Math.Clamp(up.Progress, 0, 1) * 100);
            _updateStatus.Text = Strings.T("set.downloading", up.Latest.Version, pct);
        }
        else
        {
            _updateStatus.Text = string.IsNullOrWhiteSpace(up.StatusText) ? "" : up.StatusText;
        }

        var showProgress = up.State is UpdateState.Checking or UpdateState.Downloading or UpdateState.Ready or UpdateState.Installing;
        _updateProgress.Visibility = showProgress ? Visibility.Visible : Visibility.Collapsed;
        _updateProgress.IsIndeterminate = up.State is UpdateState.Checking or UpdateState.Installing;
        _updateProgress.Value = up.State == UpdateState.Downloading ? Math.Clamp(up.Progress, 0, 1) * 100 : 100;

        _btnCheckUpdate.IsEnabled = up.State is not (UpdateState.Checking or UpdateState.Installing);
        _btnInstallUpdate.Visibility = up.HasUpdate ? Visibility.Visible : Visibility.Collapsed;
        _btnInstallUpdate.IsEnabled = up.State is not (UpdateState.Checking or UpdateState.Installing);
        _btnInstallUpdate.Content = up.State == UpdateState.Installing
            ? Strings.T("set.installing")
            : Strings.T("set.installUpdate");
    }

    private static TextBlock SectionTitle(string text)
    {
        var t = Ui.Txt(text, 15, "TextBrush", true);
        t.Margin = new Thickness(0, 6, 0, 10);
        return t;
    }

    private static Grid Field(string label, FrameworkElement control)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(184) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var l = Ui.Txt(label, 12, "MutedBrush");
        l.VerticalAlignment = VerticalAlignment.Center;
        l.Margin = new Thickness(0, 0, 10, 0);
        l.TextWrapping = TextWrapping.Wrap;
        Grid.SetColumn(control, 1);
        g.Children.Add(l);
        g.Children.Add(control);
        return g;
    }

    private static DockPanel DirPicker(TextBox tb, Action browse)
    {
        var dp = new DockPanel();
        var btn = Ui.Btn(Strings.T("common.browse"));
        btn.Click += (_, _) => browse();
        DockPanel.SetDock(btn, Dock.Right);
        tb.Margin = new Thickness(0, 0, 6, 0);
        dp.Children.Add(btn);
        dp.Children.Add(tb);
        return dp;
    }

    private void PickFolder(TextBox target)
    {
        var dlg = new OpenFolderDialog
        {
            Title = Strings.T("common.browse"),
            InitialDirectory = Directory.Exists(target.Text) ? target.Text : AppState.SnapshotFolder
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) == true) target.Text = dlg.FolderName;
    }

    public void OnShown()
    {
        LoadFromSettings();
        RefreshUpdateUi();
    }

    private void LoadFromSettings()
    {
        _loading = true;
        var s = AppState.Settings;
        _cmbLang.SelectedIndex = s.Language == "en" ? 1 : 0;
        _tbSnap.Text = s.SnapshotFolder;
        _tbSnap.ToolTip = AppState.SnapshotFolder;
        _tbVolume.Text = s.Volume.ToString();
        _tbMaxLive.Text = s.MaxLiveStreams.ToString();
        _chkAutostart.IsChecked = s.StartWithWindows;
        _chkTopmost.IsChecked = s.AlwaysOnTop;
        _chkTray.IsChecked = s.MinimizeToTray;
        _chkSub.IsChecked = s.PreferSubStream;
        _chkAutoMain.IsChecked = s.AutoMainOnSingle;
        _chkAutoCheck.IsChecked = s.AutoCheckUpdate;
        _chkAutoDownload.IsChecked = s.AutoDownloadUpdate;
        _tbUpdateManifest.Text = s.UpdateManifestUrl;
        _saved.Text = "";
        _loading = false;
    }

    private void Save()
    {
        var s = AppState.Settings;
        if (!int.TryParse(_tbVolume.Text.Trim(), out var vol) || vol < 0 || vol > 100 ||
            !int.TryParse(_tbMaxLive.Text.Trim(), out var maxLive) || maxLive < 1 || maxLive > 25)
        {
            _saved.Text = "";
            AppState.Toast(Strings.T("set.invalid"));
            return;
        }

        var oldLang = s.Language;
        var oldSub = s.PreferSubStream;
        var oldAutoMain = s.AutoMainOnSingle;
        var oldMaxLive = s.MaxLiveStreams;
        var newLang = (_cmbLang.SelectedItem as ComboBoxItem)?.Tag as string ?? "zh";
        s.Language = newLang;
        s.SnapshotFolder = _tbSnap.Text.Trim();
        s.Volume = vol;
        s.MaxLiveStreams = maxLive;
        s.StartWithWindows = _chkAutostart.IsChecked == true;
        s.AlwaysOnTop = _chkTopmost.IsChecked == true;
        s.MinimizeToTray = _chkTray.IsChecked == true;
        s.PreferSubStream = _chkSub.IsChecked == true;
        s.AutoMainOnSingle = _chkAutoMain.IsChecked == true;
        s.AutoCheckUpdate = _chkAutoCheck.IsChecked == true;
        s.AutoDownloadUpdate = _chkAutoDownload.IsChecked == true;
        s.UpdateManifestUrl = _tbUpdateManifest.Text.Trim();

        try { AppState.Save(); } catch { }
        AppState.ApplySettings();
        if (oldSub != s.PreferSubStream || oldAutoMain != s.AutoMainOnSingle || oldMaxLive != s.MaxLiveStreams)
            AppState.RaiseStreamPreferenceChanged();
        SystemIntegration.ApplyAutostart(s.StartWithWindows);
        if (AppState.Main != null) AppState.Main.ApplyTopmostFromSettings();

        _saved.Text = Strings.T("set.saved") + (oldLang != newLang ? " · 重启后生效 / restart to apply" : "");
        AppState.Toast(Strings.T("set.saved"));
    }

    private static void OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppState.Toast(ex.Message);
        }
    }
}

/// <summary>Windows integration helpers (autostart registry entry).</summary>
public static class SystemIntegration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "OpenNvrViewer";

    public static void ApplyAutostart(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key == null) return;
            if (enable)
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe)) key.SetValue(ValueName, $"\"{exe}\" --minimized");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // registry may be locked down by policy; ignore
        }
    }
}
