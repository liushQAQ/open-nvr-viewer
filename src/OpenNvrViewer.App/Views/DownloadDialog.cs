using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenNvrViewer.Core;
using OpenNvrViewer.Core.Playback;
using OpenNvrViewer.Services;

namespace OpenNvrViewer.Views;

/// <summary>
/// Download a recording interval from the NVR. Start/end are picked with year/month/day and
/// hour/minute/second selectors; the time base is the recorder's local wall-clock time, identical
/// to the timestamp shown in the camera OSD. Downloads longer than one hour show a prominent
/// notice and ask for confirmation before continuing.
/// </summary>
public sealed class DownloadDialog : Window
{
    private readonly CameraRef _cam;
    private readonly PlaybackProtocol _proto;
    private readonly int _channel;
    private readonly DateTime _initialStart;

    private readonly Grid _selectionPanel = new();
    private readonly Border _progressCard = new();
    private readonly DateTimeSelector _startPicker;
    private readonly DateTimeSelector _endPicker;
    private readonly TextBlock _durationText = new();
    private readonly Border _warnBanner;
    private readonly TextBlock _errorText = new();
    private readonly TextBlock _progressTitle = new();
    private readonly TextBlock _progressFile = new();
    private readonly TextBlock _progressStatus = new();
    private readonly TextBlock _progressPercent = new();
    private readonly ProgressBar _progressBar = new();
    private readonly Button _btnPrimary;
    private readonly Button _btnSecondary;

    private enum UiState { Select, Downloading, Done, Failed }
    private UiState _state = UiState.Select;
    private CancellationTokenSource? _cts;
    private Task? _downloadTask;
    private bool _closeAfterCancel;
    private string _resultPath = "";
    private bool _progressQueued;
    private ClipDownloadProgress? _pendingProgress;

