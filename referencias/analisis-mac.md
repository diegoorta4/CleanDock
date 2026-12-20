# Análisis: trucos del Mac y apps del Mac para CleanDock

20/12/2026. Hecho para Diego. Versión en castellano arriba y en inglés abajo.

---

## Castellano

### 1. Lo que CleanDock ya tiene

Dock con lupa y genio, barra de menú, Launchpad con carpetas, Spotlight, Mission Control, esquinas activas, Centro de control, vista rápida (Espacio), carpetas rápidas, capturas con Mayús+Win+3/4/5, Forzar salida, widgets, apilar el escritorio, calendario con reloj, aviso de volumen, papelera, expulsar unidades, nota rápida y pomodoro.

Esto ya cubre casi todo lo que la gente dice que echa de menos al pasar del Mac a Windows (Spotlight, esquinas activas, Mission Control).

### 2. Trucos y utilidades del Mac que faltan

Ordenados por lo que yo haría primero. «Esfuerzo» es mi estimación.

| Truco del Mac | Qué hace en el Mac | Cómo sería en CleanDock | Esfuerzo | Mi opinión |
|---|---|---|---|---|
| Historial del portapapeles en Spotlight | En macOS Tahoe, ⌘Espacio y luego ⌘4 enseña lo último copiado (30 min, 8 h o 7 días, se puede borrar) | Una sección «Portapapeles» en nuestro Spotlight, con textos e imágenes, y la opción de cuánto tiempo guardarlo | Medio | **Primero.** Es de lo más útil y ya lo tienes en la lista |
| Mantener despierto (como Amphetamine) | Que el ordenador no se duerma ni se apague la pantalla | Un botón en el Centro de control: «Mantener despierto» 1 h, 2 h o siempre | Bajo | Rápido y muy práctico |
| Agitar el ratón para encontrarlo | Si mueves el ratón rápido, el puntero se hace grande un momento | Una ventana transparente con un puntero grande que sigue al ratón y se encoge | Bajo | Muy vistoso para un Short |
| Clic en el fondo para apartar las ventanas | En macOS Sonoma, pulsar el fondo aparta todas las ventanas a los lados para ver el escritorio | Otra opción de «Clic en el escritorio»: apartar las ventanas (minimizarlas con animación) y devolverlas al pulsar otra vez | Medio | Encaja con lo que ya hicimos |
| Texto en imágenes (Live Text) | Seleccionar y copiar el texto de una foto o captura | Windows trae un lector de texto (OCR) propio: botón «Copiar texto» en la vista rápida y en la miniatura de las capturas | Medio | Muy útil, nadie lo espera en Windows |
| Sustitución de texto | Escribes «;dir» y sale tu dirección completa | Una lista en Configuración y un gancho de teclado que cambia el atajo por el texto | Medio | Útil, pero hay que hacerlo con cuidado (contraseñas, juegos) |
| Acciones y atajos de Spotlight | En Tahoe, Spotlight hace cosas (crear recordatorio, mandar correo) y tiene «teclas rápidas» como «sm» | Acciones propias en nuestro Spotlight: «nota …», «temporizador 10», «recordar …» | Medio | Mejor cuando existan las apps propias |
| Esquina activa «Nota rápida» | En el Mac, una esquina abre una nota nueva | Una acción más en las esquinas activas que abre nuestra nota | Muy bajo | Casi gratis |
| Espejo de cámara (Hand Mirror) | Mirar la cámara antes de una videollamada | Icono en la barra que abre una vista pequeña de la cámara | Medio | Bonito, no prioritario |
| Diccionario (Consultar) | Definición de la palabra seleccionada | Hace falta un diccionario: en internet (Wiktionary) o descargado | Medio-alto | Más adelante |
| Escritorios (Spaces) en Mission Control | Fila de escritorios arriba, arrastrar ventanas entre ellos | Windows tiene escritorios virtuales, pero no deja manejarlos de forma pública y estable | Alto | Arriesgado: puede romperse con cada actualización de Windows |
| Stage Manager | Agrupa las ventanas y deja las demás en miniatura a un lado | Posible moviendo y escondiendo ventanas, pero delicado | Alto | Más adelante, si acaso |

Lo que **no** merece la pena o no se puede hacer:
- Copiar en el iPhone y pegar en el PC, AirDrop o desbloquear con el reloj: dependen de los aparatos de Apple. Para el móvil, Windows ya trae Enlace Móvil y «Uso compartido en proximidad».
- Ajustar ventanas a los lados: Windows 11 ya lo hace mejor que el Mac.
- Emojis, dictado y luz nocturna: Windows ya los trae (Win + . , Win + H, «Luz nocturna»).
- «No molestar»: Windows no deja cambiarlo desde fuera (ya lo vimos con el Centro de control).

