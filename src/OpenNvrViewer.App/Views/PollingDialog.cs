using System.Windows;
using System.Windows.Controls;
using OpenNvrViewer.Core;

namespace OpenNvrViewer.Views;

/// <summary>Polling (tour) plans: create/edit/delete named plans, each with its own cameras, interval and page size.</summary>
public sealed class PollingDialog : Window
{
    private readonly List<PollPlan> _plans = new();
    private readonly IReadOnlyList<DeviceConfig> _devices;
    private readonly ListBox _lst = new();
    private readonly TextBox _tbName = new();
    private readonly ComboBox _cmbInterval = new();
    private readonly ComboBox _cmbPageSize = new();
    private readonly ComboBox _cmbQuality = new();
    private readonly CameraCheckList _cams = new();
    private readonly TextBlock _count = new();
    private readonly TextBlock _error = new();
    private string? _curId;
    private bool _loading;

    public bool StartRequested { get; private set; }
    public PollPlan? SelectedPlan { get; private set; }

    public PollingDialog(Window owner, IReadOnlyList<DeviceConfig> devices, IEnumerable<PollPlan> plans, IEnumerable<string> defaultCameraIds)
    {
        _devices = devices;
        foreach (var p in plans)
        {
            _plans.Add(new PollPlan
            {
                Id = p.Id,
                Name = p.Name,
                CameraIds = p.CameraIds.ToList(),
                IntervalSeconds = p.IntervalSeconds,
                PageSize = p.PageSize,
                Quality = PollingQuality.Normalize(p.Quality)
            });
        }
        if (_plans.Count == 0)
        {
            _plans.Add(new PollPlan
            {
                Name = Strings.T("poll.plan.defaultName", "A"),
                CameraIds = defaultCameraIds.ToList(),
                IntervalSeconds = Math.Clamp(AppState.Settings.PollSeconds, 5, 3600),
                PageSize = PollingPlanner.NormalizePageSize(AppState.Settings.PollPageSize)
            });
        }

        Title = Strings.T("poll.title");
        Width = 820;
        Height = 680;
        MinWidth = 640;
        MinHeight = 520;
        Owner = owner;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Ui.Res("BgBrush");
        FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI");
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.CanResizeWithGrip;

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // hint
        root.RowDefinitions.Add(new RowDefinition());                            // body
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // error
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // buttons

        var hint = Ui.Txt(Strings.T("poll.hint"), 12, "MutedBrush");
        hint.TextWrapping = TextWrapping.Wrap;
        hint.Margin = new Thickness(0, 0, 0, 10);
        Grid.SetRow(hint, 0);
        root.Children.Add(hint);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        // ---------- left: plan list ----------
        var left = new DockPanel { LastChildFill = true };
        var lblList = Ui.Txt(Strings.T("poll.plans"), 12, "MutedBrush");
        DockPanel.SetDock(lblList, Dock.Top);
        left.Children.Add(lblList);

        var listButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        var btnNew = Ui.Btn(Strings.T("poll.plan.new"));
        btnNew.Padding = new Thickness(8, 3, 8, 3);
        btnNew.Click += (_, _) => AddPlan();
        var btnCopy = Ui.Btn(Strings.T("poll.plan.copy"));
        btnCopy.Padding = new Thickness(8, 3, 8, 3);
        btnCopy.Margin = new Thickness(6, 0, 0, 0);
        btnCopy.Click += (_, _) => CopyPlan();
        listButtons.Children.Add(btnNew);
        listButtons.Children.Add(btnCopy);
        DockPanel.SetDock(listButtons, Dock.Top);
        left.Children.Add(listButtons);

        var delRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        var btnDel = Ui.Btn(Strings.T("poll.plan.delete"), "DangerButton");
        btnDel.Padding = new Thickness(8, 3, 8, 3);
        btnDel.Click += (_, _) => DeletePlan();
        delRow.Children.Add(btnDel);
        DockPanel.SetDock(delRow, Dock.Bottom);
        left.Children.Add(delRow);

        _lst.Margin = new Thickness(0, 4, 0, 4);
        _lst.SelectionChanged += (_, _) => OnListSelectionChanged();
        left.Children.Add(_lst);
        Grid.SetColumn(left, 0);
        body.Children.Add(left);

        // ---------- right: editor ----------
        var right = new Grid();
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // name
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // interval + page size
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // camera bar
        right.RowDefinitions.Add(new RowDefinition());                            // checklist

        var nameRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 8) };
        var lblName = Ui.Txt(Strings.T("poll.plan.name"), 12, "MutedBrush");
        lblName.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(lblName, Dock.Left);
        nameRow.Children.Add(lblName);
        _tbName.TextChanged += (_, _) =>
        {
            if (_loading) return;
            var p = CurrentPlan;
            if (p == null) return;
            p.Name = _tbName.Text;
            RefreshListKeepSelection();
        };
        nameRow.Children.Add(_tbName);
        Grid.SetRow(nameRow, 0);
        right.Children.Add(nameRow);

        var setGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        setGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        setGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        setGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var intervalSp = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
        var lblInterval = Ui.Txt(Strings.T("poll.interval"), 12, "MutedBrush");
        lblInterval.Margin = new Thickness(0, 0, 0, 4);
        intervalSp.Children.Add(lblInterval);
        intervalSp.Children.Add(_cmbInterval);
        Grid.SetColumn(intervalSp, 0);
        setGrid.Children.Add(intervalSp);

        var pageSp = new StackPanel();
        var lblPage = Ui.Txt(Strings.T("poll.pageSize"), 12, "MutedBrush");
        lblPage.Margin = new Thickness(0, 0, 0, 4);
        pageSp.Children.Add(lblPage);
        pageSp.Children.Add(_cmbPageSize);
        Grid.SetColumn(pageSp, 1);
        setGrid.Children.Add(pageSp);

        var qualitySp = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
        var lblQuality = Ui.Txt(Strings.T("poll.quality"), 12, "MutedBrush");
        lblQuality.Margin = new Thickness(0, 0, 0, 4);
        _cmbQuality.ToolTip = Strings.T("poll.quality.hint");
        qualitySp.Children.Add(lblQuality);
        qualitySp.Children.Add(_cmbQuality);
        Grid.SetColumn(qualitySp, 2);
        setGrid.Children.Add(qualitySp);
        Grid.SetRow(setGrid, 1);
        right.Children.Add(setGrid);

        var camBar = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 6) };
        var lblCam = Ui.Txt(Strings.T("poll.cameras"), 12, "MutedBrush");
        DockPanel.SetDock(lblCam, Dock.Left);
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        var btnAll = Ui.Btn(Strings.T("cams.all"));
        btnAll.Padding = new Thickness(8, 2, 8, 2);
        btnAll.Click += (_, _) => _cams.SetAll(true);
        var btnNone = Ui.Btn(Strings.T("cams.none"));
        btnNone.Padding = new Thickness(8, 2, 8, 2);
        btnNone.Margin = new Thickness(6, 0, 0, 0);
        btnNone.Click += (_, _) => _cams.SetAll(false);
        _count.FontSize = 12;
        _count.Foreground = Ui.Res("MutedBrush");
        _count.VerticalAlignment = VerticalAlignment.Center;
        _count.Margin = new Thickness(10, 0, 0, 0);
        tools.Children.Add(btnAll);
        tools.Children.Add(btnNone);
        tools.Children.Add(_count);
        DockPanel.SetDock(tools, Dock.Right);
        camBar.Children.Add(tools);
        camBar.Children.Add(lblCam);
        Grid.SetRow(camBar, 2);
        right.Children.Add(camBar);

        _cams.SelectionChanged += () =>
        {
            if (_loading) return;
            CommitCurrent();
            UpdateCount();
            RefreshListKeepSelection();
        };
        Grid.SetRow(_cams, 3);
        right.Children.Add(_cams);

        Grid.SetColumn(right, 2);
        body.Children.Add(right);

        // ---------- error ----------
        _error.FontSize = 12;
        _error.Foreground = Ui.Res("DangerBrush");
        _error.Margin = new Thickness(0, 8, 0, 0);
        Grid.SetRow(_error, 2);
        root.Children.Add(_error);

        // ---------- buttons ----------
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var btnCancel = Ui.Btn(Strings.T("common.cancel"));
        btnCancel.Click += (_, _) => Close();
        var btnSave = Ui.Btn(Strings.T("poll.save"));
        btnSave.Margin = new Thickness(8, 0, 0, 0);
        btnSave.Click += (_, _) => SaveAll(start: false);
        var btnStart = Ui.Btn(Strings.T("poll.start"), "AccentButton");
        btnStart.Margin = new Thickness(8, 0, 0, 0);
        btnStart.Click += (_, _) => SaveAll(start: true);
        buttons.Children.Add(btnCancel);
        buttons.Children.Add(btnSave);
        buttons.Children.Add(btnStart);
        Grid.SetRow(buttons, 3);
        root.Children.Add(buttons);

        Content = root;

        // Remember which plan was used last.
        var want = AppState.Settings.ActivePollPlanId;
        _curId = _plans.FirstOrDefault(p => p.Id == want)?.Id ?? _plans.First().Id;
        RefreshList();
        LoadCurrent();
    }

    private PollPlan? CurrentPlan => _plans.FirstOrDefault(p => p.Id == _curId);

    private void RefreshList()
    {
        _loading = true;
        _lst.Items.Clear();
        foreach (var p in _plans)
        {
            var name = string.IsNullOrWhiteSpace(p.Name) ? "—" : p.Name.Trim();
            _lst.Items.Add(Strings.T("poll.plan.item", name, p.CameraIds.Count));
        }
        _lst.SelectedIndex = _plans.FindIndex(p => p.Id == _curId);
        _loading = false;
    }

    private void RefreshListKeepSelection()
    {
        int sel = _lst.SelectedIndex;
        RefreshList();
        _loading = true;
        _lst.SelectedIndex = sel;
        _loading = false;
    }

    private void OnListSelectionChanged()
    {
        if (_loading) return;
        int idx = _lst.SelectedIndex;
        if (idx < 0 || idx >= _plans.Count) return;
        var id = _plans[idx].Id;
        if (id == _curId) return;
        CommitCurrent();
        _curId = id;
        LoadCurrent();
    }

    private void PopulateInterval(int want)
    {
        _cmbInterval.Items.Clear();
        var values = new List<int> { 5, 10, 15, 30, 60, 120, 300, 600 };
        want = Math.Clamp(want, 5, 3600);
        if (!values.Contains(want)) values.Add(want);
        values.Sort();
        int idx = 0;
        for (int i = 0; i < values.Count; i++)
        {
            _cmbInterval.Items.Add(new ComboBoxItem { Content = Strings.T("poll.seconds", values[i]), Tag = values[i] });
            if (values[i] == want) idx = i;
        }
        _cmbInterval.SelectedIndex = idx;
    }

    private void PopulatePageSize(int want)
    {
        _cmbPageSize.Items.Clear();
        var sizes = new[] { 1, 4, 6, 9, 16 };
        want = PollingPlanner.NormalizePageSize(want);
        int idx = 0;
        for (int i = 0; i < sizes.Length; i++)
        {
            _cmbPageSize.Items.Add(new ComboBoxItem { Content = Strings.T("poll.pageSize." + sizes[i]), Tag = sizes[i] });
            if (sizes[i] == want) idx = i;
        }
        _cmbPageSize.SelectedIndex = idx;
    }

    private void PopulateQuality(int want)
    {
        _cmbQuality.Items.Clear();
        want = PollingQuality.Normalize(want);
        var entries = new[]
        {
            (Value: PollingQuality.Auto, Key: "auto"),
            (Value: PollingQuality.High, Key: "high"),
            (Value: PollingQuality.Low, Key: "low")
        };
        int idx = 0;
        for (int i = 0; i < entries.Length; i++)
        {
            _cmbQuality.Items.Add(new ComboBoxItem
            {
                Content = Strings.T("poll.quality." + entries[i].Key),
                Tag = entries[i].Value
            });
            if (entries[i].Value == want) idx = i;
        }
        _cmbQuality.SelectedIndex = idx;
    }

    private void LoadCurrent()
    {
        var p = CurrentPlan;
        _loading = true;
        _tbName.Text = p?.Name ?? "";
        PopulateInterval(p?.IntervalSeconds ?? 15);
        PopulatePageSize(p?.PageSize ?? 4);
        PopulateQuality(p?.Quality ?? PollingQuality.Auto);
        _cams.Load(_devices, p?.CameraIds ?? new List<string>());
        _loading = false;
        UpdateCount();
    }

    private void CommitCurrent()
    {
        var p = CurrentPlan;
        if (p == null) return;
        p.Name = _tbName.Text.Trim();
        if (_cmbInterval.SelectedItem is ComboBoxItem ci && ci.Tag is int sec) p.IntervalSeconds = Math.Clamp(sec, 5, 3600);
        if (_cmbPageSize.SelectedItem is ComboBoxItem cp && cp.Tag is int ps) p.PageSize = PollingPlanner.NormalizePageSize(ps);
        if (_cmbQuality.SelectedItem is ComboBoxItem cq && cq.Tag is int q) p.Quality = PollingQuality.Normalize(q);
        // Keep the configured camera order (device / order field) so polling follows the mosaic order.
        var order = _devices.SelectMany(d => d.Cameras.Select(c => c.Id)).ToList();
        var picked = _cams.GetCheckedCameraIds();
        p.CameraIds = order.Where(picked.Contains).ToList();
    }

    private void UpdateCount()
    {
        _count.Text = Strings.T("cams.picked", _cams.CheckedCount, _cams.TotalCount);
    }

    private void AddPlan()
    {
        CommitCurrent();
        var p = new PollPlan
        {
            Name = NextName(false),
            IntervalSeconds = 15,
            PageSize = 4,
            Quality = PollingQuality.Auto
        };
        _plans.Add(p);
        _curId = p.Id;
        _error.Text = "";
        RefreshList();
        LoadCurrent();
        _tbName.Focus();
        _tbName.SelectAll();
    }

    private void CopyPlan()
    {
        var src = CurrentPlan;
        if (src == null) return;
        CommitCurrent();
        var copy = new PollPlan
        {
            Name = NextName(true, src.Name.Trim()),
            CameraIds = src.CameraIds.ToList(),
            IntervalSeconds = src.IntervalSeconds,
            PageSize = src.PageSize,
            Quality = src.Quality
        };
        _plans.Add(copy);
        _curId = copy.Id;
        _error.Text = "";
        RefreshList();
        LoadCurrent();
    }

    private void DeletePlan()
    {
        var p = CurrentPlan;
        if (p == null) return;
        if (!Ui.Confirm(this, Strings.T("poll.plan.delete.confirm", string.IsNullOrWhiteSpace(p.Name) ? "—" : p.Name.Trim()))) return;
        int idx = _plans.IndexOf(p);
        _plans.Remove(p);
        _curId = _plans.Count == 0 ? null : _plans[Math.Min(idx, _plans.Count - 1)].Id;
        _error.Text = "";
        RefreshList();
        LoadCurrent();
    }

    private string NextName(bool copy, string baseName = "")
    {
        if (copy)
        {
            var b = string.IsNullOrWhiteSpace(baseName) ? "方案" : baseName;
            var candidate = b + Strings.T("poll.plan.copySuffix");
            int n = 2;
            while (_plans.Any(p => string.Equals(p.Name.Trim(), candidate, StringComparison.OrdinalIgnoreCase)))
                candidate = b + Strings.T("poll.plan.copySuffix") + " " + n++;
            return candidate;
        }
        for (char c = 'A'; c <= 'Z'; c++)
        {
            var n = Strings.T("poll.plan.defaultName", c.ToString());
            if (_plans.All(p => !string.Equals(p.Name.Trim(), n, StringComparison.OrdinalIgnoreCase))) return n;
        }
        for (int i = 1; i < 1000; i++)
        {
            var n = Strings.T("poll.plan.defaultName", i.ToString());
            if (_plans.All(p => !string.Equals(p.Name.Trim(), n, StringComparison.OrdinalIgnoreCase))) return n;
        }
        return "方案";
    }

    private void SaveAll(bool start)
    {
        CommitCurrent();
        if (_plans.Count == 0)
        {
            _error.Text = Strings.T("poll.plan.empty");
            return;
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in _plans)
        {
            var name = p.Name.Trim();
            if (name.Length == 0)
            {
                ShowErrorOn(p, Strings.T("poll.plan.needName"));
                return;
            }
            if (!seen.Add(name))
            {
                ShowErrorOn(p, Strings.T("poll.plan.dupName", name));
                return;
            }
            if (p.CameraIds.Count == 0)
            {
                ShowErrorOn(p, Strings.T("poll.needCamera"));
                return;
            }
        }

        AppState.Data.PollPlans = _plans;
        var cur = CurrentPlan;
        if (cur != null)
        {
            AppState.Settings.ActivePollPlanId = cur.Id;
            // Keep legacy single-plan fields in sync for compatibility.
            AppState.Settings.PollCameraIds = cur.CameraIds.ToList();
            AppState.Settings.PollSeconds = cur.IntervalSeconds;
            AppState.Settings.PollPageSize = cur.PageSize;
        }
        AppState.Save();
        SelectedPlan = cur;
        StartRequested = start;
        DialogResult = true;
        Close();
    }

    private void ShowErrorOn(PollPlan p, string message)
    {
        _error.Text = message;
        _curId = p.Id;
        RefreshList();
        LoadCurrent();
    }
}
