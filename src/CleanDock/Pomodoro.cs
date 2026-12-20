using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace CleanDock;

/// <summary>
/// A pomodoro timer for the menu bar: a stretch of focus (25 minutes by default), then a break (5), with a soft
/// bell and a question at the end of each. It runs on the clock, so a sleeping PC doesn't stretch it.
/// </summary>
internal static class Pomodoro
{
    public enum Phase { Idle, Focus, Break }

    private static readonly DispatcherTimer Timer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
    private static DateTime _endsAt;
    private static TimeSpan _leftWhenPaused;
    private static Func<DockConfig>? _config;

    public static Phase Current { get; private set; }
    public static bool Paused { get; private set; }

    /// <summary>Every second while it runs, and when it starts, pauses or stops.</summary>
    public static event Action? Changed;

    public static void Init(Func<DockConfig> config)
    {
        if (_config is not null) return;
        _config = config;
        Timer.Tick += (_, _) =>
        {
            if (Left <= TimeSpan.Zero) Finish();
            else Changed?.Invoke();
        };
    }

    public static TimeSpan Left
    {
        get
        {
            if (Current == Phase.Idle) return TimeSpan.Zero;
            var left = Paused ? _leftWhenPaused : _endsAt - DateTime.Now;
            return left < TimeSpan.Zero ? TimeSpan.Zero : left;
        }
    }

    /// <summary>"24:13": the minutes and seconds left, rounded up so it never shows 00:00 while running.</summary>
    public static string Clock
    {
        get
        {
            var seconds = (int)Math.Ceiling(Left.TotalSeconds);
            return $"{seconds / 60:00}:{seconds % 60:00}";
        }
    }

    public static int FocusMinutes => Math.Clamp(_config?.Invoke().PomodoroFocus ?? 25, 1, 180);
    public static int BreakMinutes => Math.Clamp(_config?.Invoke().PomodoroBreak ?? 5, 1, 60);

    public static void Start(Phase phase)
    {
        if (phase == Phase.Idle) { Stop(); return; }
        Current = phase;
        Paused = false;
        _endsAt = DateTime.Now.AddMinutes(phase == Phase.Focus ? FocusMinutes : BreakMinutes);
        Timer.Start();
        Changed?.Invoke();
    }

    public static void Pause()
    {
        if (Current == Phase.Idle || Paused) return;
        _leftWhenPaused = Left;
        Paused = true;
        Timer.Stop();
        Changed?.Invoke();
    }

    public static void Resume()
    {
        if (Current == Phase.Idle || !Paused) return;
        _endsAt = DateTime.Now + _leftWhenPaused;
        Paused = false;
        Timer.Start();
        Changed?.Invoke();
    }

    public static void Stop()
    {
        Current = Phase.Idle;
        Paused = false;
        Timer.Stop();
        Changed?.Invoke();
    }

    private static void Finish()
    {
        var ended = Current;
        Stop();
        Sounds.Chime();
        if (ended == Phase.Focus)
            ConfirmDialog.Ask(Lang.T("¡Hora de descansar!", "Time for a break!"),
                _ => Lang.T($"Has terminado {Minutes(FocusMinutes)} de enfoque. ¿Empiezas el descanso de {Minutes(BreakMinutes)}?",
                            $"You've finished {Minutes(FocusMinutes)} of focus. Start your {Minutes(BreakMinutes)} break?"),
                Lang.T("Descansar", "Take a Break"), "\uE916", 0, () => Start(Phase.Break), Lang.T("Ahora no", "Not Now"));
        else
            ConfirmDialog.Ask(Lang.T("Se acabó el descanso", "Break's over"),
                _ => Lang.T($"¿Empiezas otros {Minutes(FocusMinutes)} de enfoque?", $"Start another {Minutes(FocusMinutes)} of focus?"),
                Lang.T("Empezar", "Start"), "\uE916", 0, () => Start(Phase.Focus), Lang.T("Ahora no", "Not Now"));
    }

    public static string Minutes(int minutes) => minutes == 1 ? Lang.T("1 minuto", "1 minute") : Lang.T($"{minutes} minutos", $"{minutes} minutes");
}

