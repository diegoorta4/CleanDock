using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace CleanDock;

/// <summary>
/// The Mac's floating thumbnail: a small picture of the screenshot slides in at the bottom right of the
/// screen for a few seconds. Click it to open the file, drag it into an app or a folder, flick it to the
/// right to put it away, or right-click for more (show in File Explorer, copy, delete).
/// </summary>
internal sealed class ShotThumbnail : Window
{
    private const double Widest = 200, Tallest = 140, Room = 18;

    private static ShotThumbnail? _current;

    private readonly string _path;
    private readonly BitmapSource _image;
    private readonly TranslateTransform _slide = new();
    private readonly DispatcherTimer _stay = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(5) };
    private readonly Border _card;
    private Point? _pressAt;
    private bool _leaving;

    public static void Show(BitmapSource image, string path, ScreenInfo screen, DockEdge edge)
    {
        _current?.Leave();
        _current = new ShotThumbnail(image, path, screen, edge);
        _current.Show();
        _current.Arrive();
    }

    private ShotThumbnail(BitmapSource image, string path, ScreenInfo screen, DockEdge edge)
    {
        _image = image;
        _path = path;
        Title = "CleanDock screenshot thumbnail";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true; // the shadow around the card fades into the desktop
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = Brushes.Transparent;
        UseLayoutRounding = true;

        var fit = Math.Min(Widest / image.PixelWidth, Tallest / image.PixelHeight);
        var w = Math.Max(40, Math.Round(image.PixelWidth * fit));
        var h = Math.Max(30, Math.Round(image.PixelHeight * fit));
        var picture = new Image { Source = image, Width = w, Height = h, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        _card = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Color.FromArgb(0x30, 0x80, 0x80, 0x80)),
            Child = new Border
            {
                CornerRadius = new CornerRadius(5),
                ClipToBounds = true,
                Child = picture,
            },
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Direction = 270, Opacity = 0.45 },
            RenderTransform = _slide,
            Margin = new Thickness(Room),
            Cursor = Cursors.Hand,
        };
        ((Border)_card.Child).Clip = new RectangleGeometry(new Rect(0, 0, w, h), 5, 5);
        Content = _card;

        // Bottom right of the screen it was taken on; out of the way of a dock on the right.
        Width = w + 2 * Room;
        Height = h + 2 * Room;
        var work = screen.WorkDip;
        var bounds = screen.BoundsDip;
        Left = bounds.Right - Width - (edge == DockEdge.Right ? 96 : 4);
        Top = work.Bottom - Height - 6;
        _slide.X = Width; // starts off to the right, beyond the window's edge

        SourceInitialized += (_, _) => Native.MakeToolWindow(new WindowInteropHelper(this).Handle);
        _stay.Tick += (_, _) => Leave();
        MouseEnter += (_, _) => _stay.Stop();
        MouseLeave += (_, _) =>
        {
            if (!_leaving && !DockMenu.IsOpen) Restart();
        };

        _card.MouseLeftButtonDown += (_, e) =>
        {
            _pressAt = e.GetPosition(this);
            _card.CaptureMouse();
            e.Handled = true;
        };
        _card.MouseMove += (_, e) =>
        {
            if (_pressAt is not { } at || e.LeftButton != MouseButtonState.Pressed) return;
            var now = e.GetPosition(this);
            var dx = now.X - at.X;
            var dy = now.Y - at.Y;
            if (dx > 24 && Math.Abs(dy) < dx * 0.6)
            {
                // A flick to the right puts it away, like the Mac.
                _pressAt = null;
                _card.ReleaseMouseCapture();
                Leave();
            }
            else if (Math.Abs(dx) + Math.Abs(dy) > 8 && dx <= 24)
            {
                _pressAt = null;
                _card.ReleaseMouseCapture();
                DragOut();
            }
        };
        _card.MouseLeftButtonUp += (_, _) =>
        {
            var clicked = _pressAt is not null;
            _pressAt = null;
            _card.ReleaseMouseCapture();
            if (!clicked) return;
            Open();
            Leave();
        };
        _card.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            _stay.Stop();
            ShowMenu();
        };
        DockMenu.AllClosed += MenuClosed;
        Closed += (_, _) => DockMenu.AllClosed -= MenuClosed;
    }

    private void MenuClosed()
    {
        if (!_leaving && !IsMouseOver) Restart();
    }

    private void Restart()
    {
        _stay.Stop();
        _stay.Interval = TimeSpan.FromSeconds(3);
        _stay.Start();
    }

    private void Arrive()
    {
        var slide = new DoubleAnimation(0, TimeSpan.FromMilliseconds(320)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        _slide.BeginAnimation(TranslateTransform.XProperty, slide);
        _stay.Start();
    }

    private void Leave()
    {
        if (_leaving) return;
        _leaving = true;
        _stay.Stop();
        if (_current == this) _current = null;
        var slide = new DoubleAnimation(Width, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        slide.Completed += (_, _) => Close();
        _slide.BeginAnimation(TranslateTransform.XProperty, slide);
    }

    private void Open()
    {
        if (!File.Exists(_path)) return;
        try { Process.Start(new ProcessStartInfo(_path) { UseShellExecute = true }); }
        catch { /* no app opens pictures: nothing to do */ }
    }

    /// <summary>Drags the file out, into an app, an email or a folder; the thumbnail goes once it's dropped.</summary>
    private void DragOut()
    {
        if (!File.Exists(_path)) return;
        _stay.Stop();
        var data = new DataObject(DataFormats.FileDrop, new[] { _path });
        data.SetImage(_image);
        Opacity = 0.6;
        try { DragDrop.DoDragDrop(_card, data, DragDropEffects.Copy | DragDropEffects.Move); }
        catch { /* the target refused it */ }
        Opacity = 1;
        Leave();
    }

    private void ShowMenu()
    {
        var entries = new List<MenuEntry>
        {
            new(Lang.T("Abrir", "Open"), () => { Open(); Leave(); }),
            new(Lang.T("Mostrar en el Explorador", "Show in File Explorer"), () =>
            {
                if (File.Exists(_path)) Process.Start("explorer.exe", $"/select,\"{_path}\"");
                Leave();
            }),
            new(Lang.T("Copiar", "Copy"), () => { Screenshot.CopyToClipboard(_image); Leave(); }),
            MenuEntry.Separator(),
            new(Lang.T("Eliminar", "Delete"), () =>
            {
                try { File.Delete(_path); } catch { /* already gone or in use */ }
                Leave();
            }),
            new(Lang.T("Cerrar", "Close"), Leave),
        };
        var origin = _card.PointToScreen(new Point(0, 0));
        var scale = Screens.Scale;
        DockMenu.Show(entries, new Rect(origin.X / scale, origin.Y / scale, _card.ActualWidth, _card.ActualHeight));
    }
}
