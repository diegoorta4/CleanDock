using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CleanDock;

/// <summary>
/// An open stack, like the Mac's: a fan of its newest files rising from the icon (dock at the bottom, a few files),
/// or a grid of all of them that can go into subfolders. Click a file to open it, or drag it out (to the desktop,
/// an email, another folder). It's a <see cref="DockMenu"/>, so it closes like one.
/// </summary>
internal static class StackView
{
    private const int FanMax = 12;
    private const double FanIcon = 52;
    private const double FanStep = 60;
    private const double FanRadius = 2600; // the curve the fan bends along, to the right as it goes up
    private const double FanOpenMs = 260;

    private const double TileWidth = 92;
    private const double TileIcon = 56;

    private static readonly FontFamily Font = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private static string? _openFor;
    private static string? _closedFor;
    private static long _closedAt;

    static StackView()
    {
        DockMenu.AllClosed += () =>
        {
            if (_openFor is null) return;
            _closedFor = _openFor;
            _closedAt = Environment.TickCount64;
            _openFor = null;
        };
    }

    /// <summary>
    /// True if this stack was open until a moment ago: the press on its icon closed it (menus close on any press
    /// outside them), so the click that follows must not open it again.
    /// </summary>
    public static bool JustClosed(string key) =>
        string.Equals(_closedFor, key, StringComparison.OrdinalIgnoreCase) && Environment.TickCount64 - _closedAt < 600;

    /// <summary>Opens the stack over (or beside) its icon; <paramref name="anchor"/> spans the icon across the dock's depth, in DIPs.</summary>
    public static void Show(StackFolder stack, string key, Rect anchor, DockEdge edge)
    {
        var folder = stack.FullPath;
        var files = Stacks.Files(folder, stack.Sort);
        var fan = edge == DockEdge.Bottom && files.Count > 0 && (stack.View == "fan" || (stack.View == "auto" && files.Count <= 10));
        if (fan) ShowFan(folder, files, anchor);
        else ShowGrid(folder, stack.Sort, files, anchor, edge);
        _openFor = key;
    }

    // ---------------------------------------------------------------- The fan

    private static void ShowFan(string folder, List<StackFile> files, Rect anchor)
    {
        var shown = files.Take(FanMax).ToList();
        var rest = files.Count - shown.Count;

        // From the icon up: the files, newest (first) nearest the dock, then a way into File Explorer at the top.
        var rows = new List<FrameworkElement>();
        foreach (var file in shown) rows.Add(FanRow(file.Name, FileImage(file, FanIcon), () => OpenFile(file), file.Path));
        var more = rest > 0
            ? Lang.T($"{rest} más en el Explorador", $"{rest} more in File Explorer")
            : Lang.T("Abrir en el Explorador", "Open in File Explorer");
        rows.Add(FanRow(more, ExplorerArrow(), () => OpenFolder(folder), null));

        foreach (var row in rows) row.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var labels = rows.Max(r => r.DesiredSize.Width) - FanIcon;
        var bends = rows.Select((_, i) => Bend(i)).ToList();
        var width = labels + FanIcon + bends[^1].Dx + 24;
        var height = 10 + rows.Count * FanStep + 14;
        var iconLeft = labels; // the icon column at the bottom, in the canvas

        var canvas = new Canvas { Width = width, Height = height, Background = Brushes.Transparent };
        var moves = new List<(TranslateTransform Move, ScaleTransform Scale, RotateTransform Turn, double Dx, double Dy, double Angle, UIElement Row)>();
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var (dx, angle) = bends[i];
            var rowWidth = row.DesiredSize.Width;
            var centerX = iconLeft + FanIcon / 2 + dx;
            var dy = 10 + i * FanStep; // up from the bottom
            Canvas.SetLeft(row, centerX - (rowWidth - FanIcon / 2));
            Canvas.SetTop(row, height - dy - FanIcon - 4);
            row.RenderTransformOrigin = new Point((rowWidth - FanIcon / 2) / rowWidth, 0.5); // turns about its icon
            var scale = new ScaleTransform(1, 1);
            var turn = new RotateTransform(angle);
            var move = new TranslateTransform();
            var transforms = new TransformGroup();
            transforms.Children.Add(scale);
            transforms.Children.Add(turn);
            transforms.Children.Add(move);
            row.RenderTransform = transforms;
            canvas.Children.Add(row);
            moves.Add((move, scale, turn, dx, dy, angle, row));
        }