### 3. Apps del Mac: cuáles se pueden hacer

Siempre como apps **propias**: misma idea y aspecto de Mac, pero con nombre, icono y diseño nuestros. Nada de iconos, fuentes (SF Pro) ni símbolos de Apple. Para el nombre, por ejemplo «CleanDock Notas» o «Clean Notes», no «Notes» a secas con un icono parecido al de Apple. No he encontrado casos de Apple denunciando a apps por parecerse al macOS, pero sí denuncias por logotipos e iconos parecidos (por ejemplo, contra Samsung), así que lo seguro es no parecerse en el logotipo ni en el icono.

| App del Mac | Qué tiene | Se puede | Esfuerzo | Comentario |
|---|---|---|---|---|
| **Notas** | Carpetas, texto con formato, listas para marcar (lo marcado baja solo), etiquetas #, carpetas inteligentes por filtros, vista de galería, notas fijadas, bloquear una nota, buscar | Sí | Medio-alto | **La primera.** Se puede bloquear con Windows Hello (huella, cara o PIN). Guardado en local y, si quieres, en una carpeta de OneDrive para tenerlo en varios PC |
| **Notas adhesivas** (Stickies) | Notas de colores en el escritorio, «siempre encima» y translúcidas | Sí | Bajo | Puede ser un modo de la app de Notas: «Sacar al escritorio» |
| **Recordatorios** | Listas, fechas y avisos, listas inteligentes (Hoy, Programados, Marcados), subtareas | Sí | Medio | Los avisos salen como notificaciones de Windows. Buena segunda app |
| **Vista previa** (Preview) | Ver fotos y PDF, subrayar, notas, firmar, unir PDF arrastrando páginas, girar, quitar el fondo | Sí, casi todo | Medio-alto | Se junta con lo que ya sabes de **FirmarPDF**. Quitar el fondo necesita inteligencia artificial: solo en algunos PC o más adelante |
| **Monitor de actividad** | Procesos con CPU, memoria, energía, disco y red, con gráficas | Sí | Medio | Ya tenemos la base en Forzar salida y en el widget Sistema |
| **Calculadora** | Básica, científica y de programador, con «cinta» de operaciones | Sí | Bajo-medio | Windows ya tiene una, pero esta tendría el aspecto del Mac. Buena para un Short |
| **Notas de voz** (Grabadora) | Grabar, recortar, lista de grabaciones | Sí | Medio | |
| **Photo Booth** | Cámara con efectos divertidos y cuenta atrás | Sí | Medio | Muy vistosa para vídeos |
| **TextEdit** | Editor de texto con formato o sin él | Sí | Bajo | Poco valor: Windows ya tiene el Bloc de notas |
| **Reloj** | Alarmas, temporizadores, cronómetro y hora mundial | Sí | Medio | Se solapa con el pomodoro y con la app Reloj de Windows |
| **El tiempo** | Previsión con fondos animados | Sí | Medio | Ya tenemos el widget y Open-Meteo |
| **Freeform** | Pizarra infinita con notas, formas y fotos | Sí, pero grande | Alto | Más adelante |
| Calendario, Mail, Mensajes, FaceTime, Música, Safari, Mapas, Contraseñas | | No tiene sentido | | Necesitan cuentas, servidores o los aparatos de Apple, o hay que manejar datos muy delicados |

**Orden que propongo:** Notas (con modo adhesivo) → Recordatorios → Vista previa → Monitor de actividad → Calculadora → Notas de voz → Photo Booth.

### 4. Cómo repartir las apps: la «tienda» dentro de CleanDock

Tu idea de una pequeña tienda en la configuración me parece buena: el ejecutable sigue siendo ligero y cada uno instala lo que quiera. Así la haría yo:

**Cómo se ve:** una sección nueva en Configuración, «Apps», con tarjetas: icono, nombre, una línea de descripción, tamaño y un botón **Instalar**. Una vez instalada, el botón pasa a **Abrir**, **Actualizar** o **Desinstalar**. Al instalar, la app sale en el Launchpad, en el menú Inicio y en la búsqueda de Windows, y se puede fijar en el Dock.

