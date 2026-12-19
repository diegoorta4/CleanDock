using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace CleanDock;

/// <summary>
/// The panel under the menu bar's date and time, like the Mac's calendar: today's date in full, the month
/// with today in a blue circle (arrows to move through the months, "Today" to come back), and buttons for
/// Windows' notifications and its date and time settings.
/// </summary>
internal static class CalendarPanel
{
    private const double PanelWidth = 300;
    private const double DayWidth = 38;
    private const double DayHeight = 32;
    private static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily DisplayFont = new("Segoe UI Variable Display, Segoe UI");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private static Brush Text => Theme.Brush(Theme.TextColor);
    private static Brush Dim => Theme.Brush(Theme.IsLight ? Color.FromArgb(0x8C, 0, 0, 0) : Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF));
    private static Brush Faint => Theme.Brush(Theme.IsLight ? Color.FromArgb(0x48, 0, 0, 0) : Color.FromArgb(0x48, 0xFF, 0xFF, 0xFF));
    private static Brush TileFill => Theme.Brush(Theme.IsLight ? Color.FromArgb(0x16, 0, 0, 0) : Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
    private static Brush TileBorder => Theme.Brush(Theme.IsLight ? Color.FromArgb(0x10, 0, 0, 0) : Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
    private static Brush Hover => Theme.Brush(Theme.IsLight ? Color.FromArgb(0x1A, 0, 0, 0) : Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));

    /// <param name="openNotifications">Opens Windows' notifications (what a click on the clock did before).</param>
    public static FrameworkElement Build(Action openNotifications)
    {
        var culture = Lang.Culture;
        var today = DateTime.Today;
        var panel = new StackPanel { Width = PanelWidth, Margin = new Thickness(2) };

        // ---- Today, in full: "Sábado" over "19 de diciembre de 2026".
        var head = new StackPanel { Margin = new Thickness(4, 2, 4, 2) };
        head.Children.Add(new TextBlock
        {
            Text = Capital(culture.DateTimeFormat.GetDayName(today.DayOfWeek)),
            FontFamily = TextFont,
            FontSize = 13,
            Foreground = Theme.Brush(Theme.Accent),
            FontWeight = FontWeights.SemiBold,
        });
        head.Children.Add(new TextBlock
        {
            Text = LongDate(today, culture),
            FontFamily = DisplayFont,
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Foreground = Text,
        });
        panel.Children.Add(Tile(head));

        // ---- The month.
        var month = new MonthView(culture, today);
        panel.Children.Add(Tile(month.Element, new Thickness(8, 8, 8, 6)));

        // ---- The time, large: a Mac-style clock face beside the digits, ticking every second.
        var clock = new ClockView(culture);
        panel.Children.Add(Tile(clock.Element, new Thickness(12, 10, 12, 10)));

        // ---- Buttons.
        var buttons = new Grid();
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        var notifications = Button("\uE7E7", Lang.T("Notificaciones", "Notifications"), () =>
        {
            DockMenu.CloseAll();
            openNotifications();
        });
        var settings = Button("\uE787", Lang.T("Fecha y hora", "Date & Time"), () =>
        {
            DockMenu.CloseAll();
            try { Process.Start(new ProcessStartInfo("ms-settings:dateandtime") { UseShellExecute = true }); }
            catch (Exception) { }
        });
        Grid.SetColumn(settings, 1);
        buttons.Children.Add(notifications);
        buttons.Children.Add(settings);
        panel.Children.Add(buttons);
        return panel;
    }

    /// <summary>"19 de diciembre de 2026" or "19 December 2026".</summary>
    private static string LongDate(DateTime date, CultureInfo culture) =>
        culture.TwoLetterISOLanguageName == "es"
            ? date.ToString("d 'de' MMMM 'de' yyyy", culture)
            : date.ToString("d MMMM yyyy", culture);

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];

    private static Border Tile(UIElement child, Thickness? padding = null) => new()
    {
        CornerRadius = new CornerRadius(12),
        Background = TileFill,
        BorderBrush = TileBorder,
        BorderThickness = new Thickness(1),
        Padding = padding ?? new Thickness(10, 8, 10, 8),
        Margin = new Thickness(3),
        Child = child,
    };

    private static Border Button(string glyph, string text, Action click)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        row.Children.Add(new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 14, Foreground = Text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 8, 0) });
        row.Children.Add(new TextBlock { Text = text, FontFamily = TextFont, FontSize = 12.5, Foreground = Text, VerticalAlignment = VerticalAlignment.Center });
        var tile = Tile(row, new Thickness(8, 9, 8, 9));
        tile.Cursor = Cursors.Hand;
        tile.MouseEnter += (_, _) => tile.Background = Hover;
        tile.MouseLeave += (_, _) => tile.Background = TileFill;
        tile.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            click();
        };
        return tile;
    }

    private static Border IconButton(string glyph, Action click)
    {
        var button = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Child = new TextBlock
            {
                Text = glyph,
                FontFamily = IconFont,
                FontSize = 11,
                Foreground = Text,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        button.MouseEnter += (_, _) => button.Background = Hover;
        button.MouseLeave += (_, _) => button.Background = Brushes.Transparent;
        button.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            click();
        };
        return button;
    }

    /// <summary>A month: its name with arrows and "Today", the weekday initials and six weeks of days (always six, so the panel doesn't jump).</summary>
    private sealed class MonthView
    {
        private readonly CultureInfo _culture;
        private readonly DateTime _today;
        private readonly TextBlock _title = new() { FontFamily = TextFont, FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        private readonly Border _todayButton;
        private readonly UniformGrid _days = new() { Columns = 7, Rows = 6 };
        private DateTime _shown; // the first of the month on show

        public StackPanel Element { get; } = new();

        public MonthView(CultureInfo culture, DateTime today)
        {
            _culture = culture;
            _today = today;
            _shown = new DateTime(today.Year, today.Month, 1);
            _title.Foreground = Text;

            var top = new DockPanel { Margin = new Thickness(4, 0, 0, 6), LastChildFill = false };
            DockPanel.SetDock(_title, Dock.Left);
            top.Children.Add(_title);
            var next = IconButton("\uE76C", () => Move(1));
            var previous = IconButton("\uE76B", () => Move(-1));
            _todayButton = new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(8, 2, 8, 3),
                Margin = new Thickness(0, 0, 4, 0),
                Background = Hover,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = Lang.T("Hoy", "Today"), FontFamily = TextFont, FontSize = 11.5, Foreground = Text },
            };
            _todayButton.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                _shown = new DateTime(_today.Year, _today.Month, 1);
                Fill();
            };
            foreach (var button in new[] { next, previous, _todayButton })
            {
                DockPanel.SetDock(button, Dock.Right);
                top.Children.Add(button);
            }
            Element.Children.Add(top);

            // Weekday initials, starting on the culture's first day (Monday in Spain and Britain).
            var names = new UniformGrid { Columns = 7, Rows = 1, Margin = new Thickness(0, 0, 0, 2) };
            var first = (int)culture.DateTimeFormat.FirstDayOfWeek;
            for (var i = 0; i < 7; i++)
            {
                names.Children.Add(new TextBlock
                {
                    Text = culture.DateTimeFormat.GetShortestDayName((DayOfWeek)((first + i) % 7)).ToUpper(culture),
                    FontFamily = TextFont,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Dim,
                    HorizontalAlignment = HorizontalAlignment.Center,
                });
            }
            Element.Children.Add(names);
            _days.Width = 7 * DayWidth;
            _days.Height = 6 * DayHeight;
            Element.Children.Add(_days);
            Fill();
        }

        private void Move(int months)
        {
            _shown = _shown.AddMonths(months);
            Fill();
        }

        private void Fill()
        {
            var name = _culture.DateTimeFormat.GetMonthName(_shown.Month);
            _title.Text = $"{Capital(name)} {_shown.Year}";
            _todayButton.Visibility = _shown.Year == _today.Year && _shown.Month == _today.Month ? Visibility.Hidden : Visibility.Visible;

            _days.Children.Clear();
            var first = (int)_culture.DateTimeFormat.FirstDayOfWeek;
            var lead = ((int)_shown.DayOfWeek - first + 7) % 7;
            var day = _shown.AddDays(-lead);
            for (var i = 0; i < 42; i++, day = day.AddDays(1))
                _days.Children.Add(Day(day, inMonth: day.Month == _shown.Month));
        }

        private UIElement Day(DateTime day, bool inMonth)
        {
            var isToday = day == _today;
            var number = new TextBlock
            {
                Text = day.Day.ToString(_culture),
                FontFamily = TextFont,
                FontSize = 12.5,
                FontWeight = isToday ? FontWeights.Bold : FontWeights.Normal,
                Foreground = isToday ? Brushes.White : inMonth ? Text : Faint,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var circle = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(14),
                Background = isToday ? Theme.Brush(Theme.Accent) : Brushes.Transparent,
                Child = number,
            };
            if (!isToday)
            {
                circle.MouseEnter += (_, _) => circle.Background = Hover;
                circle.MouseLeave += (_, _) => circle.Background = Brushes.Transparent;
            }
            return new Grid { Width = DayWidth, Height = DayHeight, Children = { circle } };
        }
    }

    /// <summary>
    /// A round clock face like the Mac's clock widget (light hands on a dark face, or the other way round in
    /// the light theme, an orange second hand) and the time in large, thin digits with the seconds small beside them.
    /// </summary>
    private sealed class ClockView
    {
        private const double Face = 74;
        private readonly RotateTransform _hour = new(), _minute = new(), _second = new();
        private readonly TextBlock _time = new() { FontFamily = DisplayFont, FontSize = 46, FontWeight = FontWeights.Light, VerticalAlignment = VerticalAlignment.Bottom };
        private readonly TextBlock _seconds = new() { FontFamily = DisplayFont, FontSize = 18, FontWeight = FontWeights.Light, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(5, 0, 0, 9) };
        private readonly DispatcherTimer _timer = new(DispatcherPriority.Normal);

        public Grid Element { get; } = new();

        public ClockView(CultureInfo culture)
        {
            _time.Foreground = Text;
            _seconds.Foreground = Dim;
            Element.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Element.ColumnDefinitions.Add(new ColumnDefinition());

            var face = DrawFace();
            face.Margin = new Thickness(0, 0, 16, 0);
            face.VerticalAlignment = VerticalAlignment.Center;
            Element.Children.Add(face);

            var digits = new StackPanel { Orientation = Orientation.Horizontal };
            digits.Children.Add(_time);
            digits.Children.Add(_seconds);
            var zone = new TextBlock
            {
                Text = ZoneName(),
                FontFamily = TextFont,
                FontSize = 11.5,
                Foreground = Dim,
                Margin = new Thickness(2, -4, 0, 0),
            };
            var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(digits);
            right.Children.Add(zone);
            Grid.SetColumn(right, 1);
            Element.Children.Add(right);

            Tick();
            // Ticks on the second, like a real clock; stops when the panel closes.
            _timer.Tick += (_, _) => Tick();
            Element.Loaded += (_, _) => _timer.Start();
            Element.Unloaded += (_, _) => _timer.Stop();
            _timer.Interval = TimeSpan.FromMilliseconds(1000 - DateTime.Now.Millisecond + 5);
        }

        private void Tick()
        {
            var now = DateTime.Now;
            _time.Text = now.ToString("HH:mm", CultureInfo.InvariantCulture);
            _seconds.Text = now.ToString("ss", CultureInfo.InvariantCulture);
            _second.Angle = now.Second * 6;
            _minute.Angle = now.Minute * 6 + now.Second * 0.1;
            _hour.Angle = now.Hour % 12 * 30 + now.Minute * 0.5;
            _timer.Interval = TimeSpan.FromMilliseconds(1000 - now.Millisecond + 5); // stays on the second
        }

        /// <summary>"Hora local · UTC+1".</summary>
        private static string ZoneName()
        {
            var offset = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now);
            var sign = offset < TimeSpan.Zero ? "−" : "+";
            var hours = Math.Abs(offset.Hours) + (offset.Minutes != 0 ? $":{Math.Abs(offset.Minutes):00}" : "");
            return Lang.T("Hora local", "Local time") + $" · UTC{sign}{hours}";
        }

        private Canvas DrawFace()
        {
            var light = Theme.IsLight;
            var faceFill = light ? Color.FromRgb(0xFA, 0xFA, 0xFA) : Color.FromRgb(0x1C, 0x1C, 0x1E);
            var ink = light ? Color.FromRgb(0x1C, 0x1C, 0x1E) : Color.FromRgb(0xF5, 0xF5, 0xF7);
            var canvas = new Canvas { Width = Face, Height = Face };
            canvas.Children.Add(new Ellipse
            {
                Width = Face,
                Height = Face,
                Fill = new SolidColorBrush(faceFill),
                Stroke = new SolidColorBrush(light ? Color.FromArgb(0x22, 0, 0, 0) : Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
                StrokeThickness = 1,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 8, ShadowDepth = 1.5, Opacity = 0.3 },
            });

            // Twelve marks: the four quarters longer.
            var centre = Face / 2;
            for (var i = 0; i < 12; i++)
            {
                var quarter = i % 3 == 0;
                var mark = new Line
                {
                    X1 = centre, Y1 = 5, X2 = centre, Y2 = quarter ? 11 : 8.5,
                    Stroke = new SolidColorBrush(Color.FromArgb(quarter ? (byte)0xE0 : (byte)0x80, ink.R, ink.G, ink.B)),
                    StrokeThickness = quarter ? 2 : 1.2,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    RenderTransform = new RotateTransform(i * 30, centre, centre),
                };
                canvas.Children.Add(mark);
            }

            Line Hand(double length, double back, double width, Color color, RotateTransform turn)
            {
                turn.CenterX = centre;
                turn.CenterY = centre;
                return new Line
                {
                    X1 = centre, Y1 = centre + back, X2 = centre, Y2 = centre - length,
                    Stroke = new SolidColorBrush(color),
                    StrokeThickness = width,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    RenderTransform = turn,
                };
            }
            var orange = Color.FromRgb(0xFF, 0x9F, 0x0A);
            canvas.Children.Add(Hand(19, 3, 3.2, ink, _hour));
            canvas.Children.Add(Hand(28, 3, 2.4, ink, _minute));
            canvas.Children.Add(Hand(30, 7, 1.1, orange, _second));
            var pin = new Ellipse { Width = 5, Height = 5, Fill = new SolidColorBrush(orange) };
            Canvas.SetLeft(pin, centre - 2.5);
            Canvas.SetTop(pin, centre - 2.5);
            canvas.Children.Add(pin);
            return canvas;
        }
    }
}
