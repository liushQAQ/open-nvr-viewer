using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenNvrViewer.Core;

namespace OpenNvrViewer.Views;

/// <summary>Add / edit a device: ONVIF, Hikvision ISAPI or manual RTSP, with a connection test.</summary>
public sealed class AddDeviceDialog : Window
{
    private readonly DeviceConfig _seed;
    private readonly bool _isEdit;
    private readonly TextBox _tbName = new();
    private readonly ComboBox _cmbMode = new();
    private readonly TextBox _tbHost = new();
    private readonly TextBox _tbHttpPort = new();
    private readonly TextBox _tbRtspPort = new();
    private readonly TextBox _tbUser = new();
    private readonly PasswordBox _pbPass = new();
    private readonly CheckBox _chkHttps = new() { Content = Strings.T("add.https") };
    private readonly TextBox _tbMain = new();
    private readonly TextBox _tbSub = new();
    private readonly List<FrameworkElement> _networkFields = new();
    private readonly List<FrameworkElement> _manualFields = new();
    private readonly TextBlock _testResult;
    private readonly StackPanel _camPanel = new();
    private readonly TextBlock _camCount = new();
    private readonly List<(CheckBox Box, CameraConfig Cam)> _camChecks = new();
    private readonly Button _btnSave;
    private DeviceProbeResult? _probed;
    private string _probedSignature = "";

    private static string MakeSignature(DeviceConfig t, string pass)
        => $"{t.Mode}|{t.Host}|{t.HttpPort}|{t.RtspPort}|{t.UseHttps}|{t.Username}|{pass}|{t.ManualMainUri}|{t.ManualSubUri}";

    public DeviceConfig? ResultDevice { get; private set; }

