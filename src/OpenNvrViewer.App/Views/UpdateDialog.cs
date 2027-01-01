using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenNvrViewer.Services;

namespace OpenNvrViewer.Views;

/// <summary>Startup update prompt: shows release notes, download progress and one-click update/restart.</summary>
public sealed class UpdateDialog : Window
{
    private readonly TextBlock _title = new();
    private readonly TextBlock _current = new();
    private readonly TextBlock _status = new();
    private readonly TextBlock _notes = new();
    private readonly ProgressBar _progress = new();
    private readonly Button _btnInstall;
    private readonly Button _btnCheck;
    private readonly Button _btnPage;
    private readonly Button _btnLater;
    private bool _busy;

    public UpdateDialog(Window owner)
    {
        Owner = owner;
        Title = Strings.T("update.title");
        Width = 560;
        Height = 390;
        MinWidth = 480;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Background = Ui.Res("BgBrush");
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");

        var root = new Grid { Margin = new Thickness(20, 16, 20, 16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _title.FontSize = 18;
        _title.FontWeight = FontWeights.SemiBold;
        _title.Foreground = Ui.Res("TextBrush");
        root.Children.Add(_title);

        _current.FontSize = 12;
        _current.Foreground = Ui.Res("MutedBrush");
        _current.Margin = new Thickness(0, 4, 0, 12);
        Grid.SetRow(_current, 1);
        root.Children.Add(_current);

        var notePanel = new Border
        {
            Background = Ui.Res("PanelBrush"),
            BorderBrush = Ui.Res("LineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 12)
        };
        _notes.TextWrapping = TextWrapping.Wrap;
        _notes.Foreground = Ui.Res("TextBrush");
        _notes.FontSize = 13;
        _notes.LineHeight = 20;
        var scroll = new ScrollViewer
        {
            Content = _notes,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        notePanel.Child = scroll;
        Grid.SetRow(notePanel, 2);
        root.Children.Add(notePanel);

        var statusPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        _status.FontSize = 12;
        _status.Foreground = Ui.Res("MutedBrush");
        _status.TextWrapping = TextWrapping.Wrap;
        _status.Margin = new Thickness(0, 0, 0, 8);
        statusPanel.Children.Add(_status);
        _progress.Height = 6;
        _progress.IsIndeterminate = false;
        statusPanel.Children.Add(_progress);
        Grid.SetRow(statusPanel, 3);
        root.Children.Add(statusPanel);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 0, 0)
        };
        _btnPage = Ui.Btn(Strings.T("set.releasePage"));
        _btnPage.Click += (_, _) => AppUpdater.Instance.OpenReleasePage();
        _btnPage.Margin = new Thickness(0, 0, 8, 0);
        _btnCheck = Ui.Btn(Strings.T("update.retry"));
        _btnCheck.Click += async (_, _) => await RunCheckAsync();
        _btnCheck.Margin = new Thickness(0, 0, 8, 0);
        _btnInstall = Ui.Btn(Strings.T("update.install"), "AccentButton");
        _btnInstall.Click += async (_, _) => await InstallAsync();
        _btnInstall.Margin = new Thickness(0, 0, 8, 0);
        _btnLater = Ui.Btn(Strings.T("update.later"));
        _btnLater.Click += (_, _) => Close();
        buttons.Children.Add(_btnPage);
        buttons.Children.Add(_btnCheck);
        buttons.Children.Add(_btnInstall);
        buttons.Children.Add(_btnLater);
        Grid.SetRow(buttons, 4);
        root.Children.Add(buttons);

        Content = root;
        AppUpdater.Instance.Changed += OnUpdaterChanged;
        Closed += (_, _) => AppUpdater.Instance.Changed -= OnUpdaterChanged;
        Loaded += (_, _) => RefreshUi();
    }

    private void OnUpdaterChanged()
    {
        if (Dispatcher.CheckAccess()) RefreshUi();
        else Dispatcher.BeginInvoke(new Action(RefreshUi));
    }

    private async Task RunCheckAsync()
    {
        try
        {
            await AppUpdater.Instance.CheckAsync();
        }
        catch
        {
            // Status text already carries the error; keep the dialog open with Retry / download page.
        }
        RefreshUi();
    }

    private async Task InstallAsync()
    {
        if (_busy) return;
        _busy = true;
        RefreshUi();
        try
        {
            await AppUpdater.Instance.InstallAndRestartAsync();
            if (Owner is MainWindow mw) mw.CloseForUpdate();
            else System.Windows.Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            _busy = false;
            MessageBox.Show(this, Strings.T("set.updateFailed", ex.Message), Strings.T("app.title"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
            RefreshUi();
        }
    }

    private void RefreshUi()
    {
        var up = AppUpdater.Instance;
        var has = up.Latest != null;
        _title.Text = has ? Strings.T("update.newVersion", up.Latest!.Version) : Strings.T("update.title");
        _current.Text = Strings.T("update.current", up.CurrentVersion);

        var notes = has ? (up.Latest!.Notes ?? "").Trim() : "";
        _notes.Text = notes.Length > 0 ? notes : Strings.T("update.noNotes");
        _notes.Visibility = has ? Visibility.Visible : Visibility.Collapsed;

        if (up.State == UpdateState.Downloading && has)
        {
            var pct = (int)Math.Round(Math.Clamp(up.Progress, 0, 1) * 100);
            _status.Text = Strings.T("set.downloading", up.Latest!.Version, pct);
        }
        else if (!string.IsNullOrWhiteSpace(up.StatusText))
        {
            _status.Text = up.StatusText;
        }
        else
        {
            _status.Text = Strings.T("update.current", up.CurrentVersion);
        }

        var showProgress = up.State is UpdateState.Checking or UpdateState.Downloading or UpdateState.Ready or UpdateState.Installing;
        _progress.Visibility = showProgress ? Visibility.Visible : Visibility.Collapsed;
        _progress.IsIndeterminate = up.State is UpdateState.Checking or UpdateState.Installing;
        _progress.Value = up.State == UpdateState.Downloading ? Math.Clamp(up.Progress, 0, 1) * 100 : 100;

        _btnCheck.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        _btnCheck.Content = up.State == UpdateState.Error ? Strings.T("update.retry") : Strings.T("set.checkUpdate");
        _btnCheck.IsEnabled = !_busy && up.State != UpdateState.Checking && up.State != UpdateState.Downloading;

        _btnInstall.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        _btnInstall.Content = up.State == UpdateState.Installing
            ? Strings.T("set.installing")
            : Strings.T("update.install");
        _btnInstall.IsEnabled = !_busy && up.State != UpdateState.Installing;
        _btnPage.IsEnabled = !_busy;
        _btnLater.IsEnabled = !_busy;
    }
}
