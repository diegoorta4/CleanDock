using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace CleanDock;

/// <summary>
/// A Mac-style slider: a thin rounded track, filled in white up to a round white knob.
/// Click anywhere on it or drag; <see cref="ValueChanged"/> fires as it moves.
/// </summary>
internal sealed class VolumeSlider : Grid
{
    private const double KnobSize = 18;
    private const double TrackHeight = 6;

    private readonly Border _fill;
    private readonly Ellipse _knob;
    private double _value;

    public event Action<double>? ValueChanged;

    public VolumeSlider(double value, double width = 220)
    {
        Width = width;
        Height = KnobSize + 4;
        Background = Brushes.Transparent; // the whole strip takes clicks, not only the thin track
        Cursor = Cursors.Hand;

        var track = new Border
        {
            Height = TrackHeight,
            CornerRadius = new CornerRadius(TrackHeight / 2),
            Background = Theme.Brush(Theme.SliderTrack),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(KnobSize / 2, 0, KnobSize / 2, 0),
        };
        _fill = new Border
        {
            Height = TrackHeight,
            CornerRadius = new CornerRadius(TrackHeight / 2),
            Background = Theme.Brush(Theme.SliderFill),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(KnobSize / 2, 0, 0, 0),
        };
        _knob = new Ellipse
        {
            Width = KnobSize,
            Height = KnobSize,
            Fill = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Effect = new DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Opacity = 0.45 },
        };
        Children.Add(track);
        Children.Add(_fill);
        Children.Add(_knob);

        SetValue(value, notify: false);

        MouseLeftButtonDown += (_, e) =>
        {
            CaptureMouse();
            Follow(e.GetPosition(this));
            e.Handled = true;
        };
        MouseMove += (_, e) =>
        {
            if (IsMouseCaptured) Follow(e.GetPosition(this));
        };
        MouseLeftButtonUp += (_, e) =>
        {
            ReleaseMouseCapture();
            e.Handled = true;
        };
    }

    /// <summary>Where the knob is, 0 to 1; setting it moves the knob without raising <see cref="ValueChanged"/>.</summary>
    public double Value
    {
        get => _value;
        set => SetValue(value, notify: false);
    }

    private void Follow(Point point)
    {
        var usable = Width - KnobSize;
        SetValue((point.X - KnobSize / 2) / usable, notify: true);
    }

    private void SetValue(double value, bool notify)
    {
        _value = Math.Clamp(value, 0, 1);
        var usable = Width - KnobSize;
        _knob.Margin = new Thickness(_value * usable, 0, 0, 0);
        _fill.Width = Math.Max(0.1, _value * usable);
        if (notify) ValueChanged?.Invoke(_value);
    }
}
