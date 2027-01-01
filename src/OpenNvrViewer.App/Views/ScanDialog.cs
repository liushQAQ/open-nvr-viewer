using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenNvrViewer.Core;
using OpenNvrViewer.Core.Onvif;

namespace OpenNvrViewer.Views;

/// <summary>
/// Subnet scan dialog: finds NVRs (recorders) and cameras in an IP range, fingerprints
/// ONVIF / Hikvision ISAPI / Dahua CGI / RTSP, optionally validates credentials to read
/// the model and channel count, and lets the user tick several devices to add at once.
/// </summary>
public sealed class ScanDialog : Window
{
    private readonly TextBox _tbRange = new();
    private readonly TextBox _tbUser = new();
    private readonly PasswordBox _tbPass = new();
    private readonly Button _btnScan;
    private readonly Button _btnStop;
    private readonly Button _btnAdd;
    private readonly Button _btnAll;
    private readonly Button _btnNone;
    private readonly TextBlock _status;
    private readonly StackPanel _resultPanel = new();
    private readonly ScrollViewer _resultScroll;
    private readonly TextBlock _empty;
    private readonly List<(CheckBox Box, ScanResult Result)> _rows = new();
    private readonly Dictionary<string, ScanResult> _byIp = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _cts;
    private bool _scanning;
    private int _found;
    private int _done;
    private int _total;

    public List<ScanResult> SelectedResults { get; private set; } = new();
    public string Username => _tbUser.Text.Trim();
    public string Password => _tbPass.Password;

