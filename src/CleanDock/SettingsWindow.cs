using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace CleanDock;

/// <summary>
/// CleanDock's settings, laid out like the Mac's System Settings: sections on the left, their options on the
/// right in rounded groups. Every change takes effect at once (sliders a moment after they stop moving).
/// </summary>
internal sealed class SettingsWindow : Window
{
    private static SettingsWindow? _current;

    private static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly DockConfig _config;
    private readonly Action _apply;
    private readonly Action _editFile;
    private readonly Action _reload;
    private readonly DispatcherTimer _applySoon = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private string _section = "dock";

    private SettingsWindow(DockConfig config, Action apply, Action editFile, Action reload, string section)
    {
        _config = config;
        _apply = apply;
        _editFile = editFile;
        _reload = reload;
        if (Sections.Any(s => s.Id == section)) _section = section;

        Title = Lang.T("Configuración de CleanDock", "CleanDock Settings");
        Width = 760;
        Height = 500;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UseLayoutRounding = true;

        _applySoon.Tick += (_, _) =>
        {
            _applySoon.Stop();
            _apply();
        };

        SourceInitialized += (_, _) => Native.MakeFrostedGlass(new WindowInteropHelper(this).Handle, roundCorners: true, blur: true);
        Loaded += (_, _) => Native.ForceForeground(new WindowInteropHelper(this).Handle);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
        Theme.Changed += OnThemeChanged;
        Lang.Changed += OnLanguageChanged;
        Closed += (_, _) =>
        {
            Theme.Changed -= OnThemeChanged;
            Lang.Changed -= OnLanguageChanged;
            if (_applySoon.IsEnabled)
            {
                _applySoon.Stop();
                _apply();
            }
            _current = null;
        };

        Build();
    }

    private bool _builtLight;

    /// <summary>Redraws in the new colors, only when light/dark changed (not while a slider moves).</summary>
    private void OnThemeChanged()
    {
        if (Theme.IsLight != _builtLight) Build();
    }

    private void OnLanguageChanged()
    {
        Title = Lang.T("Configuración de CleanDock", "CleanDock Settings");
        Build();
    }

    /// <summary>Opens the window, or brings it forward if it's already open.</summary>
    public static void Open(DockConfig config, Action apply, Action editFile, Action reload, string section = "dock")
    {
        if (_current is not null)
        {
            _current.Activate();
            Native.ForceForeground(new WindowInteropHelper(_current).Handle);
            return;
        }
        _current = new SettingsWindow(config, apply, editFile, reload, section);
        _current.Show();
    }

    // ---------------------------------------------------------------- Colors (more solid than the rest: it's for reading)

    private static Brush Text => Theme.Brush(Theme.TextColor);
    private static Brush Dim => Theme.Brush(Theme.IsLight ? Color.FromArgb(0x99, 0, 0, 0) : Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
    private static Brush WindowFill => Theme.Brush(Theme.IsLight ? Color.FromArgb(0xE8, 0xF5, 0xF5, 0xF7) : Color.FromArgb(0xE6, 0x24, 0x24, 0x27));
    private static Brush Sidebar => Theme.Brush(Theme.IsLight ? Color.FromArgb(0x60, 0xE8, 0xE8, 0xEC) : Color.FromArgb(0x50, 0x14, 0x14, 0x16));
    private static Brush Group => Theme.Brush(Theme.IsLight ? Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
    private static Brush Line => Theme.Brush(Theme.Separator);
    private static Brush Accent => Theme.Brush(Theme.Accent);
    private static Brush ControlOff => Theme.Brush(Theme.IsLight ? Color.FromArgb(0x24, 0, 0, 0) : Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));

    // ---------------------------------------------------------------- Layout

    private void Build()
    {
        _builtLight = Theme.IsLight;
        var root = new Grid { Background = WindowFill };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
        root.ColumnDefinitions.Add(new ColumnDefinition());

        // ---- Sidebar: the sections
        var sidebar = new StackPanel { Background = Sidebar, Margin = new Thickness(0) };
        sidebar.Children.Add(new Border { Height = 44, Background = Brushes.Transparent }); // room to drag the window
        foreach (var (id, glyph, color) in Sections)
            sidebar.Children.Add(SectionButton(id, glyph, color));
        var sidebarHost = new Border { Background = Sidebar, Child = sidebar };
        sidebarHost.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };
        root.Children.Add(sidebarHost);

        // ---- Right: the section's title and options
        var header = new Grid { Height = 52, Background = Brushes.Transparent };
        header.Children.Add(new TextBlock
        {
            Text = SectionName(_section),
            Foreground = Text,
            FontFamily = TextFont,
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(24, 6, 0, 0),
        });
        header.Children.Add(CloseButton());
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };

        var page = new StackPanel { Margin = new Thickness(24, 4, 24, 24) };
        foreach (var group in Page(_section)) page.Children.Add(group);

        var right = new DockPanel();
        DockPanel.SetDock(header, System.Windows.Controls.Dock.Top);
        right.Children.Add(header);
        right.Children.Add(new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Grid.SetColumn(right, 1);
        root.Children.Add(right);

        TextOptions.SetTextFormattingMode(root, TextFormattingMode.Display);
        Content = root;
    }

    private static readonly (string Id, string Glyph, Color Color)[] Sections =
    [
        ("dock", "", Color.FromRgb(0x2F, 0x7B, 0xF6)),
        ("stacks", "\uE8B7", Color.FromRgb(0x1E, 0x9B, 0xD7)),
        ("trash", "\uE74D", Color.FromRgb(0x63, 0x6B, 0x7A)),
        ("menubar", "", Color.FromRgb(0x5E, 0x5C, 0xE6)),
        ("corners", "\uE740", Color.FromRgb(0xAF, 0x52, 0xDE)),
        ("launchpad", "", Color.FromRgb(0xF2, 0x8A, 0x1C)),
        ("screenshots", "\uE722", Color.FromRgb(0x2A, 0x9D, 0x8F)),
        ("desktop", "\uE7F4", Color.FromRgb(0x1C, 0x7C, 0xC8)),
        ("appearance", "", Color.FromRgb(0x34, 0x34, 0x3A)),
        ("startup", "\uE7E8", Color.FromRgb(0x30, 0xB1, 0x58)),
        ("language", "\uE774", Color.FromRgb(0x0A, 0x84, 0xFF)),
        ("advanced", "\uE713", Color.FromRgb(0x8E, 0x8E, 0x93)),
    ];

