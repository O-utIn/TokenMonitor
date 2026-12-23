using System.Windows;
using System.Windows.Input;
using TokenMonitor.Models;
using TokenMonitor.Services;

namespace TokenMonitor;

public partial class SpriteWindow : Window
{
    private readonly MonitorStore _store;
    private readonly Action _onTap;
    private Point? _lastMouseScreen;
    private bool _didDrag;

    public SpriteWindow(MonitorStore store, Action onTap)
    {
        InitializeComponent();
        _store = store;
        _onTap = onTap;

        var workArea = SystemParameters.WorkArea;
        var origin = SpriteSettings.SavedOrigin;
        Left = origin is { } o
            ? Math.Clamp(o.X, workArea.Left, workArea.Right - Width)
            : workArea.Right - Width - 16;
        Top = origin is { } p
            ? Math.Clamp(p.Y, workArea.Top, workArea.Bottom - Height)
            : workArea.Top + 16;

        _store.SnapshotsUpdated += UpdateBadge;
        Closed += (_, _) => _store.SnapshotsUpdated -= UpdateBadge;
        UpdateBadge();
    }

    private void UpdateBadge()
    {
        var running = _store.Snapshots.Count(s => s.TaskState == ToolTaskState.Running);
        RunningBadge.Visibility = running > 0 ? Visibility.Visible : Visibility.Collapsed;
        RunningCountText.Text = running.ToString();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        _lastMouseScreen = PointToScreen(e.GetPosition(this));
        _didDrag = false;
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_lastMouseScreen is not { } last) return;
        var current = PointToScreen(e.GetPosition(this));
        var dx = current.X - last.X;
        var dy = current.Y - last.Y;
        _lastMouseScreen = current;
        if (Math.Abs(dx) > 0.5 || Math.Abs(dy) > 0.5) _didDrag = true;

        var workArea = SystemParameters.WorkArea;
        Left = Math.Clamp(Left + dx, workArea.Left, workArea.Right - Width);
        Top = Math.Clamp(Top + dy, workArea.Top, workArea.Bottom - Height);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        ReleaseMouseCapture();
        if (_didDrag)
        {
            SpriteSettings.SaveOrigin(Left, Top);
        }
        else
        {
            _onTap();
        }
        _lastMouseScreen = null;
    }
}
