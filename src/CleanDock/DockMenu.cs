using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace CleanDock;

/// <summary>One line of a <see cref="DockMenu"/>: an action, a submenu or a separator.</summary>
internal sealed class MenuEntry(string text, Action? action = null)
{
    public string Text { get; } = text;
    public Action? Action { get; } = action;
    public bool IsChecked { get; init; }
    public bool IsSeparator { get; private init; }
    public IReadOnlyList<MenuEntry>? Children { get; init; }

    /// <summary>Custom content shown as is (a title, a slider...), instead of a clickable line.</summary>
    public FrameworkElement? Content { get; init; }

    public static MenuEntry Separator() => new("") { IsSeparator = true };
}

/// <summary>
/// Mac-style menu: dark frosted glass, rounded corners, blue highlight, submenus that open on hover.
/// </summary>
/// <remarks>
/// WPF's ContextMenu doesn't fit here: CleanDock's windows never take focus (so they don't steal it from
/// the user's apps), and a ContextMenu only notices a click elsewhere when its window has focus.
/// So this menu watches every mouse click and the Escape key with low-level hooks while it's open,
/// and closes when a click lands outside it.
/// </remarks>
internal sealed class DockMenu : Window
{
    private static readonly List<DockMenu> OpenMenus = [];
    private static Brush Highlight => Theme.Brush(Theme.Accent);
    private static Brush TextBrush => Theme.Brush(Theme.TextColor);
    private static readonly FontFamily Font = new("Segoe UI Variable Text, Segoe UI");

    private static IntPtr _mouseHook, _keyboardHook;
    private static HookProc? _mouseProc, _keyboardProc; // kept alive while the hooks are installed

    private DockMenu? _child;
    private Border? _childRow;

    /// <summary>True while any CleanDock menu is showing.</summary>
    public static bool IsOpen => OpenMenus.Count > 0;

    /// <summary>Raised when the last open menu closes.</summary>
    public static event Action? AllClosed;

    /// <summary>
    /// Shows a menu centered above (or below) <paramref name="anchor"/> (screen rectangle in DIPs),
    /// or starting at its left edge, like the menus of the menu bar.
    /// </summary>
    public static void Show(IReadOnlyList<MenuEntry> entries, Rect anchor, bool below = false, bool alignLeft = false)
    {
        CloseAll();
        var menu = new DockMenu(entries);
        var area = Screens.WorkAreaAt(new Point(anchor.Left + anchor.Width / 2, anchor.Top + anchor.Height / 2)); // the screen the anchor is on
        var left = alignLeft ? anchor.Left : anchor.Left + (anchor.Width - menu.Width) / 2;
        menu.Left = Math.Clamp(left, area.Left + 4, area.Right - menu.Width - 4);
        menu.Top = below
            ? Math.Min(area.Bottom - menu.Height - 4, anchor.Bottom + 4)
            : Math.Max(area.Top + 4, anchor.Top - menu.Height - 8);
        menu._growsUp = !below;
        menu.Open();
        InstallHooks();
    }

    /// <summary>
    /// Shows a menu next to the dock: above the anchor for a dock at the bottom, beside it (toward the
    /// middle of the screen) for a dock on the left or right.
    /// </summary>
    public static void ShowBeside(IReadOnlyList<MenuEntry> entries, Rect anchor, DockEdge edge)
    {
        if (edge == DockEdge.Bottom)
        {
            Show(entries, anchor);
            return;
        }

        CloseAll();
        var menu = new DockMenu(entries);
        var area = Screens.WorkAreaAt(new Point(anchor.Left + anchor.Width / 2, anchor.Top + anchor.Height / 2));
        var left = edge == DockEdge.Left ? anchor.Right + 8 : anchor.Left - menu.Width - 8;
        menu.Left = Math.Clamp(left, area.Left + 4, area.Right - menu.Width - 4);
        menu.Top = Math.Clamp(anchor.Top + (anchor.Height - menu.Height) / 2, area.Top + 4, area.Bottom - menu.Height - 4);
        menu.Open();
        InstallHooks();
    }

    /// <summary>
    /// Shows content of its own with no glass around it (a stack's fan), placed by <paramref name="place"/> from its size.
    /// It closes like a menu; clicks on its see-through parts count as outside.
    /// </summary>
    public static void ShowBare(FrameworkElement content, Func<Size, Point> place)
    {
        CloseAll();
        var menu = new DockMenu(content);
        var at = place(new Size(menu.Width, menu.Height));
        menu.Left = at.X;
        menu.Top = at.Y;
        OpenMenus.Add(menu);
        menu.Show();
        InstallHooks();
    }

