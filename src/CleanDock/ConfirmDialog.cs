using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace CleanDock;

/// <summary>
/// A small alert in the Mac's style, on frosted glass: an icon, the question in bold, a line of detail and two
/// buttons side by side. Enter answers with the action, Esc cancels. With a countdown, like the Mac's shut down
/// alert, the action happens by itself when it runs out.
/// </summary>
internal sealed class ConfirmDialog : Window
{
    private static ConfirmDialog? _current;

    private static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly Action _onYes;
    private readonly Func<int, string>? _detail;
    private readonly TextBlock _detailText;
    private readonly DispatcherTimer _countdown = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
    private int _secondsLeft;
    private bool _answered;

    /// <param name="title">The question, in bold.</param>
    /// <param name="detail">The line under it, given the seconds left (or 0 without a countdown).</param>
    /// <param name="action">The blue button.</param>
    /// <param name="glyph">A Segoe Fluent Icons character for the icon on top.</param>
    /// <param name="seconds">Seconds until it answers by itself with the action; 0 for never.</param>
    /// <param name="cancel">The other button's text (Cancel if null); empty: only the action's button.</param>
    public static void Ask(string title, Func<int, string> detail, string action, string glyph, int seconds, Action onYes, string? cancel = null)
    {
        _current?.Close();
        _current = new ConfirmDialog(title, detail, action, glyph, seconds, onYes, cancel);
        _current.Show();
    }

    /// <summary>
    /// The same alert without buttons, for something under way (an update downloading): a progress bar under
    /// the detail. Esc and Enter do nothing; whoever opened it moves the bar and closes it.
    /// </summary>
    public static ConfirmDialog Progress(string title, string detail, string glyph)
    {
        _current?.Close();
        _current = new ConfirmDialog(title, _ => detail, "", glyph, 0, () => { }, "");
        _current.Show();
        return _current;
    }

    private readonly Border? _bar;
    private readonly Border? _barFill;

    /// <summary>Moves the progress bar (0 to 1) and, if given, changes the detail line.</summary>
    public void Report(double fraction, string? detail = null)
    {
        if (detail is not null) _detailText.Text = detail;
        if (_bar is null || _barFill is null) return;
        _barFill.Width = Math.Clamp(fraction, 0, 1) * (Width - 44);
    }

    /// <summary>Closes a progress alert.</summary>
    public void Finish()
    {
        _answered = true;
        Close();
    }

    private ConfirmDialog(string title, Func<int, string> detail, string action, string glyph, int seconds, Action onYes, string? cancelText)
    {
        _onYes = onYes;
        _detail = detail;
        _secondsLeft = seconds;

        Title = title;
        Width = 300;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        Topmost = true;
        UseLayoutRounding = true;

        var light = Theme.IsLight;
        var text = Theme.Brush(Theme.TextColor);
        var dim = Theme.Brush(light ? Color.FromArgb(0xA6, 0, 0, 0) : Color.FromArgb(0xA6, 0xFF, 0xFF, 0xFF));

        var content = new StackPanel { Margin = new Thickness(22, 24, 22, 18) };

        // The icon: a glyph in a round accent badge.
        var badge = new Border
        {
            Width = 56,
            Height = 56,
            CornerRadius = new CornerRadius(28),
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = new LinearGradientBrush(Color.FromRgb(0x4C, 0x8D, 0xF6), Color.FromRgb(0x0A, 0x5C, 0xD6), 90),
            Child = new TextBlock
            {
                Text = glyph,
                FontFamily = IconFont,
                FontSize = 26,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        content.Children.Add(badge);

        content.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = TextFont,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = text,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 14, 0, 0),
        });

        _detailText = new TextBlock
        {
            Text = detail(seconds),
            FontFamily = TextFont,
            FontSize = 12,
            Foreground = dim,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
        };
        content.Children.Add(_detailText);

