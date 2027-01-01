using System.Windows;
using System.Windows.Controls;
using OpenNvrViewer.Core;

namespace OpenNvrViewer.Views;

/// <summary>Device management: device list + camera list, add/edit/delete/refresh/discover.</summary>
public sealed class DevicesPage : UserControl, IPage
{
    private readonly ListBox _lstDevices = new();
    private readonly ListBox _lstCameras = new();
    private readonly TextBlock _camTitle;
    private readonly TextBlock _empty;
    private bool _loading;
    private string? _keepDeviceId;

    public DevicesPage()
    {
        var root = new Grid { Margin = new Thickness(14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(190) });

        // ---------- toolbar ----------
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        var btnDiscover = Ui.Btn(Strings.T("dev.discover"), "AccentButton");
        btnDiscover.Click += async (_, _) => await ScanAsync();
        var btnAdd = Ui.Btn(Strings.T("dev.add"));
        btnAdd.Click += (_, _) => OpenDeviceDialog(new DeviceConfig(), false);
        var btnEdit = Ui.Btn(Strings.T("dev.edit"));
        btnEdit.Click += (_, _) => EditSelected();
        var btnDel = Ui.Btn(Strings.T("dev.remove"), "DangerButton");
        btnDel.Click += async (_, _) => await DeleteSelectedAsync();
        var btnRefresh = Ui.Btn(Strings.T("dev.refresh"));
        btnRefresh.Click += async (_, _) => await RefreshSelectedAsync();

        foreach (var b in new[] { btnDiscover, btnAdd, btnEdit, btnDel, btnRefresh })
        {
            b.Margin = new Thickness(0, 0, 8, 0);
            toolbar.Children.Add(b);
        }
        Grid.SetRow(toolbar, 0);
        root.Children.Add(toolbar);

        // ---------- header + devices list ----------
        var listHost = new Grid();
        listHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        listHost.RowDefinitions.Add(new RowDefinition());

        var header = BuildHeader(
            ("dev.col.name", new GridLength(1.3, GridUnitType.Star)),
            ("dev.col.address", new GridLength(1.4, GridUnitType.Star)),
            ("dev.col.mode", new GridLength(170)),
            ("dev.col.cameras", new GridLength(80)));
        header.Margin = new Thickness(12, 0, 12, 4);
        Grid.SetRow(header, 0);
        listHost.Children.Add(header);

        _lstDevices.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            RefreshCameraList();
        };
        Grid.SetRow(_lstDevices, 1);
        listHost.Children.Add(_lstDevices);

