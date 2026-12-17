# CDock (Clear Dock)

App para Windows que le da un aire parecido al del Mac: un dock abajo y una barra de menú arriba. Hermana de CLauncher (`IA/CLauncher`), el lanzador minimalista para Android.

Estado (17/12/2026): fases 0 y 1 hechas, probadas por Diego y subidas a GitHub (apps abiertas con punto, traer o minimizar, lupa, menú por app, ocultar automáticamente), más el Launchpad con la tecla Windows (adelantado de la fase 5) y un README en inglés y español. Siguiente: fase 2, la barra de arriba.

## Cómo está hecho

- .NET 10 + WPF. Solución `CDock.slnx`, proyecto en `src/CDock`. Compilar: `dotnet build CDock.slnx`.
- `MainWindow`: ventana transparente a todo el ancho de abajo (los píxeles transparentes dejan pasar los clics), siempre encima, sin foco al pulsar ni entrada en Alt+Tab (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE). Iconos centrados; hueco arriba para la lupa. Refresca las ventanas cada 600 ms y solo redibuja si cambia algo. Lupa y ocultar automáticamente se animan con `CompositionTarget.Rendering`; el deslizamiento va por tiempo (unos 300 ms, suave al empezar y al acabar) y mueve iconos y cristal a la vez con `DeferWindowPos`, para que no se desfasen. Clic en una app abierta: trae al frente todas sus ventanas (o las minimiza si ya está delante). Sin etiqueta con el nombre al pasar el ratón (Diego no la quiere). Temporizadores con prioridad `Normal`: con la de por defecto, una animación que no paraba los dejaba sin ejecutar y el dock se quedaba congelado. La lupa calcula distancias desde las posiciones sin ampliar (medir los iconos en movimiento hacía que no se parara nunca). Un tic de 50 ms mira dónde está de verdad el cursor (los eventos del ratón se pierden al moverse las ventanas).
- `WindowPreview`: al dejar el ratón en una app con 2 o más ventanas salen miniaturas en directo (`DwmRegisterThumbnail`) con su título; clic para ir a esa. Las minimizadas muestran el icono. Se cierran al salir del icono y de las miniaturas.
- `DockMenu`: menú propio estilo Mac (cristal oscuro difuminado, esquinas redondeadas, resaltado azul, submenús al pasar el ratón). No usar `ContextMenu` de WPF: como las ventanas de CDock nunca cogen el foco, no se cerraba al pulsar fuera. Este se cierra con ganchos de ratón y teclado de bajo nivel (clic fuera o Esc). Menú de app: sus ventanas por título (✓ en la de delante) para elegir una, «Opciones ›» (Mantener en el Dock, Mostrar en el Explorador), «Nueva ventana»/«Abrir», «Salir». Submenú «Dock ›» al final del menú de cada app, y también con clic derecho en los bordes del dock: ocultar automáticamente, ampliación, ocultar la barra de Windows, editar, recargar, salir.
- `WindowPreview` (reglas de cierre): se cierra en cuanto el ratón no está encima de las miniaturas; antes de entrar en ellas aguanta solo sobre su icono o en el hueco entre icono y miniaturas. Si se cierra estando aún sobre el icono, no se vuelve a abrir hasta salir de él.
- `Launchpad` (elegido por Diego el 17/12/2026 frente a un buscador tipo Spotlight): pantalla completa con cristal difuminado, buscador arriba (sin acentos ni mayúsculas), páginas de 7×5 iconos con puntos, rueda/flechas para pasar página, Intro abre el primero. Se cierra con Esc, clic en vacío, al perder el foco, con la tecla Windows o al abrir una app. Clic derecho en un icono: Abrir, Mantener en el Dock, Ocultar del Launchpad (`hiddenApps` en la config). También en el menú «Dock ›».
- `WinKey`: gancho de teclado; la tecla Windows sola abre el Launchpad (pulsa la tecla libre 0xE8 antes de soltarla para que no salga Inicio). Win+atajo sigue funcionando. Ignora teclas simuladas, así que solo se puede probar a mano. Opción `launchpadOnWinKey`.
- `AppCatalog`: apps de la carpeta «shell:AppsFolder» (`SHGetKnownFolderItem`), filtrando herramientas del sistema, desinstaladores, manuales y similares. Iconos en caché, precargados en segundo plano al arrancar.
- Animaciones de Mac (17/12/2026): al abrir una app fijada que no está abierta, su icono rebota hasta que sale su ventana (máx. 8 s). `Genie`: efecto «genio» al minimizar y restaurar desde el dock (clic, menú o miniatura). Una sola ventana superpuesta, creada al arrancar y oculta cuando no se usa. **No** es «layered»: se hace transparente con `DwmExtendFrameIntoClientArea(-1)` para que la dibuje la tarjeta gráfica (la «layered» a pantalla completa iba a tirones). Queda justo bajo el cristal del dock. Dibuja una foto de la ventana (`PrintWindow` con `PW_RENDERFULLCONTENT`) en 160 franjas con recorte. La animación de Windows se apaga solo durante la llamada (`SPI_SETANIMATION` sin guardar). Restaurar: si se puede, la ventana se restaura al momento pero transparente (`WS_EX_LAYERED` con alfa 0), se le hace una foto nueva y se vuelve visible al acabar. Las apps WPF (y las de administrador) no dejan cambiar ese estilo desde fuera; entonces se usa la foto de cuando se minimizó (o el icono de la app) y la ventana se restaura al final. El gancho `EVENT_SYSTEM_MINIMIZESTART` también hace la foto al minimizar desde la propia ventana, pero nunca de una ya minimizada (era el fallo de «a veces sí, a veces no»: sobrescribía la foto buena con una barra de título fuera de pantalla). Las ventanas que se quedan transparentes se devuelven al salir o si CDock falla (`App.RestoreDesktop`).
- `AppWindows`: las ventanas abiertas con reglas parecidas a las de la barra de tareas (visibles, sin dueño, no «tool», no ocultas por DWM, con título). Identifica la app por su id de la Store (`GetApplicationUserModelId`; para las de `ApplicationFrameHost`, el id de la ventana) o por la ruta del .exe.
- `DockItems`: junta fijadas y abiertas. Una fijada casa con una abierta por id de app (`shell:AppsFolder\<id>`) o por ruta del .exe (los .lnk se resuelven). Las abiertas no fijadas van tras una rayita, en el orden en que aparecieron.
- `DockConfig`: `%AppData%\CDock\config.json`: tamaño de icono, `magnification` (1.6), `autoHide`, `hideTaskbar` y apps fijadas (nombre, ruta, argumentos; admite variables de entorno, .lnk y `shell:AppsFolder\<id>`). Se crea con Explorador, Edge y el Bloc de notas de la Store.
- `Shell`: iconos (`IShellItemImageFactory`, siempre a 256 px), nombres de apps de la Store y destino de los .lnk. Windows los da con alfa **sin premultiplicar** (`Bgra32`, no `Pbgra32`); con el formato equivocado los bordes salían sucios.
- `Native.MakeFrostedGlass` (lo usan `GlassWindow` y `DockMenu`) y `GlassWindow`: el cristal es una ventana aparte detrás de la de los iconos (la de iconos es «owned», así queda encima, y tiene hueco arriba para que crezcan). Probado en Windows 11: el difuminado que funciona es el acento «blur behind» (`SetWindowCompositionAttribute`, 3); Mica y el acrílico del sistema se vuelven sólidos en ventanas inactivas. El acento ignora `SetWindowRgn`, así que las esquinas salen del redondeo de Windows 11 (`DWMWA_WINDOW_CORNER_PREFERENCE`), con un radio fijo de 8 px, y eso exige una ventana no «layered» (`AllowsTransparency=false`).
- `Taskbar`: oculta la barra de Windows (al instante con `SetWinEventHook` cuando Windows la vuelve a mostrar, más un temporizador de respaldo) (opción en el clic derecho, activada por defecto) y la pone en «ocultar automáticamente» para liberar su hueco; al salir devuelve el estado que tenía Diego. **No** usar `SPI_SETWORKAREA`: Windows lo revierte y las ventanas maximizadas suben y bajan sin parar. La restauración está enganchada a la salida, a los fallos y al cierre de sesión (`App`). Si CDock muere a la fuerza (Administrador de tareas), la barra queda oculta: abrir CDock y salir desde su menú la recupera.


