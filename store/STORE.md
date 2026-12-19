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
3. **Probarlo antes en el PC** (recomendado): `build-msix.ps1 -Sign` crea `CleanDock_<versión>_x64-test.msix`, firmado con un certificado de prueba (el que se sube a la Store es el otro, sin firmar). Hay que confiar en ese certificado una vez como administrador y luego instalar el .msix (el script dice los comandos). Comprobar: abre, la barra de Windows se oculta y vuelve al salir, «Abrir CleanDock automáticamente» funciona (sale en Configuración de Windows › Aplicaciones › Inicio), la configuración sigue en `%AppData%\CleanDock`, «Ocultar la papelera del escritorio» funciona y las apps abiertas desde el dock no se cierran al cerrar CleanDock. Después, desinstalar la versión de prueba.
4. **Envío** en Partner Center (Crear envío):
   - **Precios y disponibilidad:** gratis, todos los mercados.
   - **Propiedades:** categoría *Utilidades y herramientas* (subcategoría *Personalización*, si la ofrece). Política de privacidad: `https://diegoorta4.github.io/CleanDock/privacy.html`. Sitio web: `https://diegoorta4.github.io/CleanDock/`. Contacto de soporte: `https://github.com/diegoorta4/CleanDock/issues`.
   - **Clasificación por edades:** cuestionario IARC. Respuestas: no hay violencia, ni sexo, ni lenguaje, ni apuestas; no hay interacción entre usuarios, no comparte la ubicación, no hay compras dentro de la app, no hay contenido de terceros sin filtrar. Debería salir para todas las edades.
   - **Paquetes:** sube `store/out/CleanDock_1.0.0_x64.msix`. Dispositivos: solo escritorio.
   - **Descripciones de la Store:** una en inglés y otra en español, con los textos de abajo y las capturas de `listing/screenshots/en` y `listing/screenshots/es`. El paquete declara inglés y español, así que la Store pide las dos.
   - **Opciones de envío › Notas para la certificación:** pega el texto de «Notes for certification» de abajo.
   - **Funcionalidades restringidas:** la Store pregunta por qué se usan `runFullTrust` y `unvirtualizedResources`. Pega el texto de «Restricted capabilities» de abajo.
5. Envía. La certificación suele tardar entre unas horas y tres días laborables.

## Riesgos que conviene saber

- **La palabra «Mac».** Las fichas usan «Mac-style» y llevan la aclaración de que macOS es una marca de Apple y CleanDock no tiene relación con Apple. Si la Store lo rechaza por propiedad intelectual, se quitan «Mac» y «macOS» de los textos y de las palabras clave.
- **Cambios en el sistema por defecto.** Al abrirse, CleanDock oculta la barra de tareas de Windows y la tecla Windows abre el Launchpad, porque las dos opciones vienen activadas. La política pide no hacer cambios inesperados. Ambas cosas están explicadas en la ficha y en las notas para la certificación, y se deshacen al salir. Si la rechazan por esto, la solución es que la versión de la Store empiece con las dos opciones apagadas.
- **El vigilante usa PowerShell.** En el paquete, Task Manager cierra todas las copias de CleanDock.exe a la vez (también una lanzada desde fuera, porque Windows la mete en el paquete), así que el vigilante es `watchdog.ps1` ejecutado con Windows PowerShell, que no es del paquete. Probado: tras cerrar todos los procesos del paquete, la barra volvió con su ajuste. Un revisor o un antivirus podría ver con recelo un PowerShell oculto; está explicado en las notas para la certificación.
- **Actualizaciones.** Windows no actualiza un paquete mientras la app está abierta; espera a que se cierre. Si se desinstala con CleanDock abierto, la app intenta devolver la barra de Windows antes de cerrarse, pero eso solo se puede probar con el paquete instalado.

---

## Textos para la ficha · Listing texts

### English (en-us)

**Product name:** CleanDock

**Short description** (shown at the top):

> A Mac-style dock and menu bar for Windows 11: magnifying icons, the genie effect, a Launchpad on the Windows key and frosted glass.

**Description:**

> CleanDock gives your Windows desktop the calm, clean look of a Mac: a glass dock that magnifies under your mouse, a slim menu bar on top and a Launchpad on the Windows key. It keeps working the Windows way.
>
> THE DOCK
> • Your pinned apps and the ones that are open, each with a dot underneath, on frosted glass with rounded corners.
> • Icons grow under the mouse, bounce while an app opens, and slide in and out as apps come and go.
> • Click an app to bring all its windows to the front; click again to minimize them.
> • The genie effect: windows pour into their icon when they minimize and flow back out, even with the window's own minimize button.
> • Live thumbnails when an app has several windows.
> • A Trash at the end, so your desktop can stay clean: drop files on it to send them to the Recycle Bin.
> • At the bottom, left or right of the screen, with auto-hide if you like.
>
> THE MENU BAR
> • The app in front, Wi-Fi, volume, battery, search and the clock.
> • Sleep, restart, shut down or lock from the logo menu, with a clean confirmation.
> • It can live on the desktop only, under your windows.
>
> AND MORE
> • Launchpad: press the Windows key for all your apps in pages, with instant search. Shortcuts like Win+E keep working.
> • A Mac-style volume overlay when the volume changes.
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
>
> macOS is a trademark of Apple Inc. CleanDock is an independent app and is not affiliated with Apple.

