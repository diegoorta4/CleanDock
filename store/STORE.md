# CleanDock en la Microsoft Store

Todo lo necesario para publicar CleanDock en la Store como paquete MSIX. Con MSIX la Store firma la app gratis; un .exe o un .msi necesitaría un certificado de pago.

## Qué hay en esta carpeta

| Archivo | Para qué |
| --- | --- |
| `AppxManifest.xml` | El manifiesto del paquete (nombre, iconos, «abrir al iniciar Windows», permisos). |
| `identity.json` | Los tres datos de identidad de Partner Center. **Hay que rellenarlo.** |
| `Assets/` | Los iconos del paquete (menú Inicio, mosaicos, logo de la Store), sacados del icono de la app. |
| `build-msix.ps1` | Crea `out/CleanDock_<versión>_x64.msix`, el archivo que se sube. |
| `listing/screenshots/en`, `listing/screenshots/es` | Capturas para la ficha, en PNG y a 1920×1080 o 1520×860. |
| `listing/boxart-1080.png`, `listing/boxart-2160.png` | «Arte de caja 1:1» de Descripciones › Logotipos de Store. El póster 9:16 solo hace falta para Xbox. |
| Este archivo | Los pasos y los textos para pegar en Partner Center. |

## Pasos

1. **Identidad.** En [Partner Center](https://partner.microsoft.com/dashboard) › Aplicaciones y juegos › CleanDock › Administración de productos › **Identidad del producto**, copia los tres valores en `identity.json`:
   - `Package/Identity/Name` → `Name`
   - `Package/Identity/Publisher` (empieza por `CN=`) → `Publisher`
   - `Package/Properties/PublisherDisplayName` → `PublisherDisplayName`
2. **Crear el paquete.** Hacen falta las herramientas del SDK de Windows (`makeappx`, `makepri`): el paquete NuGet `Microsoft.Windows.SDK.BuildTools` basta. Después:
   `powershell -ExecutionPolicy Bypass -File store\build-msix.ps1`
3. **Probarlo antes en el PC** (recomendado): `build-msix.ps1 -Sign` crea `CleanDock_<versión>_x64-test.msix`, firmado con un certificado de prueba (el que se sube a la Store es el otro, sin firmar). Hay que confiar en ese certificado una vez como administrador y luego instalar el .msix (el script dice los comandos). Comprobar: abre, la barra de Windows se oculta y vuelve al salir, «Abrir CleanDock automáticamente» funciona (sale en Configuración de Windows › Aplicaciones › Inicio), la configuración está en la carpeta del paquete (`%LocalAppData%\Packages\diegoorta4.CleanDock_…\LocalState`), la barra vuelve al cerrarlo desde el Administrador de tareas y las apps abiertas desde el dock no se cierran al cerrar CleanDock. Después, desinstalar la versión de prueba.
4. **Envío** en Partner Center (Crear envío):
   - **Precios y disponibilidad:** gratis, todos los mercados.
   - **Propiedades:** categoría *Utilidades y herramientas* (subcategoría *Personalización*, si la ofrece). Política de privacidad: `https://diegoorta4.github.io/CleanDock/privacy.html`. Sitio web: `https://diegoorta4.github.io/CleanDock/`. Contacto de soporte: `https://github.com/diegoorta4/CleanDock/issues`.
   - **Clasificación por edades:** cuestionario IARC. Respuestas: no hay violencia, ni sexo, ni lenguaje, ni apuestas; no hay interacción entre usuarios, no comparte la ubicación, no hay compras dentro de la app, no hay contenido de terceros sin filtrar. Debería salir para todas las edades.
   - **Paquetes:** sube `store/out/CleanDock_1.0.0_x64.msix`. Dispositivos: solo escritorio.
   - **Descripciones de la Store:** una en inglés y otra en español, con los textos de abajo y las capturas de `listing/screenshots/en` y `listing/screenshots/es`. El paquete declara inglés y español, así que la Store pide las dos.
   - **Opciones de envío › Notas para la certificación:** pega el texto de «Notes for certification» de abajo.
   - **Funcionalidades restringidas:** la Store pregunta por qué se usa `runFullTrust`. Pega el texto de «Restricted capabilities» de abajo.
5. Envía. La certificación suele tardar entre unas horas y tres días laborables.

## Riesgos que conviene saber

- **La palabra «Mac» y otras marcas.** El 20/12/2026 la primera certificación falló por «10.1.4.3 App Quality – Description» («una descripción clara y sobre tu app»): la ficha hablaba del Mac, de macOS y de Apple, y usaba «Launchpad» y «efecto genio», nombres de Apple. Se reescribió sin ellos: «lanzador de apps» y «animación al minimizar». No volver a ponerlos en la ficha (sí pueden seguir dentro de la app).
- **Cambios en el sistema por defecto.** Al abrirse, CleanDock oculta la barra de tareas de Windows y la tecla Windows abre el Launchpad, porque las dos opciones vienen activadas. La política pide no hacer cambios inesperados. Ambas cosas están explicadas en la ficha y en las notas para la certificación, y se deshacen al salir. Si la rechazan por esto, la solución es que la versión de la Store empiece con las dos opciones apagadas.
- **El vigilante usa PowerShell.** En el paquete, Task Manager cierra todas las copias de CleanDock.exe a la vez (también una lanzada desde fuera, porque Windows la mete en el paquete), así que el vigilante es `watchdog.ps1` ejecutado con Windows PowerShell, que no es del paquete. Probado: tras cerrar todos los procesos del paquete, la barra volvió con su ajuste. Un revisor o un antivirus podría ver con recelo un PowerShell oculto; está explicado en las notas para la certificación.
- **Internet y widget del tiempo (20/12/2026).** La ficha dice «CleanDock never connects to the internet». Cuando se suba a la Store una versión con widgets, cambiarlo por «CleanDock only connects to the internet for the weather widget, if you add it» (y en español), y comprobar que la política de privacidad lo explica (ya lo hace).
- **Actualizaciones.** Windows no actualiza un paquete mientras la app está abierta; espera a que se cierre. Si se desinstala con CleanDock abierto, la app intenta devolver la barra de Windows antes de cerrarse, pero eso solo se puede probar con el paquete instalado.

---

## Textos para la ficha · Listing texts

### English (en-us)

**Product name:** CleanDock

**Short description** (shown at the top):

> A dock and a menu bar for Windows 11. Pinned and open apps sit on frosted glass, icons magnify under the mouse, windows animate into the dock, and a full-screen app launcher opens with the Windows key.

**Description:**

> CleanDock replaces the Windows taskbar with a glass dock at the bottom of the screen and a slim menu bar at the top, for a calmer and tidier desktop.
>
> THE DOCK
> • Your pinned apps and the ones that are open, each with a dot underneath, on frosted glass with rounded corners.
> • Icons grow under the mouse, bounce while an app opens, and slide in and out as apps come and go.
> • Click an app to bring all its windows to the front; click again to minimize them.
> • Minimize animation: windows flow into their dock icon when they minimize and flow back out when they restore, also with the window's own minimize button.
> • Live thumbnails when an app has several windows.
> • A Trash at the end of the dock: drop files on it to send them to the Recycle Bin.
> • At the bottom, left or right of the screen, with auto-hide if you like.
>
> THE MENU BAR
> • The name of the app in front, Wi-Fi, volume, battery, search and the clock.
> • Sleep, restart, shut down or lock from the logo menu, each with a confirmation.
> • It can stay on the desktop only, under your windows.
>
> AND MORE
> • App launcher: press the Windows key to see all your apps in pages, with instant search. Shortcuts like Win+E keep working.
> • A clean volume overlay when the volume changes.
> • Light, dark or automatic theme, adjustable transparency and blur.
> • English and Spanish.
>
> YOUR TASKBAR, ALWAYS BACK
> CleanDock hides the Windows taskbar while it runs (you can turn this off) and always gives it back exactly as it was when it closes, even if it is ended from Task Manager.
>
> PRIVATE
> No accounts, no ads, no tracking. CleanDock never connects to the internet.
>
> To quit, right-click the edge of the dock and choose Quit CleanDock. All the options are in CleanDock Settings.

**What's new in this version:**

> A volume slider for each app, a quick note and a focus timer in the menu bar, a clipboard history in search, Keep Awake, desktop widgets, screenshots, desktop stacks, and desktop icons that stay where you put them.

**Product features** (one per line):

> Dock with magnifying icons
> Minimize and restore animation into the dock
> Menu bar with Wi-Fi, volume, battery, search and clock
> Full-screen app launcher on the Windows key, with instant search
> Live window thumbnails
> Trash in the dock
> Volume overlay
> Light, dark and automatic themes with frosted glass
> Dock at the bottom, left or right, with auto-hide
> Gives the Windows taskbar back when it closes
> No ads, no tracking, works offline

**Keywords** (max. 7):

> dock, taskbar replacement, menu bar, app launcher, desktop customization, desktop dock, frosted glass

**Screenshots** (`listing/screenshots/en`, in this order), with captions:

1. `1-genie.png` — Windows flow into the dock when they minimize
2. `2-launchpad.png` — All your apps on the Windows key
3. `3-settings-dark.png` — Settings, in the dark theme
4. `4-settings-light.png` — And in the light theme

### Español (es-es)

**Nombre del producto:** CleanDock

**Descripción breve:**

> Un dock y una barra de menú para Windows 11. Tus apps fijadas y abiertas sobre cristal difuminado, iconos que se amplían bajo el ratón, ventanas que se animan hacia el dock y un lanzador de apps a pantalla completa con la tecla Windows.

**Descripción:**

> CleanDock sustituye la barra de tareas de Windows por un dock de cristal abajo y una barra de menú fina arriba, para un escritorio más tranquilo y ordenado.
>
> EL DOCK
> • Tus apps fijadas y las que están abiertas, cada una con un punto debajo, sobre cristal difuminado con esquinas redondeadas.
> • Los iconos crecen bajo el ratón, rebotan mientras se abre una app y entran y salen deslizándose cuando las apps se abren y se cierran.
> • Clic en una app para traer todas sus ventanas al frente; otro clic para minimizarlas.
> • Animación al minimizar: las ventanas se vierten en su icono del dock al minimizarse y vuelven a salir al restaurarse, también con el botón de minimizar de la propia ventana.
> • Miniaturas en directo cuando una app tiene varias ventanas.
> • Una papelera al final del dock: suelta archivos encima para mandarlos a la papelera.
> • Abajo, a la izquierda o a la derecha de la pantalla, y se puede ocultar solo.
>
> LA BARRA DE MENÚ
> • El nombre de la app de delante, el wifi, el volumen, la batería, el buscador y la hora.
> • Suspender, reiniciar, apagar o bloquear desde el menú del logo, siempre con confirmación.
> • Puede quedarse solo en el escritorio, debajo de las ventanas.
>
> Y ADEMÁS
> • Lanzador de apps: pulsa la tecla Windows y salen todas tus apps por páginas, con buscador instantáneo. Los atajos como Win+E siguen funcionando.
> • Un aviso de volumen limpio cuando cambia el volumen.
> • Tema claro, oscuro o automático, con transparencia y difuminado a tu gusto.
> • En español e inglés.
>
> TU BARRA DE TAREAS, SIEMPRE DE VUELTA
> CleanDock oculta la barra de tareas de Windows mientras está abierto (se puede desactivar) y al cerrarse siempre la devuelve tal y como estaba, aunque se cierre desde el Administrador de tareas.
>
> PRIVADO
> Sin cuentas, sin anuncios, sin seguimiento. CleanDock nunca se conecta a internet.
>
> Para salir, clic derecho en el borde del dock › Salir de CleanDock. Todas las opciones están en Configuración de CleanDock.

**Novedades de esta versión:**

> Un control de volumen para cada app, una nota rápida y un temporizador de concentración en la barra de menú, historial del portapapeles en el buscador, mantener despierto, widgets en el escritorio, capturas de pantalla, pilas en el escritorio y los iconos del escritorio siempre en su sitio.

**Características del producto:**

> Dock con iconos que se amplían
> Animación al minimizar y restaurar hacia el dock
> Barra de menú con wifi, volumen, batería, buscador y hora
> Lanzador de apps a pantalla completa con la tecla Windows y buscador instantáneo
> Miniaturas de las ventanas en directo
> Papelera en el dock
> Aviso de volumen
> Temas claro, oscuro y automático con cristal difuminado
> Dock abajo, a la izquierda o a la derecha, con ocultación automática
> Devuelve la barra de tareas de Windows al cerrarse
> Sin anuncios ni seguimiento, funciona sin conexión

**Palabras clave:**

> dock, sustituir barra de tareas, barra de menú, lanzador de apps, personalizar escritorio, dock de escritorio, cristal difuminado

**Capturas** (`listing/screenshots/es`, en este orden), con su texto:

1. `1-hero.png` — El escritorio con CleanDock y su configuración
2. `2-genie.png` — Las ventanas se vierten en el dock al minimizarse
3. `3-launchpad.png` — Todas tus apps con la tecla Windows
4. `4-settings-dark.png` — La configuración, en el tema oscuro
5. `5-settings-light.png` — Y en el tema claro

---

## Notes for certification

(Partner Center › Submission options › Notes for certification. In English, for the testers.)

> CleanDock is a dock and menu bar for the desktop. When it starts:
> - A dock appears at the bottom of the screen and a menu bar at the top.
> - It hides the Windows taskbar while it runs (option "Hide the Windows taskbar" in Settings › Dock). The taskbar always comes back exactly as it was when CleanDock closes, also if it is ended from Task Manager: a small watchdog script (watchdog.ps1, in the package, run by Windows PowerShell so that "End task" does not end it with the app) waits for CleanDock to close and gives the taskbar back. It only calls Windows to show the taskbar and restore its setting, and never connects to the internet.
> - The Windows key opens CleanDock's Launchpad (all apps with search) instead of Start. Windows shortcuts such as Win+E keep working. This can be turned off in Settings › Launchpad.
>
> How to test: click the icons in the dock to open apps; minimize a window to see the genie effect; press the Windows key for the Launchpad; drop a file on the Trash at the end of the dock. All options: right-click the edge of the dock › CleanDock Settings…
>
> To quit: right-click the edge of the dock (or any icon › Dock) › Quit CleanDock. Everything returns to normal.
>
> The app has no account and needs no sign-in. It only connects to the internet for the optional weather widget (Open-Meteo, the city the user types); this Store version never checks for updates itself.

## Restricted capabilities

(The Store asks why the package uses them. In English.)

(Each box takes about 500 characters at most: longer text is cut off. The first submission was cut and the request was denied.)

> runFullTrust: CleanDock is a desktop (Win32/WPF) dock and menu bar. It draws always-on-top windows, registers the menu bar as an app bar, lists open windows (EnumWindows, WinEvent hooks) to switch, minimize and preview them (DWM), and hides the Windows taskbar while it runs, giving it back on exit or crash. It also reads volume, battery and Wi-Fi. No data is collected. Support: https://github.com/diegoorta4/CleanDock/issues Web: https://diegoorta4.github.io/CleanDock/

`unvirtualizedResources` was denied twice (26/12/2026 and 01/01/2027, 10.6.3) and is no longer in the package (1.14.0): settings and notes live in the package's own data folder (`StorePackage.DataFolder`), which the watchdog reads by its real path; the Store copy doesn't offer "Hide the Recycle Bin from the desktop", and its Dark Mode tile opens Windows' Colors page.