## Decidido por Diego

- Se llama **CDock**, de «Clear Dock» (17/12/2026).
- Inspirada en MyDockFinder (de pago, unos 5 $ en Steam), pero **app propia**: misma idea y funciones parecidas, sin copiar su código, su aspecto exacto, su nombre ni sus recursos. Tampoco recursos de Apple (iconos, fuentes SF Pro, fondos): solo cosas propias o con licencia libre.
- Empezar por algo básico y desde ahí ir mejorando.
- Tecnología: **.NET 10 con WPF** (17/12/2026).
- Plan por fases (ver abajo) aceptado; se empieza por la fase 0 (17/12/2026).
- Aspecto (17/12/2026, con captura de ejemplo en `referencias/escritorio-ejemplo.png`, un escritorio de Mac):
  - **Dock abajo:** una caja translúcida (cristal difuminado) con los bordes redondeados, centrada, con una fila de iconos de apps dentro.
  - **Barra de arriba:** fina, translúcida, a todo el ancho. A la izquierda, el logo y el nombre de la app activa con su menú; a la derecha, los iconos de estado: wifi, volumen, batería, búsqueda, y la fecha y la hora.
  - Página de referencia que dio Diego: https://education.apple.com/learning-center/T024582A?backTo=%2F (mirarla para el aspecto; no copiar sus recursos).