        // Two buttons of the same width, the action on the right (the default).
        var progress = action == "" && cancelText == "";
        if (progress)
        {
            // A thin rounded track with the accent filling it from the left.
            _barFill = new Border { Width = 0, CornerRadius = new CornerRadius(3), Background = Theme.Brush(Theme.Accent), HorizontalAlignment = HorizontalAlignment.Left };
            _bar = new Border
            {
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Margin = new Thickness(0, 18, 0, 6),
                Background = Theme.Brush(light ? Color.FromArgb(0x1F, 0, 0, 0) : Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)),
                Child = _barFill,
            };
            content.Children.Add(_bar);
        }

        var buttons = new Grid { Margin = new Thickness(0, 20, 0, 0) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        var yes = Button(action, primary: true, light, () => Answer(true));
        if (cancelText == "")
        {
            Grid.SetColumnSpan(yes, 3); // one button, the whole width
        }
        else
        {
            var cancel = Button(cancelText ?? Lang.T("Cancelar", "Cancel"), primary: false, light, () => Answer(false));
            Grid.SetColumn(cancel, 0);
            Grid.SetColumn(yes, 2);
            buttons.Children.Add(cancel);
        }
        buttons.Children.Add(yes);
        if (!progress) content.Children.Add(buttons);

        // Settles in with a slight zoom, like the Mac's alerts.
        var zoom = new ScaleTransform(0.94, 0.94);
        content.RenderTransform = zoom;
        content.RenderTransformOrigin = new Point(0.5, 0.5);
        content.Opacity = 0;

        Content = new Border
        {
            Background = Theme.Brush(light ? Color.FromArgb(0xE0, 0xF6, 0xF6, 0xF8) : Color.FromArgb(0xD8, 0x28, 0x28, 0x2C)),
            Child = content,
        };

        SourceInitialized += (_, _) => Native.MakeFrostedGlass(new WindowInteropHelper(this).Handle, roundCorners: true, blur: true);
        Loaded += (_, _) =>
        {
            Native.ForceForeground(new WindowInteropHelper(this).Handle);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var duration = TimeSpan.FromMilliseconds(180);
            content.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration));
            zoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.94, 1, duration) { EasingFunction = ease });
            zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, 1, duration) { EasingFunction = ease });
            if (_secondsLeft > 0) _countdown.Start();
        };
        KeyDown += (_, e) =>
        {
            if (progress) return;
            if (e.Key == Key.Escape) Answer(false);
            else if (e.Key == Key.Enter) Answer(true);
        };
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };
        _countdown.Tick += (_, _) =>
        {
            _secondsLeft--;
            if (_secondsLeft <= 0) Answer(true);
            else _detailText.Text = _detail?.Invoke(_secondsLeft) ?? "";
        };
        Closed += (_, _) =>
        {
            _countdown.Stop();
            if (_current == this) _current = null;
        };
    }

    private void Answer(bool yes)
    {
        if (_answered) return;
        _answered = true;
        _countdown.Stop();
        Close();
        if (yes) _onYes();
    }

    private static Border Button(string label, bool primary, bool light, Action click)
    {
        var normal = primary
            ? Theme.Brush(Theme.Accent)
            : Theme.Brush(light ? Color.FromArgb(0x1F, 0, 0, 0) : Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
        var hover = primary
            ? Theme.Brush(Color.FromRgb(0x1A, 0x74, 0xE8))
            : Theme.Brush(light ? Color.FromArgb(0x2E, 0, 0, 0) : Color.FromArgb(0x42, 0xFF, 0xFF, 0xFF));
        var button = new Border
        {
            Height = 30,
            CornerRadius = new CornerRadius(7),
            Background = normal,
            Cursor = Cursors.Hand,
            Child = new TextBlock
            {
                Text = label,
                FontFamily = TextFont,
                FontSize = 13,
                FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = primary ? Brushes.White : Theme.Brush(Theme.TextColor),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        button.MouseEnter += (_, _) => button.Background = hover;
        button.MouseLeave += (_, _) => button.Background = normal;
        button.MouseLeftButtonDown += (_, e) => e.Handled = true; // not a drag of the window
        button.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            click();
        };
        return button;
    }
}