        // They spread out from the icon, the far ones last, like the Mac's.
        var start = Environment.TickCount64;
        void Frame(object? sender, EventArgs e)
        {
            var t = Math.Min(1, (Environment.TickCount64 - start) / FanOpenMs);
            for (var i = 0; i < moves.Count; i++)
            {
                var (move, scale, turn, dx, dy, angle, row) = moves[i];
                var local = Math.Clamp(t * 1.25 - 0.25 * i / Math.Max(1, moves.Count - 1), 0, 1);
                var eased = 1 - Math.Pow(1 - local, 3);
                move.X = -(1 - eased) * dx;
                move.Y = (1 - eased) * dy;
                scale.ScaleX = scale.ScaleY = 0.55 + 0.45 * eased;
                turn.Angle = angle * eased;
                row.Opacity = Math.Min(1, local * 2.5);
            }
            if (t >= 1) CompositionTarget.Rendering -= Frame;
        }
        Frame(null, EventArgs.Empty);
        CompositionTarget.Rendering += Frame;
        canvas.Unloaded += (_, _) => CompositionTarget.Rendering -= Frame;

        DockMenu.ShowBare(canvas, size =>
        {
            var area = Screens.WorkAreaAt(new Point(anchor.Left + anchor.Width / 2, anchor.Top));
            var left = anchor.Left + anchor.Width / 2 - (iconLeft + FanIcon / 2);
            return new Point(Math.Clamp(left, area.Left, Math.Max(area.Left, area.Right - size.Width)), Math.Max(area.Top, anchor.Top - size.Height + 6));
        });
    }

    /// <summary>How far right a row of the fan sits, and how far it's turned, along the curve.</summary>
    private static (double Dx, double Angle) Bend(int index)
    {
        var y = 10 + index * FanStep + FanIcon / 2;
        return (FanRadius - Math.Sqrt(FanRadius * FanRadius - y * y), Math.Asin(y / FanRadius) * 180 / Math.PI);
    }

    /// <summary>One row of the fan: the name in a dark pill, then the icon.</summary>
    private static FrameworkElement FanRow(string name, FrameworkElement image, Action open, string? dragPath)
    {
        var text = new TextBlock
        {
            Text = name,
            FontFamily = Font,
            FontSize = 12.5,
            Foreground = Brushes.White,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 220,
        };
        var pill = new Border
        {
            Child = text,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 2, 9, 3),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x26, 0x26, 0x28)),
        };
        image.Width = image.Height = FanIcon;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Cursor = Cursors.Hand };
        row.Children.Add(pill);
        row.Children.Add(image);
        row.MouseEnter += (_, _) => pill.Background = Theme.Brush(Theme.Accent);
        row.MouseLeave += (_, _) => pill.Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x26, 0x26, 0x28));
        Clickable(row, open, dragPath);
        return row;
    }

    /// <summary>The top of the fan: a round arrow into File Explorer.</summary>
    private static FrameworkElement ExplorerArrow() => new Border
    {
        CornerRadius = new CornerRadius(FanIcon / 2),
        Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x3A, 0x3A, 0x3E)),
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
        BorderThickness = new Thickness(1),
        Margin = new Thickness(6),
        Child = new TextBlock
        {
            Text = "\uE8A7",
            FontFamily = IconFont,
            FontSize = 17,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        },
    };

    // ---------------------------------------------------------------- The grid

    private static void ShowGrid(string folder, string sort, List<StackFile> files, Rect anchor, DockEdge edge)
    {
        var area = Screens.WorkAreaAt(new Point(anchor.Left + anchor.Width / 2, anchor.Top + anchor.Height / 2));
        var columns = Math.Clamp((int)Math.Ceiling(Math.Sqrt(files.Count * 1.6)), 4, 7);
        var current = folder;
        var trail = new Stack<string>(); // the folders it went into, to come back out

        var back = new TextBlock
        {
            Text = "\uE76B",
            FontFamily = IconFont,
            FontSize = 12,
            Foreground = Theme.Brush(Theme.TextColor),
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(6, 4, 6, 4),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Visibility = Visibility.Hidden,
        };
        var title = new TextBlock
        {
            FontFamily = Font,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Brush(Theme.TextColor),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(28, 2, 28, 2),
        };
        var header = new Grid();
        header.Children.Add(title);
        header.Children.Add(back);
        back.HorizontalAlignment = HorizontalAlignment.Left;

        var tiles = new WrapPanel { Width = columns * TileWidth };
        var scroller = new ScrollViewer
        {
            Content = tiles,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, // the wheel still scrolls it; a bar would spoil the glass
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = Math.Max(240, area.Height * 0.62),
            Margin = new Thickness(-6, 4, -6, 2),
        };

        void Fill(List<StackFile> list)
        {
            title.Text = Stacks.NameOf(current);
            back.Visibility = trail.Count > 0 ? Visibility.Visible : Visibility.Hidden;
            tiles.Children.Clear();
            scroller.ScrollToTop();
            if (list.Count == 0)
            {
                tiles.Children.Add(new TextBlock
                {
                    Text = Lang.T("No hay nada en esta carpeta", "This folder is empty"),
                    FontFamily = Font,
                    FontSize = 12.5,
                    Foreground = Theme.Brush(Theme.TextColor),
                    Opacity = 0.6,
                    Width = tiles.Width,
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(0, 30, 0, 34),
                });
                return;
            }
            foreach (var file in list)
                tiles.Children.Add(Tile(file, () =>
                {
                    if (!file.IsFolder)
                    {
                        OpenFile(file);
                        return;
                    }
                    // A folder opens right here, in the grid, like the Mac's.
                    trail.Push(current);
                    current = file.Path;
                    Fill(Stacks.Files(current, sort));
                }));
        }

        back.MouseLeftButtonUp += (_, e) =>
        {
            if (trail.Count == 0) return;
            current = trail.Pop();
            Fill(Stacks.Files(current, sort));
            e.Handled = true;
        };
        Fill(files);

        var body = new StackPanel();
        body.Children.Add(header);
        body.Children.Add(scroller);
        DockMenu.ShowBeside(
        [
            new MenuEntry("") { Content = body },
            MenuEntry.Separator(),
            new MenuEntry(Lang.T("Abrir en el Explorador", "Open in File Explorer"), () => OpenFolder(current)),
        ], anchor, edge);
    }

    /// <summary>One file in the grid: its icon or preview, and its name under it on up to two lines.</summary>
    private static FrameworkElement Tile(StackFile file, Action open)
    {
        var image = FileImage(file, TileIcon);
        image.Width = image.Height = TileIcon;
        image.HorizontalAlignment = HorizontalAlignment.Center;
        var name = new TextBlock
        {
            Text = file.Name,
            FontFamily = Font,
            FontSize = 11.5,
            Foreground = Theme.Brush(Theme.TextColor),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxHeight = 32,
            Margin = new Thickness(0, 5, 0, 0),
        };
        var content = new StackPanel();
        content.Children.Add(image);
        content.Children.Add(name);
        var tile = new Border
        {
            Width = TileWidth - 6,
            Height = TileIcon + 50,
            Margin = new Thickness(3),
            Padding = new Thickness(4, 6, 4, 4),
            CornerRadius = new CornerRadius(7),
            Background = Brushes.Transparent,
            Child = content,
            Cursor = Cursors.Hand,
        };
        var hover = Theme.Brush(Theme.IsLight ? Color.FromArgb(0x1C, 0, 0, 0) : Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
        tile.MouseEnter += (_, _) => tile.Background = hover;
        tile.MouseLeave += (_, _) => tile.Background = Brushes.Transparent;
        Clickable(tile, open, file.Path);
        return tile;
    }

    // ---------------------------------------------------------------- Shared

    /// <summary>The file's picture, filled in when its icon or preview is ready (a folder icon or blank until then).</summary>
    private static Image FileImage(StackFile file, double size)
    {
        var image = new Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var pixels = (int)Math.Ceiling(size * 2); // sharp on screens at up to 200 %
        Stacks.LoadIcon(file.Path, pixels, icon => image.Source = icon);
        return image;
    }

    /// <summary>A click opens it; a drag takes the file out of the stack (to the desktop, an email…), as from File Explorer.</summary>
    private static void Clickable(FrameworkElement element, Action open, string? dragPath)
    {
        Point? down = null;
        element.MouseLeftButtonDown += (_, e) =>
        {
            down = e.GetPosition(element);
            e.Handled = true;
        };
        element.MouseMove += (_, e) =>
        {
            if (down is not { } from || dragPath is null || e.LeftButton != MouseButtonState.Pressed) return;
            var now = e.GetPosition(element);
            if (Math.Abs(now.X - from.X) < 6 && Math.Abs(now.Y - from.Y) < 6) return;
            down = null;
            var data = new DataObject(DataFormats.FileDrop, new[] { dragPath });
            DockMenu.HideAll(); // out of the way of where it's going
            try { DragDrop.DoDragDrop(element, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link); }
            catch (Exception) { }
            DockMenu.CloseAll();
        };
        element.MouseLeftButtonUp += (_, e) =>
        {
            if (down is null) return;
            down = null;
            e.Handled = true;
            open();
        };
        element.MouseLeave += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed) down = null;
        };
    }

    private static void OpenFile(StackFile file)
    {
        DockMenu.CloseAll();
        try
        {
            Process.Start(new ProcessStartInfo(file.Path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(file.Path) ?? "" });
        }
        catch (Exception)
        {
            // Nothing set to open it, or it was cancelled: Windows says so itself where it can.
        }
    }

    private static void OpenFolder(string folder)
    {
        DockMenu.CloseAll();
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true }); }
        catch (Exception) { }
    }
}
