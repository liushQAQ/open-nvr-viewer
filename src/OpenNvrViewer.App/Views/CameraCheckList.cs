using System.Windows;
using System.Windows.Controls;
using OpenNvrViewer.Core;

namespace OpenNvrViewer.Views;

/// <summary>
/// Reusable camera picker: one device header per NVR (checked / unchecked / indeterminate) plus an indented
/// checkbox per camera. Ticking a device selects all of its channels; unticking clears them; clicking a
/// partially selected device selects all of its channels.
/// </summary>
public sealed class CameraCheckList : UserControl
{
    private sealed class DeviceEntry
    {
        public DeviceConfig Device = null!;
        public CheckBox Header = null!;
        public List<(CheckBox Box, string CameraId)> Cams = new();
        public bool WasPartial;
    }

    private readonly StackPanel _panel = new();
    private readonly List<DeviceEntry> _devices = new();
    private bool _updating;

    public event Action? SelectionChanged;

    public CameraCheckList()
    {
        var scroll = new ScrollViewer
        {
            Content = _panel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(8, 4, 8, 4),
            Background = Ui.Res("PanelBrush")
        };
        Content = scroll;
    }

    public int TotalCount => _devices.Sum(d => d.Cams.Count);
    public int CheckedCount => _devices.Sum(d => d.Cams.Count(c => c.Box.IsChecked == true));

    public void Load(IEnumerable<DeviceConfig> devices, IEnumerable<string>? checkedCameraIds)
    {
        var wanted = new HashSet<string>(checkedCameraIds ?? Array.Empty<string>());
        _updating = true;
        try
        {
            _panel.Children.Clear();
            _devices.Clear();
            foreach (var dev in devices)
            {
                if (dev.Cameras.Count == 0) continue;

                var entry = new DeviceEntry { Device = dev };
                var header = new CheckBox
                {
                    Content = Strings.T("cams.devCount", string.IsNullOrWhiteSpace(dev.Name) ? dev.Host : dev.Name, dev.Cameras.Count),
                    FontWeight = FontWeights.SemiBold,
                    Tag = dev,
                    Margin = new Thickness(0, 8, 0, 2),
                    IsThreeState = false,
                    VerticalContentAlignment = VerticalAlignment.Center
                };
                entry.Header = header;
                header.Checked += (_, _) =>
                {
                    if (_updating) return;
                    SetDevice(entry, true);
                };
                header.Unchecked += (_, _) =>
                {
                    if (_updating) return;
                    // A partially selected device clicked by the user becomes fully selected.
                    SetDevice(entry, entry.WasPartial);
                };
                _panel.Children.Add(header);

                foreach (var cam in dev.Cameras)
                {
                    var chk = new CheckBox
                    {
                        Content = string.IsNullOrWhiteSpace(cam.Name) ? cam.OriginalName : cam.Name,
                        IsChecked = wanted.Contains(cam.Id),
                        Tag = cam.Id,
                        Margin = new Thickness(22, 3, 0, 3),
                        VerticalContentAlignment = VerticalAlignment.Center
                    };
                    chk.Checked += (_, _) => OnCameraToggled();
                    chk.Unchecked += (_, _) => OnCameraToggled();
                    entry.Cams.Add((chk, cam.Id));
                    _panel.Children.Add(chk);
                }
                _devices.Add(entry);
            }
        }
        finally
        {
            _updating = false;
        }
        UpdateDeviceStates();
        SelectionChanged?.Invoke();
    }

    private void SetDevice(DeviceEntry entry, bool on)
    {
        _updating = true;
        foreach (var c in entry.Cams) c.Box.IsChecked = on;
        _updating = false;
        UpdateDeviceStates();
        SelectionChanged?.Invoke();
    }

    private void OnCameraToggled()
    {
        if (_updating) return;
        UpdateDeviceStates();
        SelectionChanged?.Invoke();
    }

    private void UpdateDeviceStates()
    {
        bool prev = _updating;
        _updating = true;
        foreach (var d in _devices)
        {
            int n = d.Cams.Count(x => x.Box.IsChecked == true);
            d.WasPartial = n > 0 && n < d.Cams.Count;
            if (n == 0) d.Header.IsChecked = false;
            else if (n == d.Cams.Count) d.Header.IsChecked = true;
            else d.Header.IsChecked = null;
        }
        _updating = prev;
    }

    public HashSet<string> GetCheckedCameraIds()
    {
        var ids = new HashSet<string>();
        foreach (var d in _devices)
            foreach (var c in d.Cams)
                if (c.Box.IsChecked == true) ids.Add(c.CameraId);
        return ids;
    }

    /// <summary>Devices whose every camera is selected (used to store "whole NVR" in a directory).</summary>
    public List<string> GetFullyCheckedDeviceIds()
    {
        var ids = new List<string>();
        foreach (var d in _devices)
        {
            if (d.Cams.Count > 0 && d.Cams.All(c => c.Box.IsChecked == true)) ids.Add(d.Device.Id);
        }
        return ids;
    }

    public void SetAll(bool on)
    {
        _updating = true;
        foreach (var d in _devices)
            foreach (var c in d.Cams)
                c.Box.IsChecked = on;
        _updating = false;
        UpdateDeviceStates();
        SelectionChanged?.Invoke();
    }
}