    public AddDeviceDialog(Window owner, DeviceConfig seed, bool isEdit)
    {
        _seed = seed;
        _isEdit = isEdit;
        Title = isEdit ? Strings.T("add.editTitle") : Strings.T("add.title");
        Width = 580;
        Height = 670;
        MinWidth = 520;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Ui.Res("BgBrush");
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        Owner = owner;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.CanResizeWithGrip;

        var root = new Grid { Margin = new Thickness(18) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // ---------- form ----------
        var form = new Grid();
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        form.ColumnDefinitions.Add(new ColumnDefinition());
        int row = 0;

        FrameworkElement AddField(string label, FrameworkElement control, int kind)
        {
            // kind: 0 = always, 1 = network only (onvif/isapi), 2 = manual only
            form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = Ui.Txt(label, 12, "MutedBrush");
            l.Margin = new Thickness(0, 0, 8, 10);
            control.Margin = new Thickness(0, 0, 0, 10);
            control.HorizontalAlignment = HorizontalAlignment.Stretch;
            Grid.SetRow(l, row);
            Grid.SetColumn(l, 0);
            form.Children.Add(l);
            Grid.SetRow(control, row);
            Grid.SetColumn(control, 1);
            form.Children.Add(control);
            if (kind == 1)
            {
                _networkFields.Add(l);
                _networkFields.Add(control);
            }
            else if (kind == 2)
            {
                _manualFields.Add(l);
                _manualFields.Add(control);
            }
            row++;
            return control;
        }

        _tbName.Text = seed.Name;
        AddField(Strings.T("add.name"), _tbName, 0);

        _cmbMode.Items.Add(new ComboBoxItem { Content = Strings.T("dev.mode.onvif"), Tag = "onvif" });
        _cmbMode.Items.Add(new ComboBoxItem { Content = Strings.T("dev.mode.isapi"), Tag = "isapi" });
        _cmbMode.Items.Add(new ComboBoxItem { Content = Strings.T("dev.mode.dahua"), Tag = "dahua" });
        _cmbMode.Items.Add(new ComboBoxItem { Content = Strings.T("dev.mode.manual"), Tag = "manual" });
        _cmbMode.SelectedIndex = seed.Mode == "isapi" ? 1 : seed.Mode == "dahua" ? 2 : seed.Mode == "manual" ? 3 : 0;
        _cmbMode.SelectionChanged += (_, _) => ToggleModeFields();
        AddField(Strings.T("add.mode"), _cmbMode, 0);

        _tbHost.Text = seed.Host;
        AddField(Strings.T("add.host"), _tbHost, 1);

        _tbHttpPort.Text = (seed.HttpPort > 0 ? seed.HttpPort : 80).ToString();
        AddField(Strings.T("add.httpPort"), _tbHttpPort, 1);

        _tbRtspPort.Text = (seed.RtspPort > 0 ? seed.RtspPort : 554).ToString();
        AddField(Strings.T("add.rtspPort"), _tbRtspPort, 1);

        _tbUser.Text = seed.Username;
        AddField(Strings.T("add.user"), _tbUser, 1);

        if (isEdit && !string.IsNullOrEmpty(seed.ProtectedPassword))
            _pbPass.ToolTip = Strings.T("add.passKeep");
        AddField(Strings.T("add.pass"), _pbPass, 1);

        AddField("", _chkHttps, 1);

        _tbMain.Text = seed.ManualMainUri;
        AddField(Strings.T("add.manualMain"), _tbMain, 2);
        _tbSub.Text = seed.ManualSubUri;
        AddField(Strings.T("add.manualSub"), _tbSub, 2);

        var hint = Ui.Txt(Strings.T("add.manualHint") + "  " + Strings.T("add.passHint"), 11, "MutedBrush");
        hint.TextWrapping = TextWrapping.Wrap;
        hint.Margin = new Thickness(0, 0, 0, 4);
        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(hint, row);
        Grid.SetColumnSpan(hint, 2);
        form.Children.Add(hint);

        var scroll = new ScrollViewer
        {
            Content = form,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroll, 0);
        root.Children.Add(scroll);

        // ---------- test + cameras ----------
        var mid = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        mid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        mid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        mid.RowDefinitions.Add(new RowDefinition());

        var testBar = new StackPanel { Orientation = Orientation.Horizontal };
        var btnTest = Ui.Btn(Strings.T("add.test"), "AccentButton");
        btnTest.Click += async (_, _) => await TestAsync(btnTest);
        _testResult = Ui.Txt("", 12, "MutedBrush");
        _testResult.Margin = new Thickness(10, 0, 0, 0);
        _testResult.TextWrapping = TextWrapping.Wrap;
        _testResult.VerticalAlignment = VerticalAlignment.Center;
        _testResult.MaxWidth = 380;
        testBar.Children.Add(btnTest);
        testBar.Children.Add(_testResult);
        Grid.SetRow(testBar, 0);
        mid.Children.Add(testBar);

        var camBar = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 8, 0, 4) };
        var camLbl = Ui.Txt(Strings.T("add.cameras"), 12, "MutedBrush");
        var camTools = new StackPanel { Orientation = Orientation.Horizontal };
        var btnAll = Ui.Btn(Strings.T("add.cams.selectAll"));
        btnAll.Padding = new Thickness(8, 2, 8, 2);
        btnAll.Click += (_, _) => SetAllCameras(true);
        var btnNone = Ui.Btn(Strings.T("add.cams.selectNone"));
        btnNone.Padding = new Thickness(8, 2, 8, 2);
        btnNone.Margin = new Thickness(6, 0, 0, 0);
        btnNone.Click += (_, _) => SetAllCameras(false);
        _camCount.FontSize = 12;
        _camCount.Foreground = Ui.Res("MutedBrush");
        _camCount.VerticalAlignment = VerticalAlignment.Center;
        _camCount.Margin = new Thickness(10, 0, 0, 0);
        camTools.Children.Add(btnAll);
        camTools.Children.Add(btnNone);
        camTools.Children.Add(_camCount);
        DockPanel.SetDock(camTools, Dock.Right);
        camBar.Children.Add(camTools);
        camBar.Children.Add(camLbl);
        Grid.SetRow(camBar, 1);
        mid.Children.Add(camBar);