**Cómo funciona por dentro (lo que recomiendo):** cada app es un **módulo pequeño** (un archivo .dll de pocos cientos de KB) que abre el propio CleanDock.exe en un proceso aparte: `CleanDock.exe --app notas`.
- El .exe de CleanDock ya lleva dentro .NET y WPF (los 70 MB). Si cada app fuera un .exe completo, pesaría otros 65 MB; como módulo, solo unos cientos de KB.
- Todas comparten el mismo aspecto: el cristal, los menús, los temas claro y oscuro y los idiomas de CleanDock. Parecen hechas de una pieza, como las del Mac.
- Al ser un proceso aparte, si una app falla no se cae el Dock.
- Cada una lleva su propio identificador de Windows, así sale en el Dock con su icono y no como «CleanDock».

**El catálogo:** un archivo `apps.json` en la web de GitHub Pages con cada app: nombre, versión, descripción, icono, dirección de descarga, huella SHA-256 y la versión mínima de CleanDock que necesita. Los archivos se suben a GitHub Releases, igual que el .exe.

**Instalar:** se descarga, se comprueba la huella (que nadie lo haya cambiado por el camino), se guarda en `%LocalAppData%\Programs\CleanDock\Apps\<app>`, y se crea su acceso en el menú Inicio y su entrada en «Aplicaciones instaladas» de Windows, para poder desinstalarla también desde allí. No hace falta ser administrador. Las actualizaciones van como las de CleanDock: el mismo aviso con barra de progreso.

**Ojo con la Microsoft Store:** las normas de la Store no dejan que una app descargue código que cambie lo que hace. En la versión de la Store, la sección «Apps» llevaría a la ficha de cada app en la Store (cada una publicada por separado, o como complemento del paquete de CleanDock). La tienda propia, solo en la versión de GitHub.

**La otra opción** (más sencilla al principio, peor después): cada app como un .exe completo y separado. Es más fácil de empezar, pero cada una pesa 65 MB, el aspecto se va separando y las actualizaciones se multiplican. No la recomiendo.

### 5. Siguientes pasos que propongo

1. Terminar los trucos rápidos que quedan: historial del portapapeles en Spotlight, mantener despierto, agitar el ratón para encontrarlo y la esquina activa «Nota rápida».
2. Preparar la base de los módulos y la sección «Apps» con una primera app sencilla (la Calculadora) para probar todo el camino: catálogo, descarga, instalar, abrir, actualizar y desinstalar.
3. Hacer Notas como primera app de verdad.

### Fuentes