    public ScanDialog(Window owner)
    {
        Title = Strings.T("scan.title");
        Width = 920;
        Height = 660;
        MinWidth = 760;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Ui.Res("BgBrush");
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        Owner = owner;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.CanResizeWithGrip;

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // hint
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // range
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // creds
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // header
        root.RowDefinitions.Add(new RowDefinition());                            // results
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // bottom

        var hint = Ui.Txt(Strings.T("scan.hint"), 12, "MutedBrush");
        hint.TextWrapping = TextWrapping.Wrap;
        hint.Margin = new Thickness(0, 0, 0, 10);
        Grid.SetRow(hint, 0);
        root.Children.Add(hint);

        // ---------- range + scan buttons ----------
        var rangeGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        rangeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
        rangeGrid.ColumnDefinitions.Add(new ColumnDefinition());
        rangeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rangeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var lblRange = Ui.Txt(Strings.T("scan.range"), 12, "MutedBrush");
        _tbRange.ToolTip = Strings.T("scan.rangeHint");
        _tbRange.Margin = new Thickness(0, 0, 8, 0);
        _tbRange.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter) { _ = StartScanAsync(); e.Handled = true; }
        };
        Grid.SetColumn(lblRange, 0);
        Grid.SetColumn(_tbRange, 1);
        rangeGrid.Children.Add(lblRange);
        rangeGrid.Children.Add(_tbRange);

        _btnScan = Ui.Btn(Strings.T("scan.start"), "AccentButton");
        _btnScan.Click += async (_, _) => await StartScanAsync();
        _btnScan.Margin = new Thickness(0, 0, 6, 0);
        Grid.SetColumn(_btnScan, 2);
        rangeGrid.Children.Add(_btnScan);

        _btnStop = Ui.Btn(Strings.T("scan.stop"));
        _btnStop.IsEnabled = false;
        _btnStop.Click += (_, _) => _cts?.Cancel();
        Grid.SetColumn(_btnStop, 3);
        rangeGrid.Children.Add(_btnStop);
        Grid.SetRow(rangeGrid, 1);
        root.Children.Add(rangeGrid);

        // ---------- credentials ----------
        var credGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        credGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        credGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        credGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        credGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        credGrid.ColumnDefinitions.Add(new ColumnDefinition());
        var lblUser = Ui.Txt(Strings.T("scan.user"), 12, "MutedBrush");
        lblUser.VerticalAlignment = VerticalAlignment.Center;
        _tbUser.Margin = new Thickness(0, 0, 8, 0);
        var lblPass = Ui.Txt(Strings.T("scan.pass"), 12, "MutedBrush");
        lblPass.VerticalAlignment = VerticalAlignment.Center;
        _tbPass.Margin = new Thickness(0, 0, 10, 0);
        var credHint = Ui.Txt(Strings.T("scan.credsHint"), 11, "MutedBrush");
        credHint.TextWrapping = TextWrapping.Wrap;
        Grid.SetColumn(lblUser, 0);
        Grid.SetColumn(_tbUser, 1);
        Grid.SetColumn(lblPass, 2);
        Grid.SetColumn(_tbPass, 3);
        Grid.SetColumn(credHint, 4);
        credGrid.Children.Add(lblUser);
        credGrid.Children.Add(_tbUser);
        credGrid.Children.Add(lblPass);
        credGrid.Children.Add(_tbPass);
        credGrid.Children.Add(credHint);
        Grid.SetRow(credGrid, 2);
        root.Children.Add(credGrid);

        // ---------- column header ----------
        var header = new Grid { Margin = new Thickness(6, 0, 6, 4) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.2, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
        AddHeader(header, Strings.T("scan.col.device"), 1);
        AddHeader(header, Strings.T("scan.col.kind"), 2);
        AddHeader(header, Strings.T("scan.col.proto"), 3);
        AddHeader(header, Strings.T("scan.col.ports"), 4);
        Grid.SetRow(header, 3);
        root.Children.Add(header);

        // ---------- results ----------
        var host = new Grid();
        var border = new Border
        {
            Background = Ui.Res("PanelBrush"),
            BorderBrush = Ui.Res("LineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(4)
        };
        _resultScroll = new ScrollViewer
        {
            Content = _resultPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        border.Child = _resultScroll;
        host.Children.Add(border);

        _empty = new TextBlock
        {
            Text = Strings.T("scan.hint"),
            Foreground = Ui.Res("MutedBrush"),
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(30, 0, 30, 0)
        };
        host.Children.Add(_empty);
        Grid.SetRow(host, 4);
        root.Children.Add(host);

        // ---------- bottom ----------
        var bottom = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 12, 0, 0) };
        _status = Ui.Txt("", 12, "MutedBrush");
        _status.TextWrapping = TextWrapping.Wrap;
        _status.VerticalAlignment = VerticalAlignment.Center;

        var right = new StackPanel { Orientation = Orientation.Horizontal };
        _btnAll = Ui.Btn(Strings.T("scan.selectAll"));
        _btnAll.Click += (_, _) => SetAll(true);
        _btnAll.Margin = new Thickness(0, 0, 6, 0);
        _btnNone = Ui.Btn(Strings.T("scan.selectNone"));
        _btnNone.Click += (_, _) => SetAll(false);
        _btnNone.Margin = new Thickness(0, 0, 6, 0);
        _btnAdd = Ui.Btn(Strings.T("scan.addSelected", 0), "AccentButton");
        _btnAdd.IsEnabled = false;
        _btnAdd.Click += (_, _) => ConfirmSelection();
        _btnAdd.Margin = new Thickness(0, 0, 6, 0);
        var btnClose = Ui.Btn(Strings.T("common.close"));
        btnClose.Click += (_, _) => Close();
        right.Children.Add(_btnAll);
        right.Children.Add(_btnNone);
        right.Children.Add(_btnAdd);
        right.Children.Add(btnClose);

        DockPanel.SetDock(right, Dock.Right);
        bottom.Children.Add(right);
        bottom.Children.Add(_status);
        Grid.SetRow(bottom, 5);
        root.Children.Add(bottom);

        Content = root;
        Loaded += (_, _) =>
        {
            _tbRange.Text = SubnetScanner.SuggestRange();
            _ = StartScanAsync();
        };
        Closed += (_, _) =>
        {
            try { _cts?.Cancel(); } catch { }
        };
    }

    private static void AddHeader(Grid g, string text, int col)
    {
        var t = Ui.Txt(text, 11, "MutedBrush");
        Grid.SetColumn(t, col);
        g.Children.Add(t);
    }

    private void SetStatus(string text, string colorKey)
    {
        _status.Text = text;
        _status.Foreground = Ui.Res(colorKey);
    }

    // ------------------------------------------------------------------
    private async Task StartScanAsync()
    {
        if (_scanning) return;
        var targets = SubnetScanner.ParseTargets(_tbRange.Text, out var err);
        if (err.Length > 0)
        {
            SetStatus(Strings.T("scan.error", err), "DangerBrush");
            return;
        }
        if (targets.Count == 0) return;

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        _scanning = true;
        _found = 0;
        _done = 0;
        _total = targets.Count;
        _rows.Clear();
        _byIp.Clear();
        _resultPanel.Children.Clear();
        _empty.Visibility = Visibility.Collapsed;
        _btnScan.IsEnabled = false;
        _btnStop.IsEnabled = true;
        UpdateAddButton();
        SetStatus(Strings.T("scan.scanning", 0, _total, 0), "MutedBrush");

        string user = _tbUser.Text.Trim();
        string pass = _tbPass.Password;

        // ONVIF multicast discovery runs in parallel with the active subnet scan.
        var discoveryTask = WsDiscovery.DiscoverAsync(TimeSpan.FromSeconds(2.5), ct);

        try
        {
            await SubnetScanner.ScanAsync(
                targets, user, pass, null,
                onFound: r => Dispatcher.BeginInvoke(new Action(() => OnFound(r))),
                onProgress: (done, total) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    _done = done;
                    if (_scanning) SetStatus(Strings.T("scan.scanning", done, total, _found), "MutedBrush");
                })),
                ct: ct);

            List<DiscoveredDevice> discovered = new();
            try { discovered = await discoveryTask; } catch { }
            foreach (var d in discovered)
            {
                var ip = d.Host;
                if (string.IsNullOrEmpty(ip) || _byIp.ContainsKey(ip)) continue;
                var r = new ScanResult
                {
                    Ip = ip,
                    HttpPort = d.HttpPort > 0 ? d.HttpPort : 80,
                    HttpHttps = d.UsesHttps,
                    RtspPort = 554,
                    Onvif = true,
                    Protocol = "onvif",
                    Name = d.Name,
                    Kind = SubnetScanner.InferKindFromBanners(d.Scopes, "", "", "")
                };
                r.OpenPorts.Add(r.HttpPort);
                OnFound(r);
            }
        }
        catch (Exception ex)
        {
            SetStatus(Strings.T("scan.error", ex.Message), "DangerBrush");
        }
        finally
        {
            _scanning = false;
            _btnScan.IsEnabled = true;
            _btnStop.IsEnabled = false;
            int addable = _rows.Count(x => x.Box.IsEnabled);
            if (_rows.Count == 0)
            {
                _empty.Visibility = Visibility.Visible;
                _empty.Text = Strings.T("scan.none");
                SetStatus(Strings.T("scan.none"), "MutedBrush");
            }
            else
            {
                SetStatus(Strings.T("scan.done", _rows.Count, addable), "OkBrush");
            }
            UpdateAddButton();
        }
    }

    private void OnFound(ScanResult r)
    {
        if (_byIp.ContainsKey(r.Ip)) return;
        _byIp[r.Ip] = r;
        _found++;
        _rows.Add((AddResultRow(r), r));
        _empty.Visibility = Visibility.Collapsed;
        UpdateAddButton();
        if (_scanning) SetStatus(Strings.T("scan.scanning", _done, _total, _found), "MutedBrush");
    }

    private CheckBox AddResultRow(ScanResult r)
    {
        bool addable = !string.IsNullOrEmpty(r.Protocol);
        var grid = new Grid { Margin = new Thickness(2, 5, 2, 5) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.2, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });

        var chk = new CheckBox
        {
            IsChecked = addable,
            IsEnabled = addable,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = addable ? null : Strings.T("scan.proto.rtsp")
        };
        chk.Checked += (_, _) => UpdateAddButton();
        chk.Unchecked += (_, _) => UpdateAddButton();
        Grid.SetColumn(chk, 0);
        grid.Children.Add(chk);

        // --- device cell ---
        var devSp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = Ui.Txt($"{r.Ip}  {r.Name}".Trim(), 13, "TextBrush", true);
        devSp.Children.Add(title);
        var extraParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(r.Manufacturer)) extraParts.Add(r.Manufacturer);
        if (!string.IsNullOrWhiteSpace(r.Model) && !string.Equals(r.Model, r.Name, StringComparison.OrdinalIgnoreCase)) extraParts.Add(r.Model);
        if (!string.IsNullOrWhiteSpace(r.HttpRealm)) extraParts.Add("realm: " + r.HttpRealm);
        if (!string.IsNullOrWhiteSpace(r.HttpTitle)) extraParts.Add(r.HttpTitle);
        if (!string.IsNullOrWhiteSpace(r.RtspServer)) extraParts.Add("RTSP: " + r.RtspServer);
        if (extraParts.Count > 0)
        {
            var subTxt = Ui.Txt(string.Join(" · ", extraParts), 11, "MutedBrush");
            subTxt.ToolTip = string.Join(" · ", extraParts);
            devSp.Children.Add(subTxt);
        }
        Grid.SetColumn(devSp, 1);
        grid.Children.Add(devSp);

        // --- kind ---
        string kindText = r.Kind == "nvr" ? Strings.T("scan.kind.nvr")
            : r.Kind == "ipc" ? Strings.T("scan.kind.ipc") : Strings.T("scan.kind.unknown");
        if (r.Channels > 0) kindText += " · " + Strings.T("scan.channels", r.Channels);
        var kindTxt = Ui.Txt(kindText, 12, r.Kind == "nvr" ? "AccentBrush" : "TextBrush", r.Kind == "nvr");
        Grid.SetColumn(kindTxt, 2);
        grid.Children.Add(kindTxt);

        // --- protocol ---
        string protoText = r.Protocol switch
        {
            "onvif" => Strings.T("scan.proto.onvif"),
            "isapi" => Strings.T("scan.proto.isapi"),
            "dahua" => Strings.T("scan.proto.dahua"),
            _ => Strings.T("scan.proto.rtsp")
        };
        var protoTxt = Ui.Txt(protoText, 12, addable ? "TextBrush" : "MutedBrush");
        Grid.SetColumn(protoTxt, 3);
        grid.Children.Add(protoTxt);

        // --- ports ---
        var portsTxt = Ui.Txt(string.Join(", ", r.OpenPorts), 11, "MutedBrush");
        Grid.SetColumn(portsTxt, 4);
        grid.Children.Add(portsTxt);

        _resultPanel.Children.Add(grid);
        return chk;
    }

    private void SetAll(bool on)
    {
        foreach (var x in _rows)
        {
            if (x.Box.IsEnabled) x.Box.IsChecked = on;
        }
        UpdateAddButton();
    }

    private void UpdateAddButton()
    {
        int n = _rows.Count(x => x.Box.IsEnabled && x.Box.IsChecked == true);
        _btnAdd.Content = Strings.T("scan.addSelected", n);
        _btnAdd.IsEnabled = n > 0;
    }

    private void ConfirmSelection()
    {
        var picked = _rows.Where(x => x.Box.IsEnabled && x.Box.IsChecked == true).Select(x => x.Result).ToList();
        if (picked.Count == 0) return;
        try { _cts?.Cancel(); } catch { }
        SelectedResults = picked;
        DialogResult = true;
        Close();
    }
}
