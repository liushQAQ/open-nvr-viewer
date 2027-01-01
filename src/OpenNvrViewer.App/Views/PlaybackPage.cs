using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.Threading.Tasks;
using LibVLCSharp.Shared;
using LibVLCSharp.WPF;
using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;
using OpenNvrViewer.Core;
using OpenNvrViewer.Core.Isapi;
using OpenNvrViewer.Core.Playback;
using OpenNvrViewer.Core.Uniview;
using OpenNvrViewer.Core.Util;

namespace OpenNvrViewer.Views;

/// <summary>
/// 录像回放 (recorder-side playback): plays the recordings stored on the NVR / camera itself over
/// RTSP. Nothing is recorded on this PC. Hikvision recorders are also queried through ISAPI so the
/// day's recorded ranges appear on the timeline and as a clickable segment list; Uniview / Dahua
/// NVRs are played straight from the timeline. Seeking restarts the RTSP stream at the clicked
/// time (RTSP Range Play is unreliable on embedded NVRs), and the position follows LibVLC's real
/// playback clock of the current stream so the bar matches the camera OSD time instead of racing
/// ahead while the RTSP session is still connecting or buffering.
/// </summary>
public sealed class PlaybackPage : UserControl, IPage
{
    private const int ChunkMinutes = 10;          // window per RTSP request for NVRs without a segment list
    private const int ConnectTimeoutSeconds = 9;  // no video within this → "no recording / refused"
    private const double TimelinePad = 10;

    /// <summary>Diagnostics sink, active only when the OPENNVR_PLAYBACK_DIAG env var names a log file.</summary>
    private static void Diag(string msg)
    {
        var path = Environment.GetEnvironmentVariable("OPENNVR_PLAYBACK_DIAG");
        if (string.IsNullOrEmpty(path)) return;
        try { System.IO.File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {msg}\r\n"); } catch { }
    }

    private static string TimeLabel(DateTime t, DateTime dayEnd)
        => t >= dayEnd ? "24:00:00" : t.ToString("HH:mm:ss");

    private sealed class CamItem
    {
        public required CameraRef Ref { get; init; }
        public required string Text { get; init; }
    }

    // ---------- left panel ----------
    private readonly ComboBox _cmbCam = new();
    private readonly TextBlock _lblMonth;
    private readonly UniformGrid _calDays = new() { Columns = 7, Rows = 6 };
    private readonly TextBlock _calStatus;
    private readonly Button _btnQuery;
    private readonly ListBox _lstSegs = new();
    private readonly TextBlock _segHint;
    private readonly TextBlock _segTitle;
    private readonly List<CamItem> _items = new();

    // ---------- right panel ----------
    private readonly VideoView _videoView = new();
    private readonly Services.VideoFit _fit;
    private readonly Grid _videoHost = new();
    private readonly TextBlock _placeholder;
    private readonly Image _pauseImage;
    private readonly Grid _loadingOverlay;
    private readonly TextBlock _loadingText;
    private readonly Border _tlHost;
    private readonly Canvas _tlCanvas = new();
    private readonly Rectangle _playheadLine;
    private readonly Ellipse _playheadDot;
    private readonly Button _btnPlay;
    private readonly Button _btnStop;
    private readonly Button _btnSnap;
    private readonly Button _btnDownload;
    private readonly ComboBox _cmbSpeed = new();
    private readonly TextBlock _timeText;
    private readonly TextBlock _infoText;
    private readonly DispatcherTimer _tick;

    // ---------- state ----------
    private CameraRef? _cam;
    private PlaybackProtocol _proto = PlaybackProtocol.Unsupported;
    private int _channel;
    private bool _useSubTrack;
    private DateTime _date = DateTime.Today;
    private DateTime _month = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private readonly Dictionary<int, int> _dayStatus = new();
    private bool _monthKnown;
    private bool _monthLoading;
    private int _monthSeq;
    private List<RecordSegment> _segs = new();
    private bool _loadingSegs;
    private int _loadSeq;
    private bool _suppress;
    private bool _camLoaded;
    private bool _dirty = true;

    private MediaPlayer? _player;
    private EventHandler<EventArgs>? _hPlaying, _hEndReached, _hError;
    private EventHandler<MediaPlayerVoutEventArgs>? _hVout;
    private DateTime _cursor = DateTime.Now;
    private bool _active;
    private bool _paused;
    private bool _autoAdvance;
    private DateTime _chunkStart;
    private DateTime _chunkEnd;
    private DateTime _posBase;
    private DateTime _chunkLoadWall;
    private float _rate = 1f;
    // Playback display clock. Preferred mode is anchored to the camera's own OSD timestamp
    // read from a snapshot (OSD calibration); if OSD cannot be read, fall back to the first
    // decoded frame (Vout) so the display never runs ahead while RTSP is connecting.
    private bool _clockReady;
    private bool _osdCalibrated;
    private bool _voutSeen;
    private DateTime _voutWall;
    private DateTime _clockAnchorPos;
    private DateTime _clockAnchorWall;
    private bool _chunkVideo;
    private bool _advanceQueued;
    private bool _starting;
    private int _chunkSeq;
    private bool _scrubbing;
    private bool _frameConfirmed;
    private DispatcherTimer? _revealTimer;
    private DispatcherTimer? _revealFallbackTimer;

    // timeline geometry (canvas pixels)
    private double _tlW, _tlH, _barW, _barY, _barH;

    public PlaybackPage()
    {
        _fit = new Services.VideoFit(_videoView);
        AppState.CamerasChanged += () =>
        {
            _dirty = true;
            Dispatcher.BeginInvoke(new Action(() => { if (IsVisible) ReloadCameras(true); }));
        };

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(340) });
        root.ColumnDefinitions.Add(new ColumnDefinition());

        // ================= left panel =================
        var left = new Border
        {
            Background = Ui.Res("PanelBrush"),
            BorderBrush = Ui.Res("LineBrush"),
            BorderThickness = new Thickness(0, 0, 1, 0),
            Padding = new Thickness(10)
        };
        var lg = new Grid();
        lg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        lg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        lg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        lg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        lg.RowDefinitions.Add(new RowDefinition());
        lg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var lblCam = Ui.Txt(Strings.T("pb.camera"), 12, "MutedBrush");
        lblCam.Margin = new Thickness(0, 0, 0, 4);
        _cmbCam.Height = 32;
        _cmbCam.SelectionChanged += (_, _) => { if (!_suppress) OnCamChanged(); };
        var camBox = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        camBox.Children.Add(lblCam);
        camBox.Children.Add(_cmbCam);
        Grid.SetRow(camBox, 0);
        lg.Children.Add(camBox);

        // month navigation
        var dateGrid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        dateGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dateGrid.ColumnDefinitions.Add(new ColumnDefinition());
        dateGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dateGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var btnPrevMonth = Ui.Btn("◀");
        btnPrevMonth.Width = 34;
        btnPrevMonth.Padding = new Thickness(0);
        btnPrevMonth.ToolTip = Strings.T("pb.prevMonth");
        btnPrevMonth.Click += (_, _) => ChangeMonth(-1);
        _lblMonth = Ui.Txt("", 14, "TextBrush", true);
        _lblMonth.HorizontalAlignment = HorizontalAlignment.Center;
        var btnNextMonth = Ui.Btn("▶");
        btnNextMonth.Width = 34;
        btnNextMonth.Padding = new Thickness(0);
        btnNextMonth.ToolTip = Strings.T("pb.nextMonth");
        btnNextMonth.Click += (_, _) => ChangeMonth(1);
        var btnToday = Ui.Btn(Strings.T("pb.today"));
        btnToday.Margin = new Thickness(6, 0, 0, 0);
        btnToday.Click += (_, _) => SetDate(DateTime.Today);
        Grid.SetColumn(btnPrevMonth, 0);
        Grid.SetColumn(_lblMonth, 1);
        Grid.SetColumn(btnNextMonth, 2);
        Grid.SetColumn(btnToday, 3);
        dateGrid.Children.Add(btnPrevMonth);
        dateGrid.Children.Add(_lblMonth);
        dateGrid.Children.Add(btnNextMonth);
        dateGrid.Children.Add(btnToday);
        Grid.SetRow(dateGrid, 1);
        lg.Children.Add(dateGrid);

