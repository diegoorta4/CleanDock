# CleanDock

**English** · [Español](#español)

A macOS-style dock and menu bar for Windows 11, made with .NET 10 and WPF.

**[Website](https://diegoorta4.github.io/CleanDock/) · [Download CleanDock.exe](https://github.com/diegoorta4/CleanDock/releases/latest/download/CleanDock.exe)**: one file, nothing to install.

## Screenshots

<table>
  <tr>
    <td width="50%" align="center"><img src="capturas/mission-control.jpg" alt="Mission Control with Windows + Tab"><br><sub>Mission Control with Windows + Tab</sub></td>
    <td width="50%" align="center"><img src="capturas/dock-left.jpg" alt="The dock on the left (or right, or bottom)"><br><sub>The dock on the left (or right, or bottom)</sub></td>
  </tr>
  <tr>
    <td width="50%" align="center"><img src="capturas/stacks.jpg" alt="Stacks: a folder's files fan out from the dock"><br><sub>Stacks: a folder's files fan out from the dock</sub></td>
    <td width="50%" align="center"><img src="capturas/quick-look.jpg" alt="Quick Look: press Space in File Explorer"><br><sub>Quick Look: press Space in File Explorer</sub></td>
  </tr>
  <tr>
    <td width="50%" align="center"><img src="capturas/hot-corners.jpg" alt="Hot Corners: pick what each corner does"><br><sub>Hot Corners: pick what each corner does</sub></td>
    <td width="50%" align="center"><img src="capturas/volume.jpg" alt="The Mac-style volume overlay"><br><sub>The Mac-style volume overlay</sub></td>
  </tr>
</table>

<p align="center"><img src="capturas/calendar.png" alt="The calendar and clock under the menu bar's date" width="560"><br><sub>The calendar and clock under the menu bar's date</sub></p>

## Features

- **Dock** at the bottom, left or right of the screen, on frosted glass with rounded corners (slight, medium or very round), and a white, black or automatic dot under open apps.
  - Pinned apps, plus the apps that are open, each with a dot underneath.
  - Click an open app to bring all its windows to the front; click again to minimize them.
  - Magnification under the mouse, icons that bounce while an app opens and grow or shrink as apps come and go.
  - The genie effect when windows minimize or come back, also with the window's own minimize button, drawn by the graphics card; or Scale, Fade, Glide or no animation, at three speeds (Settings › Appearance).
  - Optional auto-hide with a smooth slide, and the option to keep the dock in sight on the desktop, screen by screen.
  - An optional separator line before the Trash, like on a Mac.
  - Drag icons to reorder them; drop an open app to keep it in the dock, or pull an icon out to remove it (in a puff).
  - Live window thumbnails when you click an app with two or more windows open, each with a red dot to close it.
  - A Trash at the end, so the desktop can stay clean: drop files on it to send them to the Recycle Bin (with a little hop and a crumple sound you can turn off). Settings can also hide the Recycle Bin from the desktop.
  - When a window asks for attention, its icon bounces until you look at it.
  - With several displays, a dock and a menu bar on each one, with the same settings; auto-hide brings out the dock of the display the mouse is on.
- **Volume overlay** like the Mac's: a frosted square with 16 steps whenever the volume changes, in place of the Windows pop-up.
- **Menu bar** at the top: the app in front, Wi-Fi, a volume slider, battery, search, the date and time, and a system menu (sleep, restart, shut down, lock). It can stay on the desktop only, under your windows. Click the date for a calendar with a Mac-style clock; with an app full screen, push the pointer against the top edge and the bar slides down. An eject button appears while a USB stick, card or external disk is plugged in, and there's a quick note and a pomodoro timer always at hand. Control Center can keep the PC awake, and shaking the mouse makes the pointer big so you can find it.
- **Control Centre** in the menu bar: Wi-Fi and Bluetooth switches, dark mode, screenshot, cast, the screen's brightness (when the screen allows it), the volume, and what's playing with its buttons.
- **Force Quit** from the logo menu or with Ctrl+Alt+Esc: the open apps, with the ones not responding marked, to end one at once.
- **Spotlight** with Alt+Space or the menu bar's magnifier: apps, Windows settings, files and folders from the search index, quick sums and a web search, as you type. Ctrl+4 shows your clipboard history (kept only in memory) and pastes from it.
- **Stacks**: folders next to the Trash (add them in Settings › Stacks). Click one and its files fan out or open in a grid, newest first; click a file to open it or drag it out.
- **Hot Corners**: push the pointer into a screen corner to open Mission Control, show the desktop, open Launchpad or Spotlight, show notifications, open the quick note, turn the display off or lock the screen (Settings › Hot Corners).
- **Quick Look**: select a file in File Explorer and press Space to preview it large (photos, PDFs, video, music, text); the arrow keys move to the next one.
- **Desktop widgets**: clock, calendar, weather, what's playing, system (CPU, memory, disk, battery) and notes, on the desktop under your windows. Right-click the desktop › Edit Widgets… to add them; drag to move, right-click to resize or remove.
- **Screenshots** like the Mac: Shift+Windows+3 (screen), 4 (area, or Space for a window) and 5 (a toolbar with a timer and options); add Ctrl to copy instead. A floating thumbnail lets you open, drag or delete the picture.
- **Desktop stacks**: right-click the desktop › Use Stacks to gather your files into piles by kind or date, without moving them. The desktop menu also has New Folder, Change Wallpaper and Windows' full menu. An option hides everything on the desktop (icons, stacks and widgets) with one click on an empty spot; another click brings it back.
- **Updates**: once a day CleanDock asks GitHub whether there is a new version and offers to install it; it closes and opens again by itself (Settings › Advanced). The Store version is updated by the Store.
- **Menus** in a Mac-like style: right-click an app to pick one of its windows, keep it in the dock, show it in Explorer, open a new window or close it.
- **Launchpad** with the Windows key: every installed app in pages, with a search box (it ignores accents) and a right-click menu to keep an app in the dock, hide it or uninstall it. Drag icons to rearrange them, or drop one app onto another to make a folder. Windows shortcuts such as Win+E still work.
- **Mission Control** with Windows + Tab: every open window spread out on its screen as a live thumbnail; click one to bring it forward.
- **Settings window**: size, magnification, position, light, dark or automatic theme, transparency and blur, opening CleanDock when Windows starts, and the language.
- **Hides the Windows taskbar** (optional), and always gives it back, even if CleanDock is closed from Task Manager.

CleanDock speaks English and Spanish. It follows the language of Windows, and you can change it in **Settings › Language**.

## Build and run

Needs Windows 11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```
dotnet build CleanDock.slnx
dotnet run --project src/CleanDock
```

To quit, right-click the edge of the dock and choose **Quit CleanDock**. Settings live in `%AppData%\CleanDock\config.json` and can be changed from **CleanDock Settings…** in the same menu.

The website is in `docs/` and is served with GitHub Pages.

CleanDock is an original app. It is inspired by the macOS dock but uses no Apple code, icons, fonts or images. macOS is a trademark of Apple Inc.

---

# Español

[English](#cleandock) · **Español**

Un dock y una barra de menú al estilo del Mac para Windows 11, hecho con .NET 10 y WPF.

**[Página web](https://diegoorta4.github.io/CleanDock/es/) · [Descargar CleanDock.exe](https://github.com/diegoorta4/CleanDock/releases/latest/download/CleanDock.exe)**: un solo archivo, sin instalar nada.

## Qué hace

- **Dock** abajo, a la izquierda o a la derecha, con cristal difuminado y esquinas redondeadas (poco, medio o muy redondas), y un punto blanco, negro o automático bajo las apps abiertas.
  - Apps fijadas y apps abiertas, cada una con un punto debajo.
  - Clic en una app abierta para traer al frente todas sus ventanas; otro clic para minimizarlas.
  - Efecto lupa al pasar el ratón, iconos que rebotan mientras se abre una app y que crecen o se encogen al entrar y salir.
  - Efecto genio al minimizar y restaurar ventanas, también con el botón de minimizar de la propia ventana, dibujado por la tarjeta gráfica; o Escala, Desvanecer, Deslizar o ninguna, a tres velocidades (Configuración › Apariencia).
  - Ocultar automáticamente (opcional), con un deslizamiento suave, y la opción de que se quede a la vista en el escritorio, pantalla por pantalla.
  - Una línea separadora opcional antes de la papelera, como en el Mac.
  - Arrastra los iconos para ordenarlos; suelta una app abierta para fijarla en el Dock, o saca un icono para quitarlo (con una nubecita).
  - Miniaturas en directo de las ventanas al pulsar una app con dos o más abiertas, cada una con un punto rojo para cerrarla.
  - Una papelera al final, para dejar el escritorio limpio: suelta archivos encima para mandarlos a la papelera (con un saltito y un sonido de papel arrugado que se puede quitar). La configuración también puede ocultar la papelera del escritorio.
  - Cuando una ventana pide atención, su icono rebota hasta que la miras.
  - Con varias pantallas, un dock y una barra de menú en cada una, con la misma configuración; al ocultarse, sale el dock de la pantalla donde está el ratón.
- **Aviso de volumen** como el del Mac: un cuadrado de cristal con 16 pasos cada vez que cambia el volumen, en lugar del aviso de Windows.
- **Barra de menú** arriba: la app de delante, el wifi, un deslizador de volumen, la batería, el buscador, la fecha y la hora, y un menú del sistema (suspender, reiniciar, apagar, bloquear). Puede quedarse solo en el escritorio, bajo las ventanas. Pulsa la fecha para ver un calendario con un reloj como el del Mac; con una app a pantalla completa, lleva el ratón al borde de arriba y la barra baja. Con un USB, una tarjeta o un disco externo conectado sale un botón para expulsarlo, y hay una nota rápida y un temporizador pomodoro siempre a mano. El Centro de control puede mantener el PC despierto, y al agitar el ratón el puntero se hace grande para encontrarlo.
- **Centro de control** en la barra de menú: interruptores de wifi y Bluetooth, modo oscuro, captura, proyectar, el brillo de la pantalla (si la pantalla lo permite), el volumen y lo que suena, con sus botones.
- **Forzar salida** desde el menú del logo o con Ctrl+Alt+Esc: las apps abiertas, con las que no responden marcadas, para cerrar una al momento.
- **Spotlight** con Alt+Espacio o la lupa de la barra de menú: apps, ajustes de Windows, archivos y carpetas del índice de búsqueda, cuentas rápidas y búsqueda en la web, mientras escribes. Ctrl+4 enseña el historial del portapapeles (solo en memoria) y pega desde ahí.
- **Carpetas rápidas**: carpetas junto a la papelera (se añaden en Configuración › Carpetas rápidas). Al pulsar una, sus archivos salen en abanico o en cuadrícula, los más nuevos primero; clic para abrir un archivo o arrástralo fuera.
- **Esquinas activas**: lleva el ratón a una esquina para abrir Mission Control, ver el escritorio, abrir el Launchpad o Spotlight, ver las notificaciones, abrir la nota rápida, apagar la pantalla o bloquearla (Configuración › Esquinas activas).
- **Vista rápida**: selecciona un archivo en el Explorador y pulsa Espacio para verlo en grande (fotos, PDF, vídeo, música, texto); con las flechas pasas al siguiente.
- **Widgets en el escritorio**: reloj, calendario, el tiempo, lo que suena, sistema (CPU, memoria, disco, batería) y notas, en el escritorio bajo las ventanas. Clic derecho en el escritorio › Editar widgets… para añadirlos; arrástralos para moverlos y con clic derecho cambias su tamaño o los quitas.
- **Capturas de pantalla** como en el Mac: Mayús+Windows+3 (pantalla), 4 (zona, o Espacio para una ventana) y 5 (una barra con temporizador y opciones); con Ctrl, al portapapeles. Una miniatura flotante deja abrir, arrastrar o borrar la imagen.
- **Apilar el escritorio**: clic derecho en el escritorio › Apilar junta tus archivos en montones por clase o por fecha, sin moverlos. El menú del escritorio también tiene Nueva carpeta, Cambiar fondo y el menú completo de Windows. Una opción oculta todo lo del escritorio (iconos, pilas y widgets) con un clic en un hueco; otro clic lo devuelve.
- **Actualizaciones**: una vez al día CleanDock pregunta a GitHub si hay una versión nueva y te ofrece instalarla; se cierra y se vuelve a abrir solo (Configuración › Avanzado). La versión de la Store la actualiza la Store.
- **Menús** al estilo del Mac: clic derecho en una app para elegir una de sus ventanas, mantenerla en el Dock, mostrarla en el Explorador, abrir otra ventana o salir.
- **Launchpad** con la tecla Windows: todas las apps instaladas por páginas, con buscador (no distingue acentos) y un menú con clic derecho para mantener una app en el Dock, ocultarla o desinstalarla. Arrastra los iconos para ordenarlos, o suelta una app sobre otra para hacer una carpeta. Los atajos de Windows, como Win+E, siguen funcionando.
- **Mission Control** con Windows + Tab: todas las ventanas abiertas repartidas por su pantalla en miniatura y en directo; pulsa una para traerla delante.
- **Ventana de configuración**: tamaño, lupa, posición, tema claro, oscuro o automático, transparencia y difuminado, abrir CleanDock al iniciar Windows y el idioma.
- **Oculta la barra de tareas de Windows** (opcional) y siempre la devuelve, aunque CleanDock se cierre desde el Administrador de tareas.

CleanDock está en español y en inglés. Sigue el idioma de Windows y se puede cambiar en **Configuración › Idioma**.

## Capturas

<table>
  <tr>
    <td width="50%" align="center"><img src="capturas/mission-control.jpg" alt="Mission Control con Windows + Tab"><br><sub>Mission Control con Windows + Tab</sub></td>
    <td width="50%" align="center"><img src="capturas/dock-left.jpg" alt="El dock a la izquierda (o a la derecha, o abajo)"><br><sub>El dock a la izquierda (o a la derecha, o abajo)</sub></td>
  </tr>
  <tr>
    <td width="50%" align="center"><img src="capturas/stacks.jpg" alt="Carpetas rápidas: los archivos salen en abanico"><br><sub>Carpetas rápidas: los archivos salen en abanico</sub></td>
    <td width="50%" align="center"><img src="capturas/quick-look.jpg" alt="Vista rápida: pulsa Espacio en el Explorador"><br><sub>Vista rápida: pulsa Espacio en el Explorador</sub></td>
  </tr>
  <tr>
    <td width="50%" align="center"><img src="capturas/hot-corners.jpg" alt="Esquinas activas: elige qué hace cada esquina"><br><sub>Esquinas activas: elige qué hace cada esquina</sub></td>
    <td width="50%" align="center"><img src="capturas/volume.jpg" alt="El aviso de volumen como en el Mac"><br><sub>El aviso de volumen como en el Mac</sub></td>
  </tr>
</table>

<p align="center"><img src="capturas/calendar.png" alt="El calendario y el reloj al pulsar la fecha" width="560"><br><sub>El calendario y el reloj al pulsar la fecha</sub></p>

## Compilar y abrir

Hace falta Windows 11 y el [SDK de .NET 10](https://dotnet.microsoft.com/download).

```
dotnet build CleanDock.slnx
dotnet run --project src/CleanDock
```

Para salir, clic derecho en el borde del dock y **Salir de CleanDock**. La configuración está en `%AppData%\CleanDock\config.json` y se cambia desde **Configuración de CleanDock…**, en el mismo menú.

La página web está en `docs/` y se sirve con GitHub Pages.

CleanDock es una app propia. Se inspira en el dock de macOS, pero no usa código, iconos, fuentes ni imágenes de Apple. macOS es una marca de Apple Inc.
