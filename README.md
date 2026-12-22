<div align="center">

<img src="AudioLan.ico" width="96" alt="AudioLan">

# AudioLan

**Controla el audio, la música y el escritorio de todas tus PCs, con Windows o Debian, desde una sola ventana.**

[![Release](https://img.shields.io/github/v/release/D3M0N63/AudioLan?style=flat-square&color=f5a33c)](https://github.com/D3M0N63/AudioLan/releases/latest)
![Plataforma](https://img.shields.io/badge/plataforma-Windows%2010%2F11%20%7C%20Debian%20%2F%20Ubuntu-1f2937?style=flat-square)
![.NET](https://img.shields.io/badge/.NET-8-512bd4?style=flat-square)
[![Licencia](https://img.shields.io/badge/licencia-MIT-green?style=flat-square)](LICENSE)
![Red](https://img.shields.io/badge/red-solo%20LAN-1f2937?style=flat-square)

[Descargar](https://github.com/D3M0N63/AudioLan/releases/latest) · [Funciones](#funciones) · [Windows](#instalación-en-windows) · [Debian](#instalación-en-debian-y-derivados) · [Seguridad](#seguridad) · [Compilar](#compilar-desde-el-código)

</div>

---

<p align="center">
  <img src="docs/main.png" width="360" alt="Ventana principal de AudioLan con tres equipos">
</p>

## Para qué sirve

Tienes varias PCs en casa u oficina y unos auriculares conectados a una sola. AudioLan te deja **oír en esos auriculares lo que suena en las demás**, subir o bajar el volumen de cualquiera, pausar su música y, si hace falta, **controlar su escritorio** como con AnyDesk, todo dentro de tu red local y sin cuentas ni servidores.

Es una aplicación nativa (C# / .NET 8): un único `.exe` en Windows y un paquete `.deb` en Debian y Ubuntu. Cada PC ejecuta AudioLan; las PCs se vinculan entre sí con un token, y las de Windows y Linux se entienden por el mismo protocolo.

## Funciones

| | |
|---|---|
| **Windows, Debian y Android** | Aplicación nativa para Windows y Debian, con las mismas funciones (ver [comparativa](#instalación-en-debian-y-derivados)), y una app de [Android](#audiolan-para-android). |
| **Panel de equipos** | Volumen, silencio, reproducir/pausar y siguiente/anterior de cualquier PC, más volumen por aplicación. |
| **Audio compartido** | Una PC reproduce el audio de otra por su salida predeterminada. Opcionalmente la PC de origen se silencia mientras tanto. |
| **Varios audífonos (Windows)** | Si hay dos o más audífonos conectados a la PC, todo lo que suena sale por todos a la vez. Se puede desactivar en *Ajustes → Audio*. |
| **Servidor de audio** | Eliges una PC y esta escucha automáticamente a todas las demás a la vez, sin elegirlas una por una. |
| **Control de escritorio** | Ver y controlar otra PC: ratón, teclado, portapapeles de texto, pantalla completa y selector visual de monitor. Pide permiso en la PC controlada. |
| **PCs sin monitor** | Modo «aceptar sin preguntar» para controlar un equipo que no tiene a nadie delante. |
| **Ventanas de administrador** | Componente opcional que permite ver y usar los avisos de UAC durante el control remoto. |
| **Atajos globales** | Volumen, silencio, reproducción, cambio de equipo y escucha, todos configurables. |
| **Nombres propios y música** | Haz clic (o toca en Android) en el nombre de una PC para ponerle un alias: la PC lo guarda y todas las demás PCs y celulares vinculados la ven con ese nombre (el nombre real no cambia). Cada tarjeta muestra qué suena: título, artista, álbum, app y tiempo. |
| **Vincular celulares con QR** | Windows y Debian muestran un código QR; la app de Android lo escanea y vincula sin escribir dirección ni token. |
| **Bluetooth (Windows, Debian y Android; experimental)** | Vincula y usa otra PC sin red compartida: control, audio (comprimido con Opus, 150–300 ms de retraso) y escritorio (10 fotogramas por segundo, JPEG más comprimido). También funciona con el celular Android: la PC reproduce lo que suena en él (control y audio; el escritorio del celular todavía no). Empareja antes los equipos en los ajustes de Bluetooth del sistema (cada pareja de equipos que quiera verse entre sí; en Debian hace falta `bluez`, que el paquete instala); si tienen AudioLan abierto, aparecen en su propia sección «Conexión por Bluetooth · equipos detectados», separada de la de red (LAN). |
| **Actualizaciones** | Desde GitHub Releases, con verificación SHA-256. Ya no se actualiza entre PCs. |
| **Instalador** | Asistente por usuario, sin permisos de administrador, con desinstalación desde *Aplicaciones instaladas*. |

## Instalación en Windows

**Requisitos:** Windows 10 u 11 y las PCs en la misma red local. No hace falta instalar .NET. Para Debian y Ubuntu, ve a [su sección](#instalación-en-debian-y-derivados).

1. Descarga `AudioLan.exe` (Windows) de la [última release](https://github.com/D3M0N63/AudioLan/releases/latest).
2. Ejecútalo en cada PC. Para ver el asistente de instalación, renómbralo a `Instalar AudioLan.exe` o ejecútalo con `--install`. Se instala solo para tu usuario en `%LOCALAPPDATA%\Programs\AudioLan`.
3. En cada PC, clic derecho en el icono de la bandeja → **Permitir en el firewall** (pide permiso de administrador una vez).
4. Vincula las PCs: en la ventana, pega el token del otro equipo (**Copiar mi token** en ese equipo). Si quieres que se vean entre todas, vincúlalas en ambos sentidos. Para un celular no hace falta escribir nada: pulsa el icono de código QR de la cabecera (**Vincular un celular**) y escanéalo con la app de Android.

> El `.exe` no está firmado, así que SmartScreen puede avisar la primera vez. Puedes comprobar la descarga con `AudioLan.exe.sha256`, incluido en cada release.

### Opciones del instalador

```text
AudioLan.exe --install [--silent] [--no-autostart] [--no-shortcuts] [--no-start] [--firewall] [--desktop]
AudioLan.exe --uninstall [--silent] [--delete-data] [--firewall]
```

## Instalación en Debian y derivados

Hay una versión nativa para Linux (Debian 12 o más nuevo, Ubuntu y derivados, 64 bits) que se entiende con las PCs Windows por el mismo protocolo: se ven, se vinculan y comparten audio entre sí.

<p align="center">
  <img src="docs/linux-main.png" width="340" alt="AudioLan en Debian: ventana principal">
  <img src="docs/linux-settings.png" width="300" alt="AudioLan en Debian: ajustes">
</p>

```bash
sudo apt install ./audiolan_1.25.0_amd64.deb      # instala también pulseaudio-utils, playerctl, xclip y xrandr
audiolan                                         # o búscalo en el menú de aplicaciones
```

Usa PulseAudio o PipeWire (con `pipewire-pulse`) para el sonido y `playerctl` para la música (Spotify, VLC, navegadores...). Abre los puertos si usas cortafuegos: `sudo ufw allow 5055/tcp && sudo ufw allow 5058/tcp && sudo ufw allow 5059/tcp && sudo ufw allow 5056/udp`.

| | Windows | Debian |
|---|---|---|
| Volumen, silencio y música | Sí | Sí |
| Volumen por aplicación | Sí | Sí |
| Escuchar el audio de otra PC y servidor de audio | Sí | Sí |
| Ventana con bandeja e inicio con la sesión | Sí | Sí |
| Controlar el escritorio de otra PC (y dejar que controlen la tuya) | Sí | Sí, solo en sesión Xorg (X11) |
| Atajos globales de teclado | Sí | Sí, solo en sesión Xorg (X11) |
| Actualizar desde la propia app | Sí | Sí (pide tu contraseña con polkit) |
| Control de ventanas de administrador | Sí | No aplica |

Sin ventana (servidor o mini-PC): `audiolan --no-gui`. En GNOME la bandeja necesita la extensión *AppIndicator*; sin ella, abre AudioLan desde el menú de aplicaciones.

Compilar el paquete (desde Windows o Linux, con el SDK de .NET 8):

```bash
cd linux
dotnet publish -c Release -r linux-x64 --self-contained -p:DebugType=none -o publish
python3 build-deb.py publish audiolan_1.25.0_amd64.deb
audiolan --selftest      # comprueba los lectores de pactl y playerctl
```

## Uso

Cada equipo vinculado tiene una tarjeta con sus controles:

- **Escuchar su audio aquí** reproduce el audio de esa PC en esta.
- **Usar como servidor de audio** convierte a esa PC en el destino de todas las demás. Solo hay un servidor a la vez.
- **Controlar su escritorio** abre el visor remoto.
- **Volumen por aplicación** ajusta cada programa por separado.
- **Clic en el nombre** de la PC (o un toque en Android) para ponerle un alias. Lo guarda esa PC y se ve igual en todas las demás; su nombre real no cambia. Para cambiarlo desde otra PC, ambas deben tener 1.19.0 o posterior.
- La tarjeta muestra qué suena: título, artista, álbum, la app y el tiempo.

### Control de escritorio

Al conectar, la PC controlada muestra una petición que hay que aceptar (se rechaza sola a los 30 s) y, mientras dura la sesión, una barra roja con el botón **Detener**. La barra se puede ocultar en **Ajustes → Remoto**; en ese caso, quien esté delante de esa PC no se entera de que la controlan.

| Atajo en el visor | Acción |
|---|---|
| `Ctrl+Alt+F` | Pantalla completa (en el visor de escritorio remoto; en Android, toca con tres dedos) |
| `Ctrl+Alt+Q` | Cerrar el visor de escritorio remoto (en Android, el botón Atrás) |
| `Ctrl+Alt+1…9` | Elegir monitor |

El visor no tiene botones de pantalla completa ni de cerrar; solo aparece el botón **Monitor** arriba cuando la otra PC tiene varias pantallas.

### Atajos globales por defecto

| Atajo | Acción |
|---|---|
| `Ctrl+Alt+RePág` / `AvPág` | Subir / bajar volumen |
| `Ctrl+Alt+M` | Silenciar |
| `Ctrl+Alt+Espacio` | Reproducir o pausar |
| `Ctrl+Alt+N` / `B` | Siguiente / anterior canción |
| `Ctrl+Alt+T` | Cambiar de equipo |
| `Ctrl+Alt+L` | Escuchar su audio |

Se pueden cambiar en **Ajustes → Atajos**.

### Ajustes

<p align="center">
  <img src="docs/settings-audio.png" width="260" alt="Ajustes de audio">
  <img src="docs/settings-atajos.png" width="260" alt="Atajos de teclado">
  <img src="docs/settings-remoto.png" width="260" alt="Ajustes de control remoto">
</p>

| Pestaña | Contenido |
|---|---|
| General | Versión, búsqueda e instalación de actualizaciones |
| Audio | Latencia (Baja, Normal o Estable), ganancia y silenciar el equipo de origen |
| Atajos | Atajos globales |
| Equipos | Token propio e instalación en este equipo |
| Remoto | Aceptar control sin preguntar, mostrar u ocultar el aviso de control y control de ventanas de administrador |

## Solución de problemas

- **No llega el audio o no abre el escritorio remoto.** Comprueba que la PC de origen escuche en los puertos 5058 (audio) y 5059 (escritorio): en Debian, `ss -ltn | grep -E '5058|5059'`; en Windows, `netstat -an | findstr "5058 5059"`. Si no aparecen, reinicia AudioLan y revisa el firewall (Windows: **Permitir en el firewall** en la bandeja; Debian: los comandos `ufw` de [su sección](#instalación-en-debian-y-derivados)).
- **El puerto dejó de escuchar.** Desde 1.20.2 AudioLan lo reintenta cada 3 segundos y anota el motivo en `desktop.log` (Windows: `%APPDATA%\AudioLan`; Debian: `~/.config/audiolan`), en líneas que empiezan por «audio:» o «escritorio remoto:».
- **Sin sonido en Debian.** Comprueba que la captura funcione: `parec --device=@DEFAULT_MONITOR@ --format=s16le --rate=48000 --channels=2 | head -c 200000 | wc -c` debe imprimir `200000` mientras suena algo por la salida predeterminada.
- **Una PC no se ve con su nuevo nombre.** Cambiar el nombre desde otra PC exige 1.19.0 o posterior en ambas.

## Cómo funciona

```mermaid
flowchart LR
    subgraph A["PC A · con auriculares"]
        UI["Ventana y bandeja"] --> AgA["Agente local"]
        RX["Receptor de audio"]
    end
    subgraph B["PC B"]
        AgB["Agente local"]
        TX["Emisor de audio · WASAPI loopback"]
        DK["Servidor de escritorio"]
    end
    AgA <-- "HTTP 5055 · token" --> AgB
    TX -- "PCM 48 kHz · TCP 5058" --> RX
    UI -- "JPEG por teselas · TCP 5059" --> DK
    AgA -. "UDP 5056 · descubrimiento" .- AgB
```

| Puerto | Protocolo | Uso |
|---|---|---|
| 5055 | TCP | API de control: volumen, música, ajustes, actualizaciones |
| 5056 | UDP | Descubrimiento de equipos |
| 5058 | TCP | Transmisión de audio |
| 5059 | TCP | Control de escritorio |

**Audio.** Se captura la mezcla del equipo con WASAPI (loopback), se convierte a estéreo de 48 kHz con limitador de picos y se envía como PCM de 16 bits. El receptor lo reproduce con un colchón de latencia (*jitter buffer*) ajustable y recorta el exceso si se acumula retraso.

**Escritorio.** Se captura con BitBlt, se divide en teselas de 128 px y solo se envían las que cambian, codificadas en JPEG, a unos 30 fps. La entrada del visor se normaliza al monitor elegido.

**Ventanas de administrador.** Un programa normal no puede ver el escritorio protegido de UAC. El componente opcional se instala una vez, con permiso de administrador, en `Archivos de programa` y corre como sistema mediante una tarea programada. Se comunica con AudioLan por una tubería local restringida al usuario de la sesión y solo atiende a un cliente con el mismo contenido que él.

## AudioLan para Android

Una app de Android (10 o posterior) con las mismas funciones que la de escritorio, salvo los atajos globales de teclado (no existen en Android):

- **Compartir el audio del celular** con tus PCs: YouTube, TikTok, Facebook, música... lo que suene en el celular se escucha en la PC que elijas.
- **Panel de PCs**: volumen, silencio, música (anterior / pausa / siguiente), volumen por aplicación, nombres propios para las PCs y descubrimiento y vinculación de equipos.
- **Escuchar el audio de las PCs** en el celular (o auriculares conectados a él), con latencia, potenciación de volumen y «usar como servidor de audio».
- **Escritorio remoto**: ver y controlar una PC con toques, arrastre, clic derecho con pulsación larga, dos dedos para desplazar, teclado, portapapeles, elegir monitor y pantalla completa (tres dedos a la vez). Se cierra con el botón Atrás.
- **Ser controlado**: una PC puede ver la pantalla del celular (con tu permiso en una notificación); para que también pueda tocar y escribir hay que activar el servicio de accesibilidad de AudioLan.
- **Vincular con QR**: escanea el código que muestran Windows y Debian (cámara, sin teclear nada).
- **Actualizaciones** desde GitHub con comprobación SHA-256.

1. Descarga `AudioLan.apk` de la última [release](https://github.com/D3M0N63/AudioLan/releases/latest) e instálalo (hay que permitir «instalar apps desconocidas»).
2. Abre la app y toca **Compartir audio**; Android pide permiso para capturar la pantalla y el audio (queda fijado en «pantalla completa»).
3. Para ver y controlar una PC desde el celular, en la PC pulsa el icono de código QR (**Vincular un celular**) y en la app toca **Escanear QR de una PC**: queda vinculada sin escribir dirección ni token. También funciona con la cámara del sistema (el QR es un enlace `audiolan://pair?...`) o a mano con la dirección y el token.
4. Para escuchar el audio del celular en una PC, vincula el celular en esa PC (aparece en «Equipos encontrados» o con su dirección y token) y pulsa **Escuchar su audio aquí**.

**Instalación y Play Protect.** La APK no viene de Play Store y está firmada con una clave propia, por lo que Play Protect puede avisar o bloquearla. Toca **Más detalles → Instalar de todos modos**, o desactiva temporalmente *Analizar apps con Play Protect* mientras la instalas. En Android 13 o posterior, para activar el servicio de accesibilidad hay que permitir antes los ajustes restringidos (Ajustes → Apps → AudioLan → ⋮ → *Permitir ajustes restringidos*).

**Estado de las pruebas.** La app de Android se ha probado solo en un emulador (panel, vinculación por enlace, ver la pantalla del celular, cámara del escáner y ajustes). Sin probar en un celular real: los gestos y el teclado del visor frente a una PC real, el control por accesibilidad, escuchar el audio de una PC, el actualizador, la captura de TikTok/Facebook/YouTube y el escaneo de un QR con una cámara física.

**Limitaciones.**
- Algunas apps impiden que se capture su audio (por ejemplo las de streaming con DRM) y seguirán sonando solo en el celular. Las pantallas protegidas salen en negro en el escritorio remoto.
- El celular y la PC deben estar en la misma red Wi-Fi. Compartir pantalla o audio exige aceptar el aviso de Android cada vez, y la app no se inicia sola con el celular.
- Las PCs ven la música del celular como un genérico «Celular» (sin título ni artista), no pueden ajustar el volumen por aplicación del celular y «Silenciar el otro equipo» no se aplica.
- El portapapeles solo viaja de la PC al celular. Al controlar el celular, el texto solo se añade al final del campo (sin combinaciones Ctrl), el desplazamiento es aproximado, la captura no se ajusta al girar el celular y va a unos 15 fotogramas por segundo.
- Solo español y tema oscuro; sin diseño para tablets ni horizontal.

Para compilarla: `python android/build.py` (usa el SDK de Android y el JDK de Android Studio; no necesita Gradle; descarga y verifica la librería zxing del lector de QR la primera vez). El código QR contiene el token de la PC: no lo compartas.

## Seguridad

AudioLan está pensado para **redes locales de confianza**.

- **Token.** Cada PC genera uno aleatorio (`%APPDATA%\AudioLan\token.txt`) que se exige para cualquier acción. Quien lo tenga puede controlar el volumen y la música de esa PC trátalo como una contraseña.
- **Control de escritorio.** Exige confirmación en la PC controlada y muestra un aviso mientras dura (se puede ocultar en Ajustes; entonces quien esté delante no se entera). *Aceptar control sin preguntar* existe para PCs sin nadie delante; no lo actives en otras.
- **Ventanas de administrador.** Quien pueda controlar esa PC podrá aceptar avisos de UAC. Hay que reactivar el componente después de cada actualización, porque solo acepta la misma versión exacta.
- **Actualizaciones.** La descarga de GitHub solo se acepta de este repositorio y si la suma SHA-256 coincide. Quien pueda publicar una release puede ejecutar código en las PCs que se actualicen: protege la cuenta del repositorio con verificación en dos pasos.
- **Sin cifrado.** El tráfico no va cifrado. No expongas los puertos a internet.

## Limitaciones

- Solo red local. En Debian, el control de escritorio y los atajos globales necesitan Xorg: en una sesión Wayland no están disponibles (elige «Xorg» en la pantalla de inicio de sesión). Esa versión está probada solo en parte y no en todas las distribuciones.
- El control de escritorio no muestra la pantalla de bloqueo ni la de inicio de sesión.
- El portapapeles compartido es solo texto (hasta 1 MB).
- El ejecutable de Windows no está firmado y la APK de Android tampoco viene de Play Store (ver [Android](#audiolan-para-android)).

## Compilar desde el código

Requiere el [SDK de .NET 8](https://dotnet.microsoft.com/download/dotnet/8.0). Abajo, la versión de Windows; la de Debian se compila como se explica [aquí](#instalación-en-debian-y-derivados).

```powershell
dotnet publish -c Release -r win-x64 --self-contained `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -p:DebugType=none -o dist
```

El resultado es un único `dist\AudioLan.exe`.

### Estructura

| Archivo | Contenido |
|---|---|
| `Program.cs` | Agente HTTP, API y arranque |
| `Audio.cs`, `Dsp.cs` | Emisor y receptor de audio, servidor de audio, procesado |
| `AudioControl.cs` | Volumen, música (SMTC) y volumen por aplicación |
| `Desktop.cs`, `DesktopViewer.cs`, `Helper.cs` | Control de escritorio y componente de administrador |
| `MainForm.cs`, `SettingsForm.cs`, `Ui.cs`, `Tray.cs` | Interfaz y bandeja |
| `Hotkeys.cs`, `HotkeyCombo.cs` | Atajos globales |
| `Installer.cs`, `Update.cs` | Instalación y actualizaciones |
| `TcpServe.cs` | Escucha de los puertos de audio y escritorio, con reintento si falla (compartido con Linux) |
| `Peers.cs`, `Settings.cs`, `ApiClient.cs` | Equipos vinculados, ajustes y cliente local (compartidos con Linux) |
| `Aliases.cs`, `RenameForm.cs` | Nombre personalizado de la PC (se publica en `/api/state`; `alias.txt`) |
| `PairQr.cs`, `PairForm.cs` | Código QR de vinculación para celulares (`linux/PairWindow.cs` en Debian) |
| `android/` | App de Android (Java, sin Gradle): panel, audio en ambos sentidos, escritorio remoto y actualizaciones (`build.py` compila la APK) |
| `linux/` | Versión para Debian: agente, audio con PulseAudio/PipeWire, escritorio remoto y atajos con X11, interfaz Avalonia y `build-deb.py` |

## Licencia

Distribuido bajo la [licencia MIT](LICENSE).

## Créditos

Usa [NAudio](https://github.com/naudio/NAudio) para WASAPI.