**What's new in this version:**

> A Trash in the dock (drop files on it, with a little hop and a crumple sound you can turn off), an option to hide the Recycle Bin from the desktop, and a Mac-style volume overlay.

**Product features** (one per line):

> Mac-style dock with magnification
> Genie effect when windows minimize and restore
> Menu bar with Wi-Fi, volume, battery, search and clock
> Launchpad on the Windows key with instant search
> Live window thumbnails
> Trash in the dock
> Mac-style volume overlay
> Light, dark and automatic themes with frosted glass
> Dock at the bottom, left or right, with auto-hide
> Gives the Windows taskbar back when it closes
> No ads, no tracking, works offline

**Keywords** (max. 7):

> dock, mac dock, menu bar, launchpad, taskbar replacement, genie effect, desktop customization

**Screenshots** (`listing/screenshots/en`, in this order), with captions:

1. `1-genie.png` — The genie effect, as windows pour into the dock
2. `2-launchpad.png` — Launchpad on the Windows key
3. `3-settings-dark.png` — Settings, in the dark theme
4. `4-settings-light.png` — And in the light theme

### Español (es-es)

**Nombre del producto:** CleanDock

**Descripción breve:**

> Un dock y una barra de menú estilo Mac para Windows 11: iconos que se amplían, el efecto genio, un Launchpad con la tecla Windows y cristal difuminado.

**Descripción:**

> CleanDock le da a tu escritorio de Windows el aire tranquilo y limpio de un Mac: un dock de cristal que se amplía bajo el ratón, una barra de menú fina arriba y un Launchpad con la tecla Windows. Y sigue funcionando a la manera de Windows.
>
> EL DOCK
> • Tus apps fijadas y las que están abiertas, cada una con un punto debajo, sobre cristal difuminado con esquinas redondeadas.
> • Los iconos crecen bajo el ratón, rebotan mientras se abre una app y entran y salen deslizándose cuando las apps se abren y se cierran.
> • Clic en una app para traer todas sus ventanas al frente; otro clic para minimizarlas.
> • El efecto genio: las ventanas se vierten en su icono al minimizarse y vuelven a salir, también con el botón de minimizar de la propia ventana.
> • Miniaturas en directo cuando una app tiene varias ventanas.
> • Una papelera al final, para que el escritorio quede limpio: suelta archivos encima para mandarlos a la papelera.
> • Abajo, a la izquierda o a la derecha de la pantalla, y se puede ocultar solo.
>
> LA BARRA DE MENÚ
> • La app de delante, el wifi, el volumen, la batería, el buscador y la hora.
> • Suspender, reiniciar, apagar o bloquear desde el menú del logo, con una confirmación limpia.
> • Puede quedarse solo en el escritorio, debajo de las ventanas.
>
> Y ADEMÁS
> • Launchpad: pulsa la tecla Windows y salen todas tus apps por páginas, con buscador instantáneo. Los atajos como Win+E siguen funcionando.
> • Un aviso de volumen como el del Mac cuando cambia el volumen.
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
>
> macOS es una marca de Apple Inc. CleanDock es una app independiente y no tiene relación con Apple.

**Novedades de esta versión:**

> Una papelera en el dock (suelta archivos encima, con un saltito y un sonido de papel arrugado que se puede quitar), una opción para ocultar la papelera del escritorio y un aviso de volumen como el del Mac.

**Características del producto:**

> Dock estilo Mac con efecto lupa
> Efecto genio al minimizar y restaurar ventanas
> Barra de menú con wifi, volumen, batería, buscador y hora
> Launchpad con la tecla Windows y buscador instantáneo
> Miniaturas de las ventanas en directo
> Papelera en el dock
> Aviso de volumen estilo Mac
> Temas claro, oscuro y automático con cristal difuminado
> Dock abajo, a la izquierda o a la derecha, con ocultación automática
> Devuelve la barra de tareas de Windows al cerrarse
> Sin anuncios ni seguimiento, funciona sin conexión

**Palabras clave:**

> dock, dock mac, barra de menú, launchpad, barra de tareas, efecto genio, personalizar escritorio

**Capturas** (`listing/screenshots/es`, en este orden), con su texto:

1. `1-hero.png` — El escritorio con CleanDock y su configuración
2. `2-genie.png` — El efecto genio, con las ventanas vertiéndose en el dock
3. `3-launchpad.png` — El Launchpad con la tecla Windows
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
> The app has no account, needs no sign-in and never connects to the internet.

## Restricted capabilities

(The Store asks why the package uses them. In English.)

> runFullTrust: CleanDock is a desktop (Win32/WPF) app. It draws a dock and a menu bar over the desktop, lists the open windows to show and switch between them, and reads the volume, battery and Wi-Fi to show them in the menu bar.
>
> unvirtualizedResources: CleanDock keeps its settings in %AppData%\CleanDock\config.json, which the user can open and edit from CleanDock Settings › Advanced (it opens in Notepad), and which the stand-alone version of the app shares. It also changes a Windows setting when the user asks for it ("Hide the Recycle Bin from the desktop" in Settings › Trash, under HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons). With write virtualization, these files and settings would go to a private copy that Notepad and Windows Explorer never see, so the features would not work.
