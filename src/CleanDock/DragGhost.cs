using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace CleanDock;

/// <summary>
/// The icon under the mouse while it's dragged around the dock. A window of its own, so it can leave the dock:
/// pulled far enough out, a pinned app shows "Remove" and goes in a puff of smoke when let go, like the Mac.
/// </summary>
internal sealed class DragGhost : Window
{
    private readonly double _size;
    private readonly Image _image;
    private readonly Border _label;
    private readonly Canvas _canvas = new();
    private bool _removing;

    public DragGhost(ImageSource? icon, double size)
    {
        _size = size;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        IsHitTestVisible = false;
        Width = Height = size * 3;

        _image = new Image { Source = icon, Width = size, Height = size, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1) };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        Canvas.SetLeft(_image, size);
        Canvas.SetTop(_image, size);

        _label = new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = Theme.Brush(Theme.PanelFill),
            BorderBrush = Theme.Brush(Theme.PanelBorder),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 3, 9, 4),
            Opacity = 0,
            Child = new TextBlock
            {
                Text = Lang.T("Quitar", "Remove"),
                Foreground = Theme.Brush(Theme.TextColor),
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 12,
            },
        };
        _label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(_label, size * 1.5 - _label.DesiredSize.Width / 2);
        Canvas.SetTop(_label, size - _label.DesiredSize.Height - 6);

        _canvas.Children.Add(_image);
        _canvas.Children.Add(_label);
        Content = _canvas;

        SourceInitialized += (_, _) => Native.MakeToolWindow(new WindowInteropHelper(this).Handle, clickThrough: true);
    }

    /// <summary>Centers the icon on a point of the screen, in DIPs.</summary>
    public void MoveTo(Point center)
    {
        Left = center.X - Width / 2;
        Top = center.Y - Height / 2;
    }

    /// <summary>Out of the dock with a pinned app: let go and it's removed.</summary>
    public void SetRemoving(bool removing)
    {
        if (removing == _removing) return;
        _removing = removing;
        _label.BeginAnimation(OpacityProperty, new DoubleAnimation(removing ? 1 : 0, TimeSpan.FromMilliseconds(120)));
        _image.BeginAnimation(OpacityProperty, new DoubleAnimation(removing ? 0.75 : 1, TimeSpan.FromMilliseconds(120)));
    }

    /// <summary>Goes back into its place in the dock (a screen rectangle in DIPs), then closes.</summary>
    public void FlyTo(Rect target, Action landed)
    {
        var to = new Point(target.Left + target.Width / 2 - Width / 2, target.Top + target.Height / 2 - Height / 2);
        var duration = TimeSpan.FromMilliseconds(150);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var scale = Math.Max(0.2, Math.Min(target.Width, target.Height) / _size);
        var transform = (ScaleTransform)_image.RenderTransform;
        transform.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(scale, duration) { EasingFunction = ease });
        transform.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(scale, duration) { EasingFunction = ease });
        BeginAnimation(LeftProperty, new DoubleAnimation(to.X, duration) { EasingFunction = ease });
        var top = new DoubleAnimation(to.Y, duration) { EasingFunction = ease };
        top.Completed += (_, _) =>
        {
            landed();
            Close();
        };
        BeginAnimation(TopProperty, top);
    }

    /// <summary>A puff of smoke where the icon was: the icon shrinks away and a few soft clouds swell and fade.</summary>
    public void Poof()
    {
        _label.Opacity = 0;
        var quick = TimeSpan.FromMilliseconds(160);
        var transform = (ScaleTransform)_image.RenderTransform;
        transform.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.3, quick));
        transform.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.3, quick));
        _image.BeginAnimation(OpacityProperty, new DoubleAnimation(0, quick));

        var center = _size * 1.5;
        var random = new Random(7);
        var slow = TimeSpan.FromMilliseconds(420);
        for (var i = 0; i < 9; i++)
        {
            var angle = i * Math.PI * 2 / 9 + random.NextDouble() * 0.4;
            var start = _size * (0.18 + random.NextDouble() * 0.12);
            var cloud = new Ellipse
            {
                Width = start * 2,
                Height = start * 2,
                Fill = new RadialGradientBrush(Color.FromArgb(0xE0, 0xF2, 0xF2, 0xF2), Color.FromArgb(0x00, 0xD8, 0xD8, 0xD8)),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new ScaleTransform(0.4, 0.4),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(cloud, center - start + Math.Cos(angle) * _size * 0.12);
            Canvas.SetTop(cloud, center - start + Math.Sin(angle) * _size * 0.12);
            _canvas.Children.Add(cloud);

            var drift = new TranslateTransform();
            var group = new TransformGroup();
            group.Children.Add(cloud.RenderTransform);
            group.Children.Add(drift);
            cloud.RenderTransform = group;
            var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            var grow = 1.3 + random.NextDouble() * 0.5;
            ((ScaleTransform)group.Children[0]).BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(grow, slow) { EasingFunction = ease });
            ((ScaleTransform)group.Children[0]).BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(grow, slow) { EasingFunction = ease });
            drift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(Math.Cos(angle) * _size * 0.55, slow) { EasingFunction = ease });
            drift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(Math.Sin(angle) * _size * 0.55, slow) { EasingFunction = ease });
            var fade = new DoubleAnimation(1, 0, slow) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } };
            if (i == 8) fade.Completed += (_, _) => Close(); // the last cloud gone: the puff is over
            cloud.BeginAnimation(OpacityProperty, fade);
        }
    }
}
