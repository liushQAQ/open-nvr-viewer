using System.Windows;
using System.Windows.Controls;
using OpenNvrViewer.Core;

namespace OpenNvrViewer.Views;

/// <summary>Manage live-view directories (camera groups): create, rename, delete, pick whole NVRs or single cameras.</summary>
public sealed class GroupsDialog : Window
{
    private readonly List<CameraGroup> _groups = new();
    private readonly IReadOnlyList<DeviceConfig> _devices;
    private readonly ListBox _lst = new();
    private readonly TextBox _tbName = new();
    private readonly CameraCheckList _cams = new();
    private readonly TextBlock _count = new();
    private readonly TextBlock _error = new();
    private string? _curId;
    private bool _loading;

    public GroupsDialog(Window owner, IEnumerable<CameraGroup> groups, IReadOnlyList<DeviceConfig> devices)
    {
        _devices = devices;
        foreach (var g in groups)
        {
            _groups.Add(new CameraGroup
            {
                Id = g.Id,
                Name = g.Name,
                DeviceIds = g.DeviceIds.ToList(),
                CameraIds = g.CameraIds.ToList()
            });
        }

        Title = Strings.T("groups.title");
        Width = 780;
        Height = 640;
        MinWidth = 620;
        MinHeight = 480;
        Owner = owner;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Ui.Res("BgBrush");
        FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI");
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.CanResizeWithGrip;

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // hint
        root.RowDefinitions.Add(new RowDefinition());                            // content
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // error
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // buttons

        var hint = Ui.Txt(Strings.T("groups.hint"), 12, "MutedBrush");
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

        // ---------- left: directory list ----------
        var left = new DockPanel { LastChildFill = true };
        var lblList = Ui.Txt(Strings.T("groups.list"), 12, "MutedBrush");
        DockPanel.SetDock(lblList, Dock.Top);
        left.Children.Add(lblList);
        var listTools = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        var listButtons = new StackPanel { Orientation = Orientation.Horizontal };
        var btnNew = Ui.Btn(Strings.T("groups.new"));
        btnNew.Padding = new Thickness(8, 3, 8, 3);
        btnNew.Click += (_, _) => AddGroup();
        var btnDel = Ui.Btn(Strings.T("groups.delete"), "DangerButton");
        btnDel.Padding = new Thickness(8, 3, 8, 3);
        btnDel.Margin = new Thickness(6, 0, 0, 0);
        btnDel.Click += (_, _) => DeleteGroup();
        listButtons.Children.Add(btnNew);
        listButtons.Children.Add(btnDel);
        listTools.Children.Add(listButtons);
        var btnFromDevices = Ui.Btn(Strings.T("groups.fromDevices"), null, Strings.T("groups.fromDevices.tip"));
        btnFromDevices.Padding = new Thickness(8, 3, 8, 3);
        btnFromDevices.Margin = new Thickness(0, 6, 0, 0);
        btnFromDevices.Click += (_, _) => AddGroupsFromDevices();
        listTools.Children.Add(btnFromDevices);
        DockPanel.SetDock(listTools, Dock.Top);
        left.Children.Add(listTools);
        _lst.Margin = new Thickness(0, 4, 0, 4);
        _lst.SelectionChanged += (_, _) => OnListSelectionChanged();
        left.Children.Add(_lst);
        Grid.SetColumn(left, 0);
        body.Children.Add(left);

        // ---------- right: editor ----------
        var right = new Grid();
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // name
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // camera bar
        right.RowDefinitions.Add(new RowDefinition());                            // checklist

        var nameRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 8) };
        var lblName = Ui.Txt(Strings.T("groups.name"), 12, "MutedBrush");
        lblName.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(lblName, Dock.Left);
        nameRow.Children.Add(lblName);
        _tbName.TextChanged += (_, _) =>
        {
            if (_loading) return;
            var g = CurrentGroup;
            if (g == null) return;
            g.Name = _tbName.Text;
            RefreshListKeepSelection();
        };
        nameRow.Children.Add(_tbName);
        Grid.SetRow(nameRow, 0);
        right.Children.Add(nameRow);

        var camBar = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 6) };
        var lblCam = Ui.Txt(Strings.T("groups.cameras"), 12, "MutedBrush");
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
        Grid.SetRow(camBar, 1);
        right.Children.Add(camBar);

        _cams.SelectionChanged += () =>
        {
            if (_loading) return;
            CommitCurrent();
            UpdateCount();
            RefreshListKeepSelection();
        };
        Grid.SetRow(_cams, 2);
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
        var btnSave = Ui.Btn(Strings.T("common.save"), "AccentButton");
        btnSave.Margin = new Thickness(8, 0, 0, 0);
        btnSave.Click += (_, _) => Confirm();
        buttons.Children.Add(btnCancel);
        buttons.Children.Add(btnSave);
        Grid.SetRow(buttons, 3);
        root.Children.Add(buttons);

        Content = root;

        _curId = _groups.FirstOrDefault()?.Id;
        RefreshList();
        LoadCurrent();
    }

    private CameraGroup? CurrentGroup => _groups.FirstOrDefault(g => g.Id == _curId);

    private void RefreshList()
    {
        _loading = true;
        _lst.Items.Clear();
        foreach (var g in _groups)
        {
            var name = string.IsNullOrWhiteSpace(g.Name) ? "—" : g.Name.Trim();
            var n = CameraSelection.ResolveCameraIds(g, _devices).Count;
            _lst.Items.Add(Strings.T("groups.item", name, n));
        }
        _lst.SelectedIndex = _groups.FindIndex(g => g.Id == _curId);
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
        if (idx < 0 || idx >= _groups.Count) return;
        var id = _groups[idx].Id;
        if (id == _curId) return;
        CommitCurrent();
        _curId = id;
        LoadCurrent();
    }

    private void LoadCurrent()
    {
        var g = CurrentGroup;
        _loading = true;
        _tbName.Text = g?.Name ?? "";
        var initial = g == null ? new List<string>() : CameraSelection.ResolveCameraIds(g, _devices).ToList();
        _cams.Load(_devices, initial);
        _loading = false;
        UpdateCount();
    }

    private void CommitCurrent()
    {
        var g = CurrentGroup;
        if (g == null) return;
        g.Name = _tbName.Text.Trim();
        var checkedIds = _cams.GetCheckedCameraIds();
        var fullDevices = new HashSet<string>(_cams.GetFullyCheckedDeviceIds());
        g.DeviceIds = _devices.Where(d => fullDevices.Contains(d.Id)).Select(d => d.Id).ToList();
        var fullCams = new HashSet<string>(_devices.Where(d => fullDevices.Contains(d.Id)).SelectMany(d => d.Cameras.Select(c => c.Id)));
        g.CameraIds = checkedIds.Where(id => !fullCams.Contains(id)).ToList();
    }

    private void UpdateCount()
    {
        _count.Text = Strings.T("cams.picked", _cams.CheckedCount, _cams.TotalCount);
    }

    private void AddGroup()
    {
        CommitCurrent();
        var g = new CameraGroup { Name = NextName() };
        _groups.Add(g);
        _curId = g.Id;
        _error.Text = "";
        RefreshList();
        LoadCurrent();
        _tbName.Focus();
        _tbName.SelectAll();
    }

    private string NextName()
    {
        for (int i = 1; i < 1000; i++)
        {
            var n = Strings.T("groups.defaultName", i);
            if (_groups.All(g => !string.Equals(g.Name.Trim(), n, StringComparison.OrdinalIgnoreCase))) return n;
        }
        return "目录";
    }

    /// <summary>One-click helper: create one directory per NVR (all of its channels selected).</summary>
    private void AddGroupsFromDevices()
    {
        CommitCurrent();
        int added = 0;
        foreach (var dev in _devices)
        {
            if (dev.Cameras.Count == 0) continue;
            if (_groups.Any(g => g.DeviceIds.Contains(dev.Id) && g.CameraIds.Count == 0)) continue;
            var baseName = string.IsNullOrWhiteSpace(dev.Name) ? dev.Host : dev.Name.Trim();
            if (string.IsNullOrWhiteSpace(baseName)) continue;
            var name = baseName;
            int n = 2;
            while (_groups.Any(g => string.Equals(g.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)))
                name = $"{baseName} ({n++})";
            var g = new CameraGroup { Name = name };
            g.DeviceIds.Add(dev.Id);
            _groups.Add(g);
            if (_curId == null) _curId = g.Id;
            added++;
        }
        _error.Foreground = Ui.Res("MutedBrush");
        _error.Text = added == 0 ? Strings.T("groups.fromDevices.none") : "";
        RefreshList();
        if (_curId != null) LoadCurrent();
        if (added > 0) AppState.Toast(Strings.T("groups.fromDevices.done", added));
    }

    private void DeleteGroup()
    {
        var g = CurrentGroup;
        if (g == null) return;
        if (!Ui.Confirm(this, Strings.T("groups.delete.confirm", string.IsNullOrWhiteSpace(g.Name) ? "—" : g.Name.Trim()))) return;
        int idx = _groups.IndexOf(g);
        _groups.Remove(g);
        _curId = _groups.Count == 0 ? null : _groups[Math.Min(idx, _groups.Count - 1)].Id;
        _error.Text = "";
        RefreshList();
        LoadCurrent();
    }

    private void Confirm()
    {
        CommitCurrent();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in _groups)
        {
            var name = g.Name.Trim();
            if (name.Length == 0)
            {
                ShowErrorOn(g, Strings.T("groups.needName"));
                return;
            }
            if (!seen.Add(name))
            {
                ShowErrorOn(g, Strings.T("groups.dupName", name));
                return;
            }
            if (CameraSelection.ResolveCameraIds(g, _devices).Count == 0)
            {
                ShowErrorOn(g, Strings.T("groups.needCamera", name));
                return;
            }
        }

        AppState.Data.Groups = _groups;
        AppState.Save();
        DialogResult = true;
        Close();
    }

    private void ShowErrorOn(CameraGroup g, string message)
    {
        _error.Foreground = Ui.Res("DangerBrush");
        _error.Text = message;
        _curId = g.Id;
        RefreshList();
        LoadCurrent();
    }
}
