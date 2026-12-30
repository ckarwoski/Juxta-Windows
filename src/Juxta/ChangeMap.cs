using Juxta.Core;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.UI;

namespace Juxta;

/// <summary>The vertical scroll bar, which shows where every difference is. Click or drag to jump.</summary>
internal sealed partial class ChangeMap : UserControl
{
    private readonly CanvasControl _canvas = new() { UseSharedDevice = true };
    private CompareWindow _window = null!;
    private double? _dragOffset;

    public ChangeMap()
    {
        Content = _canvas;
        _canvas.Draw += (_, args) => Draw(args.DrawingSession);
        Unloaded += (_, _) => _canvas.RemoveFromVisualTree();
    }

    public void Attach(CompareWindow window) => _window = window;

    public void Redraw()
    {
        _canvas.ClearColor = _window.Palette.Filler;
        _canvas.Invalidate();
    }

    private ChangeMapTrack Track => new(ActualHeight, 4, 4);

    /// <summary>The part of the document on screen, as fractions of its height; null when all of it is.</summary>
    private (double Top, double Height)? View =>
        _window.ContentHeight > _window.ViewHeight && _window.ContentHeight > 0
            ? (_window.OffsetY / _window.ContentHeight, _window.ViewHeight / _window.ContentHeight) : null;

    private Rect Knob((double Top, double Height) view)
    {
        var (y, height) = Track.Knob(view.Top, view.Height);
        return new(2, y + 0.5, Math.Max(1, ActualWidth - 4), Math.Max(1, height - 1));
    }

    private void Draw(CanvasDrawingSession session)
    {
        var palette = _window.Palette;
        session.DrawLine(0.5f, 0, 0.5f, (float)ActualHeight, palette.Separator);
        // When everything fits on screen the panes already show every change, and stretching a few rows over the
        // whole track would exaggerate them.
        if (View is not { } view) return;
        var presentation = _window.Presentation;
        var track = Track;
        foreach (var segment in presentation.Segments)
        {
            var (y, height) = track.Marker(segment.Rows, presentation.Result.Rows.Length);
            session.FillRectangle(new Rect(4, y, ActualWidth - 7, height), palette.Marker(segment.Kind));
        }
        var knob = Knob(view);
        Color Ink(byte alpha) => Color.FromArgb(alpha, palette.Text.R, palette.Text.G, palette.Text.B);
        session.FillRoundedRectangle(knob, 3, 3, Ink(33));
        session.DrawRoundedRectangle(knob, 3, 3, Ink(palette.IsHighContrast ? (byte)255 : (byte)110), palette.IsHighContrast ? 2 : 1);
    }

    protected override void OnPointerPressed(PointerRoutedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed || View is not { } view) return;
        var knob = Knob(view);
        double y = point.Position.Y;
        _dragOffset = y >= knob.Top && y <= knob.Bottom ? y - knob.Top : knob.Height / 2;
        CapturePointer(e.Pointer);
        Drag(y);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerRoutedEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragOffset is not null) Drag(e.GetCurrentPoint(this).Position.Y);
    }

    protected override void OnPointerReleased(PointerRoutedEventArgs e)
    {
        base.OnPointerReleased(e);
        ReleasePointerCapture(e.Pointer);
    }

    protected override void OnPointerCaptureLost(PointerRoutedEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragOffset = null;
    }

    protected override void OnPointerWheelChanged(PointerRoutedEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        _window.Wheel(e, this);
    }

    private void Drag(double y)
    {
        if (_dragOffset is double offset && View is { } view && Track.Fraction(y - offset, Knob(view).Height) is double fraction)
            _window.ScrollTo(y: fraction * (_window.ContentHeight - _window.ViewHeight));
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed partial class Peer(ChangeMap map) : FrameworkElementAutomationPeer(map), IRangeValueProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ScrollBar;
        protected override string GetClassNameCore() => nameof(ChangeMap);
        protected override AutomationOrientation GetOrientationCore() => AutomationOrientation.Vertical;
        protected override string GetNameCore() => "Change map";
        protected override object? GetPatternCore(PatternInterface pattern) =>
            pattern == PatternInterface.RangeValue ? this : base.GetPatternCore(pattern);

        /// <summary>How many changes there are and what is on screen.</summary>
        protected override string GetItemStatusCore()
        {
            var presentation = map._window.Presentation;
            int count = presentation.Result.Hunks.Length, rows = presentation.Result.Rows.Length;
            var parts = new List<string> { count == 0 ? "No changes" : count == 1 ? "1 change" : $"{count:N0} changes" };
            if (presentation.CurrentHunk is int current) parts.Add($"at change {current + 1}");
            if (rows > 0)
            {
                int first = Math.Min((int)(map._window.OffsetY / presentation.LineHeight) + 1, rows);
                int last = Math.Min((int)((map._window.OffsetY + map._window.ViewHeight) / presentation.LineHeight), rows);
                parts.Add($"showing rows {first:N0} to {Math.Max(first, last):N0} of {rows:N0}");
            }
            return string.Join(", ", parts);
        }

        private double Largest => Math.Max(0, map._window.ContentHeight - map._window.ViewHeight);
        public bool IsReadOnly => false;
        public double Minimum => 0;
        public double Maximum => 100;
        public double SmallChange => 1;
        public double LargeChange => 10;
        public double Value => Largest <= 0 ? 0 : map._window.OffsetY / Largest * 100;
        public void SetValue(double value) => map._window.ScrollTo(y: value / 100 * Largest);
    }
}