## Propuesto, sin confirmar

No darlo por decidido: preguntárselo a Diego.

- Fases (aceptadas por Diego el 17/12/2026; la fase 0 ya está hecha):
  0. Dock básico: ventana transparente, siempre encima, centrada abajo, con apps fijadas (elegidas por Diego) que se abren al pulsar.
  1. Dock útil: apps abiertas con punto debajo, pulsar para traer o minimizar, efecto lupa al pasar el ratón, ocultar automáticamente, quitar o fijar con clic derecho.
  2. Barra de menú arriba: logo de CDock con menú (apagar, reiniciar, configuración), nombre de la app activa, reloj, batería, wifi, volumen.
  3. Ocultar la barra de tareas de Windows (opcional, y que siempre se pueda volver a mostrar).
  4. Personalización: tamaño, posición, temas claro y oscuro, cristal difuminado (acrílico o mica).
  5. Extras: pantalla de apps tipo Launchpad, buscador tipo Spotlight, arranque con Windows.
  6. Publicar (Microsoft Store, como FirmarPDF).
- Sin rayita entre fijadas y abiertas: a Diego no le gusta (17/12/2026).
- Minimalista y en la línea estética de CLauncher (cristal oscuro, letra Inter, iconos de línea blancos opcionales).

## Notas técnicas (de Claude, por comprobar)

- Ventanas de las apps abiertas y la activa: API de Win32 (`EnumWindows`, `SetWinEventHook`), desde .NET con P/Invoke.
- Reservar espacio en pantalla para la barra de arriba: «AppBar» de Windows (`SHAppBarMessage`), para que las ventanas maximizadas no queden debajo.
- Ocultar la barra de tareas de Windows es delicado: si CDock se cierra mal, hay que volver a mostrarla.
- El menú de cada app no se puede subir a la barra de arriba como en el Mac: Windows no lo permite de forma general.
- Apps parecidas: MyDockFinder, Winstep Nexus (gratis), el mod «macOS Style Dock» de Windhawk, TaskbarXI, Droptop Four, Zebar con GlazeWM, Seelen UI (código abierto). Si se mira su código, comprobar antes la licencia.

## Forma de trabajar

- Idioma y preferencias generales: `~/.claude/CLAUDE.md`.
- Repositorio: https://github.com/diegoorta4/CDock (creado por Diego el 17/12/2026, vacío). Rama `main` conectada con `origin`. Diego quiere las imágenes en el repositorio: `referencias/` y `capturas/` (capturas del dock).
- Commits y subidas a GitHub solo cuando Diego lo pida. Mensajes de commit en inglés; nunca «Co-Authored-By: Claude».
