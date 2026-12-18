#!/usr/bin/env python3
"""Crea audiolan_<versión>_amd64.deb a partir de la carpeta `publish` (dotnet publish -r linux-x64 --self-contained).

Uso:  python3 build-deb.py [carpeta_publish] [salida.deb]
No necesita dpkg: arma el archivo `ar` y los tar.gz a mano, así se puede generar también desde Windows.
"""
import gzip, hashlib, io, os, re, sys, tarfile, time

here = os.path.dirname(os.path.abspath(__file__))
pub = sys.argv[1] if len(sys.argv) > 1 else os.path.join(here, "publish")
csproj = open(os.path.join(here, "AudioLan.Linux.csproj"), encoding="utf-8").read()
version = re.search(r"<Version>([^<]+)</Version>", csproj).group(1)
out = sys.argv[2] if len(sys.argv) > 2 else os.path.join(here, f"audiolan_{version}_amd64.deb")
now = int(time.time())

DEPENDS = ("libc6, libgcc-s1, libstdc++6, zlib1g, libfontconfig1, libx11-6, libice6, libsm6, "
           "pulseaudio-utils, playerctl, xclip, x11-xserver-utils, libxtst6, bluez")
RECOMMENDS = "pipewire-pulse | pulseaudio, libgl1, policykit-1 | polkitd"

def ti(name, size=0, mode=0o644, typ=tarfile.REGTYPE, link=""):
    t = tarfile.TarInfo(name); t.size = size; t.mode = mode; t.type = typ; t.linkname = link
    t.uid = t.gid = 0; t.uname = t.gname = "root"; t.mtime = now
    return t

def add_dir(tf, name):
    tf.addfile(ti(name.rstrip("/") + "/", 0, 0o755, tarfile.DIRTYPE))

def targz(build):
    raw = io.BytesIO()
    with tarfile.open(fileobj=raw, mode="w", format=tarfile.GNU_FORMAT) as tf: build(tf)
    gz = io.BytesIO()
    with gzip.GzipFile(fileobj=gz, mode="wb", mtime=now, compresslevel=9) as g: g.write(raw.getvalue())
    return gz.getvalue()

md5s, installed = [], 0
def data(tf):
    global installed
    for d in ("./opt", "./opt/audiolan", "./usr", "./usr/bin", "./usr/share", "./usr/share/applications", "./usr/share/doc",
              "./usr/share/doc/audiolan", "./usr/share/icons", "./usr/share/icons/hicolor", "./usr/share/icons/hicolor/256x256",
              "./usr/share/icons/hicolor/256x256/apps"):
        add_dir(tf, d)
    def put(arc, blob, mode=0o644, md5=True):
        global installed
        tf.addfile(ti(arc, len(blob), mode), io.BytesIO(blob)); installed += len(blob)
        if md5: md5s.append((hashlib.md5(blob).hexdigest(), arc.lstrip("./")))
    for root, dirs, files in os.walk(pub):
        dirs.sort()
        rel = os.path.relpath(root, pub).replace("\\", "/")
        if rel != ".": add_dir(tf, f"./opt/audiolan/{rel}")
        for f in sorted(files):
            blob = open(os.path.join(root, f), "rb").read()
            exe = f in ("audiolan", "createdump") or ".so" in f
            put(f"./opt/audiolan/{'' if rel == '.' else rel + '/'}{f}", blob, 0o755 if exe else 0o644)
    tf.addfile(ti("./usr/bin/audiolan", 0, 0o777, tarfile.SYMTYPE, "/opt/audiolan/audiolan"))
    put("./usr/share/applications/audiolan.desktop", (
        "[Desktop Entry]\nType=Application\nName=AudioLan\nComment=Audio, música y volumen de tus PCs en la red local\n"
        "Exec=audiolan\nIcon=audiolan\nTerminal=false\nCategories=AudioVideo;Audio;Mixer;Network;\nStartupWMClass=audiolan\n").encode())
    put("./usr/share/icons/hicolor/256x256/apps/audiolan.png", open(os.path.join(here, "Assets", "icon.png"), "rb").read())
    lic = open(os.path.join(here, "..", "LICENSE"), "rb").read()
    put("./usr/share/doc/audiolan/copyright", b"Format: https://www.debian.org/doc/packaging-manuals/copyright-format/1.0/\nUpstream-Name: AudioLan\n"
        b"Source: https://github.com/D3M0N63/AudioLan\nLicense: MIT\n\n" + lic)

data_gz = targz(data)

control = f"""Package: audiolan
Version: {version}
Section: sound
Priority: optional
Architecture: amd64
Depends: {DEPENDS}
Recommends: {RECOMMENDS}
Installed-Size: {installed // 1024 + 1}
Maintainer: AudioLan <noreply@users.noreply.github.com>
Homepage: https://github.com/D3M0N63/AudioLan
Description: Controla el audio, la música y el volumen de varias PCs en la red local
 AudioLan muestra en una ventana todas tus PCs (Windows y Debian), permite
 cambiar su volumen, controlar la música, oír en una el audio de las demás y
 elegir un servidor de audio. Usa PulseAudio o PipeWire (pactl, parec, pacat)
 y playerctl.
"""
postinst = "#!/bin/sh\nset -e\nif command -v gtk-update-icon-cache >/dev/null 2>&1; then gtk-update-icon-cache -q -t /usr/share/icons/hicolor || true; fi\nif command -v update-desktop-database >/dev/null 2>&1; then update-desktop-database -q || true; fi\nexit 0\n"
def ctl(tf):
    for name, blob, mode in (("./control", control.encode(), 0o644),
                             ("./md5sums", "".join(f"{h}  {p}\n" for h, p in md5s).encode(), 0o644),
                             ("./postinst", postinst.encode(), 0o755)):
        tf.addfile(ti(name, len(blob), mode), io.BytesIO(blob))
control_gz = targz(ctl)

def member(name, blob):
    hdr = f"{name + '/':<16}{now:<12}{0:<6}{0:<6}{'100644':<8}{len(blob):<10}`\n".encode()
    return hdr + blob + (b"\n" if len(blob) % 2 else b"")

with open(out, "wb") as f:
    f.write(b"!<arch>\n")
    f.write(member("debian-binary", b"2.0\n")); f.write(member("control.tar.gz", control_gz)); f.write(member("data.tar.gz", data_gz))
print(f"{out}  ({os.path.getsize(out) / 1e6:.1f} MB, versión {version}, {len(md5s)} archivos)")
