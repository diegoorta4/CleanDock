# CDock (Clear Dock)

**English** · [Español](#español)

A Mac-style dock and Launchpad for Windows 11, made with .NET 10 and WPF.

![The dock](capturas/dock-fase-1.png)

![Launchpad](capturas/launchpad.png)

## Features

- **Dock** at the bottom of the screen, on frosted glass with rounded corners.
  - Pinned apps, plus the apps that are open, each with a dot underneath.
  - Click an open app to bring all its windows to the front; click again to minimize them.
  - Magnification when the mouse moves over the icons.
  - Optional auto-hide with a smooth slide.
  - Live window thumbnails when an app has two or more windows open.
- **Menus** in a Mac-like style: right-click an app to pick one of its windows, keep it in the dock, show it in Explorer, open a new window or quit it.
- **Launchpad** with the Windows key: every installed app in pages, with a search box (it ignores accents), magnification on hover, and a right-click menu to keep an app in the dock or hide it from the Launchpad. Windows shortcuts such as Win+E still work.
- **Hides the Windows taskbar** (optional), and gives it back when CDock closes.

![Launchpad search](capturas/launchpad-busqueda.png)

## Requirements

- Windows 11
- [.NET 10 SDK](https://dotnet.microsoft.com/download) to build it

## Build and run

```
dotnet build CDock.slnx
dotnet run --project src/CDock
```

To quit, right-click the edge of the dock and choose **Dock › Salir de CDock**.

## Settings

Settings live in `%AppData%\CDock\config.json`: icon size, magnification, auto-hide, hiding the taskbar, the Windows key opening the Launchpad, pinned apps and apps hidden from the Launchpad. You can also change most of them from the dock's right-click menu.

## Status

Work in progress. Next up: a menu bar at the top of the screen with the clock, Wi-Fi, volume and battery.

CDock is an original app. It is inspired by the macOS dock but uses no Apple code, icons, fonts or images.

---

# Español

[English](#cdock-clear-dock) · **Español**

Un dock y un Launchpad al estilo del Mac para Windows 11, hecho con .NET 10 y WPF.

## Qué hace

- **Dock** abajo, con cristal difuminado y esquinas redondeadas.
  - Apps fijadas y apps abiertas, cada una con un punto debajo.
  - Clic en una app abierta para traer al frente todas sus ventanas; otro clic para minimizarlas.
  - Efecto lupa al pasar el ratón por los iconos.
  - Ocultar automáticamente (opcional), con un deslizamiento suave.
  - Miniaturas en directo de las ventanas cuando una app tiene dos o más abiertas.
- **Menús** al estilo del Mac: clic derecho en una app para elegir una de sus ventanas, mantenerla en el Dock, mostrarla en el Explorador, abrir otra ventana o salir.
- **Launchpad** con la tecla Windows: todas las apps instaladas por páginas, con buscador (no distingue acentos), efecto lupa al pasar el ratón y un menú con clic derecho para mantener una app en el Dock u ocultarla del Launchpad. Los atajos de Windows, como Win+E, siguen funcionando.
- **Oculta la barra de tareas de Windows** (opcional) y la devuelve al cerrar CDock.

## Requisitos

- Windows 11
- [SDK de .NET 10](https://dotnet.microsoft.com/download) para compilarlo

## Compilar y abrir

```
dotnet build CDock.slnx
dotnet run --project src/CDock
```

Para salir, clic derecho en el borde del dock y **Dock › Salir de CDock**.

## Configuración

La configuración está en `%AppData%\CDock\config.json`: tamaño de los iconos, lupa, ocultar automáticamente, ocultar la barra de Windows, abrir el Launchpad con la tecla Windows, apps fijadas y apps ocultas del Launchpad. Casi todo se puede cambiar también desde el menú del clic derecho del dock.

## Estado

En desarrollo. Lo siguiente: una barra de menú arriba con el reloj, el wifi, el volumen y la batería.

CDock es una app propia. Se inspira en el dock de macOS, pero no usa código, iconos, fuentes ni imágenes de Apple.