    public DownloadDialog(Window owner, CameraRef cam, PlaybackProtocol proto, int channel,
        DateTime initialStart, DateTime initialEnd)
    {
        _cam = cam;
        _proto = proto;
        _channel = channel;
        _initialStart = initialStart;

        Title = Strings.T("pb.dl.title");
        Width = 640;
        Height = 500;
        MinWidth = 580;
        MinHeight = 460;
        Owner = owner;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Ui.Res("BgBrush");
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.CanResizeWithGrip;

        var root = new Grid { Margin = new Thickness(18) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // header
        root.RowDefinitions.Add(new RowDefinition());                            // body (select/progress)
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // buttons

        // ---------- header ----------
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        var title = Ui.Txt(Strings.T("pb.dl.title"), 17, "TextBrush", true);
        header.Children.Add(title);
        var camLine = Ui.Txt($"{_cam.Device.Name} · {_cam.Camera.Name}", 12, "MutedBrush");
        camLine.Margin = new Thickness(0, 4, 0, 0);
        header.Children.Add(camLine);
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        // ---------- selection panel ----------
        _selectionPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _selectionPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _selectionPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _selectionPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _selectionPanel.RowDefinitions.Add(new RowDefinition());
        _selectionPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _selectionPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var tip = Ui.Txt(Strings.T("pb.dl.current", initialStart.ToString("yyyy-MM-dd HH:mm:ss")), 12, "TextBrush");
        tip.TextWrapping = TextWrapping.Wrap;
        tip.Margin = new Thickness(0, 0, 0, 12);
        Grid.SetRow(tip, 0);
        _selectionPanel.Children.Add(tip);

        _startPicker = new DateTimeSelector(initialStart);
        var startRow = MakePickerRow(Strings.T("pb.dl.start"), _startPicker);
        Grid.SetRow(startRow, 1);
        _selectionPanel.Children.Add(startRow);

        _endPicker = new DateTimeSelector(initialEnd);
        var endRow = MakePickerRow(Strings.T("pb.dl.end"), _endPicker);
        endRow.Margin = new Thickness(0, 0, 0, 10);
        Grid.SetRow(endRow, 2);
        _selectionPanel.Children.Add(endRow);

        _startPicker.Changed += OnRangeChanged;
        _endPicker.Changed += OnRangeChanged;

        var durRow = Ui.HStack(Ui.Txt(Strings.T("pb.dl.duration"), 12, "MutedBrush"));
        _durationText.Text = "";
        _durationText.FontSize = 13;
        _durationText.Foreground = Ui.Res("TextBrush");
        _durationText.Margin = new Thickness(4, 0, 0, 0);
        durRow.Children.Add(_durationText);
        Grid.SetRow(durRow, 3);
        _selectionPanel.Children.Add(durRow);

        // over-1-hour warning banner
        _warnBanner = new Border
        {
            Background = Ui.Hex("#2A2414"),
            BorderBrush = Ui.Hex("#6B5326"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 10, 0, 0),
            Visibility = Visibility.Collapsed,
            Child = new TextBlock
            {
                Text = Strings.T("pb.dl.over1h"),
                Foreground = Ui.Hex("#F0C36A"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            }
        };
        _warnBanner.Tag = "warn";
        Grid.SetRow(_warnBanner, 4);
        _selectionPanel.Children.Add(_warnBanner);

        var saveTo = Ui.Txt(Strings.T("pb.dl.saveTo", PlaybackDownloadService.DownloadsFolder), 11, "MutedBrush");
        saveTo.TextWrapping = TextWrapping.Wrap;
        saveTo.Margin = new Thickness(0, 10, 0, 0);
        Grid.SetRow(saveTo, 5);
        _selectionPanel.Children.Add(saveTo);

        _errorText.Foreground = Ui.Res("DangerBrush");
        _errorText.FontSize = 12;
        _errorText.TextWrapping = TextWrapping.Wrap;
        _errorText.Margin = new Thickness(0, 8, 0, 0);
        Grid.SetRow(_errorText, 6);
        _selectionPanel.Children.Add(_errorText);

        // ---------- progress panel ----------
        _progressCard.Background = Ui.Res("PanelBrush");
        _progressCard.BorderBrush = Ui.Res("LineBrush");
        _progressCard.BorderThickness = new Thickness(1);
        _progressCard.CornerRadius = new CornerRadius(8);
        _progressCard.Padding = new Thickness(18);
        _progressCard.Visibility = Visibility.Collapsed;
        var pg = new StackPanel();
        _progressTitle.FontSize = 15;
        _progressTitle.FontWeight = FontWeights.SemiBold;
        _progressTitle.Foreground = Ui.Res("TextBrush");
        _progressTitle.Text = Strings.T("pb.dl.inProgressTitle");
        pg.Children.Add(_progressTitle);
        _progressFile.FontSize = 11;
        _progressFile.Foreground = Ui.Res("MutedBrush");
        _progressFile.Margin = new Thickness(0, 6, 0, 12);
        _progressFile.TextWrapping = TextWrapping.Wrap;
        pg.Children.Add(_progressFile);

        var barRow = new Grid();
        barRow.ColumnDefinitions.Add(new ColumnDefinition());
        barRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _progressBar.Height = 14;
        _progressBar.Minimum = 0;
        _progressBar.Maximum = 100;
        _progressBar.Margin = new Thickness(0, 0, 12, 0);
        _progressPercent.FontSize = 13;
        _progressPercent.Foreground = Ui.Res("TextBrush");
        _progressPercent.VerticalAlignment = VerticalAlignment.Center;
        _progressPercent.MinWidth = 46;
        _progressPercent.TextAlignment = TextAlignment.Right;
        Grid.SetColumn(_progressBar, 0);
        Grid.SetColumn(_progressPercent, 1);
        barRow.Children.Add(_progressBar);
        barRow.Children.Add(_progressPercent);
        pg.Children.Add(barRow);

        _progressStatus.FontSize = 12;
        _progressStatus.Foreground = Ui.Res("MutedBrush");
        _progressStatus.Margin = new Thickness(0, 12, 0, 0);
        _progressStatus.TextWrapping = TextWrapping.Wrap;
        pg.Children.Add(_progressStatus);
        _progressCard.Child = pg;
        Grid.SetRow(_progressCard, 1);
        _selectionPanel.Visibility = Visibility.Visible;
        Grid.SetRow(_selectionPanel, 1);

        var body = new Grid();
        body.Children.Add(_selectionPanel);
        body.Children.Add(_progressCard);
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        // ---------- buttons ----------
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };
        _btnSecondary = Ui.Btn(Strings.T("common.cancel"));
        _btnSecondary.MinWidth = 92;
        _btnSecondary.Margin = new Thickness(0, 0, 8, 0);
        _btnSecondary.Click += (_, _) => OnSecondary();
        _btnPrimary = Ui.Btn(Strings.T("pb.dl.startBtn"), "AccentButton");
        _btnPrimary.MinWidth = 108;
        _btnPrimary.Click += (_, _) => OnPrimary();
        buttons.Children.Add(_btnSecondary);
        buttons.Children.Add(_btnPrimary);
        Grid.SetRow(buttons, 2);
        root.Children.Add(buttons);

        Content = root;
        Closing += OnClosing;
        UpdateRangeUi();
        SetState(UiState.Select);
    }

    private static FrameworkElement MakePickerRow(string label, DateTimeSelector picker)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(74) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var l = Ui.Txt(label, 12, "MutedBrush");
        Grid.SetColumn(l, 0);
        row.Children.Add(l);
        Grid.SetColumn(picker, 1);
        row.Children.Add(picker);
        return row;
    }

