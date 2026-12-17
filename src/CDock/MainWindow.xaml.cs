using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace CDock;

/// <summary>The dock's icons. The frosted glass behind them is <see cref="GlassWindow"/>.</summary>
public partial class MainWindow : Window
{
    /// <summary>Gap between the dock and the bottom of the screen, in DIPs.</summary>
    private const double BottomGap = 6;

    private readonly GlassWindow _glass = new();
    private DockConfig _config = new();

    public MainWindow()
    {
        InitializeComponent();

        // An owned window always sits above its owner, which keeps the icons above the glass.
        // WPF only accepts an owner that has already been shown.
        _glass.Show();
        Owner = _glass;

        SourceInitialized += (_, _) => Native.MakeToolWindow(new WindowInteropHelper(this).Handle);
        SizeChanged += (_, _) => PositionAtBottom();
        SystemParameters.StaticPropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SystemParameters.WorkArea)) PositionAtBottom();
        };

        LoadApps();
        ApplyTaskbarSetting();
    }

    private void LoadApps()
    {
        try
        {
            _config = DockConfig.Load();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"No se pudo leer la configuración:\n{DockConfig.FilePath}\n\n{ex.Message}",
                "CDock", MessageBoxButton.OK, MessageBoxImage.Warning);
            _config = new DockConfig();
        }

        AppsPanel.Children.Clear();

        // Ask for the big 256 px icon and let WPF scale it down: smaller sizes come out with rough edges.
        const int pixelSize = 256;

        foreach (var app in _config.Apps)
        {
            var path = Environment.ExpandEnvironmentVariables(app.Path);
            var image = new Image
            {
                Width = _config.IconSize,
                Height = _config.IconSize,
                Source = ShellIcons.Get(path, pixelSize),
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

            var button = new Button
            {
                Style = (Style)FindResource("DockButton"),
                Content = image,
                ToolTip = string.IsNullOrWhiteSpace(app.Name) ? Path.GetFileNameWithoutExtension(path) : app.Name,
            };
            button.Click += (_, _) => Launch(app);
            AppsPanel.Children.Add(button);
        }

        // An empty dock still needs something to right-click on.
        AppsPanel.MinWidth = _config.Apps.Count == 0 ? 120 : 0;
        AppsPanel.MinHeight = _config.IconSize;
    }

    private void ApplyTaskbarSetting()
    {
        if (_config.HideTaskbar) Taskbar.Hide();
        else Taskbar.Restore();

        TaskbarMenuItem.IsChecked = _config.HideTaskbar;
        PositionAtBottom();
    }

    private static void Launch(PinnedApp app)
    {
        var path = Environment.ExpandEnvironmentVariables(app.Path);
        try
        {
            Process.Start(new ProcessStartInfo(path)
            {
                Arguments = app.Arguments ?? "",
                UseShellExecute = true,
                WorkingDirectory = File.Exists(path) ? Path.GetDirectoryName(path) ?? "" : "",
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"No se pudo abrir «{app.Name}»:\n{path}\n\n{ex.Message}",
                "CDock", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Centers the dock at the bottom of the primary screen's work area, with the glass right behind the icons.</summary>
    private void PositionAtBottom()
    {
        if (!IsLoaded && ActualWidth == 0) return;

        var area = SystemParameters.WorkArea;
        Left = Math.Round(area.Left + (area.Width - ActualWidth) / 2);
        Top = Math.Round(area.Bottom - ActualHeight - BottomGap);

        var offset = Panel.TranslatePoint(new Point(0, 0), this);
        _glass.Place(new Rect(Left + offset.X, Top + offset.Y, Panel.ActualWidth, Panel.ActualHeight));
    }

    private void EditConfig_Click(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(DockConfig.FilePath)) _config.Save();
        Process.Start(new ProcessStartInfo("notepad.exe", $"\"{DockConfig.FilePath}\"") { UseShellExecute = true });
    }

    private void Reload_Click(object sender, RoutedEventArgs e)
    {
        LoadApps();
        ApplyTaskbarSetting();
    }

    private void Taskbar_Click(object sender, RoutedEventArgs e)
    {
        _config.HideTaskbar = TaskbarMenuItem.IsChecked;
        _config.Save();
        ApplyTaskbarSetting();
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Application.Current.Shutdown();
}