    private static string SectionName(string id) => id switch
    {
        "dock" => "Dock",
        "stacks" => Lang.T("Carpetas rápidas", "Stacks"),
        "trash" => Lang.T("Papelera", "Trash"),
        "menubar" => Lang.T("Barra de menú", "Menu Bar"),
        "launchpad" => "Launchpad",
        "screenshots" => Lang.T("Capturas de pantalla", "Screenshots"),
        "desktop" => Lang.T("Escritorio", "Desktop"),
        "corners" => Lang.T("Esquinas activas", "Hot Corners"),
        "appearance" => Lang.T("Apariencia", "Appearance"),
        "startup" => Lang.T("Inicio", "Startup"),
        "language" => Lang.T("Idioma", "Language"),
        _ => Lang.T("Avanzado", "Advanced"),
    };

    private FrameworkElement SectionButton(string id, string glyph, Color color)
    {
        var icon = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(5),
            Background = Theme.Brush(color),
            Child = new TextBlock
            {
                Text = glyph,
                FontFamily = IconFont,
                FontSize = 13,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var label = new TextBlock
        {
            Text = SectionName(id),
            FontFamily = TextFont,
            FontSize = 13,
            Foreground = id == _section ? Brushes.White : Text,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(icon);
        row.Children.Add(label);

        var button = new Border
        {
            Child = row,
            Padding = new Thickness(8, 5, 8, 5),
            Margin = new Thickness(10, 1, 10, 1),
            CornerRadius = new CornerRadius(6),
            Background = id == _section ? Accent : Brushes.Transparent,
            Cursor = Cursors.Hand,
        };
        // On the press, and marked handled: the sidebar around it drags the window, and a drag swallows the release.
        button.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (_section == id) return;
            _section = id;
            Build();
        };
        return button;
    }

    private FrameworkElement CloseButton()
    {
        var button = new Border
        {
            Width = 46,
            Height = 32,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Background = Brushes.Transparent,
            CornerRadius = new CornerRadius(0, 8, 0, 0),
            Child = new TextBlock
            {
                Text = "",
                FontFamily = IconFont,
                FontSize = 10,
                Foreground = Text,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        button.MouseEnter += (_, _) =>
        {
            button.Background = Theme.Brush(Color.FromRgb(0xC4, 0x2B, 0x1C));
            ((TextBlock)button.Child).Foreground = Brushes.White;
        };
        button.MouseLeave += (_, _) =>
        {
            button.Background = Brushes.Transparent;
            ((TextBlock)button.Child).Foreground = Text;
        };
        button.MouseLeftButtonDown += (_, e) => e.Handled = true; // not a drag
        button.MouseLeftButtonUp += (_, _) => Close();
        return button;
    }

    // ---------------------------------------------------------------- The sections

    private IEnumerable<FrameworkElement> Page(string section)
    {
        switch (section)
        {
            case "dock":
                yield return Caption(Lang.T("Tamaño", "Size"));
                yield return GroupOf(
                    Row(Lang.T("Tamaño de los iconos", "Icon size"), SliderRow((_config.IconSize - 32) / 64.0, Lang.T("Pequeño", "Small"), Lang.T("Grande", "Large"), v =>
                    {
                        _config.IconSize = (int)Math.Round(32 + v * 64);
                        ApplySoon();
                    })),
                    Row(Lang.T("Ampliación al pasar el ratón", "Magnification on hover"), SliderRow((_config.Magnification - 1) / 1.5, Lang.T("Nada", "Off"), Lang.T("Máxima", "Max"), v =>
                    {
                        _config.Magnification = Math.Round(1 + v * 1.5, 2);
                        ApplySoon();
                    })));
                yield return Caption(Lang.T("Posición", "Position"));
                yield return GroupOf(
                    Row(Lang.T("Posición en la pantalla", "Position on screen"), Segmented(
                        [(Lang.T("Izquierda", "Left"), "left"), (Lang.T("Abajo", "Bottom"), "bottom"), (Lang.T("Derecha", "Right"), "right")], _config.Position, value =>
                        {
                            _config.Position = value;
                            _apply();
                        })),
                    Row(Lang.T("Ocultar y mostrar el Dock automáticamente", "Automatically hide and show the Dock"), Toggle(_config.AutoHide, on =>
                    {
                        _config.AutoHide = on;
                        _apply();
                    }), Lang.T("Se esconde y sale al llevar el ratón al borde.", "It hides, and comes back when the pointer reaches the edge.")),
                    Row(Lang.T("Mostrarlo siempre en el escritorio", "Always show it on the desktop"), Toggle(_config.ShowOnDesktop, on =>
                    {
                        _config.ShowOnDesktop = on;
                        _apply();
                    }), Lang.T("Con ocultar automáticamente: se queda a la vista mientras estás en el escritorio.", "With auto-hide: it stays in sight while you're on the desktop.")),
                    Row(Lang.T("En todas las pantallas", "On every display"), Toggle(_config.DockOnAllScreens, on =>
                    {
                        _config.DockOnAllScreens = on;
                        _apply();
                    }), Lang.T("Un Dock igual en cada pantalla; sale el de la pantalla donde está el ratón.", "The same Dock on each display; the one where the pointer is comes out.")));
                yield return Caption(Lang.T("Barra separadora", "Separator"));
                yield return GroupOf(
                    Row(Lang.T("Línea en el Dock", "Line in the Dock"), Segmented(
                        [(Lang.T("Ninguna", "None"), "none"), (Lang.T("Papelera", "Trash"), "trash"), (Lang.T("Las dos", "Both"), "all")], _config.Separators, value =>
                        {
                            _config.Separators = value;
                            _apply();
                        }), Lang.T("Una línea fina antes de las carpetas y la papelera, y si quieres también antes de las apps abiertas que no están en el Dock.", "A thin line before the folders and the Trash, and if you like also before open apps that aren't kept in the Dock.")));
                yield return Caption(Lang.T("Barra de tareas de Windows", "Windows taskbar"));
                yield return GroupOf(
                    Row(Lang.T("Ocultar la barra de tareas de Windows", "Hide the Windows taskbar"), Toggle(_config.HideTaskbar, on =>
                    {
                        _config.HideTaskbar = on;
                        _apply();
                    }), Lang.T("El Dock ocupa su lugar. Vuelve a salir al cerrar CleanDock.", "The Dock takes its place. It comes back when CleanDock closes.")));
                break;

            case "stacks":
                yield return Caption(Lang.T("Carpetas en el Dock", "Folders in the Dock"));
                var rows = new List<FrameworkElement>();
                foreach (var stack in _config.Stacks.ToList())
                    rows.Add(Row(Stacks.NameOf(stack.FullPath), PushButton(Lang.T("Quitar", "Remove"), true, () =>
                    {
                        _config.Stacks.Remove(stack);
                        _apply();
                        Build();
                    }), stack.FullPath));
                rows.Add(Row(Lang.T("Añadir una carpeta", "Add a folder"), PushButton(Lang.T("Elegir…", "Choose…"), true, AddStack),
                    Lang.T("Junto a la papelera. Al pulsarla, sus archivos salen en abanico o en cuadrícula, los más nuevos primero.",
                           "By the Trash. Click it and its files fan out or open in a grid, newest first.")));
                yield return GroupOf(rows.ToArray());
                var hint = Small(Lang.T("Clic derecho en una carpeta rápida para ordenarla, cambiar su aspecto o cómo se abre.",
                                        "Right-click a stack to sort it, or change how it looks and opens."), new Thickness(4, -6, 0, 0));
                hint.TextWrapping = TextWrapping.Wrap;
                yield return hint;
                break;

            case "trash":
                yield return Caption(Lang.T("En el Dock", "In the Dock"));
                yield return GroupOf(
                    Row(Lang.T("Papelera en el Dock", "Trash in the Dock"), Toggle(_config.TrashInDock, on =>
                    {
                        _config.TrashInDock = on;
                        _apply();
                    }), Lang.T("Al final, como en el Mac. Arrastra archivos encima para mandarlos a la papelera.",
                               "At the end, like the Mac. Drag files onto it to send them to the Recycle Bin.")),
                    Row(Lang.T("Sonido al tirar archivos", "Sound when throwing files away"), Toggle(_config.TrashSound, on =>
                    {
                        _config.TrashSound = on;
                        _apply();
                    }), Lang.T("Un papel arrugándose al soltarlos en la papelera.", "Paper crumpling as they land in the Trash.")));
                if (StorePackage.IsPackaged) break; // A Windows setting in the registry: the Store copy can't change it.
                yield return Caption(Lang.T("Escritorio", "Desktop"));
                yield return GroupOf(
                    Row(Lang.T("Ocultar la papelera del escritorio", "Hide the Recycle Bin from the desktop"),
                        Toggle(RecycleBin.HiddenFromDesktop, RecycleBin.HideFromDesktop),
                        Lang.T("Para un escritorio limpio. Es un ajuste de Windows: sigue así aunque cierres CleanDock.",
                               "For a clean desktop. It's a Windows setting: it stays that way after CleanDock closes.")));
                break;

            case "menubar":
                yield return Caption(Lang.T("Barra de menú", "Menu bar"));
                yield return GroupOf(
                    Row(Lang.T("Mostrar la barra de menú", "Show the menu bar"), Toggle(_config.ShowMenuBar, on =>
                    {
                        _config.ShowMenuBar = on;
                        _apply();
                    }), Lang.T("Arriba: la app de delante, el wifi, el volumen y la hora.", "At the top: the app in front, Wi-Fi, volume and the time.")),
                    Row(Lang.T("Solo en el escritorio", "Only on the desktop"), Toggle(_config.MenuBarOnlyOnDesktop, on =>
                    {
                        _config.MenuBarOnlyOnDesktop = on;
                        _apply();
                    }), Lang.T("Las ventanas la tapan; se ve donde se ve el fondo de pantalla.", "Windows cover it; it shows wherever the wallpaper shows.")),
                    Row(Lang.T("Mostrarla en pantalla completa", "Show it in full screen"), Toggle(_config.MenuBarInFullScreen, on =>
                    {
                        _config.MenuBarInFullScreen = on;
                        _apply();
                    }), Lang.T("Lleva el ratón al borde de arriba para verla, con la hora. No sale mientras juegas.", "Push the pointer against the top edge to see it, with the time. Not while you play.")),
                    Row(Lang.T("Nota rápida", "Quick note"), Toggle(_config.QuickNoteInMenuBar, on =>
                    {
                        _config.QuickNoteInMenuBar = on;
                        _apply();
                        TopBar.RefreshEject();
                    }), Lang.T("Una nota siempre a mano, que se guarda sola.", "A note always at hand, saved as you type.")),
                    Row(Lang.T("Temporizador pomodoro", "Pomodoro timer"), Toggle(_config.PomodoroInMenuBar, on =>
                    {
                        _config.PomodoroInMenuBar = on;
                        _apply();
                        TopBar.RefreshEject();
                    }), Lang.T("Ratos de enfoque y descansos, con los minutos que quedan en la barra.", "Stretches of focus and breaks, with the minutes left in the bar.")),
                    Row(Lang.T("Botón para expulsar", "Eject button"), Toggle(_config.EjectInMenuBar, on =>
                    {
                        _config.EjectInMenuBar = on;
                        _apply();
                        TopBar.RefreshEject();
                    }), Lang.T("Sale al conectar un USB, una tarjeta o un disco externo, para quitarlo sin riesgo.", "Shows up when a USB stick, a card or an external disk is plugged in, to remove it safely.")),
                    Row(Lang.T("En todas las pantallas", "On every display"), Toggle(_config.MenuBarOnAllScreens, on =>
                    {
                        _config.MenuBarOnAllScreens = on;
                        _apply();
                    }), Lang.T("Si no, solo en la pantalla principal.", "Otherwise, only on the main display.")));
                yield return Caption(Lang.T("Aspecto", "Look"));
                yield return GroupOf(
                    Row(Lang.T("Difuminar lo que hay detrás", "Blur what's behind"), Toggle(_config.MenuBarBlur, on =>
                    {
                        _config.MenuBarBlur = on;
                        _apply();
                    }), Lang.T("Sin difuminar, el escritorio se ve nítido a través de la barra.", "Without blur, the desktop shows sharp through the bar.")));
                break;

            case "corners":
                yield return Caption(Lang.T("Al llevar el ratón a una esquina", "When the pointer reaches a corner"));
                yield return GroupOf(CornersPicture());
                var tip = Small(Lang.T("Lleva el ratón a una esquina de la pantalla para hacer lo que elijas. No funciona mientras juegas o ves un vídeo a pantalla completa.",
                                       "Push the pointer into a corner of the screen to do what you pick. Not while a game or a video fills the screen."), new Thickness(4, -6, 0, 0));
                tip.TextWrapping = TextWrapping.Wrap;
                yield return tip;
                break;

            case "launchpad":
                var hidden = _config.HiddenApps.Count;
                yield return Caption(Lang.T("Tecla Windows", "Windows key"));
                yield return GroupOf(
                    Row(Lang.T("La tecla Windows abre el Launchpad", "The Windows key opens Launchpad"), Toggle(_config.LaunchpadOnWinKey, on =>
                    {
                        _config.LaunchpadOnWinKey = on;
                        _apply();
                    }), Lang.T("Si se desactiva, la tecla Windows abre el menú Inicio de siempre.", "When off, the Windows key opens the usual Start menu.")));
                yield return Caption("Mission Control");
                yield return GroupOf(
                    Row(Lang.T("Windows + Tab abre Mission Control", "Windows + Tab opens Mission Control"), Toggle(_config.MissionControlOnWinTab, on =>
                    {
                        _config.MissionControlOnWinTab = on;
                        _apply();
                    }), Lang.T("Todas las ventanas abiertas a la vista, para elegir una. Si se desactiva, Windows + Tab abre la Vista de tareas de Windows.",
                        "Every open window in view, to pick one. When off, Windows + Tab opens Windows' Task View.")));
                yield return Caption("Spotlight");
                yield return GroupOf(
                    Row(Lang.T("Alt + Espacio abre Spotlight", "Alt + Space opens Spotlight"), Toggle(_config.SpotlightOnAltSpace, on =>
                    {
                        _config.SpotlightOnAltSpace = on;
                        _apply();
                    }), Lang.T("Busca apps, ajustes, archivos y cuentas. También con la lupa de la barra de menú.",
                        "Finds apps, settings, files and sums. Also from the magnifier in the menu bar.")),
                    Row(Lang.T("Historial del portapapeles", "Clipboard history"), Segmented(
                        [(Lang.T("No", "Off"), "off"), ("30 min", "30m"), ("8 h", "8h"), (Lang.T("7 días", "7 days"), "7d")], _config.ClipboardHistory, value =>
                        {
                            _config.ClipboardHistory = value;
                            _apply();
                        }), Lang.T("En Spotlight, Ctrl + 4 enseña lo último que has copiado; Intro lo pega. Se guarda solo en la memoria, nunca en el disco, y no guarda lo que marcan como privado los gestores de contraseñas.",
                                   "In Spotlight, Ctrl + 4 shows what you copied lately; Enter pastes it. Kept only in memory, never on disk, and anything password managers mark as private is left out.")));
                yield return Caption(Lang.T("Vista rápida", "Quick Look"));
                yield return GroupOf(
                    Row(Lang.T("Espacio en el Explorador abre la vista rápida", "Space in File Explorer opens Quick Look"), Toggle(_config.QuickLookOnSpace, on =>
                    {
                        _config.QuickLookOnSpace = on;
                        _apply();
                    }), Lang.T("Selecciona un archivo y pulsa Espacio para verlo en grande: fotos, PDF, vídeos, música y texto. Espacio o Esc la cierran.",
                        "Select a file and press Space to see it large: photos, PDFs, videos, music and text. Space or Esc closes it.")));
                yield return Caption(Lang.T("Apps ocultas", "Hidden apps"));
                yield return GroupOf(
                    Row(hidden == 0 ? Lang.T("No hay apps ocultas", "No hidden apps") : hidden == 1 ? Lang.T("1 app oculta", "1 hidden app") : Lang.T($"{hidden} apps ocultas", $"{hidden} hidden apps"),
                        PushButton(Lang.T("Volver a mostrarlas", "Show them again"), hidden > 0, () =>
                        {
                            _config.HiddenApps.Clear();
                            _apply();
                            Build();
                        }), Lang.T("Se ocultan con clic derecho en una app del Launchpad.", "Hide apps by right-clicking them in Launchpad.")));
                break;

            case "desktop":
                yield return Caption(Lang.T("Widgets", "Widgets"));
                yield return GroupOf(
                    Row(Lang.T("Widgets en el escritorio", "Widgets on the desktop"), PushButton(Lang.T("Editar widgets…", "Edit Widgets…"), true, DesktopWidgets.OpenGallery),
                        Lang.T("Reloj, calendario, el tiempo, música, sistema y notas, debajo de las ventanas. También con clic derecho en el escritorio › Editar widgets…",
                               "Clock, calendar, weather, music, system and notes, under the windows. Also from right-click on the desktop › Edit Widgets…")));
                yield return Caption(Lang.T("Apilar", "Stacks"));
                yield return GroupOf(
                    Row(Lang.T("Apilar", "Use stacks"), Toggle(_config.DesktopStacks, on =>
                    {
                        _config.DesktopStacks = on;
                        _apply();
                    }), Lang.T("Junta los archivos del escritorio en agrupaciones a la derecha, como en el Mac. No se mueve nada: al quitarlo, el escritorio vuelve a ser el de siempre.",
                               "Gathers the desktop's files into stacks down the right side, like the Mac. Nothing is moved: turn them off and the desktop is as it was.")),
                    Row(Lang.T("Agrupar por", "Group by"), Segmented(
                        [(Lang.T("Clase", "Kind"), "kind"), (Lang.T("Modificación", "Modified"), "modified"), (Lang.T("Creación", "Created"), "added")], _config.DesktopStacksGroupBy, value =>
                        {
                            _config.DesktopStacksGroupBy = value;
                            _apply();
                        })));
                yield return Caption(Lang.T("Clic en el escritorio", "Desktop clicks"));
                yield return GroupOf(
                    Row(Lang.T("Ocultar todo al hacer clic en el escritorio", "Click the desktop to hide everything on it"), Toggle(_config.HideDesktopOnClick, on =>
                    {
                        _config.HideDesktopOnClick = on;
                        _apply();
                    }), Lang.T("Un clic en un hueco del escritorio oculta los iconos, las agrupaciones y los widgets, y solo queda el fondo. Otro clic los vuelve a mostrar. No se mueve nada.",
                               "A click on an empty spot of the desktop hides its icons, stacks and widgets, leaving just the wallpaper. Another click brings them back. Nothing is moved.")),
                    Row(Lang.T("Mantener los iconos en su sitio", "Keep icons where you put them"), Toggle(_config.KeepDesktopIcons, on =>
                    {
                        _config.KeepDesktopIcons = on;
                        _apply();
                    }), Lang.T("Cuando aparece o se oculta la barra de Windows, el Explorador aparta los iconos que no caben y no los devuelve. CleanDock los vuelve a poner donde estaban.",
                               "When the Windows taskbar shows or hides, File Explorer pushes the icons that don't fit and never puts them back. CleanDock moves them back where they were.")),
                    Row(Lang.T("Menú del escritorio estilo Mac", "Mac-style desktop menu"), Toggle(_config.DesktopMenu, on =>
                    {
                        _config.DesktopMenu = on;
                        _apply();
                    }), Lang.T("Clic derecho en un hueco del escritorio: Nueva carpeta, Apilar, Cambiar fondo… y «Mostrar más opciones» para el menú de Windows.",
                               "Right-click empty desktop: New Folder, Use Stacks, Change Wallpaper… and \u201cShow more options\u201d for Windows' menu.")));
                break;

            case "screenshots":
                yield return Caption(Lang.T("Atajos", "Shortcuts"));
                yield return GroupOf(
                    Row(Lang.T("Mayús + Windows + 3, 4 y 5 hacen capturas", "Shift + Windows + 3, 4 and 5 take screenshots"), Toggle(_config.ScreenshotKeys, on =>
                    {
                        _config.ScreenshotKeys = on;
                        _apply();
                    }), Lang.T("3: la pantalla entera. 4: arrastra sobre una parte (Espacio para elegir una ventana). 5: la barra con todas las opciones. Con Ctrl, van al portapapeles.",
                               "3: the entire screen. 4: drag over a portion (Space to pick a window). 5: the bar with every option. With Ctrl, they go to the clipboard.")));
                yield return Caption(Lang.T("Guardar", "Save"));
                yield return GroupOf(
                    Row(Lang.T("Guardar en", "Save to"), SaveToButton(), Lang.T("También en Opciones, en la barra de Mayús + Windows + 5.", "Also under Options, in the Shift + Windows + 5 bar.")),
                    Row(Lang.T("Temporizador de la barra", "The bar's timer"), Segmented(
                        [(Lang.T("No", "None"), "0"), ("5 s", "5"), ("10 s", "10")], _config.ScreenshotTimer.ToString(), value =>
                        {
                            _config.ScreenshotTimer = int.Parse(value);
                            _apply();
                        })));
                yield return Caption(Lang.T("Al hacer la captura", "When it's taken"));
                yield return GroupOf(
                    Row(Lang.T("Mostrar miniatura flotante", "Show floating thumbnail"), Toggle(_config.ScreenshotThumbnail, on =>
                    {
                        _config.ScreenshotThumbnail = on;
                        _apply();
                    }), Lang.T("Unos segundos en la esquina: pulsa para abrirla, arrástrala a una app o deslízala a la derecha para quitarla.",
                               "A few seconds in the corner: click to open it, drag it into an app or flick it right to put it away.")),
                    Row(Lang.T("Sombra en las ventanas", "Shadow on windows"), Toggle(_config.ScreenshotShadow, on =>
                    {
                        _config.ScreenshotShadow = on;
                        _apply();
                    }), Lang.T("Las capturas de una ventana llevan sus esquinas redondeadas y una sombra suave, como en el Mac.",
                               "Pictures of a window get their rounded corners and a soft shadow, like the Mac's.")),
                    Row(Lang.T("Sonido de cámara", "Camera sound"), Toggle(_config.ScreenshotSound, on =>
                    {
                        _config.ScreenshotSound = on;
                        _apply();
                    })));
                break;

            case "appearance":
                yield return Caption(Lang.T("Tema", "Theme"));
                yield return GroupOf(
                    Row(Lang.T("Aspecto", "Appearance"), Segmented(
                        [(Lang.T("Claro", "Light"), "light"), (Lang.T("Oscuro", "Dark"), "dark"), (Lang.T("Automático", "Auto"), "auto")], _config.Theme, value =>
                        {
                            _config.Theme = value;
                            _apply();
                        }), Lang.T("Automático sigue el modo claro u oscuro de Windows.", "Auto follows Windows' light or dark mode.")));
                yield return Caption(Lang.T("Cristal", "Glass"));
                yield return GroupOf(
                    Row(Lang.T("Transparencia", "Transparency"), SliderRow(_config.Transparency, Lang.T("Menos", "Less"), Lang.T("Más", "More"), v =>
                    {
                        _config.Transparency = Math.Round(v, 2);
                        ApplySoon();
                    }), Lang.T("Del Dock, la barra de menú y los menús.", "Of the Dock, the menu bar and menus.")),
                    Row(Lang.T("Difuminar lo que hay detrás", "Blur what's behind"), Toggle(_config.Blur, on =>
                    {
                        _config.Blur = on;
                        _apply();
                    }), Lang.T("Del Dock y los menús. La barra de menú tiene el suyo en su sección.", "Of the Dock and menus. The menu bar has its own in its section.")));
                yield return Caption(Lang.T("Dock", "Dock"));
                yield return GroupOf(
                    Row(Lang.T("Esquinas", "Corners"), Segmented(
                        [(Lang.T("Poco", "Slight"), "small"), (Lang.T("Medio", "Medium"), "medium"), (Lang.T("Muy redondas", "Very round"), "large")], _config.DockCorners, value =>
                        {
                            _config.DockCorners = value;
                            _apply();
                        })),
                    Row(Lang.T("Punto de las apps abiertas", "Dot under open apps"), Segmented(
                        [(Lang.T("Blanco", "White"), "white"), (Lang.T("Negro", "Black"), "black"), (Lang.T("Automático", "Auto"), "auto")], _config.DotColor, value =>
                        {
                            _config.DotColor = value;
                            _apply();
                        }), Lang.T("Automático lo pone negro con el tema claro y blanco con el oscuro.", "Auto makes it black on the light theme and white on the dark one.")));
                yield return Caption(Lang.T("Al minimizar", "When minimizing"));
                yield return GroupOf(
                    Row(Lang.T("Animación", "Animation"), ChoiceButton(
                        [(Lang.T("Genio", "Genie"), "genie"), (Lang.T("Escala", "Scale"), "scale"), (Lang.T("Desvanecer", "Fade"), "pop"),
                         (Lang.T("Deslizar", "Glide"), "glide"), (Lang.T("Ninguna", "None"), "none")],
                        () => _config.WindowAnimation, value =>
                        {
                            _config.WindowAnimation = value;
                            _apply();
                        }), Lang.T("Cómo entran las ventanas en el Dock al minimizarlas y cómo vuelven a salir.",
                                   "How windows go into the Dock when minimized, and how they come back.")),
                    Row(Lang.T("Velocidad", "Speed"), Segmented(
                        [(Lang.T("Rápida", "Fast"), "fast"), (Lang.T("Normal", "Normal"), "normal"), (Lang.T("Lenta", "Slow"), "slow")], _config.AnimationSpeed, value =>
                        {
                            _config.AnimationSpeed = value;
                            _apply();
                        })));
                yield return Caption(Lang.T("Volumen", "Volume"));
                yield return GroupOf(
                    Row(Lang.T("Mostrar el volumen al cambiarlo", "Show the volume when it changes"), Toggle(_config.VolumeHud, on =>
                    {
                        _config.VolumeHud = on;
                        _apply();
                    }), Lang.T("Un aviso como el del Mac en lugar del de Windows, con las teclas de volumen o de cualquier otra forma.",
                               "A Mac-style overlay instead of Windows' own, with the volume keys or any other way.")));
                yield return Caption(Lang.T("Puntero", "Pointer"));
                yield return GroupOf(
                    Row(Lang.T("Agitar el ratón para encontrarlo", "Shake the mouse to find it"), Toggle(_config.ShakeToFind, on =>
                    {
                        _config.ShakeToFind = on;
                        _apply();
                    }), Lang.T("Al mover el ratón deprisa de un lado a otro, el puntero se hace grande un momento.",
                               "Moving the mouse quickly back and forth makes the pointer big for a moment.")));
                break;

            case "startup":
                yield return Caption(Lang.T("Al encender el ordenador", "When the computer starts"));
                yield return GroupOf(
                    Row(Lang.T("Abrir CleanDock automáticamente", "Open CleanDock automatically"), Toggle(AutoStart.IsOn, AutoStart.Set),
                        Lang.T("CleanDock se abre solo al encender el ordenador o al iniciar sesión, con esta copia del programa.",
                               "CleanDock opens by itself when the computer starts or you sign in, from this copy of the program.")));
                break;

            case "language":
                yield return Caption(Lang.T("Idioma de CleanDock", "CleanDock's language"));
                yield return GroupOf(
                    Row(Lang.T("Idioma", "Language"), Segmented(
                        [("Español", "es"), ("English", "en"), (Lang.T("Automático", "Auto"), "auto")], _config.Language, value =>
                        {
                            _config.Language = value;
                            _apply();
                        }), Lang.T("Automático usa el idioma de Windows: español si Windows está en español y si no, inglés.",
                                   "Auto uses Windows' language: Spanish if Windows is in Spanish, English otherwise.")));
                break;

            case "advanced":
                if (Updater.Available)
                {
                    yield return Caption(Lang.T("Actualizaciones", "Updates"));
                    yield return GroupOf(
                        Row(Lang.T("Buscar versiones nuevas", "Check for new versions"), Toggle(_config.CheckForUpdates, on =>
                        {
                            _config.CheckForUpdates = on;
                            _apply();
                        }), Lang.T("Una vez al día pregunta a GitHub por la última versión. No envía nada tuyo.", "Once a day it asks GitHub for the latest version. Nothing of yours is sent.")),
                        Row(Lang.T("Comprobar ahora", "Check now"), PushButton(Lang.T("Comprobar", "Check"), true, () => Updater.Check(manual: true))));
                }
                yield return Caption(Lang.T("Apps fijadas", "Pinned apps"));
                yield return GroupOf(
                    Row(Lang.T("Editar el archivo de configuración", "Edit the settings file"), PushButton(Lang.T("Abrir…", "Open…"), true, _editFile),
                        Lang.T("Para cambiar las apps fijadas a mano. Se abre en el Bloc de notas.", "To change the pinned apps by hand. It opens in Notepad.")),
                    Row(Lang.T("Aplicar los cambios del archivo", "Apply the file's changes"), PushButton(Lang.T("Recargar", "Reload"), true, () =>
                    {
                        Close();
                        _reload();
                    })));
                yield return new TextBlock
                {
                    Text = $"CleanDock {Version} · " + Lang.T("Un dock y una barra de menú para Windows", "A dock and menu bar for Windows"),
                    Foreground = Dim,
                    FontFamily = TextFont,
                    FontSize = 12,
                    Margin = new Thickness(4, 4, 0, 0),
                };
                break;
        }
    }

    /// <summary>A small screen with a menu button at each corner, like the Mac's hot corners sheet.</summary>
    private FrameworkElement CornersPicture()
    {
        var grid = new Grid { Margin = new Thickness(10, 16, 10, 16) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // The screen: a wallpaper, a menu bar and a dock.
        var wallpaper = new LinearGradientBrush(Color.FromRgb(0x3B, 0x5B, 0xDB), Color.FromRgb(0xC0, 0x4E, 0xB8), 35);
        var screen = new Grid { Width = 150, Height = 96 };
        screen.Children.Add(new Border { CornerRadius = new CornerRadius(6), Background = wallpaper, BorderBrush = Line, BorderThickness = new Thickness(3) });
        screen.Children.Add(new Border { Height = 7, Margin = new Thickness(3, 3, 3, 0), VerticalAlignment = VerticalAlignment.Top, CornerRadius = new CornerRadius(3, 3, 0, 0), Background = new SolidColorBrush(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF)) });
        screen.Children.Add(new Border { Width = 60, Height = 10, Margin = new Thickness(0, 0, 0, 7), VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF)) });
        Grid.SetColumn(screen, 1);
        Grid.SetRowSpan(screen, 2);
        grid.Children.Add(screen);

        foreach (var corner in HotCornerSettings.Corners)
        {
            var button = CornerButton(corner);
            var left = corner.EndsWith("Left");
            button.HorizontalAlignment = left ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            button.VerticalAlignment = corner.StartsWith("top") ? VerticalAlignment.Top : VerticalAlignment.Bottom;
            button.Margin = new Thickness(left ? 0 : 12, 0, left ? 12 : 0, 0);
            Grid.SetColumn(button, left ? 0 : 2);
            Grid.SetRow(button, corner.StartsWith("top") ? 0 : 1);
            grid.Children.Add(button);
        }
        return grid;
    }

    /// <summary>The corner's action, opening a menu of the others.</summary>
    private FrameworkElement CornerButton(string corner)
    {
        var text = new TextBlock { Foreground = Text, FontFamily = TextFont, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 150 };
        var arrow = new TextBlock { Text = "\uE70D", FontFamily = IconFont, FontSize = 9, Foreground = Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 1, 0, 0) };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(text);
        row.Children.Add(arrow);
        var button = new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = ControlOff,
            Padding = new Thickness(10, 4, 8, 5),
            Cursor = Cursors.Hand,
            Child = row,
        };
        void Show() => text.Text = HotCornerSettings.ActionName(_config.HotCorners.For(corner));
        Show();
        button.MouseLeftButtonUp += (_, _) =>
        {
            var scale = Screens.Scale;
            var origin = button.PointToScreen(new Point(0, 0));
            var anchor = new Rect(origin.X / scale, origin.Y / scale, button.ActualWidth, button.ActualHeight);
            var current = _config.HotCorners.For(corner);
            DockMenu.Show(HotCornerSettings.Actions.Select(action => new MenuEntry(HotCornerSettings.ActionName(action), () =>
            {
                _config.HotCorners.Set(corner, action);
                Show();
                _apply();
            }) { IsChecked = action == current }).ToList(), anchor, below: true, alignLeft: true);
        };
        return button;
    }

    /// <summary>Where screenshots go: a button that opens the choices, "Other folder…" among them.</summary>
    private FrameworkElement SaveToButton()
    {
        var text = new TextBlock { Foreground = Text, FontFamily = TextFont, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 150 };
        var arrow = new TextBlock { Text = "\uE70D", FontFamily = IconFont, FontSize = 9, Foreground = Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 1, 0, 0) };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(text);
        row.Children.Add(arrow);
        var button = new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = ControlOff,
            Padding = new Thickness(10, 4, 8, 5),
            Cursor = Cursors.Hand,
            Child = row,
        };
        void Show() => text.Text = Screenshot.FolderName(_config.ScreenshotSaveTo);
        Show();
        void Set(string value)
        {
            _config.ScreenshotSaveTo = value;
            Show();
            _apply();
        }
        button.MouseLeftButtonUp += (_, _) =>
        {
            var scale = Screens.Scale;
            var origin = button.PointToScreen(new Point(0, 0));
            var anchor = new Rect(origin.X / scale, origin.Y / scale, button.ActualWidth, button.ActualHeight);
            string[] places = ["desktop", "documents", "pictures", "clipboard"];
            var entries = places.Select(place => new MenuEntry(Screenshot.FolderName(place), () => Set(place)) { IsChecked = _config.ScreenshotSaveTo == place }).ToList();
            if (!places.Contains(_config.ScreenshotSaveTo))
                entries.Add(new MenuEntry(Screenshot.FolderName(_config.ScreenshotSaveTo), () => { }) { IsChecked = true });
            entries.Add(MenuEntry.Separator());
            entries.Add(new MenuEntry(Lang.T("Otra carpeta…", "Other folder…"), () =>
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog { Title = Lang.T("Elige dónde guardar las capturas", "Choose where screenshots go") };
                if (dialog.ShowDialog(this) == true) Set(dialog.FolderName);
            }));
            DockMenu.Show(entries, anchor, below: true, alignLeft: true);
        };
        return button;
    }

    /// <summary>A button showing the current choice; a click opens a menu with all of them.</summary>
    private FrameworkElement ChoiceButton((string Label, string Value)[] choices, Func<string> current, Action<string> set)
    {
        var text = new TextBlock { Foreground = Text, FontFamily = TextFont, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 150 };
        var arrow = new TextBlock { Text = "\uE70D", FontFamily = IconFont, FontSize = 9, Foreground = Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 1, 0, 0) };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(text);
        row.Children.Add(arrow);
        var button = new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = ControlOff,
            Padding = new Thickness(10, 4, 8, 5),
            Cursor = Cursors.Hand,
            Child = row,
        };
        void Show() => text.Text = choices.FirstOrDefault(c => c.Value == current()).Label ?? choices[0].Label;
        Show();
        button.MouseLeftButtonUp += (_, _) =>
        {
            var scale = Screens.Scale;
            var origin = button.PointToScreen(new Point(0, 0));
            var anchor = new Rect(origin.X / scale, origin.Y / scale, button.ActualWidth, button.ActualHeight);
            var entries = choices.Select(c => new MenuEntry(c.Label, () =>
            {
                set(c.Value);
                Show();
            }) { IsChecked = current() == c.Value }).ToList();
            DockMenu.Show(entries, anchor, below: true, alignLeft: true);
        };
        return button;
    }

    /// <summary>Picks a folder and adds it as a stack (once: the same folder twice is one stack).</summary>
    private void AddStack()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = Lang.T("Elige una carpeta para el Dock", "Choose a folder for the Dock") };
        if (dialog.ShowDialog(this) != true) return;
        var path = dialog.FolderName;
        if (_config.Stacks.Any(s => string.Equals(s.FullPath, path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))) return;
        _config.Stacks.Add(new StackFolder { Path = path });
        _apply();
        Build();
    }

    private static string Version =>
        typeof(SettingsWindow).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "";

    /// <summary>A small heading above a group, so each page reads in clear parts.</summary>
    private static FrameworkElement Caption(string text) => new TextBlock
    {
        Text = text,
        Foreground = Dim,
        FontFamily = TextFont,
        FontSize = 12,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(4, 0, 0, 6),
    };

    private void ApplySoon()
    {
        _applySoon.Stop();
        _applySoon.Start();
    }

    // ---------------------------------------------------------------- Building blocks

    /// <summary>A rounded group of rows with thin lines between them, like the Mac's.</summary>
    private static FrameworkElement GroupOf(params FrameworkElement[] rows)
    {
        var stack = new StackPanel();
        for (var i = 0; i < rows.Length; i++)
        {
            if (i > 0) stack.Children.Add(new Border { Height = 1, Background = Line, Margin = new Thickness(14, 0, 14, 0) });
            stack.Children.Add(rows[i]);
        }
        return new Border
        {
            Background = Group,
            CornerRadius = new CornerRadius(8),
            BorderBrush = Line,
            BorderThickness = new Thickness(Theme.IsLight ? 1 : 0),
            Margin = new Thickness(0, 0, 0, 16),
            Child = stack,
        };
    }

    /// <summary>One option: its name (and a dim note under it) on the left, its control on the right.</summary>
    private static FrameworkElement Row(string label, FrameworkElement control, string? note = null)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = label, Foreground = Text, FontFamily = TextFont, FontSize = 13, TextWrapping = TextWrapping.Wrap });
        if (note is not null)
            text.Children.Add(new TextBlock { Text = note, Foreground = Dim, FontFamily = TextFont, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });

        var grid = new Grid { Margin = new Thickness(14, 10, 14, 10), MinHeight = 26 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(text);
        control.VerticalAlignment = VerticalAlignment.Center;
        control.Margin = new Thickness(16, 0, 0, 0);
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return grid;
    }

    /// <summary>A slider between two dim words, its value from 0 to 1.</summary>
    private static FrameworkElement SliderRow(double value, string low, string high, Action<double> changed)
    {
        var slider = new VolumeSlider(Math.Clamp(value, 0, 1), width: 200);
        slider.ValueChanged += changed;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Small(low, new Thickness(0, 0, 8, 0)));
        row.Children.Add(slider);
        row.Children.Add(Small(high, new Thickness(8, 0, 0, 0)));
        return row;
    }

    private static TextBlock Small(string text, Thickness margin) => new()
    {
        Text = text,
        Foreground = Dim,
        FontFamily = TextFont,
        FontSize = 11.5,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = margin,
    };

    /// <summary>A Mac-style switch: blue and to the right when on.</summary>
    private static FrameworkElement Toggle(bool on, Action<bool> changed)
    {
        var knob = new Ellipse { Width = 18, Height = 18, Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left };
        knob.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 3, ShadowDepth = 0.5, Opacity = 0.3 };
        var track = new Border
        {
            Width = 38,
            Height = 22,
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(2),
            Child = knob,
            Cursor = Cursors.Hand,
        };
        void Show()
        {
            track.Background = on ? Accent : ControlOff;
            knob.Margin = new Thickness(on ? 16 : 0, 0, 0, 0);
        }
        Show();
        track.MouseLeftButtonUp += (_, _) =>
        {
            on = !on;
            Show();
            changed(on);
        };
        return track;
    }

    /// <summary>A few choices side by side; the chosen one is lit.</summary>
    private static FrameworkElement Segmented((string Label, string Value)[] choices, string current, Action<string> changed)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var host = new Border { CornerRadius = new CornerRadius(7), Background = ControlOff, Padding = new Thickness(2), Child = row };
        var buttons = new List<(Border Box, TextBlock Text, string Value)>();
        void Show()
        {
            foreach (var (box, text, value) in buttons)
            {
                box.Background = value == current ? Accent : Brushes.Transparent;
                text.Foreground = value == current ? Brushes.White : Text;
            }
        }
        foreach (var (label, value) in choices)
        {
            var text = new TextBlock { Text = label, FontFamily = TextFont, FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center };
            var box = new Border { Child = text, Padding = new Thickness(12, 3, 12, 4), CornerRadius = new CornerRadius(5), Cursor = Cursors.Hand };
            box.MouseLeftButtonUp += (_, _) =>
            {
                if (current == value) return;
                current = value;
                Show();
                changed(value);
            };
            buttons.Add((box, text, value));
            row.Children.Add(box);
        }
        Show();
        return host;
    }

    private static FrameworkElement PushButton(string label, bool enabled, Action click)
    {
        var button = new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = ControlOff,
            Padding = new Thickness(12, 4, 12, 5),
            Opacity = enabled ? 1 : 0.45,
            Cursor = enabled ? Cursors.Hand : Cursors.Arrow,
            Child = new TextBlock { Text = label, Foreground = Text, FontFamily = TextFont, FontSize = 12.5 },
        };
        if (enabled) button.MouseLeftButtonUp += (_, _) => click();
        return button;
    }
}