        // month calendar: a full month grid with bright (has recording) / dim (no recording) days
        var calBox = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        var weekHeader = new UniformGrid { Columns = 7, Rows = 1, Margin = new Thickness(0, 0, 0, 2) };
        foreach (var wd in new[] { "一", "二", "三", "四", "五", "六", "日" })
        {
            weekHeader.Children.Add(new TextBlock
            {
                Text = wd,
                FontSize = 11,
                Foreground = Ui.Res("MutedBrush"),
                HorizontalAlignment = HorizontalAlignment.Center
            });
        }
        calBox.Children.Add(weekHeader);
        calBox.Children.Add(_calDays);
        var legend = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 4, 0, 0) };
        legend.Children.Add(new Border { Width = 11, Height = 11, CornerRadius = new CornerRadius(2), Background = Ui.Hex("#1E3B32"), BorderBrush = Ui.Hex("#2E6B55"), BorderThickness = new Thickness(1) });
        var legHas = Ui.Txt(Strings.T("pb.cal.has"), 11, "MutedBrush");
        legHas.Margin = new Thickness(4, 0, 12, 0);
        legend.Children.Add(legHas);
        legend.Children.Add(new Border { Width = 11, Height = 11, CornerRadius = new CornerRadius(2), Background = Ui.Hex("#12161C"), BorderBrush = Ui.Res("LineBrush"), BorderThickness = new Thickness(1) });
        var legNone = Ui.Txt(Strings.T("pb.cal.none"), 11, "MutedBrush");
        legNone.Margin = new Thickness(4, 0, 12, 0);
        legend.Children.Add(legNone);
        calBox.Children.Add(legend);
        _calStatus = new TextBlock
        {
            FontSize = 11,
            Foreground = Ui.Res("MutedBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 4, 0, 0),
            Text = ""
        };
        calBox.Children.Add(_calStatus);
        Grid.SetRow(calBox, 2);
        lg.Children.Add(calBox);

        // query row
        var queryRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = false };
        _btnQuery = Ui.Btn(Strings.T("pb.query"), "AccentButton");
        _btnQuery.Click += (_, _) => { _ = ReloadSegmentsAsync(); _ = LoadMonthAsync(); };
        _segTitle = Ui.Txt(Strings.T("pb.files"), 12, "MutedBrush");
        _segTitle.Margin = new Thickness(10, 0, 0, 0);
        DockPanel.SetDock(_btnQuery, Dock.Left);
        DockPanel.SetDock(_segTitle, Dock.Left);
        queryRow.Children.Add(_btnQuery);
        queryRow.Children.Add(_segTitle);
        Grid.SetRow(queryRow, 3);
        lg.Children.Add(queryRow);

        _lstSegs.SelectionChanged += (_, _) => OnSegPicked();
        Grid.SetRow(_lstSegs, 4);
        lg.Children.Add(_lstSegs);

        _segHint = new TextBlock
        {
            FontSize = 11,
            Foreground = Ui.Res("MutedBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0)
        };
        Grid.SetRow(_segHint, 5);
        lg.Children.Add(_segHint);

        left.Child = lg;
        Grid.SetColumn(left, 0);
        root.Children.Add(left);

        // ================= right panel =================
        var right = new Grid { Margin = new Thickness(10) };
        right.RowDefinitions.Add(new RowDefinition());
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _videoHost.Background = Ui.Res("VideoBgBrush");
        _placeholder = new TextBlock
        {
            Text = Strings.T("pb.placeholder"),
            Foreground = Ui.Res("MutedBrush"),
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(24, 0, 24, 0)
        };
        _loadingText = new TextBlock
        {
            Text = Strings.T("pb.connecting"),
            Foreground = Ui.Res("MutedBrush"),
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 0)
        };
        _loadingOverlay = VideoOverlay.Veil(36, _loadingText);
        _pauseImage = new Image
        {
            Visibility = Visibility.Collapsed,
            Stretch = Stretch.Fill,
            IsHitTestVisible = false
        };
        _videoView.Background = Ui.Res("VideoBgBrush");
        // Do not touch VideoView.Content while this page is still hidden: LibVLCSharp
        // creates and shows its top-level ForegroundWindow on the first content change,
        // which used to leave a stray 375x375 "正在打开回放..." box at the desktop's
        // top-left corner whenever the app started on the Live page. The overlay is
        // attached in StartChunk right before playback becomes visible.
        _videoView.Visibility = Visibility.Collapsed;
        _videoHost.Children.Add(_placeholder);
        _videoHost.Children.Add(_videoView);
        _videoHost.Children.Add(_pauseImage);
        Grid.SetRow(_videoHost, 0);
        right.Children.Add(_videoHost);

        // timeline (24h scrub bar with recorded ranges + playhead)
        _tlHost = new Border
        {
            Background = Ui.Res("PanelBrush"),
            BorderBrush = Ui.Res("LineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Height = 78,
            Margin = new Thickness(0, 8, 0, 6),
            ClipToBounds = true,
            Child = _tlCanvas
        };
        _tlCanvas.Background = Brushes.Transparent;
        _tlCanvas.Cursor = Cursors.Hand;
        _tlCanvas.SizeChanged += (_, _) => RedrawTimeline();
        _tlCanvas.MouseLeftButtonDown += OnTimelineDown;
        _tlCanvas.MouseMove += OnTimelineMove;
        _tlCanvas.MouseLeftButtonUp += OnTimelineUp;
        _tlCanvas.LostMouseCapture += (_, _) => { _scrubbing = false; };
        _playheadLine = new Rectangle
        {
            Width = 2,
            Fill = Ui.Res("AccentBrush"),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        _playheadDot = new Ellipse
        {
            Width = 9,
            Height = 9,
            Fill = Ui.Res("AccentBrush"),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        Grid.SetRow(_tlHost, 1);
        right.Children.Add(_tlHost);

        // transport row
        var controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _btnPlay = Ui.Btn(Strings.T("pb.play"), "AccentButton");
        _btnPlay.MinWidth = 86;
        _btnPlay.Click += (_, _) => TogglePlayPause();
        _btnStop = Ui.Btn(Strings.T("pb.stop"));
        _btnStop.Margin = new Thickness(6, 0, 0, 0);
        _btnStop.Click += (_, _) => StopPlayback(true);
        _btnSnap = Ui.Btn(Strings.T("pb.snapshot"));
        _btnSnap.Margin = new Thickness(6, 0, 0, 0);
        _btnSnap.ToolTip = Strings.T("live.tip.snapshot");
        _btnSnap.Click += (_, _) => Snapshot();
        _btnDownload = Ui.Btn(Strings.T("pb.download"));
        _btnDownload.Margin = new Thickness(6, 0, 0, 0);
        _btnDownload.ToolTip = Strings.T("pb.dl.tip");
        _btnDownload.Click += (_, _) => OpenDownloadDialog();
        var lblSpeed = Ui.Txt(Strings.T("pb.speed"), 12, "MutedBrush");
        lblSpeed.Margin = new Thickness(16, 0, 6, 0);
        _cmbSpeed.Width = 74;
        foreach (var s in new[] { "0.5×", "1×", "1.5×", "2×", "4×", "8×" })
            _cmbSpeed.Items.Add(new ComboBoxItem { Content = s });
        _cmbSpeed.SelectedIndex = 1;
        _cmbSpeed.SelectionChanged += (_, _) => { if (!_suppress) OnSpeedChanged(); };
        controls.Children.Add(_btnPlay);
        controls.Children.Add(_btnStop);
        controls.Children.Add(_btnSnap);
        controls.Children.Add(_btnDownload);
        controls.Children.Add(lblSpeed);
        controls.Children.Add(_cmbSpeed);

        _timeText = Ui.Txt("", 13, "MutedBrush");
        _timeText.HorizontalAlignment = HorizontalAlignment.Right;
        _timeText.VerticalAlignment = VerticalAlignment.Center;
        _timeText.Margin = new Thickness(12, 0, 0, 0);

        var ctrlRow = new Grid();
        ctrlRow.ColumnDefinitions.Add(new ColumnDefinition());
        ctrlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(controls, 0);
        Grid.SetColumn(_timeText, 1);
        ctrlRow.Children.Add(controls);
        ctrlRow.Children.Add(_timeText);
        Grid.SetRow(ctrlRow, 2);
        right.Children.Add(ctrlRow);

        _infoText = Ui.Txt("", 12, "MutedBrush");
        _infoText.Margin = new Thickness(0, 6, 0, 0);
        Grid.SetRow(_infoText, 3);
        right.Children.Add(_infoText);

        Grid.SetColumn(right, 1);
        root.Children.Add(right);
        Content = root;

        _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _tick.Tick += (_, _) => OnTick();

        UpdatePlayButton();
        UpdateTimeUi();
        UpdateDateFormat();
    }

    // ===================== IPage =====================

    public void OnShown()
    {
        _tick.Start(); // the 500 ms progress timer only runs while this page is visible
        if (!_camLoaded || _dirty)
        {
            _dirty = false;
            ReloadCameras(true);
        }
        else if (_cam != null)
        {
            // Re-entering the page always refreshes the recording calendar / day list,
            // without waiting for the user to press Play first.
            _ = LoadMonthAsync();
            _ = ReloadSegmentsAsync();
        }
        Dispatcher.BeginInvoke(new Action(RedrawTimeline));
    }

    public void OnHidden()
    {
        _tick.Stop();
        try { StopPlayback(true); } catch { }
    }

    // ===================== camera / date selection =====================

    private void ReloadCameras(bool keepSelection)
    {
        var prevId = keepSelection ? _cam?.Camera.Id : null;
        _suppress = true;
        _cmbCam.Items.Clear();
        _items.Clear();
        int select = -1;
        foreach (var cr in AppState.AllCameras())
        {
            _items.Add(new CamItem { Ref = cr, Text = $"{cr.Device.Name} · {cr.Camera.Name}" });
            _cmbCam.Items.Add(_items[^1].Text);
            if (prevId != null && cr.Camera.Id == prevId) select = _items.Count - 1;
        }
        _camLoaded = true;
        if (_items.Count > 0 && select < 0) select = 0;
        _cmbCam.SelectedIndex = select;
        _suppress = false;
        OnCamChanged();
    }

    private void OnCamChanged()
    {
        int i = _cmbCam.SelectedIndex;
        _cam = i >= 0 && i < _items.Count ? _items[i].Ref : null;
        _proto = _cam != null ? NvrPlayback.Detect(_cam) : PlaybackProtocol.Unsupported;
        _channel = _cam != null ? NvrPlayback.ChannelOf(_cam) : 0;
        _useSubTrack = false;
        _segs = new List<RecordSegment>();
        _loadSeq++;
        _monthSeq++;
        _loadingSegs = false;
        _month = new DateTime(_date.Year, _date.Month, 1);
        _dayStatus.Clear();
        _monthKnown = false;
        _monthLoading = false;
        StopPlayback(false);
        if (_date == DateTime.Today) _cursor = DateTime.Now.AddMinutes(-10);
        else _cursor = _date.AddHours(12);
        UpdateDateFormat();
        RebuildCalendar();
        RedrawTimeline();
        UpdatePlayhead();
        UpdateTimeUi();
        _ = LoadMonthAsync();
        _ = ReloadSegmentsAsync();
    }

    private void ChangeMonth(int delta)
    {
        var m = _month.AddMonths(delta);
        var today = DateTime.Today;
        var target = (m.Year == today.Year && m.Month == today.Month)
            ? today
            : new DateTime(m.Year, m.Month, 1);
        SetDate(target);
    }

    private void SetDate(DateTime d)
    {
        d = d.Date;
        if (d == _date.Date && d.Year == _month.Year && d.Month == _month.Month) return;
        bool monthChanged = d.Year != _month.Year || d.Month != _month.Month;
        _date = d;
        if (monthChanged)
        {
            _month = new DateTime(d.Year, d.Month, 1);
            _dayStatus.Clear();
            _monthKnown = false;
            _monthLoading = false;
        }
        StopPlayback(false);
        _loadSeq++;
        _segs = new List<RecordSegment>();
        _loadingSegs = false;
        _cursor = d == DateTime.Today ? DateTime.Now.AddMinutes(-10) : d.AddHours(12);
        UpdateDateFormat();
        RebuildCalendar();
        RebuildSegList();
        RedrawTimeline();
        UpdatePlayhead();
        UpdateTimeUi();
        if (monthChanged) _ = LoadMonthAsync();
        _ = ReloadSegmentsAsync();
        if (!_active)
        {
            _placeholder.Text = Strings.T("pb.readyAt", _date.ToString("yyyy-MM-dd"));
            _placeholder.Visibility = Visibility.Visible;
        }
    }

    private DateTime DayStart => _date.Date;
    private DateTime DayEnd => _date.Date.AddDays(1);

    private bool IsHik => _proto == PlaybackProtocol.Hikvision;

    private void UpdateDateFormat()
    {
        var ci = CultureInfo.GetCultureInfo(Strings.Language == "en" ? "en-US" : "zh-CN");
        _date.ToString("yyyy-MM-dd ddd", ci);
        _lblMonth.Text = Strings.Language == "en"
            ? _month.ToString("yyyy-MM", CultureInfo.InvariantCulture)
            : _month.ToString("yyyy年M月", ci);
    }

    // ===================== month calendar =====================

    private async Task LoadMonthAsync()
    {
        int seq = ++_monthSeq;
        var cr = _cam;
        int ch = _channel;
        var proto = _proto;
        DateTime month = _month;
        _dayStatus.Clear();
        _monthKnown = false;
        _monthLoading = true;
        _calStatus.Text = Strings.T("pb.cal.loading");
        RebuildCalendar();
        Diag($"LoadMonth start seq={seq} cam={cr?.Camera.Name} ch={ch} proto={proto} month={month:yyyy-MM}");
        if (cr == null || ch <= 0 || proto == PlaybackProtocol.Unsupported)
        {
            _monthLoading = false;
            _calStatus.Text = "";
            return;
        }

        int[]? statuses = null;
        try
        {
            var pass = CredentialProtector.Unprotect(cr.Device.ProtectedPassword);
            if (proto == PlaybackProtocol.Uniview)
            {
                using var uni = new UniviewClient(cr.Device.Host, cr.Device.HttpPort, cr.Device.UseHttps,
                    cr.Device.Username, pass, 10);
                statuses = await uni.GetDailyRecordingStatusAsync(ch, month.Year, month.Month).ConfigureAwait(false);
            }
            else if (proto == PlaybackProtocol.Hikvision)
            {
                using var isapi = new IsapiClient(cr.Device.Host, cr.Device.HttpPort, cr.Device.RtspPort, cr.Device.UseHttps,
                    cr.Device.Username, pass, 10);
                var ms = new DateTime(month.Year, month.Month, 1);
                var me = ms.AddMonths(1);
                List<RecordSegment> segs;
                try
                {
                    segs = await isapi.SearchRecordingsAsync(NvrPlayback.HikTrackId(ch, false), ms, me, 100, 20).ConfigureAwait(false);
                }
                catch
                {
                    segs = new List<RecordSegment>();
                }
                if (segs.Count == 0)
                {
                    try
                    {
                        segs = await isapi.SearchRecordingsAsync(NvrPlayback.HikTrackId(ch, true), ms, me, 100, 20).ConfigureAwait(false);
                    }
                    catch { segs = new List<RecordSegment>(); }
                }
                int dim = DateTime.DaysInMonth(month.Year, month.Month);
                statuses = new int[dim];
                foreach (var seg in segs)
                {
                    var d0 = seg.Start.Date;
                    var d1 = seg.End.Date;
                    for (var d = d0; d <= d1 && d < me; d = d.AddDays(1))
                    {
                        if (d >= ms && d.Year == month.Year && d.Month == month.Month)
                            statuses[d.Day - 1] = 2;
                    }
                }
            }
        }
        catch
        {
            statuses = null;
        }

        Dispatcher.Invoke(() =>
        {
            if (seq != _monthSeq) return;
            _monthLoading = false;
            _monthKnown = statuses != null;
            _dayStatus.Clear();
            if (statuses != null)
            {
                int hasDays = 0;
                for (int i = 0; i < statuses.Length; i++)
                {
                    _dayStatus[i + 1] = statuses[i];
                    if (statuses[i] > 0 && statuses[i] != 3) hasDays++;
                }
                _calStatus.Text = hasDays > 0
                    ? Strings.T("pb.cal.ready", hasDays)
                    : Strings.T("pb.cal.readyNone");
                Diag($"LoadMonth done seq={seq} days={hasDays}");
            }
            else
            {
                _calStatus.Text = Strings.T("pb.cal.fail");
                Diag($"LoadMonth done seq={seq} null");
            }
            RebuildCalendar();
            RebuildSegList();
            UpdateInfo();
        });
    }

    private void RebuildCalendar()
    {
        _calDays.Children.Clear();
        var first = new DateTime(_month.Year, _month.Month, 1);
        int offset = ((int)first.DayOfWeek + 6) % 7; // Monday-first
        int days = DateTime.DaysInMonth(_month.Year, _month.Month);
        var hasBg = Ui.Hex("#1E3B32");
        var hasBorder = Ui.Hex("#2E6B55");
        var noBg = Ui.Hex("#12161C");
        var unknownBg = Ui.Hex("#1A212B");
        var today = DateTime.Today;

        for (int i = 0; i < 42; i++)
        {
            int day = i - offset + 1;
            if (day < 1 || day > days)
            {
                _calDays.Children.Add(new Border { Margin = new Thickness(2) });
                continue;
            }
            var d = new DateTime(_month.Year, _month.Month, day);
            bool selected = d == _date.Date;
            bool isToday = d == today;
            bool future = d > today;
            int st = 3;
            if (_dayStatus.TryGetValue(day, out var raw))
                st = raw == 0 ? 0 : raw == 3 ? 3 : 1;
            bool has = st == 1, none = st == 0;

            var btn = new Button
            {
                Content = day.ToString(),
                Tag = d,
                Height = 25,
                Margin = new Thickness(1.5, 1, 1.5, 1),
                Padding = new Thickness(0),
                FontSize = 12,
                Cursor = future ? Cursors.Arrow : Cursors.Hand,
                IsEnabled = !future,
                ToolTip = future ? "" : _monthLoading && !_monthKnown
                    ? Strings.T("pb.cal.loading")
                    : Strings.T(has ? "pb.cal.has" : none ? "pb.cal.none" : "pb.cal.unknown")
            };
            if (selected)
            {
                btn.Background = Ui.Res("AccentBrush");
                btn.Foreground = Ui.Res("BgBrush");
                btn.BorderBrush = Ui.Res("AccentBrush");
                btn.FontWeight = FontWeights.SemiBold;
                btn.IsEnabled = true;
            }
            else if (future)
            {
                btn.Background = Brushes.Transparent;
                btn.Foreground = Ui.Res("MutedBrush");
                btn.BorderBrush = Brushes.Transparent;
            }
            else if (has)
            {
                btn.Background = hasBg;
                btn.Foreground = Ui.Res("TextBrush");
                btn.BorderBrush = hasBorder;
            }
            else if (none)
            {
                btn.Background = noBg;
                btn.Foreground = Ui.Res("MutedBrush");
                btn.BorderBrush = Ui.Res("LineBrush");
            }
            else
            {
                btn.Background = unknownBg;
                btn.Foreground = Ui.Res("MutedBrush");
                btn.BorderBrush = Ui.Res("LineBrush");
            }
            if (isToday && !selected)
            {
                btn.BorderBrush = Ui.Res("AccentBrush");
                btn.BorderThickness = new Thickness(1.5);
            }
            btn.Click += (_, _) =>
            {
                if (btn.Tag is not DateTime dt) return;
                if (_monthKnown && _dayStatus.TryGetValue(dt.Day, out var raw) && raw == 0)
                {
                    AppState.Toast(Strings.T("pb.cal.none"));
                    return;
                }
                SetDate(dt);
            };
            _calDays.Children.Add(btn);
        }
    }

    // ===================== segment search =====================

    private async Task ReloadSegmentsAsync()
    {
        var cr = _cam;
        if (cr == null) return;
        int seq = ++_loadSeq;
        if (!IsHik || _channel <= 0)
        {
            _loadingSegs = false;
            RebuildSegList();
            UpdateInfo();
            return;
        }

        _loadingSegs = true;
        RebuildSegList();
        UpdateInfo();
        List<RecordSegment> segs;
        bool usedSub = false;
        try
        {
            var pass = CredentialProtector.Unprotect(cr.Device.ProtectedPassword);
            using var isapi = new IsapiClient(cr.Device.Host, cr.Device.HttpPort, cr.Device.RtspPort, cr.Device.UseHttps,
                cr.Device.Username, pass, 8);
            segs = await isapi.SearchRecordingsAsync(NvrPlayback.HikTrackId(_channel, false), DayStart, DayEnd).ConfigureAwait(false);
            if (segs.Count == 0)
            {
                var sub = await isapi.SearchRecordingsAsync(NvrPlayback.HikTrackId(_channel, true), DayStart, DayEnd).ConfigureAwait(false);
                if (sub.Count > 0) { segs = sub; usedSub = true; }
            }
        }
        catch (Exception ex)
        {
            if (seq == _loadSeq)
            {
                _loadingSegs = false;
                _segs = new List<RecordSegment>();
                RebuildSegList();
                _segHint.Text = Strings.T("pb.seg.fail", ex.Message);
                RedrawTimeline();
                UpdateInfo();
            }
            return;
        }

        // the user may have switched camera / date while the HTTP request was in flight
        Dispatcher.Invoke(() =>
        {
            if (seq != _loadSeq) return;
            _loadingSegs = false;
            _useSubTrack = usedSub;
            var ds = DayStart;
            var de = DayEnd;
            _segs = segs
                .Where(s => s.End > ds && s.Start < de)
                .Select(s => new RecordSegment
                {
                    Start = s.Start < ds ? ds : s.Start,
                    End = s.End > de ? de : s.End,
                    PlaybackUri = s.PlaybackUri
                })
                .ToList();
            RebuildSegList();
            RedrawTimeline();
            if (!_active && _segs.Count > 0)
            {
                // sensible default cursor: the latest recorded fragment of the day
                _cursor = _segs[^1].Start;
                UpdatePlayhead();
                UpdateTimeUi();
            }
            UpdateInfo();
        });
    }

    private void RebuildSegList()
    {
        _suppress = true;
        _lstSegs.Items.Clear();
        _suppress = false;

        if (_cam == null)
        {
            _segTitle.Text = Strings.T("pb.files");
            _segHint.Text = "";
            return;
        }
        if (_proto == PlaybackProtocol.Unsupported || _channel <= 0)
        {
            _segTitle.Text = Strings.T("pb.files");
            _lstSegs.Visibility = Visibility.Collapsed;
            _segHint.Text = Strings.T("pb.hint.unsupported");
            return;
        }
        if (!IsHik)
        {
            _segTitle.Text = Strings.T("pb.files");
            _lstSegs.Visibility = Visibility.Collapsed;
            _segHint.Text = _monthKnown && _proto != PlaybackProtocol.Unsupported
                ? Strings.T("pb.hint.calendar")
                : Strings.T("pb.hint.nomap");
            return;
        }

        _lstSegs.Visibility = Visibility.Visible;
        if (_loadingSegs)
        {
            _segTitle.Text = Strings.T("pb.seg.loading");
            _segHint.Text = Strings.T("pb.hint.hik");
            return;
        }
        _segTitle.Text = Strings.T("pb.seg.count", _segs.Count);
        _segHint.Text = _segs.Count == 0 ? Strings.T("pb.seg.none") : Strings.T("pb.hint.hik");
        foreach (var seg in _segs)
        {
            double secs = seg.DurationSeconds;
            string dur;
            if (secs < 60) dur = Strings.T("pb.seg.durSec", Math.Round(secs));
            else if (secs < 3600) dur = Strings.T("pb.seg.dur", Math.Round(secs / 60.0));
            else
            {
                int hh = (int)(secs / 3600);
                int mm = (int)Math.Round((secs - hh * 3600) / 60.0);
                if (mm >= 60) { hh++; mm = 0; }
                dur = mm == 0 ? Strings.T("pb.seg.durH", hh) : Strings.T("pb.seg.durHm", hh, mm);
            }
            var li = new ListBoxItem
            {
                Content = $"{TimeLabel(seg.Start, DayEnd)} – {TimeLabel(seg.End, DayEnd)}  ({dur})",
                Tag = seg
            };
            _lstSegs.Items.Add(li);
        }
    }

    private void OnSegPicked()
    {
        if (_suppress) return;
        if (_lstSegs.SelectedItem is ListBoxItem { Tag: RecordSegment seg })
            SelectAndPlay(seg.Start);
    }

    // ===================== timeline =====================

    private void RedrawTimeline()
    {
        double w = _tlCanvas.ActualWidth, h = _tlCanvas.ActualHeight;
        _tlCanvas.Children.Clear();
        _tlW = w;
        _tlH = h;
        if (w < 40 || h < 20) return;

        double pad = TimelinePad;
        _barW = Math.Max(10, w - pad * 2);
        _barH = 14;
        _barY = h / 2 - _barH / 2 - 4;

        var track = new Rectangle
        {
            Width = _barW,
            Height = _barH,
            RadiusX = 4,
            RadiusY = 4,
            Fill = (Brush)Application.Current.FindResource("Panel3Brush")
        };
        Canvas.SetLeft(track, pad);
        Canvas.SetTop(track, _barY);
        _tlCanvas.Children.Add(track);

        if (IsHik)
        {
            foreach (var seg in _segs)
            {
                double x0 = pad + _barW * Fraction(seg.Start);
                double x1 = pad + _barW * Fraction(seg.End);
                double sw = Math.Max(2, x1 - x0);
                var r = new Rectangle
                {
                    Width = sw,
                    Height = _barH,
                    RadiusX = 3,
                    RadiusY = 3,
                    Fill = Ui.Res("OkBrush"),
                    Opacity = 0.92,
                    ToolTip = $"{seg.Start:HH:mm:ss} – {seg.End:HH:mm:ss}"
                };
                Canvas.SetLeft(r, x0);
                Canvas.SetTop(r, _barY);
                _tlCanvas.Children.Add(r);
            }
        }
        else if (_proto != PlaybackProtocol.Unsupported)
        {
            // No segment list for this vendor: draw the whole day as one playable band.
            var r = new Rectangle
            {
                Width = _barW,
                Height = _barH,
                RadiusX = 4,
                RadiusY = 4,
                Fill = Ui.Res("OkBrush"),
                Opacity = 0.35,
                ToolTip = Strings.T("pb.hint.nomap")
            };
            Canvas.SetLeft(r, pad);
            Canvas.SetTop(r, _barY);
            _tlCanvas.Children.Add(r);
        }

        // hour ticks every 3 hours
        for (int i = 0; i <= 8; i++)
        {
            double x = pad + _barW * i / 8.0;
            var tick = new Rectangle { Width = 1, Height = 5, Fill = Ui.Res("LineBrush") };
            Canvas.SetLeft(tick, Math.Min(w - 1, x));
            Canvas.SetTop(tick, _barY + _barH + 2);
            _tlCanvas.Children.Add(tick);

            var lbl = new TextBlock { Text = $"{i * 3:00}:00", FontSize = 10, Foreground = Ui.Res("MutedBrush") };
            double lx = Math.Clamp(x - 13, 0, Math.Max(0, w - 30));
            Canvas.SetLeft(lbl, lx);
            Canvas.SetTop(lbl, _barY + _barH + 6);
            _tlCanvas.Children.Add(lbl);
        }

        // playhead on top
        _playheadLine.Height = _barH + 14;
        _tlCanvas.Children.Add(_playheadLine);
        _tlCanvas.Children.Add(_playheadDot);
        UpdatePlayhead();
    }

    private double Fraction(DateTime t)
    {
        var sec = (t - DayStart).TotalSeconds / 86400.0;
        return Math.Clamp(sec, 0, 1);
    }

    private void UpdatePlayhead()
    {
        bool onDay = _cursor >= DayStart && _cursor < DayEnd && _tlW > 40;
        if (!onDay)
        {
            _playheadLine.Visibility = Visibility.Collapsed;
            _playheadDot.Visibility = Visibility.Collapsed;
            return;
        }
        double x = TimelinePad + _barW * Fraction(_cursor);
        _playheadLine.Visibility = Visibility.Visible;
        _playheadDot.Visibility = Visibility.Visible;
        Canvas.SetLeft(_playheadLine, x - 1);
        Canvas.SetTop(_playheadLine, _barY - 7);
        Canvas.SetLeft(_playheadDot, x - 4.5);
        Canvas.SetTop(_playheadDot, _barY - 10.5);
    }

    private DateTime TimelineTimeAt(double x)
    {
        double f = Math.Clamp((x - TimelinePad) / _barW, 0, 1);
        var t = DayStart.AddSeconds(Math.Round(f * 86400));
        return t >= DayEnd ? DayEnd.AddSeconds(-1) : t;
    }

    private void OnTimelineDown(object sender, MouseButtonEventArgs e)
    {
        if (_tlW < 40) return;
        _scrubbing = true;
        _tlCanvas.CaptureMouse();
        _cursor = TimelineTimeAt(e.GetPosition(_tlCanvas).X);
        UpdatePlayhead();
        UpdateTimeUi();
        e.Handled = true;
    }

    private void OnTimelineMove(object sender, MouseEventArgs e)
    {
        if (!_scrubbing || e.LeftButton != MouseButtonState.Pressed) return;
        _cursor = TimelineTimeAt(e.GetPosition(_tlCanvas).X);
        UpdatePlayhead();
        UpdateTimeUi();
        e.Handled = true;
    }

    private void OnTimelineUp(object sender, MouseButtonEventArgs e)
    {
        if (!_scrubbing) return;
        _scrubbing = false;
        _tlCanvas.ReleaseMouseCapture();
        var t = TimelineTimeAt(e.GetPosition(_tlCanvas).X);
        _cursor = t;
        UpdatePlayhead();
        UpdateTimeUi();
        e.Handled = true;
        SelectAndPlay(t);
    }

    // ===================== playback control =====================

    private RecordSegment? FindSegment(DateTime t) => _segs.FirstOrDefault(s => t >= s.Start && t < s.End);

    private RecordSegment? NearestSegment(DateTime t)
    {
        if (_segs.Count == 0) return null;
        return _segs.OrderBy(s => Math.Min(Math.Abs((s.Start - t).TotalSeconds), Math.Abs((s.End - t).TotalSeconds))).First();
    }

    /// <summary>Play from the given local time (clicks on the timeline or a segment row).</summary>
    private void SelectAndPlay(DateTime t)
    {
        if (_cam == null)
        {
            AppState.Toast(Strings.T("pb.pickCamera"));
            return;
        }
        if (_proto == PlaybackProtocol.Unsupported || _channel <= 0)
        {
            AppState.Toast(Strings.T("pb.unsupported"));
            return;
        }
        if (IsHik)
        {
            if (_loadingSegs)
            {
                AppState.Toast(Strings.T("pb.seg.loading"));
                return;
            }
            if (FindSegment(t) == null)
            {
                var ne = NearestSegment(t);
                if (ne == null)
                {
                    _cursor = t;
                    UpdatePlayhead();
                    UpdateTimeUi();
                    AppState.Toast(Strings.T("pb.seg.none"));
                    _placeholder.Text = Strings.T("pb.seg.none");
                    _placeholder.Visibility = Visibility.Visible;
                    return;
                }
                t = ne.Start;
                AppState.Toast(Strings.T("pb.jump", t.ToString("HH:mm:ss")));
            }
        }
        StartPlaybackAt(t);
    }

    private void StartPlaybackAt(DateTime t)
    {
        if (_cam == null) return;
        DateTime end;
        if (IsHik)
        {
            var seg = FindSegment(t);
            if (seg == null) return;
            end = seg.End;
        }
        else
        {
            end = t.AddMinutes(ChunkMinutes);
        }
        StartChunk(t, end, false);
    }

    private void StartChunk(DateTime t, DateTime end, bool auto)
    {
        if (_starting || _cam == null) return;
        var probeUrl = NvrPlayback.BuildUrl(_cam, t, end, _useSubTrack);
        if (probeUrl.Length == 0)
        {
            _active = false;
            _paused = false;
            ClearPausedFrame();
            DestroyPlayer();
            _placeholder.Text = Strings.T("pb.unsupported");
            UpdatePlayButton();
            UpdateTimeUi();
            UpdateInfo();
            return;
        }

        _starting = true;
        try
        {
            CancelReveal();
            bool hadVisibleVideo = _videoView.Visibility == Visibility.Visible && _videoView.IsVisible;
            ClearPausedFrame();
            if (hadVisibleVideo)
            {
                // Cover the old picture with the dark spinner BEFORE detaching its player. Keep
                // the VideoView visible so its LibVLC foreground overlay window stays alive and
                // already aligned to the pane. The veil stays up until the first new frame is out.
                _loadingText.Text = Strings.T("pb.seeking");
                _placeholder.Visibility = Visibility.Collapsed;
                VideoOverlay.Show(_videoView, _loadingOverlay);
                VideoOverlay.ShowForeground(_videoView);
                DestroyPlayer(collapseVideo: false, resetOverlay: false);
            }
            else
            {
                DestroyPlayer();
                _loadingText.Text = Strings.T("pb.connecting");
                _videoView.Background = Ui.Res("VideoBgBrush");
                _videoView.Visibility = Visibility.Visible;
                _videoView.UpdateLayout();
                VideoOverlay.Show(_videoView, _loadingOverlay);
                VideoOverlay.ShowForeground(_videoView);
                _videoView.UpdateLayout();
            }
            var camRef = _cam;
            bool sub = _useSubTrack;
            int seq = ++_chunkSeq;
            Diag($"StartChunk seq={seq} t={t:HH:mm:ss} end={end:HH:mm:ss} sub={sub}");
            _chunkStart = t;
            _chunkEnd = end;
            _cursor = t;
            _posBase = t;
            _chunkLoadWall = DateTime.Now;
            _paused = false;
            _autoAdvance = auto;
            _chunkVideo = false;
            _frameConfirmed = false;
            _clockReady = false;
            _osdCalibrated = false;
            _voutSeen = false;
            _voutWall = DateTime.MinValue;
            _clockAnchorPos = t;
            _clockAnchorWall = DateTime.Now;
            _advanceQueued = false;
            _active = true;

            _placeholder.Text = Strings.T("pb.connecting");
            _placeholder.Visibility = Visibility.Collapsed;
            _videoView.Background = Ui.Res("VideoBgBrush");
            // Reveal the VLC host first and only attach the player after this layout pass has
            // created its native surface — starting LibVLC on a hidden host makes the video
            // output pop out as a separate top-level "VLC (Direct3D11 output)" window.
            Dispatcher.BeginInvoke(new Action(() => BeginChunkOnUi(seq, camRef, t, end, sub)), DispatcherPriority.Background);
        }
        finally
        {
            _starting = false;
            UpdatePlayButton();
            UpdateTimeUi();
            UpdatePlayhead();
            UpdateInfo();
        }
    }

    private void BeginChunkOnUi(int seq, CameraRef camRef, DateTime t, DateTime end, bool sub)
    {
        if (seq != _chunkSeq || !_active) { Diag($"BeginChunkOnUi skipped seq={seq} cur={_chunkSeq} active={_active}"); return; }
        var url = NvrPlayback.BuildUrl(camRef, t, end, sub);
        Diag($"BeginChunkOnUi seq={seq} url={RtspUrl.StripCredentials(url)} viewVis={_videoView.Visibility} host={_videoView.ActualWidth:0}x{_videoView.ActualHeight:0}");
        if (url.Length == 0)
        {
            _active = false;
            _placeholder.Text = Strings.T("pb.unsupported");
            _placeholder.Visibility = Visibility.Visible;
            VideoOverlay.Hide(_videoView);
            _videoView.Visibility = Visibility.Collapsed;
            VideoOverlay.HideForeground(_videoView);
            UpdatePlayButton();
            return;
        }
        try
        {
            var p = VlcEngine.NewPlayer();
            p.Volume = 0;
            var media = VlcEngine.NewPlaybackMedia(url);
            p.Media = media;
            // LibVLCSharp raises MediaPlayer events with an internal sender (not the MediaPlayer
            // instance), so events are matched to the current chunk by sequence number instead.
            int mySeq = seq;
            _hPlaying = (_, _) => OnPlayerPlaying(mySeq);
            _hEndReached = (_, _) => OnPlayerEndReached(mySeq);
            _hError = (_, _) => OnPlayerError(mySeq);
            _hVout = (_, _) => OnVoutEvent(mySeq);
            p.Playing += _hPlaying;
            p.EndReached += _hEndReached;
            p.EncounteredError += _hError;
            p.Vout += _hVout;
            _player = p;
            _chunkLoadWall = DateTime.Now;
            Diag($"player created seq={seq}, attaching");
            _videoView.MediaPlayer = p;
            _fit.Attach(p);
            var ret = p.Play();
            Diag($"Play() called ret={ret}");
        }
        catch (Exception ex)
        {
            Diag("BeginChunkOnUi EX: " + ex);
            _active = false;
            DestroyPlayer();
            _placeholder.Text = Strings.T("pb.noData");
            _placeholder.Visibility = Visibility.Visible;
            AppState.Toast(Strings.T("pb.noData") + "：" + ex.Message);
            UpdatePlayButton();
            UpdateInfo();
        }
    }

    private void TogglePlayPause()
    {
        if (!_active)
        {
            if (_cam == null)
            {
                AppState.Toast(Strings.T("pb.pickCamera"));
                return;
            }
            if (_proto == PlaybackProtocol.Unsupported || _channel <= 0)
            {
                AppState.Toast(Strings.T("pb.unsupported"));
                return;
            }
            SelectAndPlay(_cursor);
            return;
        }
        if (_paused)
        {
            ResumeFromPaused();
            return;
        }
        if (_player == null || !_chunkVideo)
        {
            // Not displaying a frame yet (still connecting) — nothing to freeze.
            _posBase = CurrentPos();
            _cursor = _posBase;
            _paused = true;
            DestroyPlayer();
            ShowPausedFallback(_posBase);
            UpdatePlayButton();
            UpdateTimeUi();
            UpdatePlayhead();
            UpdateInfo();
            return;
        }
        // Pause keeps the last decoded picture on screen. LibVLC's SetPause(true) is ignored by
        // some embedded NVR RTSP replay servers (Uniview kept sending frames), so grab the
        // current frame, show it as a still image, then close the RTSP session to stop traffic.
        // “继续” starts a fresh session from the frozen cursor position.
        _posBase = CurrentPos();
        _cursor = _posBase;
        _paused = true;
        var pausePlayer = _player;
        int pauseSeq = _chunkSeq;
        UpdatePlayButton();
        UpdateTimeUi();
        UpdatePlayhead();
        UpdateInfo();
        _ = CapturePauseFrameAsync(pausePlayer, pauseSeq, _posBase);
    }

    private void ShowPausedFallback(DateTime pos)
    {
        ClearPausedFrame();
        _placeholder.Text = Strings.T("pb.pausedAt", pos.ToString("HH:mm:ss"));
        _placeholder.Visibility = Visibility.Visible;
    }

    private void ClearPausedFrame()
    {
        _pauseImage.Visibility = Visibility.Collapsed;
        _pauseImage.Source = null;
    }

    private static BitmapImage? LoadFrozenBitmap(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = fs;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private async Task CapturePauseFrameAsync(MediaPlayer p, int seq, DateTime pos)
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"OpenNvrViewer_pause_{seq}_{Guid.NewGuid():N}.png");
        bool requested = false;
        try { p.SetPause(true); } catch { }
        try { requested = p.TakeSnapshot(0, path, 0, 0); } catch { requested = false; }
        Diag($"Pause capture seq={seq} requested={requested}");
        BitmapImage? bmp = null;
        if (requested)
        {
            for (int i = 0; i < 40 && bmp == null; i++)
            {
                await Task.Delay(35).ConfigureAwait(false);
                try
                {
                    if (!File.Exists(path)) continue;
                    if (new FileInfo(path).Length < 128) continue;
                    bmp = LoadFrozenBitmap(path);
                }
                catch { }
            }
        }
        try { if (File.Exists(path)) File.Delete(path); } catch { }
        await Dispatcher.InvokeAsync(() =>
        {
            if (!_active || !_paused || seq != _chunkSeq) return;
            DestroyPlayer();
            if (bmp != null)
            {
                _pauseImage.Source = bmp;
                _pauseImage.Visibility = Visibility.Visible;
                _placeholder.Visibility = Visibility.Collapsed;
            }
            else
            {
                ShowPausedFallback(pos);
            }
            UpdatePlayButton();
            UpdateTimeUi();
            UpdatePlayhead();
            UpdateInfo();
        });
        Diag($"Pause capture done seq={seq} frame={bmp != null}");
    }

    private void ResumeFromPaused()
    {
        if (_cam == null) { _paused = false; ClearPausedFrame(); return; }
        var t = _posBase;
        ClearPausedFrame();
        if (IsHik)
        {
            var seg = FindSegment(t);
            if (seg == null)
            {
                var ne = NearestSegment(t);
                if (ne == null)
                {
                    _paused = false;
                    _placeholder.Text = Strings.T("pb.seg.none");
                    _placeholder.Visibility = Visibility.Visible;
                    UpdatePlayButton();
                    return;
                }
                t = ne.Start;
                seg = FindSegment(t);
                if (seg == null) { _paused = false; SelectAndPlay(t); return; }
            }
            _paused = false;
            StartChunk(t, seg.End, false);
        }
        else
        {
            _paused = false;
            StartChunk(t, t.AddMinutes(ChunkMinutes), false);
        }
    }

    private void StopPlayback(bool keepCursor)
    {
        if (_active && keepCursor) _cursor = CurrentPos();
        _active = false;
        _paused = false;
        _advanceQueued = false;
        _autoAdvance = false;
        _scrubbing = false;
        ClearPausedFrame();
        DestroyPlayer();
        _placeholder.Text = Strings.T("pb.placeholder");
        _placeholder.Visibility = Visibility.Visible;
        UpdatePlayButton();
        UpdateTimeUi();
        UpdatePlayhead();
        UpdateInfo();
    }

    private void OnSpeedChanged()
    {
        float r = _cmbSpeed.SelectedIndex switch
        {
            0 => 0.5f,
            1 => 1f,
            2 => 1.5f,
            3 => 2f,
            4 => 4f,
            5 => 8f,
            _ => 1f
        };
        if (_active && !_paused)
        {
            var cur = CurrentPos();
            _posBase = cur;
            if (_clockReady)
            {
                _clockAnchorPos = cur;
                _clockAnchorWall = DateTime.Now;
            }
        }
        _rate = r;
        try { if (_player != null && _active) _player.SetRate(_rate); } catch { }
    }

    private void Snapshot()
    {
        try
        {
            if (_player == null || !_active || !_chunkVideo || _cam == null)
            {
                AppState.Toast(Strings.T("pb.snap.fail"));
                return;
            }
            var dir = AppState.SnapshotFolder;
            Directory.CreateDirectory(dir);
            var file = System.IO.Path.Combine(dir, $"{PathUtil.SafeName(_cam.Camera.Name, 30)}_PB_{DateTime.Now:yyyyMMdd_HHmmss}.jpg");
            if (!_player.TakeSnapshot(0, file, 0, 0))
            {
                AppState.Toast(Strings.T("pb.snap.fail"));
                return;
            }
            AppState.Toast(Strings.T("pb.snap.ok", file));
        }
        catch (Exception ex)
        {
            AppState.Toast(Strings.T("pb.snap.fail") + ": " + ex.Message);
        }
    }

    private void OpenDownloadDialog()
    {
        if (_cam == null)
        {
            AppState.Toast(Strings.T("pb.pickCamera"));
            return;
        }
        if (_proto == PlaybackProtocol.Unsupported || _channel <= 0)
        {
            AppState.Toast(Strings.T("pb.dl.unsupported"));
            return;
        }
        if (_starting || _loadingSegs)
        {
            AppState.Toast(Strings.T("pb.seg.loading"));
            return;
        }
        // Default range starts at the picture's current timestamp (whole second, same precision
        // as the OSD clock) and spans one minute; the user can freely change both endpoints.
        var cursor = _active ? CurrentPos() : _cursor;
        var start = new DateTime(cursor.Year, cursor.Month, cursor.Day, cursor.Hour, cursor.Minute, cursor.Second, DateTimeKind.Local);
        var now = DateTime.Now;
        var nowSec = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second, DateTimeKind.Local);
        var end = start.AddMinutes(1);
        if (start < nowSec && end > nowSec) end = nowSec;
        if (end <= start) end = start.AddSeconds(10);
        var owner = Window.GetWindow(this);
        if (owner == null) return;
        var dlg = new DownloadDialog(owner, _cam, _proto, _channel, start, end);
        dlg.ShowDialog();
    }

    // ===================== clock / advance =====================

    private DateTime CurrentPos()
    {
        if (!_active) return _cursor;
        if (_paused) return _posBase;
        // Until the OSD clock is calibrated (or the first-frame fallback takes over), hold at
        // the requested chunk start instead of counting RTSP handshake/buffering time.
        if (!_clockReady) return _posBase;
        var pos = _clockAnchorPos.AddSeconds((DateTime.Now - _clockAnchorWall).TotalSeconds * _rate);
        if (pos > _chunkEnd) pos = _chunkEnd;
        return pos;
    }

    private void OnTick()
    {
        if (!_active) return;
        if (_scrubbing) return;
        if (Environment.GetEnvironmentVariable("OPENNVR_PLAYBACK_DIAG") is { Length: > 0 } && _player != null)
            Diag($"tick cur={CurrentPos():HH:mm:ss.fff} chunk={_chunkStart:HH:mm:ss} clock={(_osdCalibrated ? "osd" : (_clockReady ? "fallback" : "wait"))} anchor={_clockAnchorPos:HH:mm:ss.fff}");
        if (!_chunkVideo)
        {
            if (!_paused && (DateTime.Now - _chunkLoadWall).TotalSeconds > ConnectTimeoutSeconds)
                FailChunk();
            return;
        }
        if (_paused) return;
        if (!_clockReady)
        {
            // If OSD OCR is unavailable, anchor on the first decoded video frame so the clock
            // no longer includes RTSP connection time. OSD calibration can still override later.
            var now = DateTime.Now;
            if (_voutSeen && (now - _voutWall).TotalSeconds > 3.0)
            {
                _clockReady = true;
                _clockAnchorPos = _chunkStart;
                _clockAnchorWall = _voutWall;
                Diag($"clock fallback vout seq={_chunkSeq} lag={(now - _voutWall).TotalMilliseconds:0}ms");
            }
            else if (!_voutSeen && (now - _chunkLoadWall).TotalSeconds > 3.5)
            {
                _clockReady = true;
                _clockAnchorPos = _chunkStart;
                _clockAnchorWall = _chunkLoadWall;
                Diag($"clock fallback load seq={_chunkSeq}");
            }
        }
        var pos = CurrentPos();
        _cursor = pos;
        UpdateTimeUi();
        UpdatePlayhead();
        if (pos >= _chunkEnd.AddSeconds(-0.3)) QueueAdvance();
    }

    private void OnVoutEvent(int seq)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_active || seq != _chunkSeq || _voutSeen) return;
            _voutSeen = true;
            _voutWall = DateTime.Now;
            Diag($"Vout seq={seq} elapsed={(DateTime.Now - _chunkLoadWall).TotalMilliseconds:0}ms");
        }));
    }

    private void CancelReveal()
    {
        _revealTimer?.Stop();
        _revealTimer = null;
        _revealFallbackTimer?.Stop();
        _revealFallbackTimer = null;
    }

    /// <summary>Called by the snapshot loop once a real decoded frame exists for this chunk.</summary>
    private void ConfirmFrame(int seq, MediaPlayer p)
    {
        if (!_active || seq != _chunkSeq || _paused || !ReferenceEquals(_player, p) || _frameConfirmed) return;
        _frameConfirmed = true;
        Diag($"frame confirmed seq={seq}");
        ScheduleReveal(seq, 60);
    }

    /// <summary>
    /// Keep the opaque dark spinner veil until a real video frame is on screen. LibVLC fires
    /// Playing before its first frame is presented; removing the veil there exposed the
    /// empty white native surface for a moment during start/seek/camera switch. The frame
    /// confirmation comes from the snapshot capture in CalibrateClockAsync, which can only
    /// produce a file after the decoder / video output has a picture.
    /// </summary>
    private void ScheduleReveal(int seq, int delayMs)
    {
        if (!_active || seq != _chunkSeq || !_frameConfirmed) return;
        _revealTimer?.Stop();
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(delayMs) };
        _revealTimer = timer;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (ReferenceEquals(_revealTimer, timer)) _revealTimer = null;
            if (!_active || seq != _chunkSeq || _paused || _player == null || !_frameConfirmed) return;
            Diag($"reveal frame seq={seq}");
            VideoOverlay.Hide(_videoView);
            _pauseImage.Visibility = Visibility.Collapsed;
            _placeholder.Visibility = Visibility.Collapsed;
            _videoView.Visibility = Visibility.Visible;
            _fit.Refresh();
        };
        timer.Start();
    }

    /// <summary>Safety net only: if a device cannot take snapshots but keeps playing, reveal after 8s.</summary>
    private void StartRevealFallback(int seq)
    {
        if (!_active || seq != _chunkSeq) return;
        _revealFallbackTimer?.Stop();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(8) };
        _revealFallbackTimer = timer;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (ReferenceEquals(_revealFallbackTimer, timer)) _revealFallbackTimer = null;
            if (!_active || seq != _chunkSeq || _paused || _player == null || _frameConfirmed) return;
            if (!_chunkVideo || !_voutSeen) return;
            Diag($"reveal fallback seq={seq}");
            _frameConfirmed = true;
            ScheduleReveal(seq, 0);
        };
        timer.Start();
    }

    private void OnPlayerPlaying(int seq)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_active || _player == null || seq != _chunkSeq) { Diag($"OnPlayerPlaying ignored seq={seq} cur={_chunkSeq}"); return; }
            _chunkVideo = true;
            _posBase = _chunkStart;
            Diag($"OnPlayerPlaying accepted chunk={_chunkStart:HH:mm:ss}");
            var calPlayer = _player;
            var calProto = _proto;
            var calNear = _chunkStart;
            float calRate = _rate;
            _ = Task.Run(() => CalibrateClockAsync(seq, calPlayer, calProto, calNear, calRate));
            _pauseImage.Visibility = Visibility.Collapsed;
            _placeholder.Visibility = Visibility.Collapsed;
            _videoView.Visibility = Visibility.Visible;
            _fit.Refresh();
            StartRevealFallback(seq);
            try
            {
                _player.SetRate(_rate);
            }
            catch { }
            UpdateInfo();
        }));
    }

    /// <summary>
    /// Reads the camera OSD clock from several initial playback frames to align the progress
    /// display with the actual recording timestamp shown on screen.
    /// </summary>
    private async Task CalibrateClockAsync(int seq, MediaPlayer p, PlaybackProtocol proto, DateTime near, float rateAtStart)
    {
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "OpenNvrViewer_osd");
        try { Directory.CreateDirectory(dir); } catch { return; }
        var refWall = DateTime.Now;
        double lower = double.NegativeInfinity, upper = double.PositiveInfinity;
        int samples = 0;
        bool finished = false;
        // Uniview OSD recognition is slower/more sensitive to scene noise; its single-side OCR pass
        // is cheaper, so keep sampling longer to get the second overlapping sample that tightens
        // the clock from +-1 s to sub-second accuracy.
        int maxAttempts = proto == PlaybackProtocol.Uniview ? 36 : 24;
        for (int attempt = 0; attempt < maxAttempts && samples < 6; attempt++)
        {
            if (!_active || seq != _chunkSeq || _paused) return;
            try { await Task.Delay(attempt == 0 ? 220 : 120).ConfigureAwait(false); } catch { return; }
            if (!_active || seq != _chunkSeq || _paused) return;
            string img = System.IO.Path.Combine(dir, $"osd_{seq}_{attempt}.jpg");
            bool ok = false;
            try { ok = p.TakeSnapshot(0, img, 0, 0); } catch { }
            if (!ok)
            {
                try { if (File.Exists(img)) File.Delete(img); } catch { }
                continue;
            }
            DateTime wall = DateTime.MinValue;
            long stableLen = 0;
            for (int w = 0; w < 25; w++)
            {
                try { await Task.Delay(40).ConfigureAwait(false); } catch { return; }
                try
                {
                    var fi = new FileInfo(img);
                    if (fi.Exists && fi.Length > 4096)
                    {
                        long len = fi.Length;
                        await Task.Delay(35).ConfigureAwait(false);
                        fi.Refresh();
                        if (fi.Exists && fi.Length == len)
                        {
                            stableLen = len;
                            wall = fi.LastWriteTime;
                            break;
                        }
                    }
                }
                catch { }
            }
            if (stableLen == 0)
            {
                try { if (File.Exists(img)) File.Delete(img); } catch { }
                continue;
            }
            // A stable non-empty snapshot proves a decoded frame exists in the video output;
            // this is the earliest reliable moment to lift the dark loading veil.
            _ = Dispatcher.BeginInvoke(new Action(() => ConfirmFrame(seq, p)));
            DateTime? osd = null;
            try
            {
                osd = Services.OsdClock.TryReadTime(img, proto, near, out string detail);
                if (osd == null) Diag($"osd fail seq={seq} a={attempt} {detail}");
            }
            catch (Exception ex) { Diag("osd ex " + ex.Message); }
            finally { try { File.Delete(img); } catch { } }
            if (osd == null) continue;
            if (Math.Abs((osd.Value - near).TotalSeconds) > 30)
            {
                Diag($"osd reject seq={seq} osd={osd:HH:mm:ss} near={near:HH:mm:ss}");
                continue;
            }

            // OSD shows whole seconds, so the true playback position at refWall lies in
            // [osdMs, osdMs+1s); intersect intervals from multiple samples to tighten it.
            double posAtRef = (osd.Value - refWall).TotalSeconds - rateAtStart * (wall - refWall).TotalSeconds;
            if (samples == 0)
            {
                lower = posAtRef;
                upper = posAtRef + 1;
                samples = 1;
            }
            else
            {
                double nl = Math.Max(lower, posAtRef), nu = Math.Min(upper, posAtRef + 1);
                if (nl < nu)
                {
                    lower = nl;
                    upper = nu;
                    samples++;
                }
                else
                {
                    // OCR occasionally shifts a digit by a few seconds; keep the existing cluster
                    // instead of letting a lone outlier move the anchor away from the picture.
                    continue;
                }
            }
            Diag($"osd sample seq={seq} #{samples} osd={osd:HH:mm:ss} wall={wall:HH:mm:ss.fff} posRef={posAtRef:0.000} range=[{lower:0.000},{upper:0.000}] w={upper - lower:0.000}");
            double snapMid = (lower + upper) / 2;
            double snapWidth = upper - lower;
            bool snapFinal = samples >= 2 && snapWidth <= 0.50;
            _ = Dispatcher.BeginInvoke(new Action(() => ApplyOsdAnchor(seq, p, refWall, snapMid, rateAtStart, snapWidth, snapFinal)));
            if (snapFinal) { finished = true; break; }
        }
        if (finished || samples == 0 || upper <= lower) return;
        double finalMid = (lower + upper) / 2;
        double finalWidth = upper - lower;
        _ = Dispatcher.BeginInvoke(new Action(() => ApplyOsdAnchor(seq, p, refWall, finalMid, rateAtStart, finalWidth, true)));
    }

    private void ApplyOsdAnchor(int seq, MediaPlayer p, DateTime refWall, double posAtRef, float rateAtStart, double width, bool final)
    {
        if (!_active || seq != _chunkSeq || _player != p || _paused) return;
        if (Math.Abs(_rate - rateAtStart) > 0.001f) return;
        var now = DateTime.Now;
        _clockAnchorPos = refWall.AddSeconds(posAtRef + rateAtStart * (now - refWall).TotalSeconds);
        _clockAnchorWall = now;
        _clockReady = true;
        _osdCalibrated = true;
        _cursor = CurrentPos();
        Diag($"osd {(final ? "calibrated" : "provisional")} seq={seq} pos={_cursor:HH:mm:ss.fff} width={width:0.000}");
        UpdateTimeUi();
        UpdatePlayhead();
    }

    private void OnPlayerEndReached(int seq)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_active || _paused || _player == null || seq != _chunkSeq || _starting) return;
            HandleVlcEnded();
        }));
    }

    private void OnPlayerError(int seq)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_active || _paused || _player == null || seq != _chunkSeq || _starting) return;
            if (!_chunkVideo) FailChunk();
            else HandleVlcEnded();
        }));
    }

    private void HandleVlcEnded()
    {
        if (!_active) return;
        if (!_chunkVideo)
        {
            FailChunk();
            return;
        }
        var pos = CurrentPos();
        if (pos >= _chunkEnd.AddSeconds(-2))
        {
            QueueAdvance();
            return;
        }
        if (pos >= DateTime.Now.AddSeconds(-15))
        {
            StopAtEnd(Strings.T("pb.end"));
            return;
        }
        if (_autoAdvance && (pos - _chunkStart).TotalSeconds < 15)
        {
            FailChunk();
            return;
        }
        // stream broke early (gap in recording): resume from where the device stopped
        var resume = pos.AddSeconds(1);
        if (IsHik)
        {
            var seg = FindSegment(resume);
            if (seg == null)
            {
                QueueAdvance();
                return;
            }
            StartChunk(resume, seg.End, true);
        }
        else
        {
            StartChunk(resume, resume.AddMinutes(ChunkMinutes), true);
        }
    }

    private void QueueAdvance()
    {
        if (_advanceQueued) return;
        _advanceQueued = true;
        Dispatcher.BeginInvoke(new Action(Advance));
    }

    private void Advance()
    {
        if (!_active) { _advanceQueued = false; return; }
        var from = _chunkEnd;
        _active = false;

        if (IsHik)
        {
            var next = _segs.FirstOrDefault(s => s.Start >= from.AddSeconds(-1) && s.End > s.Start);
            if (next != null)
            {
                StartChunk(next.Start, next.End, true);
                return;
            }
            bool nearNow = from >= DateTime.Now.AddSeconds(-5);
            StopAtEnd(Strings.T(nearNow ? "pb.end" : "pb.endDay"));
        }
        else
        {
            if (from >= DateTime.Now.AddSeconds(-2))
            {
                StopAtEnd(Strings.T("pb.end"));
                return;
            }
            StartChunk(from, from.AddMinutes(ChunkMinutes), true);
        }
    }

    private void StopAtEnd(string message)
    {
        _cursor = CurrentPos();
        _active = false;
        _paused = false;
        _advanceQueued = false;
        _autoAdvance = false;
        _scrubbing = false;
        ClearPausedFrame();
        DestroyPlayer();
        _placeholder.Text = message;
        _placeholder.Visibility = Visibility.Visible;
        UpdatePlayButton();
        UpdateTimeUi();
        UpdatePlayhead();
        UpdateInfo();
    }

    private void FailChunk()
    {
        Diag("FailChunk");
        var msg = Strings.T("pb.noData");
        _active = false;
        _paused = false;
        _advanceQueued = false;
        _autoAdvance = false;
        _scrubbing = false;
        ClearPausedFrame();
        DestroyPlayer();
        _placeholder.Text = msg;
        _placeholder.Visibility = Visibility.Visible;
        AppState.Toast(msg);
        UpdatePlayButton();
        UpdateTimeUi();
        UpdatePlayhead();
        UpdateInfo();
    }

    // ===================== ui helpers =====================

    private void DestroyPlayer(bool collapseVideo = true, bool resetOverlay = true)
    {
        _chunkSeq++;
        CancelReveal();
        _fit.Detach();
        var p = _player;
        _player = null;
        _chunkVideo = false;
        if (p != null)
        {
            try
            {
                if (_hPlaying != null) p.Playing -= _hPlaying;
                if (_hEndReached != null) p.EndReached -= _hEndReached;
                if (_hError != null) p.EncounteredError -= _hError;
                if (_hVout != null) p.Vout -= _hVout;
                _hPlaying = _hEndReached = _hError = null;
                _hVout = null;
            }
            catch { }
            try { _videoView.MediaPlayer = null; } catch { }
            // Stop/dispose on a worker thread: Stop() blocks until the NVR RTSP session closes,
            // which froze the UI whenever the user stopped or scrubbed playback.
            VlcEngine.ReleasePlayer(p);
        }
        if (!collapseVideo) return;
        try
        {
            if (resetOverlay) VideoOverlay.Hide(_videoView);
            _videoView.Visibility = Visibility.Collapsed;
            VideoOverlay.HideForeground(_videoView);
            _placeholder.Visibility = Visibility.Visible;
        }
        catch { }
    }

    private void UpdatePlayButton()
    {
        _btnPlay.Content = !_active ? Strings.T("pb.play") : (_paused ? Strings.T("pb.resume") : Strings.T("pb.pause"));
    }

    private void UpdateTimeUi()
    {
        _timeText.Text = Strings.T("pb.current", _cursor.ToString("HH:mm:ss"));
    }

    private string ProtoLabel()
    {
        return _proto switch
        {
            PlaybackProtocol.Hikvision => Strings.T("pb.proto.hik"),
            PlaybackProtocol.Uniview => Strings.T("pb.proto.uniview"),
            PlaybackProtocol.Dahua => Strings.T("pb.proto.dahua"),
            _ => Strings.T("pb.unsupported")
        };
    }

    private void UpdateInfo()
    {
        var cr = _cam;
        if (cr == null)
        {
            _infoText.Text = "";
            return;
        }
        var parts = new List<string> { cr.Device.Name, cr.Camera.Name, ProtoLabel() };
        if (_channel > 0 && _proto != PlaybackProtocol.Unsupported)
            parts.Add(Strings.T("pb.channel", _channel));
        if (IsHik && !_loadingSegs)
            parts.Add(Strings.T("pb.seg.count", _segs.Count));
        _infoText.Text = string.Join(" · ", parts);
    }
}