    private DateTime StartValue => _startPicker.Value;
    private DateTime EndValue => _endPicker.Value;

    private void OnRangeChanged()
    {
        if (_state != UiState.Select) return;
        _errorText.Text = "";
        UpdateRangeUi();
    }

    private void UpdateRangeUi()
    {
        var s = StartValue;
        var e = EndValue;
        var d = e - s;
        if (d <= TimeSpan.Zero)
        {
            _durationText.Text = Strings.T("pb.dl.badRange");
            _durationText.Foreground = Ui.Res("DangerBrush");
            _warnBanner.Visibility = Visibility.Collapsed;
            return;
        }
        _durationText.Text = FormatDuration(d);
        _durationText.Foreground = Ui.Res("TextBrush");
        bool over = d > TimeSpan.FromHours(1);
        _warnBanner.Visibility = over ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string FormatDuration(TimeSpan d)
    {
        if (d.TotalHours >= 24)
            return $"{(int)d.TotalHours}小时{d.Minutes}分{d.Seconds}秒";
        return $"{(int)d.TotalHours:00}:{d.Minutes:00}:{d.Seconds:00}";
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):0.0} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):0.00} GB";
    }

    private void OnPrimary()
    {
        switch (_state)
        {
            case UiState.Select:
                StartDownload();
                break;
            case UiState.Downloading:
                CancelDownload();
                break;
            case UiState.Done:
                OpenResultFolder();
                Close();
                break;
            case UiState.Failed:
                SetState(UiState.Select);
                break;
        }
    }

    private void OnSecondary()
    {
        switch (_state)
        {
            case UiState.Select:
                Close();
                break;
            case UiState.Done:
            case UiState.Failed:
                Close();
                break;
        }
    }

    private async void StartDownload()
    {
        _errorText.Text = "";
        var s = StartValue;
        var e = EndValue;
        if (s >= e)
        {
            _errorText.Text = Strings.T("pb.dl.badRange");
            return;
        }
        var duration = e - s;
        if (duration > TimeSpan.FromHours(1))
        {
            var ans = MessageBox.Show(this, Strings.T("pb.dl.over1h.confirm", FormatDuration(duration)),
                Strings.T("pb.dl.title"), MessageBoxButton.OKCancel, MessageBoxImage.Warning);
            if (ans != MessageBoxResult.OK) return;
        }

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var req = new ClipDownloadRequest(_cam, _proto, _channel, s, e);
        var token = _cts.Token;

        SetState(UiState.Downloading);
        try
        {
            _downloadTask = Task.Run(() => PlaybackDownloadService.DownloadAsync(req, OnProgress, token), token);
            var result = await (Task<ClipDownloadResult>)_downloadTask;
            _resultPath = result.FilePath;
            await Dispatcher.InvokeAsync(() =>
            {
                _progressBar.IsIndeterminate = false;
                _progressBar.Value = 100;
                _progressPercent.Text = "100%";
                _progressTitle.Text = Strings.T("pb.dl.doneTitle");
                _progressFile.Text = _resultPath;
                _progressStatus.Text = Strings.T("pb.dl.done", Path.GetFileName(result.FilePath), FormatSize(result.Bytes));
                _progressStatus.Foreground = Ui.Res("OkBrush");
                SetState(UiState.Done);
            });
        }
        catch (OperationCanceledException)
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (_closeAfterCancel) { _closeAfterCancel = false; SetState(UiState.Select); Close(); return; }
                _progressTitle.Text = Strings.T("pb.dl.cancelledTitle");
                _progressFile.Text = "";
                _progressStatus.Text = Strings.T("pb.dl.cancelled");
                _progressStatus.Foreground = Ui.Res("MutedBrush");
                _progressBar.IsIndeterminate = false;
                _progressBar.Value = 0;
                _progressPercent.Text = "";
                SetState(UiState.Failed);
            });
        }
        catch (Exception ex)
        {
            var msg = ex.Message;
            await Dispatcher.InvokeAsync(() =>
            {
                if (_closeAfterCancel) { _closeAfterCancel = false; SetState(UiState.Select); Close(); return; }
                _progressTitle.Text = Strings.T("pb.dl.failedTitle");
                _progressFile.Text = "";
                _progressStatus.Text = msg;
                _progressStatus.Foreground = Ui.Res("DangerBrush");
                _progressBar.IsIndeterminate = false;
                _progressBar.Value = 0;
                _progressPercent.Text = "";
                SetState(UiState.Failed);
            });
        }
    }

    private void OnProgress(ClipDownloadProgress p)
    {
        // Called from a worker thread; coalesce UI updates to at most ~5 per second.
        lock (this)
        {
            _pendingProgress = p;
            if (_progressQueued) return;
            _progressQueued = true;
        }
        Dispatcher.BeginInvoke(new Action(FlushProgress));
    }

    private void FlushProgress()
    {
        ClipDownloadProgress? p;
        lock (this)
        {
            _progressQueued = false;
            p = _pendingProgress;
            _pendingProgress = null;
        }
        if (p == null || _state != UiState.Downloading) return;

        if (p.TotalBytes > 0)
        {
            double pct = Math.Clamp((double)p.BytesReceived / p.TotalBytes * 100.0, 0, 100);
            _progressBar.IsIndeterminate = false;
            _progressBar.Value = pct;
            _progressPercent.Text = $"{pct:0}%";
            _progressStatus.Text = Strings.T("pb.dl.progressHttp", FormatSize(p.BytesReceived), FormatSize(p.TotalBytes), FormatDuration(p.Elapsed));
        }
        else if (p.Fraction >= 0)
        {
            _progressBar.IsIndeterminate = false;
            _progressBar.Value = Math.Clamp(p.Fraction * 100.0, 0, 99);
            _progressPercent.Text = $"{p.Fraction * 100:0}%";
            _progressStatus.Text = Strings.T("pb.dl.progressRtsp", FormatDuration(p.Elapsed), FormatDuration(p.RequestedDuration), FormatSize(p.BytesReceived));
        }
        else
        {
            _progressBar.IsIndeterminate = true;
            _progressPercent.Text = "";
            _progressStatus.Text = p.BytesReceived > 0
                ? Strings.T("pb.dl.progressBytes", FormatSize(p.BytesReceived), FormatDuration(p.Elapsed))
                : Strings.T("pb.dl.searching");
        }
    }

    private void CancelDownload()
    {
        if (_state != UiState.Downloading) return;
        try { _cts?.Cancel(); } catch { }
        _btnPrimary.IsEnabled = false;
        _btnPrimary.Content = Strings.T("pb.dl.cancelling");
        _progressStatus.Text = Strings.T("pb.dl.cancelling");
    }

    private void OpenResultFolder()
    {
        try
        {
            if (!string.IsNullOrEmpty(_resultPath) && File.Exists(_resultPath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_resultPath}\"") { UseShellExecute = true });
            else if (Directory.Exists(PlaybackDownloadService.DownloadsFolder))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{PlaybackDownloadService.DownloadsFolder}\"") { UseShellExecute = true });
        }
        catch { }
    }

    private void SetState(UiState st)
    {
        _state = st;
        _btnPrimary.IsEnabled = true;
        switch (st)
        {
            case UiState.Select:
                _selectionPanel.Visibility = Visibility.Visible;
                _progressCard.Visibility = Visibility.Collapsed;
                _btnPrimary.Content = Strings.T("pb.dl.startBtn");
                _btnPrimary.Style = Ui.Style("AccentButton");
                _btnSecondary.Content = Strings.T("common.cancel");
                _btnSecondary.Visibility = Visibility.Visible;
                break;
            case UiState.Downloading:
                _selectionPanel.Visibility = Visibility.Collapsed;
                _progressCard.Visibility = Visibility.Visible;
                _progressTitle.Text = Strings.T("pb.dl.inProgressTitle");
                _progressFile.Text = Strings.T("pb.dl.file", PlaybackDownloadService.BuildFilePath(_cam, StartValue, EndValue,
                    _proto == PlaybackProtocol.Hikvision ? ".mpg" : ".ts"));
                _progressFile.ToolTip = _progressFile.Text;
                _progressStatus.Foreground = Ui.Res("MutedBrush");
                _progressStatus.Text = Strings.T("pb.dl.searching");
                _progressBar.IsIndeterminate = true;
                _progressBar.Value = 0;
                _progressPercent.Text = "";
                _btnPrimary.Content = Strings.T("pb.dl.cancelBtn");
                _btnPrimary.Style = Ui.Style("DangerButton");
                _btnSecondary.Visibility = Visibility.Collapsed;
                break;
            case UiState.Done:
                _selectionPanel.Visibility = Visibility.Collapsed;
                _progressCard.Visibility = Visibility.Visible;
                _btnPrimary.Content = Strings.T("pb.dl.openFolder");
                _btnPrimary.Style = Ui.Style("AccentButton");
                _btnSecondary.Content = Strings.T("pb.dl.close");
                _btnSecondary.Visibility = Visibility.Visible;
                break;
            case UiState.Failed:
                _selectionPanel.Visibility = Visibility.Collapsed;
                _progressCard.Visibility = Visibility.Visible;
                _btnPrimary.Content = Strings.T("pb.dl.retry");
                _btnPrimary.Style = Ui.Style("AccentButton");
                _btnSecondary.Content = Strings.T("pb.dl.close");
                _btnSecondary.Visibility = Visibility.Visible;
                break;
        }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_state == UiState.Downloading)
        {
            e.Cancel = true;
            _closeAfterCancel = true;
            CancelDownload();
        }
    }

    /// <summary>Year/month/day + hour/minute/second combo picker.</summary>
    private sealed class DateTimeSelector : StackPanel
    {
        private readonly ComboBox _year = new();
        private readonly ComboBox _month = new();
        private readonly ComboBox _day = new();
        private readonly ComboBox _hour = new();
        private readonly ComboBox _minute = new();
        private readonly ComboBox _second = new();
        private bool _suppress;

        public event Action? Changed;

        public DateTimeSelector(DateTime initial)
        {
            Orientation = Orientation.Horizontal;
            VerticalAlignment = VerticalAlignment.Center;
            int minYear = Math.Min(2010, initial.Year);
            int maxYear = Math.Max(DateTime.Today.Year + 1, initial.Year);
            for (int y = minYear; y <= maxYear; y++) _year.Items.Add(y.ToString(CultureInfo.InvariantCulture));
            for (int i = 1; i <= 12; i++) _month.Items.Add(i.ToString("00"));
            for (int i = 0; i <= 23; i++) _hour.Items.Add(i.ToString("00"));
            for (int i = 0; i <= 59; i++) { _minute.Items.Add(i.ToString("00")); _second.Items.Add(i.ToString("00")); }

            _year.Width = 74; _month.Width = 56; _day.Width = 56;
            _hour.Width = 56; _minute.Width = 56; _second.Width = 56;
            foreach (var cb in new[] { _year, _month, _day, _hour, _minute, _second })
            {
                cb.Margin = new Thickness(0, 0, 4, 0);
                cb.SelectionChanged += OnAnyChanged;
            }
            Children.Add(_year);
            Children.Add(Unit(Strings.T("pb.dl.y")));
            Children.Add(_month);
            Children.Add(Unit(Strings.T("pb.dl.m")));
            Children.Add(_day);
            Children.Add(Unit(Strings.T("pb.dl.d")));
            var gap = new Border { Width = 8 };
            Children.Add(gap);
            Children.Add(_hour);
            var c1 = Unit(":"); c1.Margin = new Thickness(0, 0, 4, 0); Children.Add(c1);
            Children.Add(_minute);
            var c2 = Unit(":"); c2.Margin = new Thickness(0, 0, 4, 0); Children.Add(c2);
            Children.Add(_second);

            SetValue(initial);
        }

        private static TextBlock Unit(string text)
        {
            var t = Ui.Txt(text, 12, "MutedBrush");
            t.Margin = new Thickness(0, 0, 5, 0);
            return t;
        }

        private void OnAnyChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_suppress) return;
            if (ReferenceEquals(sender, _year) || ReferenceEquals(sender, _month))
                RebuildDays();
            Changed?.Invoke();
        }

        private void RebuildDays()
        {
            int y = SelectedYear;
            int m = SelectedMonth;
            int dim = DateTime.DaysInMonth(y, m);
            int prev = _day.SelectedIndex + 1;
            _suppress = true;
            _day.Items.Clear();
            for (int i = 1; i <= dim; i++) _day.Items.Add(i.ToString("00"));
            _day.SelectedIndex = Math.Clamp(prev, 1, dim) - 1;
            _suppress = false;
        }

        private int SelectedYear => _year.SelectedIndex >= 0 ? int.Parse((string)_year.SelectedItem, CultureInfo.InvariantCulture) : DateTime.Today.Year;
        private int SelectedMonth => Math.Clamp(_month.SelectedIndex + 1, 1, 12);
        private int SelectedDay => Math.Clamp(_day.SelectedIndex + 1, 1, DateTime.DaysInMonth(SelectedYear, SelectedMonth));
        private int SelectedHour => Math.Clamp(_hour.SelectedIndex, 0, 23);
        private int SelectedMinute => Math.Clamp(_minute.SelectedIndex, 0, 59);
        private int SelectedSecond => Math.Clamp(_second.SelectedIndex, 0, 59);

        public DateTime Value
        {
            get
            {
                return new DateTime(SelectedYear, SelectedMonth, SelectedDay,
                    SelectedHour, SelectedMinute, SelectedSecond, DateTimeKind.Local);
            }
        }

        public void SetValue(DateTime v)
        {
            _suppress = true;
            var ys = v.Year.ToString(CultureInfo.InvariantCulture);
            int yi = _year.Items.IndexOf(ys);
            if (yi >= 0) _year.SelectedIndex = yi;
            _month.SelectedIndex = Math.Clamp(v.Month, 1, 12) - 1;
            RebuildDays();
            int dim = DateTime.DaysInMonth(v.Year, v.Month);
            _day.SelectedIndex = Math.Clamp(v.Day, 1, dim) - 1;
            _hour.SelectedIndex = Math.Clamp(v.Hour, 0, 23);
            _minute.SelectedIndex = Math.Clamp(v.Minute, 0, 59);
            _second.SelectedIndex = Math.Clamp(v.Second, 0, 59);
            _suppress = false;
        }
    }
}