    /// <summary>Hides the open menus without closing them (while a file is dragged out of a stack).</summary>
    public static void HideAll()
    {
        foreach (var menu in OpenMenus) menu.Hide();
    }

    public static void CloseAll()
    {
        var wasOpen = OpenMenus.Count > 0;
        foreach (var menu in OpenMenus.ToList()) menu.Close();
        OpenMenus.Clear();
        RemoveHooks();
        if (wasOpen) AllClosed?.Invoke();
    }

    private DockMenu(IReadOnlyList<MenuEntry> entries)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        UseLayoutRounding = true;

        var list = new StackPanel { MinWidth = 190 };
        foreach (var entry in entries)
            list.Children.Add(entry.IsSeparator ? CreateSeparator() : entry.Content is not null ? CreateCustom(entry.Content) : CreateRow(entry));

        var content = new Border
        {
            CornerRadius = new CornerRadius(Native.WindowCornerRadius),
            Background = Theme.Brush(Theme.PanelFill),
            BorderBrush = Theme.Brush(Theme.PanelBorder),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(5),
            Child = list,
        };
        TextOptions.SetTextFormattingMode(content, TextFormattingMode.Display);

        // Size the window to its content before showing it, so it can be placed exactly.
        content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Width = Math.Ceiling(content.DesiredSize.Width);
        Height = Math.Ceiling(content.DesiredSize.Height);
        Content = content;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(hwnd);
            Native.MakeFrostedGlass(hwnd);
        };
        Closed += (_, _) => OpenMenus.Remove(this);
    }

    private readonly bool _bare;

    private DockMenu(FrameworkElement bare)
    {
        _bare = true;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(bare, TextFormattingMode.Display);
        bare.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Width = Math.Ceiling(bare.DesiredSize.Width);
        Height = Math.Ceiling(bare.DesiredSize.Height);
        Content = bare;
        SourceInitialized += (_, _) => Native.MakeToolWindow(new WindowInteropHelper(this).Handle);
        Closed += (_, _) => OpenMenus.Remove(this);
    }

    /// <summary>A menu above its anchor grows upward when its content grows (the Control Centre's brightness and music tiles come in late).</summary>
    private bool _growsUp;

    private void Open()
    {
        OpenMenus.Add(this);
        Show();
        // Placed at its first size; from now on it follows its content, so tiles that appear later are not cut off.
        SizeChanged += (_, e) =>
        {
            if (!e.HeightChanged || e.PreviousSize.Height == 0) return;
            var area = Screens.WorkAreaAt(new Point(Left + Width / 2, Top + 10));
            if (_growsUp) Top -= e.NewSize.Height - e.PreviousSize.Height;
            Top = Math.Max(area.Top + 4, Math.Min(Top, area.Bottom - 4 - e.NewSize.Height));
        };
        SizeToContent = SizeToContent.Height;
    }

    private static FrameworkElement CreateSeparator() => new Border
    {
        Height = 1,
        Margin = new Thickness(9, 5, 9, 5),
        Background = Theme.Brush(Theme.Separator),
    };

    private Border CreateCustom(FrameworkElement content)
    {
        var row = new Border { Padding = new Thickness(10, 4, 10, 4), Background = Brushes.Transparent, Child = content };
        row.MouseEnter += (_, _) => CloseChild();
        return row;
    }

    private Border CreateRow(MenuEntry entry)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (entry.IsChecked) grid.Children.Add(Text("✓", 0, fontSize: 12));
        grid.Children.Add(Text(entry.Text, 1));
        if (entry.Children is not null) grid.Children.Add(Text("›", 2, fontSize: 15, margin: new Thickness(16, -3, 0, 0)));

        var row = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(4, 3, 10, 4),
            Background = Brushes.Transparent,
            Child = grid,
        };

        // A line with nothing to do is information (the Wi-Fi network, the volume...): dimmed, not clickable.
        if (entry.Action is null && entry.Children is null)
        {
            row.Opacity = 0.6;
            row.MouseEnter += (_, _) => CloseChild();
            return row;
        }

        row.MouseEnter += (_, _) =>
        {
            SetHighlight(row);
            if (entry.Children is not null) OpenChild(entry.Children, row);
            else CloseChild();
        };
        row.MouseLeave += (_, _) =>
        {
            if (_childRow != row) Unhighlight(row);
        };
        row.MouseLeftButtonUp += (_, _) =>
        {
            if (entry.Children is not null)
            {
                OpenChild(entry.Children, row);
                return;
            }

            CloseAll();
            entry.Action?.Invoke();
        };

        return row;
    }

    private static TextBlock Text(string text, int column, double fontSize = 13, Thickness? margin = null)
    {
        var block = new TextBlock
        {
            Text = text,
            Foreground = TextBrush,
            FontFamily = Font,
            FontSize = fontSize,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 360,
            Margin = margin ?? new Thickness(0),
        };
        Grid.SetColumn(block, column);
        return block;
    }

    private void SetHighlight(Border row)
    {
        foreach (var other in ((Panel)row.Parent).Children.OfType<Border>()) Unhighlight(other);
        row.Background = Highlight;
        SetRowText(row, Brushes.White); // white on blue, in the light theme too
    }

    private static void Unhighlight(Border row)
    {
        row.Background = Brushes.Transparent;
        SetRowText(row, TextBrush);
    }

    private static void SetRowText(Border row, Brush brush)
    {
        if (row.Child is Grid grid)
            foreach (var text in grid.Children.OfType<TextBlock>()) text.Foreground = brush;
    }

    private void OpenChild(IReadOnlyList<MenuEntry> entries, Border row)
    {
        if (_childRow == row && _child is not null) return;
        CloseChild();

        var child = new DockMenu(entries);
        var rowTop = row.TranslatePoint(new Point(0, 0), this).Y;
        var area = Screens.WorkAreaAt(new Point(Left + Width / 2, Top + rowTop)); // the screen its parent menu is on
        var right = Left + Width - 3;
        child.Left = right + child.Width <= area.Right ? right : Left - child.Width + 3;
        child.Top = Math.Clamp(Top + rowTop - 5, area.Top + 4, area.Bottom - child.Height - 4);

        _child = child;
        _childRow = row;
        child.Open();
    }

    private void CloseChild()
    {
        if (_child is null) return;
        _child.CloseChild();
        _child.Close();
        if (_childRow is not null) Unhighlight(_childRow);
        _child = null;
        _childRow = null;
    }

    // ---------------------------------------------------------------- Closing on outside clicks and Escape

    private static void InstallHooks()
    {
        if (_mouseHook != IntPtr.Zero) return;

        var module = GetModuleHandle(Process.GetCurrentProcess().MainModule?.ModuleName);
        _mouseProc = MouseHook;
        _keyboardProc = KeyboardHook;
        _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, module, 0);
        _keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, module, 0);
    }

    private static void RemoveHooks()
    {
        if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook);
        if (_keyboardHook != IntPtr.Zero) UnhookWindowsHookEx(_keyboardHook);
        _mouseHook = _keyboardHook = IntPtr.Zero;
    }

    private static IntPtr MouseHook(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0 && (int)message is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN)
        {
            var point = Marshal.PtrToStructure<POINT>(data);
            var under = WindowFromPoint(point);
            var inside = OpenMenus.Any(menu =>
            {
                var hwnd = new WindowInteropHelper(menu).Handle;
                // A bare one only where something is drawn: its see-through parts let the click through to what's behind.
                if (menu._bare) return under == hwnd;
                return GetWindowRect(hwnd, out var r) && point.X >= r.Left && point.X < r.Right && point.Y >= r.Top && point.Y < r.Bottom;
            });

            // Close after the hook returns; the click itself still goes where it was aimed.
            if (!inside) Application.Current.Dispatcher.BeginInvoke(CloseAll);
        }

        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    private static IntPtr KeyboardHook(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0 && (int)message == WM_KEYDOWN && Marshal.ReadInt32(data) == VK_ESCAPE)
            Application.Current.Dispatcher.BeginInvoke(CloseAll);

        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    private const int WH_KEYBOARD_LL = 13;
    private const int WH_MOUSE_LL = 14;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_RBUTTONDOWN = 0x0204;
    private const int WM_MBUTTONDOWN = 0x0207;
    private const int VK_ESCAPE = 0x1B;

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc proc, IntPtr module, uint threadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);
}
