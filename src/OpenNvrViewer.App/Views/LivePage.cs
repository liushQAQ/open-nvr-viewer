using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using OpenNvrViewer.Core;

namespace OpenNvrViewer.Views;

/// <summary>Live view page: mosaic / single view with a toolbar, plus polling (tour) mode.</summary>
public sealed class LivePage : UserControl, IPage
{
    private readonly UniformGrid _grid = new();
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _empty;
    private readonly ComboBox _cmbMode = new();
    private readonly ComboBox _cmbColumns = new();
    private readonly ComboBox _cmbSingle = new();
    private readonly ComboBox _cmbGroup = new();
    private readonly Button _btnGroups;
    private readonly ComboBox _cmbMaxLive = new();
    private readonly TextBlock _lblCamera;
    private readonly TextBlock _lblColumns;
    private readonly Border _singleBox;
    private readonly Border _columnsBox;
    private readonly Border _pageBox;
    private readonly ComboBox _cmbPage = new();
    private readonly Button _btnPrevPage;
    private readonly Button _btnNextPage;
    private readonly TextBlock _pageLbl;
    private readonly Button _btnHidden;
    private readonly TextBox _tbSingleSearch = new();
    private readonly TextBlock _lblSingleStatus = new();
    private readonly Button _btnDuty;
    private readonly Border _dutyExit;
    private readonly Dictionary<string, (string Text, string Color)> _statusCache = new();
    private Popup? _hiddenPopup;
    private static readonly int[] PageSizes = { 4, 9, 16, 25 };
    private int _pageIndex;
    private readonly Button _btnPoll;
    private StackPanel _maxBox = null!;
    private readonly Border _pollBar;
    private readonly Border _toolbar;
    private readonly TextBlock _pollLbl;
    private readonly UniformGrid _pollGrid = new();
    private readonly DispatcherTimer _pollTimer = new();
    private readonly Dictionary<string, CameraTile> _tiles = new();
    private readonly Dictionary<string, CameraRef> _byId = new();
    private List<CameraRef> _cams = new();
    private List<List<CameraRef>> _pollPages = new();
    private int _pollIndex;
    private int _pollInterval = 15;
    private int _pollQuality = PollingQuality.Auto;
    private int _pollPageSize = 4;
    private string _pollPlanName = "";
    private bool _pollActive;
    private bool _singleMode;
    private bool _loading;
    private bool _hidden = true;
    private int _layoutGen;
    private bool _focusMode;
    private bool _dutyMode;
    private CameraTile? _focusTile;
    private CameraTile? _dropTargetTile;

    public bool IsFocusMode => _focusMode;
    public bool IsDutyMode => _dutyMode;

    public LivePage()
    {
        AppState.CamerasChanged += OnCamerasChanged;
        AppState.StreamPreferenceChanged += () => Dispatcher.BeginInvoke(new Action(() =>
        {
            foreach (var t in _tiles.Values) t.ApplyStreamPreference();
            // MaxLiveStreams may have changed in settings: re-apply the live budget.
            if (!_hidden && !_pollActive && !_focusMode) ApplyLayout();
        }));
        AppState.SelectionChanged += id => Dispatcher.BeginInvoke(new Action(() =>
        {
            HighlightSelection();
            UpdateSingleStatusLabel();
            SaveCurrentLayout();
            // Single view shows only the selected camera: picking another camera in the
            // "摄像头" dropdown must switch the pane right away (previously it only recoloured
            // the border and kept showing the old camera).
            if (_singleMode && !_pollActive && !_hidden && !_focusMode)
            {
                try { AppState.Save(); } catch { }
                ApplyLayout();
            }
        }));

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());

        // ---------- toolbar ----------
        var tb = new Border
        {
            Padding = new Thickness(10, 8, 10, 8),
            BorderBrush = Ui.Res("LineBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        _toolbar = tb;
        // Two real columns: the filter controls wrap inside their own column and the right-hand
        // buttons always keep their own space — they can never overlap the "同播" selector again.
        var bar = new Grid();
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        // ---------- directory (camera group) filter ----------
        var grpLbl = MakeLabel(Strings.T("live.group"));
        grpLbl.Margin = new Thickness(0, 0, 6, 0);
        _cmbGroup.Width = 150;
        _cmbGroup.Margin = new Thickness(0, 0, 4, 0);
        _cmbGroup.ToolTip = Strings.T("live.group.hint");
        _cmbGroup.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            var id = (_cmbGroup.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
            if (AppState.Settings.LiveGroupId == id) return;
            SaveCurrentLayout();
            AppState.Settings.LiveGroupId = id;
            LoadLayoutForGroup(id);
            RefreshSingleCombo();
            try { AppState.Save(); } catch { }
            ApplyLayout();
            HighlightSelection();
        };
        _btnGroups = Ui.Btn(Strings.T("live.group.manage"), null, Strings.T("live.group.manage.tip"));
        _btnGroups.Padding = new Thickness(8, 3, 8, 3);
        _btnGroups.Margin = new Thickness(0, 0, 12, 0);
        _btnGroups.Click += (_, _) => OpenGroupsDialog();
        left.Children.Add(Ui.HStack(grpLbl, _cmbGroup, _btnGroups));

        var modeLbl = MakeLabel(Strings.T("live.mode"));
        modeLbl.Margin = new Thickness(0, 0, 6, 0);
        _cmbMode.Width = 110;
        _cmbMode.Margin = new Thickness(0, 0, 12, 0);
        _cmbMode.Items.Add(new ComboBoxItem { Content = Strings.T("live.mode.mosaic") });
        _cmbMode.Items.Add(new ComboBoxItem { Content = Strings.T("live.mode.single") });
        _cmbMode.SelectedIndex = 0;
        _cmbMode.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            _singleMode = _cmbMode.SelectedIndex == 1;
            SaveCurrentLayout();
            try { AppState.Save(); } catch { }
            ApplyLayout();
        };
        left.Children.Add(Ui.HStack(modeLbl, _cmbMode));

        _lblCamera = MakeLabel(Strings.T("live.camera"));
        _cmbSingle.Width = 160;
        _cmbSingle.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            if (_cmbSingle.SelectedItem is ComboBoxItem it && it.Tag is string id)
            {
                AppState.SetSelectedCamera(id);
                UpdateSingleStatusLabel();
            }
        };
        _tbSingleSearch.Width = 96;
        _tbSingleSearch.Height = 30;
        _tbSingleSearch.ToolTip = Strings.T("live.camera.searchTip");
        _tbSingleSearch.TextChanged += (_, _) =>
        {
            if (_loading) return;
            RefreshSingleCombo();
        };
        _lblSingleStatus.Foreground = Ui.Res("MutedBrush");
        _lblSingleStatus.FontSize = 12;
        _lblSingleStatus.Margin = new Thickness(8, 0, 0, 0);
        _lblSingleStatus.VerticalAlignment = VerticalAlignment.Center;
        _lblSingleStatus.MaxWidth = 130;
        _lblSingleStatus.TextTrimming = TextTrimming.CharacterEllipsis;
        var singleRow = Ui.HStack(_lblCamera, _cmbSingle,
            MakeLabel(Strings.T("live.camera.search")), _tbSingleSearch, _lblSingleStatus);
        singleRow.Margin = new Thickness(0, 0, 12, 0);
        _singleBox = new Border { Child = singleRow };
        _singleBox.Visibility = Visibility.Collapsed;
        left.Children.Add(_singleBox);

