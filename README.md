# AudioLan

Controla el **audio, la música y el escritorio** de varias PCs con Windows desde una sola ventana, dentro de tu red local. Pensado para un caso concreto: tener los auriculares en una PC y oír en ellos lo que suena en las demás.

Es una aplicación de escritorio para Windows (C# / .NET 8). No necesita servidor ni cuenta: cada PC ejecuta el mismo programa y las PCs se vinculan entre sí con un token.

## Qué hace

- **Panel de todas tus PCs:** volumen, silencio, reproducir/pausar y siguiente/anterior de cualquier PC, y volumen por aplicación.
- **Audio compartido:** una PC reproduce el audio de otra por sus auriculares. La PC de origen puede quedarse en silencio mientras tanto.
- **Servidor de audio:** eliges una PC y esta escucha automáticamente a todas las demás a la vez, sin elegirlas una por una.
- **Control de escritorio:** ver y controlar otra PC (ratón, teclado, portapapeles de texto, pantalla completa y elección de monitor), con aviso de permiso en la PC controlada. Funciona también con una PC sin monitor.
- **Ventanas de administrador (opcional):** un componente que se instala una vez permite ver y usar los avisos de permisos de Windows (UAC) durante el control remoto.
- **Atajos globales** configurables para volumen, música, cambiar de equipo y escuchar su audio.
- **Actualizaciones** desde Ajustes: busca la última versión publicada en GitHub (Releases) y también en tus otras PCs vinculadas, sin internet.
- **Instalador por usuario** con asistente, sin permisos de administrador.

## Cómo funciona

Cada PC ejecuta un agente con la interfaz en la bandeja del sistema. Las PCs se descubren por difusión UDP y se vinculan con el token de la otra. Todo el tráfico va por la red local.

| Puerto | Uso |
|---|---|
| 5055 TCP | API de control (volumen, música, ajustes, actualizaciones) |
| 5056 UDP | Descubrimiento de equipos |
| 5058 TCP | Audio |
| 5059 TCP | Control de escritorio |

El audio se captura con WASAPI (loopback), se convierte a 48 kHz estéreo con límite de picos y se envía como PCM de 16 bits; el receptor lo reproduce con un colchón de latencia ajustable (Baja, Normal o Estable).

## Requisitos

- Windows 10 u 11.
- Las PCs en la misma red local.
- Para compilar: [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

## Compilar

```powershell
dotnet publish -c Release -r win-x64 --self-contained `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -p:DebugType=none -o dist
```

El resultado es un único `dist\AudioLan.exe` que no necesita .NET instalado.

## Instalar y usar

1. Descarga `AudioLan.exe` de la [última release](https://github.com/D3M0N63/AudioLan/releases/latest) (o compílalo) y cópialo a cada PC. Si lo renombras a `Instalar AudioLan.exe`, al abrirlo muestra un asistente de instalación (o usa `AudioLan.exe --install`). Se instala solo para tu usuario en `%LOCALAPPDATA%\Programs\AudioLan`.
2. En cada PC, haz clic derecho en el icono de la bandeja y elige **Permitir en el firewall** (pide permiso de administrador una vez).
3. Vincula las PCs: en la ventana, pega el token de la otra PC (**Copiar mi token** en la otra). Si quieres que todas se vean entre sí, vincúlalas en los dos sentidos.
4. Usa los botones de cada tarjeta: **Escuchar su audio aquí**, **Controlar su escritorio**, **Usar como servidor de audio**, etc.
5. Opcional: en **Ajustes → Remoto** puedes activar el control de ventanas de administrador (UAC) y, en una PC sin monitor, *Aceptar control sin preguntar*.

El `.exe` no está firmado: si Windows SmartScreen avisa, comprueba la suma SHA-256 con `AudioLan.exe.sha256` de la release.

Para desinstalar, usa *Aplicaciones instaladas* de Windows.

### Atajos de teclado por defecto

| Atajo | Acción |
|---|---|
| Ctrl+Alt+RePág / AvPág | Subir / bajar el volumen |
| Ctrl+Alt+M | Silenciar |
| Ctrl+Alt+Espacio | Reproducir o pausar |
| Ctrl+Alt+N / B | Siguiente / anterior canción |
| Ctrl+Alt+T | Cambiar de equipo |
| Ctrl+Alt+L | Escuchar su audio |

Se pueden cambiar en **Ajustes → Atajos**. En la ventana de control remoto: Ctrl+Alt+F pantalla completa y Ctrl+Alt+1…9 elige monitor.

## Actualizaciones

En **Ajustes → General → Buscar actualizaciones**, la app consulta la última *release* de este repositorio y a las PCs vinculadas, y ofrece la más nueva. La descarga de GitHub solo se acepta si la release incluye `AudioLan.exe` y `AudioLan.exe.sha256`, y si la suma SHA-256 coincide.

Para publicar una versión nueva (mantenedor):

```powershell
# 1. subir <Version> en AudioLan.csproj y compilar (ver «Compilar»)
# 2. generar la suma y crear la release
(Get-FileHash dist\AudioLan.exe -Algorithm SHA256).Hash.ToLower() + "  AudioLan.exe" | Set-Content dist\AudioLan.exe.sha256
gh release create v1.15.0 dist\AudioLan.exe dist\AudioLan.exe.sha256 --title "AudioLan 1.15.0" --notes "Cambios..."
```

La etiqueta (`v1.15.0`) debe coincidir con la versión del `.csproj`.

## Seguridad

- Cada PC genera un **token** aleatorio (`%APPDATA%\AudioLan\token.txt`) que se exige para cualquier acción. Quien tenga el token de una PC puede controlar su volumen y música y actualizarla; trátalo como una contraseña.
- El control de escritorio pide **confirmación** en la PC controlada, con un aviso visible mientras dura. La opción *Aceptar control sin preguntar* (Ajustes → Remoto) existe para PCs sin nadie delante y no debería activarse en otras.
- El control de ventanas de administrador instala un componente con permisos de sistema en `Archivos de programa`. Solo atiende a este mismo programa (mismo contenido) a través de un canal local restringido al usuario de la sesión. Después de actualizar AudioLan hay que reactivarlo desde Ajustes.
- Quien pueda publicar una release en el repositorio puede ejecutar código en las PCs que se actualicen desde GitHub: protege la cuenta con verificación en dos pasos.
- El tráfico no está cifrado: está pensado para una red local de confianza. No lo expongas a internet.

## Limitaciones

- Solo Windows y solo red local.
- El control de escritorio no ve la pantalla de bloqueo ni de inicio de sesión, y captura el monitor elegido (no el cursor).
- El portapapeles compartido es solo texto (hasta 1 MB).
- El ejecutable no está firmado: Windows SmartScreen puede avisar la primera vez.

## Estructura

| Archivo | Contenido |
|---|---|
| `Program.cs` | Agente HTTP y arranque |
| `Audio.cs`, `Dsp.cs` | Emisor/receptor de audio y procesado |
| `AudioControl.cs` | Volumen, música (SMTC) y volumen por aplicación |
| `Desktop.cs`, `DesktopViewer.cs`, `Helper.cs` | Control de escritorio y componente de administrador |
| `MainForm.cs`, `SettingsForm.cs`, `Ui.cs`, `Tray.cs` | Interfaz y bandeja |
| `Hotkeys.cs`, `HotkeyCombo.cs` | Atajos globales |
| `Installer.cs`, `Update.cs` | Instalación y actualizaciones |
| `Peers.cs`, `Settings.cs`, `ApiClient.cs` | Equipos vinculados, ajustes y cliente local |

Depende de [NAudio](https://github.com/naudio/NAudio) para WASAPI.