/// <summary>
/// A note always at hand: opens under its menu-bar icon, takes the keyboard, saves itself as you type, and goes
/// away with Esc or a click elsewhere. Kept in quick-note.txt next to the settings.
/// </summary>
internal sealed class QuickNote : Window
{
    private static QuickNote? _open;
    private static DateTime _closedAt;
    private readonly TextBox _box;
    private readonly DispatcherTimer _save = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(500) };

    private static string FilePath => Path.Combine(Path.GetDirectoryName(DockConfig.FilePath)!, "quick-note.txt");

    public static bool IsOpen => _open is not null;

    /// <summary>Opens it under the icon, or closes it if it's open (a click on the icon closes it, like a menu).</summary>
    public static void Toggle(Rect anchor, Action? closed = null)
    {
        if (_open is not null) { _open.CloseOnce(); return; }
        if (DateTime.Now - _closedAt < TimeSpan.FromMilliseconds(350)) return; // the click on the icon that just closed it
        DockMenu.CloseAll();
        _open = new QuickNote(anchor);
        _open.Closed += (_, _) => closed?.Invoke();
        _open.Show();
        _open.Activate();
        _open._box.Focus();
        _open._box.CaretIndex = _open._box.Text.Length;
    }

    /// <summary>Opens it in a corner of the work area (a hot corner), taking the keyboard.</summary>
    public static void Open(Point corner, bool right, bool bottom)
    {
        if (_open is not null) return;
        DockMenu.CloseAll();
        _open = new QuickNote(new Rect(corner, new Size(0, 0)));
        _open.Left = right ? corner.X - _open.Width - 10 : corner.X + 10;
        _open.Top = bottom ? corner.Y - _open.Height - 10 : corner.Y + 10;
        _open.Show();
        Native.ForceForeground(new WindowInteropHelper(_open).Handle);
        _open.Activate();
        _open._box.Focus();
        _open._box.CaretIndex = _open._box.Text.Length;
    }

    private QuickNote(Rect anchor)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        UseLayoutRounding = true;
        Title = "CleanDock note";
        Width = 320;
        Height = 300;

        var screen = Screens.WorkAreaAt(new Point(anchor.X + anchor.Width / 2, anchor.Y + anchor.Height / 2));
        Left = Math.Clamp(anchor.Left, screen.Left + 6, screen.Right - Width - 6);
        Top = anchor.Bottom + 4;

        var text = Theme.Brush(Theme.TextColor);
        var title = new TextBlock { Text = Lang.T("Nota", "Note"), FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = text, Margin = new Thickness(2, 0, 0, 0) };
        var hint = new TextBlock { Text = Lang.T("Se guarda sola", "Saves itself"), FontSize = 11.5, Foreground = text, Opacity = 0.55, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        var header = new Grid { Margin = new Thickness(4, 2, 4, 8) };
        header.Children.Add(title);
        header.Children.Add(hint);

        string saved;
        try { saved = File.Exists(FilePath) ? File.ReadAllText(FilePath) : ""; }
        catch (Exception) { saved = ""; }
        _box = new TextBox
        {
            Text = saved,
            AcceptsReturn = true,
            AcceptsTab = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = text,
            CaretBrush = text,
            SelectionBrush = Theme.Brush(Theme.Accent),
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 14,
            Padding = new Thickness(2),
        };
        _box.TextChanged += (_, _) => { _save.Stop(); _save.Start(); };
        _save.Tick += (_, _) => Save();

        var layout = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        layout.Children.Add(_box);

        Content = new Border
        {
            CornerRadius = new CornerRadius(Native.WindowCornerRadius),
            Background = Theme.Brush(Theme.PanelFill),
            BorderBrush = Theme.Brush(Theme.PanelBorder),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 12),
            Child = layout,
        };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.HideFromAltTab(hwnd);
            Native.MakeFrostedGlass(hwnd);
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; CloseOnce(); } };
        Deactivated += (_, _) => { if (IsLoaded) CloseOnce(); };
        Closing += (_, _) => { _closing = true; Save(); };
        Closed += (_, _) =>
        {
            _save.Stop();
            _open = null;
            _closedAt = DateTime.Now;
        };
    }

    private bool _closing;

    /// <summary>Esc closes it, and losing the keyboard then would close it again (which WPF doesn't allow).</summary>
    private void CloseOnce()
    {
        if (_closing) return;
        _closing = true;
        Close();
    }

    private void Save()
    {
        _save.Stop();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, _box.Text);
        }
        catch (Exception) { }
    }
}