        _lblColumns = MakeLabel(Strings.T("live.columns"));
        _cmbColumns.Width = 80;
        foreach (var c in new[] { Strings.T("live.columns.auto"), "2", "3", "4", "5" })
            _cmbColumns.Items.Add(new ComboBoxItem { Content = c });
        _cmbColumns.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            var idx = _cmbColumns.SelectedIndex;
            AppState.Settings.MosaicColumns = idx <= 0 ? 0 : idx + 1;
            SaveCurrentLayout();
            try { AppState.Save(); } catch { }
            ApplyLayout();
        };
        var colRow = Ui.HStack(_lblColumns, _cmbColumns);
        _columnsBox = new Border { Child = colRow };
        left.Children.Add(_columnsBox);

        // ---------- mosaic paging ----------
        var pgRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        pgRow.Children.Add(MakeLabel(Strings.T("live.pageSize")));
        _cmbPage.Width = 76;
        _cmbPage.Items.Add(new ComboBoxItem { Content = Strings.T("live.pageAll") });
        foreach (var n in PageSizes) _cmbPage.Items.Add(new ComboBoxItem { Content = n.ToString() });
        _cmbPage.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            var idx = _cmbPage.SelectedIndex;
            AppState.Settings.MosaicPageSize = idx <= 0 ? 0 : PageSizes[idx - 1];
            _pageIndex = 0;
            SaveCurrentLayout();
            try { AppState.Save(); } catch { }
            ApplyLayout();
        };
        pgRow.Children.Add(_cmbPage);
        _btnPrevPage = Ui.Btn("‹", null, Strings.T("live.page.prev"));
        _btnPrevPage.Margin = new Thickness(8, 0, 0, 0);
        _btnPrevPage.Padding = new Thickness(8, 3, 8, 3);
        _btnPrevPage.Click += (_, _) => GoPage(-1);
        pgRow.Children.Add(_btnPrevPage);
        _pageLbl = Ui.Txt("1/1", 12, "MutedBrush", true);
        _pageLbl.VerticalAlignment = VerticalAlignment.Center;
        _pageLbl.Margin = new Thickness(8, 0, 8, 0);
        pgRow.Children.Add(_pageLbl);
        _btnNextPage = Ui.Btn("›", null, Strings.T("live.page.next"));
        _btnNextPage.Padding = new Thickness(8, 3, 8, 3);
        _btnNextPage.Click += (_, _) => GoPage(1);
        pgRow.Children.Add(_btnNextPage);
        _pageBox = new Border { Child = pgRow, Margin = new Thickness(0, 0, 10, 0) };
        left.Children.Add(_pageBox);

        _btnPoll = Ui.Btn(Strings.T("live.poll"));
        _btnPoll.Margin = new Thickness(12, 0, 0, 0);
        _btnPoll.ToolTip = Strings.T("poll.hint");
        _btnPoll.Click += (_, _) => OpenPollingDialog();
        left.Children.Add(_btnPoll);

        var maxLbl = MakeLabel(Strings.T("live.maxLive"));
        maxLbl.ToolTip = Strings.T("live.tip.maxLive");
        _cmbMaxLive.Width = 64;
        _cmbMaxLive.ToolTip = Strings.T("live.tip.maxLive");
        _cmbMaxLive.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            if ((_cmbMaxLive.SelectedItem as ComboBoxItem)?.Tag is int n)
            {
                AppState.Settings.MaxLiveStreams = Math.Clamp(n, 1, 25);
                try { AppState.Save(); } catch { }
                ApplyLayout();
            }
        };
        _maxBox = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
            Children = { maxLbl, _cmbMaxLive }
        };
        left.Children.Add(_maxBox);

        // Recording was removed on purpose: this viewer only previews live streams.
        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        };
        _btnHidden = Ui.Btn("", null, Strings.T("live.hidden.tip"));
        _btnHidden.Padding = new Thickness(10, 3, 10, 3);
        _btnHidden.Margin = new Thickness(0, 0, 6, 0);
        _btnHidden.Visibility = Visibility.Collapsed;
        _btnHidden.Click += (_, _) => ToggleHiddenPopup();
        right.Children.Add(_btnHidden);

        _btnDuty = Ui.Btn(Strings.T("live.duty"), null, Strings.T("live.duty.tip"));
        _btnDuty.Margin = new Thickness(0, 0, 6, 0);
        _btnDuty.Click += (_, _) => EnterDutyMode();
        right.Children.Add(_btnDuty);

        var btnReAll = Ui.Btn(Strings.T("live.allReconnect"));
        btnReAll.Click += (_, _) =>
        {
            foreach (var t in _tiles.Values)
            {
                if (t.Visibility == Visibility.Visible || _singleMode) t.Reconnect();
            }
        };
        right.Children.Add(btnReAll);

        Grid.SetColumn(left, 0);
        Grid.SetColumn(right, 1);
        bar.Children.Add(left);
        bar.Children.Add(right);
        tb.Child = bar;

        Grid.SetRow(tb, 0);
        root.Children.Add(tb);

        // ---------- polling status bar ----------
        _pollLbl = Ui.Txt("", 12, "AccentBrush", true);
        _pollLbl.VerticalAlignment = VerticalAlignment.Center;
        _pollLbl.TextTrimming = TextTrimming.CharacterEllipsis;
        var btnNext = Ui.Btn(Strings.T("poll.next"));
        btnNext.Click += (_, _) => NextPollPage();
        btnNext.Margin = new Thickness(8, 0, 0, 0);
        var btnStopPoll = Ui.Btn(Strings.T("poll.stop"), "DangerButton");
        btnStopPoll.Click += (_, _) => StopPolling();
        btnStopPoll.Margin = new Thickness(8, 0, 0, 0);
        var pollTools = new StackPanel { Orientation = Orientation.Horizontal };
        pollTools.Children.Add(btnNext);
        pollTools.Children.Add(btnStopPoll);
        var pollDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(pollTools, Dock.Right);
        pollDock.Children.Add(pollTools);
        pollDock.Children.Add(_pollLbl);
        _pollBar = new Border
        {
            Child = pollDock,
            Padding = new Thickness(10, 6, 10, 6),
            Background = Ui.Res("PanelBrush"),
            BorderBrush = Ui.Res("LineBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Visibility = Visibility.Collapsed
        };
        Grid.SetRow(_pollBar, 1);
        root.Children.Add(_pollBar);

        // ---------- content ----------
        _grid.Background = Brushes.Transparent;
        _scroll = new ScrollViewer
        {
            Content = _grid,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(4)
        };
        Grid.SetRow(_scroll, 2);
        root.Children.Add(_scroll);

        _empty = new TextBlock
        {
            Text = Strings.T("live.empty"),
            Foreground = Ui.Res("MutedBrush"),
            FontSize = 15,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        Grid.SetRow(_empty, 2);
        root.Children.Add(_empty);

        // Polling host: tiles are moved here page by page; the native VLC child windows stay
        // inside this area because tiles never get reparented across windows.
        _pollGrid.Background = Ui.Res("VideoBgBrush");
        _pollGrid.Margin = new Thickness(4);
        _pollGrid.Visibility = Visibility.Collapsed;
        Grid.SetRow(_pollGrid, 2);
        root.Children.Add(_pollGrid);

        // Wall-mode exit affordance: tiny floating button so mouse-only users can always leave.
        var btnExitDuty = Ui.Btn(Strings.T("live.duty.exit"), "AccentButton");
        btnExitDuty.Click += (_, _) => ExitDutyMode();
        _dutyExit = new Border
        {
            Background = Ui.Hex("#CC171C24"),
            BorderBrush = Ui.Res("LineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(4),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 8, 10, 0),
            Visibility = Visibility.Collapsed,
            Child = btnExitDuty
        };
        Panel.SetZIndex(_dutyExit, 60);
        Grid.SetRow(_dutyExit, 0);
        Grid.SetRowSpan(_dutyExit, 3);
        root.Children.Add(_dutyExit);

        _pollTimer.Tick += (_, _) =>
        {
            if (_pollActive) NextPollPage();
        };

        Content = root;

        _loading = true;
        LoadLayoutStateIntoControls();
        _loading = false;
        ReloadMaxLiveCombo();

        ReloadCameras();
    }

    private static readonly int[] MaxLiveOptions = { 1, 2, 4, 6, 9, 12, 16, 20, 25 };

    private void ReloadMaxLiveCombo()
    {
        var prev = _loading;
        _loading = true;
        _cmbMaxLive.Items.Clear();
        var want = Math.Clamp(AppState.Settings.MaxLiveStreams, 1, 25);
        var values = MaxLiveOptions.ToList();
        if (!values.Contains(want)) { values.Add(want); values.Sort(); }
        int idx = 0;
        for (int i = 0; i < values.Count; i++)
        {
            _cmbMaxLive.Items.Add(new ComboBoxItem { Content = values[i].ToString(), Tag = values[i] });
            if (values[i] == want) idx = i;
        }
        _cmbMaxLive.SelectedIndex = idx;
        _loading = prev;
    }

    private List<CameraRef> FilteredCameras()
        => CameraSelection.CamerasInGroup(AppState.Data, AppState.Settings.LiveGroupId);

    private void ReloadGroupCombo()
    {
        var prev = _loading;
        _loading = true;
        _cmbGroup.Items.Clear();
        var total = AppState.AllCameras().Count();
        _cmbGroup.Items.Add(new ComboBoxItem { Content = Strings.T("live.group.allN", total), Tag = "" });
        foreach (var g in AppState.Data.Groups)
        {
            var n = CameraSelection.ResolveCameraIds(g, AppState.Data.Devices).Count;
            _cmbGroup.Items.Add(new ComboBoxItem { Content = Strings.T("groups.item", string.IsNullOrWhiteSpace(g.Name) ? "—" : g.Name.Trim(), n), Tag = g.Id });
        }
        var want = AppState.Settings.LiveGroupId ?? "";
        if (!AppState.Data.Groups.Any(g => g.Id == want))
        {
            want = "";
            AppState.Settings.LiveGroupId = "";
        }
        int idx = 0;
        for (int i = 0; i < _cmbGroup.Items.Count; i++)
            if ((_cmbGroup.Items[i] as ComboBoxItem)?.Tag as string == want) idx = i;
        _cmbGroup.SelectedIndex = idx;
        _loading = prev;
    }

    private void RefreshSingleCombo()
    {
        var cams = FilteredCameras();
        if (string.IsNullOrEmpty(AppState.SelectedCameraId) ||
            cams.All(c => c.Camera.Id != AppState.SelectedCameraId))
            AppState.SelectedCameraId = cams.FirstOrDefault()?.Camera.Id;

        var q = _tbSingleSearch.Text.Trim();
        var shown = cams.Where(cr => q.Length == 0 ||
                cr.Camera.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                cr.Device.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(cr => cr.Camera.Favorite)
            .ThenBy(cr => cr.Camera.Order)
            .ToList();

        var prev = _loading;
        _loading = true;
        _cmbSingle.Items.Clear();
        if (shown.Count == 0 && q.Length > 0)
        {
            _cmbSingle.Items.Add(new ComboBoxItem
            {
                Content = Strings.T("live.search.none"),
                IsEnabled = false,
                Tag = null
            });
        }
        else
        {
            foreach (var cr in shown)
            {
                var prefix = cr.Camera.Favorite ? "★ " : "";
                _cmbSingle.Items.Add(new ComboBoxItem
                {
                    Content = prefix + cr.Camera.Name,
                    ToolTip = cr.Device.Name + " · " + cr.Camera.Name,
                    Tag = cr.Camera.Id
                });
            }
        }
        _loading = prev;
        SelectComboItemById(AppState.SelectedCameraId);
        UpdateSingleStatusLabel();
    }

    private void UpdateSingleStatusLabel()
    {
        if (_lblSingleStatus == null) return;
        var id = AppState.SelectedCameraId;
        if (string.IsNullOrEmpty(id))
        {
            _lblSingleStatus.Text = "";
            return;
        }
        if (_statusCache.TryGetValue(id, out var st) && !string.IsNullOrEmpty(st.Text))
        {
            _lblSingleStatus.Text = st.Text;
            _lblSingleStatus.Foreground = Ui.Res(st.Color);
        }
        else
        {
            _lblSingleStatus.Text = Strings.T("live.status.paused");
            _lblSingleStatus.Foreground = Ui.Res("MutedBrush");
        }
    }

    private void OpenGroupsDialog()
    {
        var owner = Window.GetWindow(this);
        var dlg = new GroupsDialog(owner, AppState.Data.Groups, AppState.Data.Devices) { Owner = owner };
        if (dlg.ShowDialog() != true) return;
        var before = AppState.Settings.LiveGroupId ?? "";
        ReloadGroupCombo();
        if (!string.Equals(before, AppState.Settings.LiveGroupId ?? "", StringComparison.Ordinal))
            LoadLayoutForGroup(AppState.Settings.LiveGroupId ?? "");
        RefreshSingleCombo();
        ApplyLayout();
        AppState.Toast(Strings.T("groups.saved"));
    }

    private static int ColumnIndexFromSetting(int columns)
        => columns is >= 2 and <= 5 ? columns - 1 : 0;

    private static int NormalizePageSize(int size)
        => size <= 0 ? 0 : (Array.IndexOf(PageSizes, size) >= 0 ? size : 16);

    private void LoadLayoutStateIntoControls()
    {
        var id = AppState.Settings.LiveGroupId ?? "";
        if (AppState.Settings.LiveLayouts.TryGetValue(id, out var st) && st != null)
        {
            AppState.Settings.MosaicColumns = st.Columns is >= 2 and <= 5 ? st.Columns : 0;
            AppState.Settings.MosaicPageSize = NormalizePageSize(st.PageSize);
            _singleMode = st.Mode == 1;
            _pageIndex = Math.Max(0, st.PageIndex);
            if (!string.IsNullOrWhiteSpace(st.SelectedCameraId) &&
                CameraSelection.CamerasInGroup(AppState.Data, id).Any(c => c.Camera.Id == st.SelectedCameraId))
                AppState.SelectedCameraId = st.SelectedCameraId;
        }
        _cmbMode.SelectedIndex = _singleMode ? 1 : 0;
        _cmbColumns.SelectedIndex = ColumnIndexFromSetting(AppState.Settings.MosaicColumns);
        var pg = NormalizePageSize(AppState.Settings.MosaicPageSize);
        _cmbPage.SelectedIndex = pg <= 0 ? 0 : Array.IndexOf(PageSizes, pg) + 1;
    }

    private void LoadLayoutForGroup(string id)
    {
        var prev = _loading;
        _loading = true;
        // LoadLayoutStateIntoControls reads LiveGroupId.
        LoadLayoutStateIntoControls();
        _loading = prev;
    }

    private void SaveCurrentLayout()
    {
        var id = AppState.Settings.LiveGroupId ?? "";
        AppState.Settings.LiveLayouts[id] = new LiveLayoutState
        {
            Columns = AppState.Settings.MosaicColumns,
            PageSize = AppState.Settings.MosaicPageSize,
            Mode = _singleMode ? 1 : 0,
            PageIndex = Math.Max(0, _pageIndex),
            SelectedCameraId = AppState.SelectedCameraId ?? ""
        };
    }

    private void GoPage(int delta)
    {
        if (_pollActive || _singleMode) return;
        _pageIndex += delta;
        ApplyLayout();
        SaveCurrentLayout();
        try { AppState.Save(); } catch { }
    }

    private static TextBlock MakeLabel(string text)
    {
        var t = Ui.Txt(text, 12, "MutedBrush");
        t.Margin = new Thickness(0, 0, 6, 0);
        return t;
    }

    private void OnCamerasChanged()
    {
        Dispatcher.BeginInvoke(new Action(ReloadCameras));
    }

    public void OnShown()
    {
        _hidden = false;
        HighlightSelection();
        // Start playback only after the page is laid out and each VideoView's native surface exists;
        // starting a LibVLC player before the host surface is ready makes libvlc create a separate
        // top-level "VLC (Direct3D11 output)" window instead of embedding the video in the tile.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_hidden) return;
            if (_pollActive)
            {
                ShowPollPage(_pollIndex);
                if (!_pollTimer.IsEnabled) _pollTimer.Start();
                return;
            }
            ApplyLayout();
        }), DispatcherPriority.Background);
    }

    public void OnHidden()
    {
        _hidden = true;
        SaveCurrentLayout();
        try { AppState.Save(); } catch { }
        // Leaving the page (or minimizing) ends single-camera focus mode.
        if (_focusMode) ResetFocusUi();
        // VLC renders through a native child window that would otherwise stay visible on top of
        // other pages (and other applications) while this page is collapsed, so stop the streams.
        _pollTimer.Stop();
        foreach (var t in _tiles.Values)
        {
            try { t.Stop(); } catch { }
        }
    }

    private CameraTile EnsureTile(CameraRef cr)
    {
        if (_tiles.TryGetValue(cr.Camera.Id, out var t)) return t;
        t = new CameraTile(cr, AppState.Settings.Volume);
        t.SelectRequested += tt => AppState.SetSelectedCamera(tt.Camera.Id);
        t.LayoutChanged += ApplyLayout;
        t.FullscreenRequested += HandleFullscreenRequested;
        t.DropRequested += srcId => HandleDrop(srcId, cr.Camera.Id);
        t.DragHovered += tt => SetDropTargetTile(tt);
        t.DragLeft += tt =>
        {
            if (ReferenceEquals(_dropTargetTile, tt)) SetDropTargetTile(null);
        };
        t.DragEnded += _ => SetDropTargetTile(null);
        t.StatusUpdated += (tt, text, color) =>
        {
            _statusCache[tt.Camera.Id] = (text, color);
            if (AppState.SelectedCameraId == tt.Camera.Id) UpdateSingleStatusLabel();
        };
        t.FavoriteChanged += RefreshSingleCombo;
        _tiles[cr.Camera.Id] = t;
        return t;
    }

    private void SetDropTargetTile(CameraTile? tile)
    {
        if (ReferenceEquals(_dropTargetTile, tile)) return;
        _dropTargetTile?.SetDropTarget(false);
        _dropTargetTile = tile;
        _dropTargetTile?.SetDropTarget(true);
    }

    /// <summary>
    /// Only tiles for cameras currently on screen are kept alive. Everything else is stopped and
    /// disposed so memory, native handles and LibVLC threads stay proportional to what is visible
    /// (previously all tiles were built up front at startup).
    /// </summary>
    private void SyncTiles(IReadOnlyList<CameraRef> wanted)
    {
        var keep = new HashSet<string>();
        foreach (var cr in wanted) keep.Add(cr.Camera.Id);
        List<string>? drop = null;
        foreach (var id in _tiles.Keys)
        {
            if (!keep.Contains(id)) (drop ??= new List<string>()).Add(id);
        }
        if (drop == null) return;
        foreach (var id in drop)
        {
            if (!_tiles.Remove(id, out var t)) continue;
            try { t.Stop(); } catch { }
            try { t.Dispose(); } catch { }
        }
    }

    private void DisposeAllTiles()
    {
        SetDropTargetTile(null);
        foreach (var t in _tiles.Values)
        {
            try { t.Stop(); } catch { }
            try { t.Dispose(); } catch { }
        }
        _tiles.Clear();
    }

    public void ReloadCameras()
    {
        if (_focusMode) ResetFocusUi();
        _grid.Children.Clear();
        _pollGrid.Children.Clear();
        DisposeAllTiles();

        _cams = AppState.AllCameras().OrderBy(c => c.Camera.Order).ToList();
        _byId.Clear();
        foreach (var cr in _cams) _byId[cr.Camera.Id] = cr;
        foreach (var id in _statusCache.Keys.Where(k => !_byId.ContainsKey(k)).ToList())
            _statusCache.Remove(id);
        RefreshHiddenButton();

        ReloadGroupCombo();
        RefreshSingleCombo();

        // Ensure a valid selection inside the active directory.
        if (string.IsNullOrEmpty(AppState.SelectedCameraId) || !_byId.ContainsKey(AppState.SelectedCameraId))
        {
            var first = FilteredCameras().FirstOrDefault() ?? _cams.FirstOrDefault();
            AppState.SelectedCameraId = first?.Camera.Id;
        }

        _empty.Text = Strings.T("live.empty");
        _empty.Visibility = _cams.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _scroll.Visibility = _cams.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        if (_pollActive)
        {
            if (_cams.Count == 0)
            {
                StopPolling();
            }
            else
            {
                _scroll.Visibility = Visibility.Collapsed;
                _empty.Visibility = Visibility.Collapsed;
                ShowPollPage(_pollIndex);
            }
            HighlightSelection();
            return;
        }

        if (!_hidden)
        {
            // Newly created tiles need one layout pass before their video surfaces are ready.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_hidden && !_pollActive) ApplyLayout();
            }), DispatcherPriority.Background);
        }
        HighlightSelection();
    }

    private void RefreshHiddenButton()
    {
        int count = _cams.Count(c => c.Camera.ExcludeFromMosaic);
        if (count <= 0)
        {
            _btnHidden.Visibility = Visibility.Collapsed;
            return;
        }
        _btnHidden.Content = Strings.T("live.hidden.btn", count);
        _btnHidden.Visibility = Visibility.Visible;
    }

    private void ToggleHiddenPopup()
    {
        if (_hiddenPopup != null && _hiddenPopup.IsOpen) { _hiddenPopup.IsOpen = false; return; }
        var hidden = _cams.Where(c => c.Camera.ExcludeFromMosaic).ToList();
        if (hidden.Count == 0) { RefreshHiddenButton(); return; }

        var stack = new StackPanel { Width = 300 };
        var title = Ui.Txt(Strings.T("live.hidden.title"), 12, "MutedBrush", false);
        title.Margin = new Thickness(2, 0, 2, 2);
        stack.Children.Add(title);
        foreach (var cr in hidden)
        {
            var cam = cr.Camera;
            var b = Ui.Btn($"↩ {cr.Device.Name} · {cam.Name}", null, Strings.T("live.hidden.restoreOneTip", cam.Name));
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.Margin = new Thickness(0, 5, 0, 0);
            b.Padding = new Thickness(10, 6, 10, 6);
            b.Click += (_, _) =>
            {
                RestoreCamera(cam);
                if (_hiddenPopup != null) _hiddenPopup.IsOpen = false;
            };
            stack.Children.Add(b);
        }
        if (hidden.Count > 1)
        {
            var all = Ui.Btn(Strings.T("live.hidden.restoreAll"), "AccentButton");
            all.HorizontalAlignment = HorizontalAlignment.Stretch;
            all.Margin = new Thickness(0, 8, 0, 0);
            all.Padding = new Thickness(10, 6, 10, 6);
            all.Click += (_, _) =>
            {
                RestoreAllHidden();
                if (_hiddenPopup != null) _hiddenPopup.IsOpen = false;
            };
            stack.Children.Add(all);
        }

        var border = new Border
        {
            Background = Ui.Res("PanelBrush"),
            BorderBrush = Ui.Res("LineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10),
            Child = stack
        };
        var popup = new Popup
        {
            PlacementTarget = _btnHidden,
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true,
            VerticalOffset = 4,
            Child = border
        };
        _hiddenPopup = popup;
        popup.IsOpen = true;
    }

    private void RestoreCamera(CameraConfig cam)
    {
        cam.ExcludeFromMosaic = false;
        try { AppState.Save(); } catch { }
        RefreshHiddenButton();
        if (!_pollActive && !_focusMode) ApplyLayout();
        AppState.Toast(Strings.T("live.hidden.restored", cam.Name));
    }

    private void RestoreAllHidden()
    {
        foreach (var cr in _cams) cr.Camera.ExcludeFromMosaic = false;
        try { AppState.Save(); } catch { }
        RefreshHiddenButton();
        if (!_pollActive && !_focusMode) ApplyLayout();
        AppState.Toast(Strings.T("live.hidden.restoreAllDone"));
    }

    private void ApplyLayout()
    {
        RefreshHiddenButton();
        if (_pollActive || _focusMode) return;
        _layoutGen++;
        _loading = true;
        try
        {
            _singleBox.Visibility = _singleMode ? Visibility.Visible : Visibility.Collapsed;
            _columnsBox.Visibility = _singleMode ? Visibility.Collapsed : Visibility.Visible;
            _pageBox.Visibility = _singleMode ? Visibility.Collapsed : Visibility.Visible;
            _maxBox.Visibility = _singleMode ? Visibility.Collapsed : Visibility.Visible;

            _grid.Children.Clear();

            // Only cameras belonging to the selected directory take part in the mosaic / single view.
            var dirRefs = FilteredCameras();
            var pageRefs = new List<CameraRef>();

            if (_singleMode)
            {
                var id = AppState.SelectedCameraId;
                CameraRef? chosen = null;
                if (!string.IsNullOrEmpty(id)) chosen = dirRefs.FirstOrDefault(c => c.Camera.Id == id);
                if (chosen == null) chosen = dirRefs.FirstOrDefault(c => !c.Camera.ExcludeFromMosaic)
                                    ?? dirRefs.FirstOrDefault();
                if (chosen != null)
                {
                    _grid.Columns = 1;
                    _grid.Rows = 1;
                    pageRefs.Add(chosen);
                }
            }
            else
            {
                var all = dirRefs.Where(c => !c.Camera.ExcludeFromMosaic)
                                 .OrderBy(c => c.Camera.Order).ToList();
                if (all.Count > 0)
                {
                    var pageSize = NormalizePageSize(AppState.Settings.MosaicPageSize);
                    var pageCount = pageSize <= 0 ? 1 : (int)Math.Ceiling(all.Count / (double)pageSize);
                    _pageIndex = ((_pageIndex % pageCount) + pageCount) % pageCount;
                    var page = pageSize <= 0 ? all : all.Skip(_pageIndex * pageSize).Take(pageSize).ToList();
                    var cols = AppState.Settings.MosaicColumns;
                    if (cols < 2 || cols > 5) cols = (int)Math.Ceiling(Math.Sqrt(page.Count));
                    _grid.Columns = Math.Max(1, cols);
                    _grid.Rows = 0;
                    pageRefs.AddRange(page);
                    _pageLbl.Text = Strings.T("live.page.status", _pageIndex + 1, pageCount);
                    _btnPrevPage.IsEnabled = pageCount > 1;
                    _btnNextPage.IsEnabled = pageCount > 1;
                }
                else
                {
                    _pageLbl.Text = Strings.T("live.page.status", 1, 1);
                }
            }

            // Free every tile that is not on this page before creating the new ones.
            SyncTiles(pageRefs);
            foreach (var cr in pageRefs)
            {
                var tile = EnsureTile(cr);
                tile.SetZoomEnabled(_singleMode && !_dutyMode);
                tile.SetDragEnabled(!_singleMode && !_dutyMode);
                tile.SetHighQualityView(_singleMode && !_dutyMode);
                _grid.Children.Add(tile);
            }

            // Sync selections in the single-camera combo.
            SelectComboItemById(AppState.SelectedCameraId);

            if (pageRefs.Count == 0)
            {
                _empty.Text = _cams.Count == 0 ? Strings.T("live.empty") : Strings.T("live.emptyGroup");
                _empty.Visibility = Visibility.Visible;
                _scroll.Visibility = Visibility.Collapsed;
            }
            else
            {
                _empty.Visibility = Visibility.Collapsed;
                _scroll.Visibility = Visibility.Visible;
            }

            // Auto-play only the first MaxLiveStreams visible tiles: opening 20+ LibVLC players at
            // once exhausts memory/CPU on typical NVR PCs. Other tiles stay paused until "播" is clicked.
            var maxAuto = Math.Max(1, AppState.Settings.MaxLiveStreams);
            var autoStart = new HashSet<string>();
            if (!_hidden)
            {
                for (int i = 0; i < pageRefs.Count && i < maxAuto; i++) autoStart.Add(pageRefs[i].Camera.Id);
            }

            // Play visible tiles (up to the budget); tiles beyond it are stopped so lowering the
            // limit actually cuts the streams and bandwidth.
            var toStart = new List<CameraTile>();
            foreach (var cr in pageRefs)
            {
                var t = _tiles[cr.Camera.Id];
                if (autoStart.Contains(cr.Camera.Id))
                {
                    if (!t.IsLive) toStart.Add(t);
                }
                else
                {
                    if (t.IsLive) t.Stop();
                    t.ShowIdleHint(Strings.T("live.paused.limit", maxAuto));
                }
            }

            // Newly added tiles (e.g. after switching mosaic pages) need one layout pass so their
            // VideoView host surface exists; starting LibVLC before that detaches the video output
            // into its own top-level window (or leaves a blank white host).
            if (toStart.Count > 0)
            {
                var gen = _layoutGen;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_hidden || _pollActive || gen != _layoutGen) return;
                    foreach (var t in toStart)
                    {
                        if (!t.IsLive) t.Start();
                    }
                }), DispatcherPriority.Background);
            }
        }
        finally
        {
            _loading = false;
        }
    }

    // ------------------------------------------------------------------
    // Single-camera focus (“全”): fill the window with the running tile.
    // Every other tile is stopped; the focused tile switches to the main stream for maximum
    // picture quality (one stream only) and returns to its normal preference on exit.
    // ------------------------------------------------------------------
    private void HandleFullscreenRequested(CameraTile tile)
    {
        if (_dutyMode) return;
        if (_focusMode)
        {
            if (ReferenceEquals(_focusTile, tile)) ExitFocus();
            return;
        }
        EnterFocus(tile);
    }

    private void EnterFocus(CameraTile tile)
    {
        if (_pollActive || _hidden || _focusMode) return;
        if (!_byId.TryGetValue(tile.Camera.Id, out var cr)) return;
        _focusMode = true;
        _focusTile = tile;
        _layoutGen++;
        _toolbar.Visibility = Visibility.Collapsed;
        _pollBar.Visibility = Visibility.Collapsed;
        _empty.Visibility = Visibility.Collapsed;
        _scroll.Visibility = Visibility.Visible;
        _scroll.Padding = new Thickness(0);
        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;

        // Stop/dispose every other tile (frees streams, memory and bandwidth while focused).
        SyncTiles(new List<CameraRef> { cr });
        foreach (var child in _grid.Children.Cast<UIElement>().ToList())
        {
            if (!ReferenceEquals(child, tile)) _grid.Children.Remove(child);
        }
        _grid.Columns = 1;
        _grid.Rows = 1;
        tile.SetFocusMode(true);
        tile.SetZoomEnabled(true);
        tile.SetDragEnabled(false);
        tile.SetHighQualityView(true);
        AppState.SetSelectedCamera(cr.Camera.Id);
        if (!tile.IsLive) tile.Start();
        (Window.GetWindow(this) as MainWindow)?.SetLiveFocus(true);
    }

    public void EnterDutyMode()
    {
        if (_dutyMode || _pollActive || _hidden || _focusMode) return;
        _dutyMode = true;
        _toolbar.Visibility = Visibility.Collapsed;
        _dutyExit.Visibility = Visibility.Visible;
        _scroll.Padding = new Thickness(0);
        foreach (var t in _tiles.Values)
        {
            t.SetDragEnabled(false);
            t.SetZoomEnabled(false);
            t.SetHighQualityView(false);
        }
        (Window.GetWindow(this) as MainWindow)?.SetDutyMode(true);
        AppState.Toast(Strings.T("live.duty.toast"));
    }

    public void ExitDutyMode()
    {
        if (!_dutyMode) return;
        _dutyMode = false;
        _toolbar.Visibility = Visibility.Visible;
        _dutyExit.Visibility = Visibility.Collapsed;
        _scroll.Padding = new Thickness(4);
        foreach (var t in _tiles.Values)
        {
            t.SetDragEnabled(!_singleMode);
            t.SetZoomEnabled(_singleMode);
            t.SetHighQualityView(_singleMode);
        }
        (Window.GetWindow(this) as MainWindow)?.SetDutyMode(false);
    }

    public void ExitFocus()
    {
        if (!_focusMode) return;
        ResetFocusUi();
        if (!_hidden && !_pollActive) ApplyLayout();
    }

    private void ResetFocusUi()
    {
        var tile = _focusTile;
        _focusTile = null;
        _focusMode = false;
        if (tile != null)
        {
            tile.SetFocusMode(false);
            tile.SetZoomEnabled(_singleMode && !_dutyMode);
            tile.SetDragEnabled(!_singleMode && !_dutyMode);
            tile.SetHighQualityView(_singleMode && !_dutyMode);
        }
        _toolbar.Visibility = _dutyMode ? Visibility.Collapsed : Visibility.Visible;
        _pollBar.Visibility = _pollActive ? Visibility.Visible : Visibility.Collapsed;
        _scroll.Padding = new Thickness(4);
        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        (Window.GetWindow(this) as MainWindow)?.SetLiveFocus(false);
    }

    private void SelectComboItemById(string? id)
    {
        if (_cmbSingle.SelectedItem is ComboBoxItem cur && (cur.Tag as string) == id) return;
        foreach (ComboBoxItem it in _cmbSingle.Items)
        {
            if ((it.Tag as string) == id)
            {
                _cmbSingle.SelectedItem = it;
                return;
            }
        }
        _cmbSingle.SelectedItem = null;
    }

    private void HighlightSelection()
    {
        var id = AppState.SelectedCameraId;
        foreach (var kv in _tiles) kv.Value.SetSelected(kv.Key == id);
        SelectComboItemById(id);
    }

    // ------------------------------------------------------------------
    // Polling (tour)
    // ------------------------------------------------------------------
    private void OpenPollingDialog()
    {
        var all = AppState.AllCameras().OrderBy(c => c.Camera.Order).ToList();
        if (all.Count == 0)
        {
            AppState.Toast(Strings.T("live.empty"));
            return;
        }
        var owner = Window.GetWindow(this);
        // A brand-new plan starts with the cameras of the currently selected directory.
        var defaultIds = FilteredCameras().Where(c => !c.Camera.ExcludeFromMosaic).Select(c => c.Camera.Id).ToList();
        var dlg = new PollingDialog(owner, AppState.Data.Devices, AppState.Data.PollPlans, defaultIds) { Owner = owner };
        if (dlg.ShowDialog() != true) return;
        if (dlg.StartRequested && dlg.SelectedPlan != null)
            StartPolling(dlg.SelectedPlan);
    }

    private void StartPolling(PollPlan plan)
    {
        var wanted = new HashSet<string>(plan.CameraIds);
        var ordered = AppState.AllCameras().OrderBy(c => c.Camera.Order).Where(c => wanted.Contains(c.Camera.Id)).ToList();
        if (ordered.Count == 0) return;

        var pageSize = PollingPlanner.NormalizePageSize(plan.PageSize);
        _pollPages = PollingPlanner.BuildPages(ordered, pageSize);
        _pollInterval = Math.Clamp(plan.IntervalSeconds, 5, 3600);
        _pollQuality = PollingQuality.Normalize(plan.Quality);
        _pollPageSize = pageSize;
        _pollPlanName = string.IsNullOrWhiteSpace(plan.Name) ? Strings.T("poll.plan.defaultName", "A") : plan.Name.Trim();
        _pollIndex = 0;
        _pollActive = true;

        _btnPoll.IsEnabled = false;
        _cmbMode.IsEnabled = false;
        _cmbSingle.IsEnabled = false;
        _cmbColumns.IsEnabled = false;
        _scroll.Visibility = Visibility.Collapsed;
        _empty.Visibility = Visibility.Collapsed;
        _pollGrid.Visibility = Visibility.Visible;
        _pollBar.Visibility = Visibility.Visible;

        var (cols, rows) = PollingPlanner.GridFor(pageSize);
        _pollGrid.Columns = cols;
        _pollGrid.Rows = rows;

        _pollTimer.Interval = TimeSpan.FromSeconds(_pollInterval);
        // Tiles currently live inside the mosaic/replay grid; detach them first, otherwise adding
        // them to the polling grid throws "element is already the logical child of another element".
        _grid.Children.Clear();
        ShowPollPage(0);
        if (!_pollActive) return;
        _pollTimer.Start();
        AppState.Toast(Strings.T("poll.started", _pollPages.Count, _pollInterval));
    }

    private void ShowPollPage(int index)
    {
        if (!_pollActive || _pollPages.Count == 0) return;
        _pollIndex = ((index % _pollPages.Count) + _pollPages.Count) % _pollPages.Count;
        var page = _pollPages[_pollIndex];

        _pollGrid.Children.Clear();

        // Resolve the page's cameras against the live camera list; removed cameras are skipped.
        var pageRefs = new List<CameraRef>();
        foreach (var cr in page)
        {
            if (_byId.TryGetValue(cr.Camera.Id, out var cur)) pageRefs.Add(cur);
        }
        if (pageRefs.Count == 0)
        {
            // Every camera of this page was removed from the configuration.
            StopPolling();
            return;
        }

        // Only this page's tiles are kept alive; the previous page's tiles are disposed.
        SyncTiles(pageRefs);

        var gen = ++_layoutGen;
        var maxAutoPoll = Math.Max(1, AppState.Settings.MaxLiveStreams);
        bool useMain = PollingQuality.UseMainStream(_pollQuality, _pollPageSize);
        var toStart = new List<CameraTile>();
        var names = new List<string>();
        int slot = 0;
        foreach (var cr in pageRefs)
        {
            var tile = EnsureTile(cr);
            // Explicit polling policy also clears any high-quality/focus state left on a reused tile.
            tile.SetPollingStream(useMain);
            _pollGrid.Children.Add(tile);
            names.Add(cr.Camera.Name);
            if (!tile.IsLive)
            {
                if (!_hidden && slot < maxAutoPoll) toStart.Add(tile);
                else tile.ShowIdleHint(Strings.T("live.paused.limit", maxAutoPoll));
            }
            slot++;
        }
        _pollLbl.Text = Strings.T("poll.statusPlan", _pollIndex + 1, _pollPages.Count, _pollInterval, string.Join(" / ", names), _pollPlanName);

        if (toStart.Count > 0)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_hidden || !_pollActive || gen != _layoutGen) return;
                foreach (var t in toStart)
                {
                    if (!t.IsLive) t.Start();
                }
            }), DispatcherPriority.Background);
        }
    }

    private void NextPollPage()
    {
        if (!_pollActive) return;
        ShowPollPage(_pollIndex + 1);
        if (_pollActive && _pollTimer.IsEnabled)
        {
            // Manual advance restarts the clock so the next page gets the full interval.
            _pollTimer.Stop();
            _pollTimer.Start();
        }
    }

    private void StopPolling()
    {
        if (!_pollActive) return;
        _pollActive = false;
        _pollTimer.Stop();
        // Restore normal live-view stream policy before tiles are reused by ApplyLayout.
        foreach (var t in _tiles.Values) t.SetPollingStream(null);
        _pollGrid.Children.Clear();
        _pollGrid.Visibility = Visibility.Collapsed;
        _pollBar.Visibility = Visibility.Collapsed;
        _btnPoll.IsEnabled = true;
        _cmbMode.IsEnabled = true;
        _cmbSingle.IsEnabled = true;
        _cmbColumns.IsEnabled = true;
        // ApplyLayout reuses tiles that belong to the current mosaic page and disposes the rest.
        ApplyLayout();
    }

    private void HandleDrop(string sourceId, string targetId)
    {
        SetDropTargetTile(null);
        if (sourceId == targetId || _pollActive || _singleMode || _focusMode || _hidden) return;

        // Locate the dragged tile and its target slot as currently displayed on this page.
        int srcIndex = -1, dstIndex = -1;
        for (int i = 0; i < _grid.Children.Count; i++)
        {
            if (_grid.Children[i] is not CameraTile t) continue;
            if (t.Camera.Id == sourceId) srcIndex = i;
            if (t.Camera.Id == targetId) dstIndex = i;
        }
        if (srcIndex < 0 || dstIndex < 0 || srcIndex == dstIndex) return;

        // Persist the new order (destination tile's slot, preserving cameras outside this directory).
        if (!CameraReorder.MoveToSlot(AppState.Data, AppState.Settings.LiveGroupId, sourceId, targetId)) return;
        try { AppState.Save(); } catch { }
        _cams = AppState.AllCameras().OrderBy(c => c.Camera.Order).ToList();

        // Reorder the existing tile in place: keep every VideoView/LiveSession alive, so no
        // reconnect, no white flash and no stream interruption.
        if (_grid.Children[srcIndex] is CameraTile srcTile)
        {
            _grid.Children.Remove(srcTile);
            _grid.Children.Insert(Math.Min(dstIndex, _grid.Children.Count), srcTile);
            RefreshSingleCombo();
            HighlightSelection();
            AppState.Toast(Strings.T("live.moved.toast", srcTile.Camera.Name, dstIndex + 1));
        }
    }
}