        _empty = new TextBlock
        {
            Text = Strings.T("dev.empty"),
            Foreground = Ui.Res("MutedBrush"),
            FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetRow(_empty, 1);
        listHost.Children.Add(_empty);

        Grid.SetRow(listHost, 1);
        root.Children.Add(listHost);

        // ---------- camera section ----------
        var camBar = new DockPanel { Margin = new Thickness(0, 12, 0, 6), LastChildFill = true };
        _camTitle = Ui.Txt(Strings.T("dev.cameras", 0), 13, "TextBrush", true);

        var camButtons = new StackPanel { Orientation = Orientation.Horizontal };
        var btnRename = Ui.Btn(Strings.T("dev.cam.rename"));
        btnRename.Click += (_, _) => RenameCamera();
        var btnReset = Ui.Btn(Strings.T("dev.cam.reset"));
        btnReset.Click += (_, _) => ResetCameraName();
        var btnUp = Ui.Btn(Strings.T("dev.cam.up"));
        btnUp.Click += (_, _) => MoveCamera(-1);
        var btnDown = Ui.Btn(Strings.T("dev.cam.down"));
        btnDown.Click += (_, _) => MoveCamera(1);
        foreach (var b in new[] { btnRename, btnReset, btnUp, btnDown })
        {
            b.Margin = new Thickness(6, 0, 0, 0);
            camButtons.Children.Add(b);
        }

        DockPanel.SetDock(camButtons, Dock.Right);
        camBar.Children.Add(camButtons);
        camBar.Children.Add(_camTitle);
        Grid.SetRow(camBar, 2);
        root.Children.Add(camBar);

        Grid.SetRow(_lstCameras, 3);
        root.Children.Add(_lstCameras);

        Content = root;

        AppState.CamerasChanged += () => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (IsVisible) RefreshDeviceList(_keepDeviceId);
        }));
    }

    private static Grid BuildHeader(params (string Key, GridLength Width)[] cols)
    {
        var g = new Grid();
        foreach (var c in cols)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = c.Width });
            var t = Ui.Txt(Strings.T(c.Key), 11, "MutedBrush");
            Grid.SetColumn(t, g.ColumnDefinitions.Count - 1);
            g.Children.Add(t);
        }
        return g;
    }

    public void OnShown()
    {
        RefreshDeviceList(_keepDeviceId);
    }

    private DeviceConfig? SelectedDevice =>
        (_lstDevices.SelectedItem as ListBoxItem)?.Tag as DeviceConfig;

    private CameraConfig? SelectedCamera =>
        (_lstCameras.SelectedItem as ListBoxItem)?.Tag as CameraConfig;

    public void RefreshDeviceList(string? keepId)
    {
        _loading = true;
        try
        {
            _lstDevices.Items.Clear();
            var devices = AppState.Data.Devices;
            ListBoxItem? toSelect = null;
            foreach (var d in devices)
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });

                var name = Ui.Txt(string.IsNullOrWhiteSpace(d.Name) ? d.Host : d.Name, 13, "TextBrush", true);
                var addr = Ui.Txt($"{d.Host}:{d.HttpPort}", 13, "MutedBrush");
                var modeText = ModeText(d.Mode);
                if (d.Kind == "nvr") modeText += " · NVR";
                else if (d.Kind == "ipc") modeText += " · IPC";
                var mode = Ui.Txt(modeText, 12, "MutedBrush");
                var cams = Ui.Txt(d.Cameras.Count.ToString(), 12, "MutedBrush");
                Grid.SetColumn(addr, 1);
                Grid.SetColumn(mode, 2);
                Grid.SetColumn(cams, 3);
                row.Children.Add(name);
                row.Children.Add(addr);
                row.Children.Add(mode);
                row.Children.Add(cams);

                var li = new ListBoxItem { Content = row, Tag = d, Padding = new Thickness(10, 7, 10, 7) };
                _lstDevices.Items.Add(li);
                if (d.Id == (keepId ?? SelectedDevice?.Id)) toSelect = li;
            }
            _empty.Visibility = devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _lstDevices.Visibility = devices.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

            if (toSelect == null && _lstDevices.Items.Count > 0) toSelect = (ListBoxItem)_lstDevices.Items[0]!;
            _lstDevices.SelectedItem = toSelect;
            _keepDeviceId = (toSelect?.Tag as DeviceConfig)?.Id;
        }
        finally
        {
            _loading = false;
        }
        RefreshCameraList();
    }

    private static string ModeText(string mode) => mode switch
    {
        "isapi" => Strings.T("dev.mode.isapi"),
        "dahua" => Strings.T("dev.mode.dahua"),
        "manual" => Strings.T("dev.mode.manual"),
        _ => Strings.T("dev.mode.onvif")
    };

    private void RefreshCameraList()
    {
        _lstCameras.Items.Clear();
        var d = SelectedDevice;
        var cams = d?.Cameras ?? new List<CameraConfig>();
        _camTitle.Text = Strings.T("dev.cameras", cams.Count);

        foreach (var c in cams)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var name = Ui.Txt(string.IsNullOrWhiteSpace(c.Name) ? c.OriginalName : c.Name, 13, "TextBrush");
            var flags = new List<string>
            {
                !string.IsNullOrEmpty(c.SubUri) ? Strings.T("dev.cam.flag.mainSub") : Strings.T("dev.cam.flag.mainOnly")
            };
            if (c.ExcludeFromMosaic) flags.Add(Strings.T("dev.cam.flag.hidden"));
            var info = Ui.Txt(string.Join(" · ", flags), 11, "MutedBrush");
            Grid.SetColumn(info, 1);
            row.Children.Add(name);
            row.Children.Add(info);

            _lstCameras.Items.Add(new ListBoxItem { Content = row, Tag = c, Padding = new Thickness(8, 5, 8, 5) });
        }
    }

    private async System.Threading.Tasks.Task ScanAsync()
    {
        var owner = Window.GetWindow(this);
        var dlg = new ScanDialog(owner) { Owner = owner };
        if (dlg.ShowDialog() != true || dlg.SelectedResults.Count == 0) return;

        var picked = dlg.SelectedResults.ToList();
        string user = dlg.Username;
        string pass = dlg.Password;
        if (picked.Count > 1) AppState.Toast(Strings.T("dev.scan.adding", picked.Count));

        int withCams = 0;
        DeviceConfig? last = null;
        foreach (var r in picked)
        {
            var d = new DeviceConfig
            {
                Name = string.IsNullOrWhiteSpace(r.Name) ? r.Ip : r.Name,
                Host = r.Ip,
                HttpPort = r.HttpPort > 0 ? r.HttpPort : (r.HttpHttps ? 443 : 80),
                RtspPort = r.RtspPort > 0 ? r.RtspPort : 554,
                UseHttps = r.HttpHttps,
                Mode = string.IsNullOrEmpty(r.Protocol) ? "onvif" : r.Protocol,
                Kind = r.Kind ?? "",
                Username = r.AuthOk ? user : ""
            };
            if (r.AuthOk && !string.IsNullOrEmpty(pass)) d.ProtectedPassword = CredentialProtector.Protect(pass);

            // Already configured? Enrich the existing entry instead of adding a duplicate.
            var existing = AppState.Data.Devices.FirstOrDefault(x => string.Equals(x.Host, d.Host, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                AppState.Data.Devices.Add(d);
                existing = d;
            }
            else if (!string.IsNullOrEmpty(r.Kind))
            {
                existing.Kind = r.Kind;
            }
            last = existing;

            if (r.AuthOk)
            {
                try
                {
                    var res = await DeviceConnector.ProbeAsync(existing, pass, default, 8);
                    existing.Mode = res.ModeUsed;
                    if (!string.IsNullOrEmpty(res.Kind)) existing.Kind = res.Kind;
                    if (!string.IsNullOrEmpty(res.ObservedFingerprint)) existing.CertFingerprint = res.ObservedFingerprint!;
                    existing.Cameras = SettingsStore.MergeCameras(existing.Cameras, res.Cameras);
                }
                catch
                {
                    // Keep whatever the scan already learned; the user can refresh the device later.
                }
            }
            if (existing.Cameras.Count > 0) withCams++;
        }

        try { AppState.Save(); } catch { }
        AppState.RaiseCamerasChanged();
        RefreshDeviceList(last?.Id ?? _keepDeviceId);
        AppState.Toast(Strings.T("dev.scan.added", picked.Count, withCams));
    }

    private void EditSelected()
    {
        var d = SelectedDevice;
        if (d == null)
        {
            AppState.Toast(Strings.T("dev.selectFirst"));
            return;
        }
        OpenDeviceDialog(d, true);
    }

    private void OpenDeviceDialog(DeviceConfig seed, bool isEdit)
    {
        var owner = Window.GetWindow(this);
        var dlg = new AddDeviceDialog(owner, seed, isEdit) { Owner = owner };
        if (dlg.ShowDialog() == true && dlg.ResultDevice != null)
        {
            if (!AppState.Data.Devices.Any(d => d.Id == dlg.ResultDevice.Id))
                AppState.Data.Devices.Add(dlg.ResultDevice);
            try { AppState.Save(); } catch { }
            AppState.RaiseCamerasChanged();
            RefreshDeviceList(dlg.ResultDevice.Id);
        }
    }

    private async System.Threading.Tasks.Task DeleteSelectedAsync()
    {
        var d = SelectedDevice;
        if (d == null)
        {
            AppState.Toast(Strings.T("dev.selectFirst"));
            return;
        }
        if (!Ui.Confirm(Window.GetWindow(this), Strings.T("dev.remove.confirm", string.IsNullOrWhiteSpace(d.Name) ? d.Host : d.Name)))
            return;
        foreach (var c in d.Cameras.ToList())
        {
            try { await AppState.Recorder.StopAsync(c.Id); } catch { }
        }
        AppState.Data.Devices.Remove(d);
        try { AppState.Save(); } catch { }
        AppState.RaiseCamerasChanged();
        RefreshDeviceList(null);
    }

    private async System.Threading.Tasks.Task RefreshSelectedAsync()
    {
        var d = SelectedDevice;
        if (d == null)
        {
            AppState.Toast(Strings.T("dev.selectFirst"));
            return;
        }
        AppState.Toast(Strings.T("add.testing"));
        try
        {
            var pass = CredentialProtector.Unprotect(d.ProtectedPassword);
            var result = await DeviceConnector.ProbeAsync(d, pass);
            d.Mode = result.ModeUsed;
            if (!string.IsNullOrEmpty(result.ObservedFingerprint)) d.CertFingerprint = result.ObservedFingerprint!;
            d.Cameras = SettingsStore.MergeCameras(d.Cameras, result.Cameras);
            try { AppState.Save(); } catch { }
            AppState.RaiseCamerasChanged();
            RefreshDeviceList(d.Id);
            AppState.Toast(Strings.T("dev.refresh.done", d.Cameras.Count));
        }
        catch (Exception ex)
        {
            AppState.Toast(Strings.T("dev.refresh.fail", ex.Message));
        }
    }

    private void RenameCamera()
    {
        var c = SelectedCamera;
        if (c == null)
        {
            AppState.Toast(Strings.T("dev.cam.selectFirst"));
            return;
        }
        var owner = Window.GetWindow(this);
        var dlg = new InputDialog(owner, Strings.T("dev.cam.rename.title"),
            Strings.T("dev.cam.rename.prompt"), c.Name) { Owner = owner };
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.ResultText))
        {
            c.Name = dlg.ResultText.Trim();
            try { AppState.Save(); } catch { }
            AppState.RaiseCamerasChanged();
            RefreshCameraList();
        }
    }

    private void ResetCameraName()
    {
        var c = SelectedCamera;
        if (c == null)
        {
            AppState.Toast(Strings.T("dev.cam.selectFirst"));
            return;
        }
        if (!string.IsNullOrWhiteSpace(c.OriginalName))
        {
            c.Name = c.OriginalName;
            try { AppState.Save(); } catch { }
            AppState.RaiseCamerasChanged();
            RefreshCameraList();
        }
    }

    private void MoveCamera(int delta)
    {
        var c = SelectedCamera;
        var d = SelectedDevice;
        if (c == null || d == null)
        {
            AppState.Toast(Strings.T("dev.cam.selectFirst"));
            return;
        }
        var idx = d.Cameras.IndexOf(c);
        var ni = idx + delta;
        if (idx < 0 || ni < 0 || ni >= d.Cameras.Count) return;
        (d.Cameras[idx], d.Cameras[ni]) = (d.Cameras[ni], d.Cameras[idx]);
        for (int i = 0; i < d.Cameras.Count; i++) d.Cameras[i].Order = i;
        try { AppState.Save(); } catch { }
        AppState.RaiseCamerasChanged();
        RefreshDeviceList(d.Id);
        foreach (ListBoxItem li in _lstCameras.Items)
        {
            if (li.Tag == c)
            {
                _lstCameras.SelectedItem = li;
                break;
            }
        }
    }
}