        var camScroll = new ScrollViewer
        {
            Content = _camPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(4, 2, 4, 2)
        };
        Grid.SetRow(camScroll, 2);
        mid.Children.Add(camScroll);

        Grid.SetRow(mid, 1);
        root.Children.Add(mid);

        // ---------- buttons ----------
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var btnCancel = Ui.Btn(Strings.T("common.cancel"));
        btnCancel.Click += (_, _) => Close();
        _btnSave = Ui.Btn(Strings.T("common.save"), "AccentButton");
        _btnSave.Margin = new Thickness(8, 0, 0, 0);
        _btnSave.Click += (_, _) => Save();
        buttons.Children.Add(btnCancel);
        buttons.Children.Add(_btnSave);
        Grid.SetRow(buttons, 3);
        root.Children.Add(buttons);

        Content = root;
        ToggleModeFields();

        // Editing an existing device: show its current channels right away so a channel can be
        // ticked / unticked and saved without re-running the connection test.
        if (_isEdit && _seed.Cameras.Count > 0) BuildCamChecks(_seed.Cameras);
    }

    private string CurrentMode => (_cmbMode.SelectedItem as ComboBoxItem)?.Tag as string ?? "onvif";

    private void ToggleModeFields()
    {
        bool manual = CurrentMode == "manual";
        foreach (var c in _networkFields) c.Visibility = manual ? Visibility.Collapsed : Visibility.Visible;
        foreach (var c in _manualFields) c.Visibility = manual ? Visibility.Visible : Visibility.Collapsed;
        _probed = null;
    }

    private string EffectivePassword()
        => string.IsNullOrEmpty(_pbPass.Password)
            ? CredentialProtector.Unprotect(_seed.ProtectedPassword)
            : _pbPass.Password;

    private DeviceConfig BuildTempDevice(out string password)
    {
        password = EffectivePassword();
        var mode = CurrentMode;

        int.TryParse(_tbHttpPort.Text.Trim(), out var httpPort);
        if (httpPort <= 0) httpPort = 80;
        int.TryParse(_tbRtspPort.Text.Trim(), out var rtspPort);
        if (rtspPort <= 0) rtspPort = 554;

        var host = _tbHost.Text.Trim();
        // Allow pasted URLs like http://192.0.2.64:8080
        bool https = _chkHttps.IsChecked == true;
        if (host.Contains("://") && Uri.TryCreate(host, UriKind.Absolute, out var hu))
        {
            host = hu.Host;
            if (!hu.IsDefaultPort) httpPort = hu.Port;
            https = https || string.Equals(hu.Scheme, "https", StringComparison.OrdinalIgnoreCase);
        }
        else if (host.Contains(':') && !host.Contains("]"))
        {
            // host:port (ignore IPv6)
            var parts = host.Split(':');
            if (parts.Length == 2 && int.TryParse(parts[1], out var p))
            {
                host = parts[0];
                httpPort = p;
            }
        }

        var temp = new DeviceConfig
        {
            Id = _seed.Id,
            Name = _tbName.Text.Trim(),
            Host = host,
            HttpPort = httpPort,
            RtspPort = rtspPort,
            UseHttps = https,
            Username = _tbUser.Text.Trim(),
            Mode = mode,
            CertFingerprint = _seed.CertFingerprint,
            ManualMainUri = _tbMain.Text.Trim(),
            ManualSubUri = _tbSub.Text.Trim()
        };
        if (mode == "manual")
        {
            var m = RtspUrl.SplitCredentials(temp.ManualMainUri, out var mu, out var mp);
            var s = RtspUrl.SplitCredentials(temp.ManualSubUri, out _, out _);
            temp.ManualMainUri = m;
            temp.ManualSubUri = s;
            if (!string.IsNullOrEmpty(mu))
            {
                temp.Username = mu;
                password = mp;
            }
        }
        return temp;
    }

    private bool ValidateForm(out string error)
    {
        error = "";
        var mode = CurrentMode;
        if (mode == "manual")
        {
            if (!RtspUrl.LooksLikeRtsp(_tbMain.Text))
            {
                error = Strings.T("add.needUrl");
                return false;
            }
        }
        else if (string.IsNullOrWhiteSpace(_tbHost.Text))
        {
            error = Strings.T("add.needHost");
            return false;
        }
        return true;
    }

    private async System.Threading.Tasks.Task TestAsync(Button btnTest)
    {
        if (!ValidateForm(out var err))
        {
            ShowTestResult(err, false);
            return;
        }
        btnTest.IsEnabled = false;
        ShowTestResult(Strings.T("add.testing"), null);
        try
        {
            var temp = BuildTempDevice(out var password);
            var result = await DeviceConnector.ProbeAsync(temp, password);
            _probed = result;
            _probedSignature = MakeSignature(temp, password);

            BuildCamChecks(result.Cameras);

            var msg = Strings.T("add.testOk",
                string.IsNullOrWhiteSpace(result.Manufacturer) ? "" : result.Manufacturer,
                result.Model, result.Cameras.Count);
            if (!string.IsNullOrWhiteSpace(result.Note)) msg += " · " + result.Note;
            ShowTestResult(msg, true);
        }
        catch (Exception ex)
        {
            _probed = null;
            ShowTestResult(Strings.T("add.testFail", ex.Message), false);
        }
        finally
        {
            btnTest.IsEnabled = true;
        }
    }

    private void BuildCamChecks(List<CameraConfig> cams)
    {
        _camPanel.Children.Clear();
        _camChecks.Clear();
        foreach (var c in cams)
        {
            // Editing: keep the channels that already belong to the device ticked; new channels start unticked.
            // Adding: everything ticked by default.
            bool isChecked = !_isEdit || _seed.Cameras.Any(o =>
                (!string.IsNullOrEmpty(c.ProfileToken) && o.ProfileToken == c.ProfileToken) ||
                (!string.IsNullOrEmpty(c.MainUri) && o.MainUri == c.MainUri));
            var sub = string.IsNullOrEmpty(c.SubUri) ? Strings.T("dev.cam.flag.mainOnly") : Strings.T("dev.cam.flag.mainSub");
            var chk = new CheckBox
            {
                Content = $"{c.Name}  ({sub})",
                IsChecked = isChecked,
                Tag = c,
                Margin = new Thickness(0, 5, 0, 5),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            chk.Checked += (_, _) => UpdateCamCount();
            chk.Unchecked += (_, _) => UpdateCamCount();
            _camChecks.Add((chk, c));
            _camPanel.Children.Add(chk);
        }
        UpdateCamCount();
    }

    private void UpdateCamCount()
    {
        int picked = _camChecks.Count(x => x.Box.IsChecked == true);
        _camCount.Text = _camChecks.Count == 0 ? "" : Strings.T("add.cams.picked", picked, _camChecks.Count);
    }

    private void SetAllCameras(bool on)
    {
        foreach (var x in _camChecks) x.Box.IsChecked = on;
        UpdateCamCount();
    }

    private void ShowTestResult(string text, bool? ok)
    {
        _testResult.Text = text;
        _testResult.Foreground = Ui.Res(ok == true ? "OkBrush" : ok == false ? "DangerBrush" : "MutedBrush");
    }

    private bool SameConnection(DeviceConfig temp)
    {
        var seedMode = string.IsNullOrEmpty(_seed.Mode) ? "onvif" : _seed.Mode;
        return temp.Name == _seed.Name
               && temp.Host == _seed.Host
               && temp.HttpPort == _seed.HttpPort
               && temp.RtspPort == _seed.RtspPort
               && temp.UseHttps == _seed.UseHttps
               && temp.Username == _seed.Username
               && temp.ManualMainUri == _seed.ManualMainUri
               && temp.ManualSubUri == _seed.ManualSubUri
               && CurrentMode == seedMode;
    }

    private void Save()
    {
        if (!ValidateForm(out var err))
        {
            ShowTestResult(err, false);
            return;
        }
        var temp = BuildTempDevice(out var pass);
        if (_probed == null || _probedSignature != MakeSignature(temp, pass))
        {
            // Camera-only edit: connection settings untouched, so the checked subset of the
            // existing channels can be saved directly (no re-test needed).
            if (_isEdit && _probed == null && SameConnection(temp))
            {
                var keep = new HashSet<string>(_camChecks.Where(x => x.Box.IsChecked == true).Select(x => x.Cam.Id));
                if (keep.Count == 0)
                {
                    ShowTestResult(Strings.T("add.needCamera"), false);
                    return;
                }
                _seed.Cameras = _seed.Cameras.Where(c => keep.Contains(c.Id)).ToList();
                for (int i = 0; i < _seed.Cameras.Count; i++) _seed.Cameras[i].Order = i;
                ResultDevice = _seed;
                DialogResult = true;
                Close();
                return;
            }
            ShowTestResult(Strings.T("add.needTest"), false);
            return;
        }
        var selected = _camChecks.Where(x => x.Box.IsChecked == true).Select(x => x.Cam).ToList();
        if (selected.Count == 0)
        {
            ShowTestResult(Strings.T("add.needCamera"), false);
            return;
        }

        _seed.Name = temp.Name;
        _seed.Host = temp.Host;
        _seed.HttpPort = temp.HttpPort;
        _seed.RtspPort = temp.RtspPort;
        _seed.UseHttps = temp.UseHttps;
        _seed.Username = temp.Username;
        _seed.Mode = _probed.ModeUsed;
        _seed.Kind = _probed.Kind;
        _seed.ManualMainUri = temp.ManualMainUri;
        _seed.ManualSubUri = temp.ManualSubUri;
        if (!string.IsNullOrEmpty(pass)) _seed.ProtectedPassword = CredentialProtector.Protect(pass);
        if (!string.IsNullOrEmpty(_probed.ObservedFingerprint)) _seed.CertFingerprint = _probed.ObservedFingerprint!;
        _seed.Cameras = SettingsStore.MergeCameras(_seed.Cameras, selected);

        ResultDevice = _seed;
        DialogResult = true;
        Close();
    }
}