- [9 funciones ocultas de macOS (TechRepublic)](https://www.techrepublic.com/article/news-hidden-macos-features-2026/)
- [Trucos del Mac (MacRumors)](https://www.macrumors.com/guide/macos-tricks-and-tips/)
- [macOS Tahoe: Spotlight con acciones e historial del portapapeles (9to5Mac)](https://9to5mac.com/2025/06/10/macos-26-spotlight-gets-actions-clipboard-manager-custom-shortcuts/)
- [Ajustes del portapapeles en macOS Tahoe 26.1 (MacRumors)](https://www.macrumors.com/2025/11/04/more-spotlight-clipboard-settings-macos-26-1/)
- [Apps incluidas en el Mac (ayuda de Apple)](https://support.apple.com/guide/mac-help/mchl110b00b7)
- [Stickies (Wikipedia)](https://en.wikipedia.org/wiki/Stickies_(Apple))
- [Funciones de Notas (ayuda de Apple)](https://support.apple.com/en-la/102757)
- [Funciones ocultas de Notas (Tom's Guide)](https://www.tomsguide.com/phones/iphones/your-iphones-notes-app-can-do-way-more-than-you-realize-here-are-13-hidden-features)
- [Anotar un PDF en Vista previa (ayuda de Apple)](https://support.apple.com/guide/preview/annotate-a-pdf-prvw11589/mac)
- [Sacar partido a Vista previa (MacRumors)](https://www.macrumors.com/how-to/get-the-most-from-the-macos-preview-app/)
- [Ventanas en mosaico en macOS Sequoia (AppleInsider)](https://appleinsider.com/articles/24/06/11/tiled-window-management-comes-to-macos-sequoia-but-its-hidden)
- [Utilidades del Mac (9to5Mac)](https://9to5mac.com/2024/08/28/mac-utilities/)
- [Funciones del Mac que Microsoft debería copiar (How-To Geek)](https://www.howtogeek.com/361688/5-macos-features-that-microsoft-should-ruthlessly-steal)
- [Paquetes opcionales MSIX (Microsoft Learn)](https://learn.microsoft.com/windows/msix/package/optional-packages)
- [Paquetes de modificación MSIX (Microsoft Learn)](https://learn.microsoft.com/windows/msix/modification-packages)
- [Apple contra Samsung por iconos parecidos (eWeek)](https://www.eweek.com/fr/mobile/apple-accuses-samsung-of-copying-even-application-icons/)

---

## English

### 1. What CleanDock already has

Dock with magnification and genie, menu bar, Launchpad with folders, Spotlight, Mission Control, Hot Corners, Control Center, Quick Look (Space), Stacks, Shift+Win+3/4/5 screenshots, Force Quit, widgets, desktop stacks, calendar with clock, volume overlay, Trash, eject drives, quick note and pomodoro.

This already covers almost everything people say they miss when moving from a Mac to Windows (Spotlight, Hot Corners, Mission Control).

### 2. Mac tricks and utilities still missing

In the order I'd do them. "Effort" is my estimate.

| Mac trick | What it does on a Mac | How it would work in CleanDock | Effort | My view |
|---|---|---|---|---|
| Clipboard history in Spotlight | In macOS Tahoe, ⌘Space then ⌘4 shows what you copied recently (30 min, 8 h or 7 days, can be cleared) | A "Clipboard" section in our Spotlight, with text and images, and a setting for how long to keep it | Medium | **First.** One of the most useful, and already on your list |
| Keep awake (like Amphetamine) | Stops the computer sleeping or the screen turning off | A Control Center button: "Keep Awake" for 1 h, 2 h or always | Low | Quick and very practical |
| Shake to find the pointer | Moving the mouse fast makes the pointer big for a moment | A transparent window with a big pointer that follows the mouse and shrinks | Low | Very eye-catching for a Short |
| Click the wallpaper to move windows aside | In macOS Sonoma, clicking the wallpaper moves every window aside to show the desktop | Another "Desktop clicks" option: move windows aside (minimize them with an animation) and bring them back on the next click | Medium | Fits what we already built |
| Text in images (Live Text) | Select and copy text from a photo or screenshot | Windows has its own text reader (OCR): a "Copy Text" button in Quick Look and on the screenshot thumbnail | Medium | Very useful, nobody expects it on Windows |
| Text replacement | Type ";addr" and your full address appears | A list in Settings and a keyboard hook that swaps the shortcut for the text | Medium | Useful, but needs care (passwords, games) |
| Spotlight actions and quick keys | In Tahoe, Spotlight does things (create a reminder, send an email) and has "quick keys" like "sm" | Our own Spotlight actions: "note …", "timer 10", "remind …" | Medium | Better once our own apps exist |
| "Quick Note" hot corner | On a Mac, a corner opens a new note | One more Hot Corner action that opens our note | Very low | Almost free |
| Camera mirror (Hand Mirror) | Check your camera before a video call | Menu bar icon that opens a small camera view | Medium | Nice, not a priority |
| Dictionary (Look Up) | Definition of the selected word | Needs a dictionary: online (Wiktionary) or downloaded | Medium-high | Later |
| Desktops (Spaces) in Mission Control | Row of desktops at the top, drag windows between them | Windows has virtual desktops but no public, stable way to control them | High | Risky: may break with each Windows update |
| Stage Manager | Groups windows and keeps the others as thumbnails on the side | Possible by moving and hiding windows, but delicate | High | Later, if at all |

What is **not** worth it or can't be done:
- Copy on the iPhone and paste on the PC, AirDrop, unlocking with the watch: they depend on Apple devices. For phones, Windows already has Phone Link and Nearby Share.
- Snapping windows to the sides: Windows 11 already does it better than the Mac.
- Emoji, dictation and night light: Windows already has them (Win + . , Win + H, "Night light").
- "Do Not Disturb": Windows doesn't let other apps change it (we saw this with Control Center).

### 3. Mac apps: which can be built

Always as **our own** apps: the same idea and Mac look, but with our own name, icon and design. No Apple icons, fonts (SF Pro) or symbols. For names, something like "CleanDock Notes" or "Clean Notes", not plain "Notes" with an icon resembling Apple's. I found no cases of Apple suing apps for looking like macOS, but I did find disputes over similar logos and icons (for example, against Samsung), so the safe path is to never resemble their logos or icons.

| Mac app | What it has | Doable | Effort | Comment |
|---|---|---|---|---|
| **Notes** | Folders, rich text, checklists (checked items move down), # tags, smart folders by filter, gallery view, pinned notes, locking a note, search | Yes | Medium-high | **First.** Locking can use Windows Hello (fingerprint, face or PIN). Saved locally and, optionally, in a OneDrive folder to have it on several PCs |
| **Sticky notes** (Stickies) | Coloured notes on the desktop, "always on top" and translucent | Yes | Low | Can be a mode of the Notes app: "Put on desktop" |
| **Reminders** | Lists, dates and alerts, smart lists (Today, Scheduled, Flagged), subtasks | Yes | Medium | Alerts as Windows notifications. Good second app |
| **Preview** | View photos and PDFs, highlight, notes, sign, merge PDFs by dragging pages, rotate, remove background | Yes, almost all | Medium-high | Builds on what you already know from **FirmarPDF**. Background removal needs AI: only on some PCs, or later |
| **Activity Monitor** | Processes with CPU, memory, energy, disk and network, with graphs | Yes | Medium | We already have the basis in Force Quit and the System widget |
| **Calculator** | Basic, scientific and programmer, with a "paper tape" | Yes | Low-medium | Windows has one, but this would have the Mac look. Good for a Short |
| **Voice Memos** | Record, trim, list of recordings | Yes | Medium | |
| **Photo Booth** | Camera with fun effects and a countdown | Yes | Medium | Very eye-catching for videos |
| **TextEdit** | Rich or plain text editor | Yes | Low | Little value: Windows already has Notepad |
| **Clock** | Alarms, timers, stopwatch and world clock | Yes | Medium | Overlaps with the pomodoro and Windows' Clock app |
| **Weather** | Forecast with animated backgrounds | Yes | Medium | We already have the widget and Open-Meteo |
| **Freeform** | Infinite whiteboard with notes, shapes and photos | Yes, but big | High | Later |
| Calendar, Mail, Messages, FaceTime, Music, Safari, Maps, Passwords | | Doesn't make sense | | They need accounts, servers or Apple devices, or handle very sensitive data |

**Order I suggest:** Notes (with sticky mode) → Reminders → Preview → Activity Monitor → Calculator → Voice Memos → Photo Booth.

### 4. How to distribute the apps: a "store" inside CleanDock

Your idea of a small store in Settings sounds good to me: the main .exe stays light and each person installs what they want. This is how I'd do it:

**What it looks like:** a new Settings section, "Apps", with cards: icon, name, a one-line description, size and an **Install** button. Once installed, the button becomes **Open**, **Update** or **Uninstall**. Installed apps appear in Launchpad, the Start menu and Windows search, and can be pinned to the Dock.

**How it works inside (what I recommend):** each app is a **small module** (a .dll of a few hundred KB) that CleanDock.exe itself opens in a separate process: `CleanDock.exe --app notes`.
- CleanDock's .exe already contains .NET and WPF (the 70 MB). If each app were a full .exe it would weigh another 65 MB; as a module, just a few hundred KB.
- They all share the same look: CleanDock's glass, menus, light and dark themes and languages. They feel made as one, like Apple's.
- Being a separate process, if an app crashes the Dock stays up.
- Each has its own Windows app ID, so it shows in the Dock with its own icon and not as "CleanDock".

**The catalog:** an `apps.json` file on the GitHub Pages site listing each app: name, version, description, icon, download address, SHA-256 fingerprint and the minimum CleanDock version it needs. The files go on GitHub Releases, like the .exe.

**Installing:** download, check the fingerprint (that nobody changed it on the way), save to `%LocalAppData%\Programs\CleanDock\Apps\<app>`, and create its Start menu shortcut and an entry in Windows' "Installed apps", so it can also be uninstalled from there. No administrator rights needed. Updates work like CleanDock's: the same notice with a progress bar.

**Careful with the Microsoft Store:** Store rules don't let an app download code that changes what it does. In the Store version, the "Apps" section would link to each app's own Store listing (each published separately, or as an add-on of the CleanDock package). The built-in store would be for the GitHub version only.

**The other option** (simpler at first, worse later): each app as a full, separate .exe. Easier to start, but each weighs 65 MB, the look drifts apart and updates multiply. I don't recommend it.

### 5. Next steps I suggest

1. Finish the remaining quick tricks: clipboard history in Spotlight, keep awake, shake to find the pointer, and the "Quick Note" hot corner.
2. Build the module base and the "Apps" section with a first simple app (Calculator) to test the whole path: catalog, download, install, open, update and uninstall.
3. Build Notes as the first real app.

### Sources

The same list as in the Spanish section above.