/// <summary>Simple single-line text prompt dialog.</summary>
public sealed class InputDialog : Window
{
    private readonly TextBox _tb;
    public string ResultText { get; private set; } = "";

    public InputDialog(Window owner, string title, string prompt, string initial)
    {
        Title = title;
        Width = 420;
        Height = 190;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        Background = Ui.Res("BgBrush");
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        Owner = owner;
        ShowInTaskbar = false;

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var lbl = Ui.Txt(prompt, 13);
        Grid.SetRow(lbl, 0);
        root.Children.Add(lbl);

        _tb = new TextBox { Text = initial, Margin = new Thickness(0, 10, 0, 10) };
        Grid.SetRow(_tb, 1);
        root.Children.Add(_tb);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var btnCancel = Ui.Btn(Strings.T("common.cancel"));
        btnCancel.Click += (_, _) => Close();
        var btnOk = Ui.Btn(Strings.T("common.ok"), "AccentButton");
        btnOk.Margin = new Thickness(8, 0, 0, 0);
        btnOk.Click += (_, _) =>
        {
            ResultText = _tb.Text.Trim();
            DialogResult = true;
            Close();
        };
        buttons.Children.Add(btnCancel);
        buttons.Children.Add(btnOk);
        Grid.SetRow(buttons, 2);
        root.Children.Add(buttons);

        Content = root;
        Loaded += (_, _) =>
        {
            _tb.Focus();
            _tb.SelectAll();
        };
    }
}
