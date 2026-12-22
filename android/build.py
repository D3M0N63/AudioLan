#!/usr/bin/env python3
"""Compila la APK sin Gradle: aapt2 + javac + d8 + zipalign + apksigner (SDK de Android y JDK de Android Studio)."""
import glob, os, shutil, subprocess, sys, zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
SDK = os.environ.get("ANDROID_HOME") or os.path.expandvars(r"%LOCALAPPDATA%\Android\Sdk")
JBR = os.environ.get("JAVA_HOME") or r"C:\Program Files\Android\Android Studio\jbr"
VERSION, CODE = "1.25.0", 1025000
OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, "build", "AudioLan.apk")
KEYSTORE = os.environ.get("AUDIOLAN_KEYSTORE") or os.path.join(os.path.expanduser("~"), ".audiolan-android.keystore")
KEYPASS = os.environ.get("AUDIOLAN_KEYPASS", "audiolan-local")

# Librerías: lector de QR (zxing) y códec Opus en Java (Concentus, para el audio por Bluetooth). Se descargan de Maven Central
# (y se verifican con su SHA-1) si faltan.
LIBS = [
    ("zxing-core-3.5.3.jar", "ca1349214a356cd7958651b2d5a0e1f3811a9c4b", "https://repo1.maven.org/maven2/com/google/zxing/core/3.5.3/core-3.5.3.jar"),
    ("concentus-1.0.2.jar", "3658ef53df76c1fb635617c03320cd56dfdd49f3", "https://repo1.maven.org/maven2/io/github/jaredmdobson/concentus/1.0.2/concentus-1.0.2.jar"),
]
JARS = []
for name, sha1, url in LIBS:
    path = os.path.join(HERE, "libs", name); JARS.append(path)
    if not os.path.exists(path):
        import hashlib, urllib.request
        os.makedirs(os.path.dirname(path), exist_ok=True)
        data = urllib.request.urlopen(url, timeout=60).read()
        if hashlib.sha1(data).hexdigest() != sha1: sys.exit(f"La suma SHA-1 de {name} no coincide; no se usa.")
        open(path, "wb").write(data)

def newest(p):
    return sorted(glob.glob(p))[-1]

bt = newest(os.path.join(SDK, "build-tools", "*"))
android_jar = newest(os.path.join(SDK, "platforms", "android-*", "android.jar"))
exe = lambda n: os.path.join(bt, n + (".exe" if os.name == "nt" else ""))
bat = lambda n: os.path.join(bt, n + (".bat" if os.name == "nt" else ""))
java = lambda n: os.path.join(JBR, "bin", n)
def run(*a):
    r = subprocess.run(a, capture_output=True, text=True, env={**os.environ, "JAVA_HOME": JBR})
    if r.returncode: sys.exit(f"FALLÓ: {' '.join(a[:2])}\n{r.stdout}{r.stderr}")
    return r

B = os.path.join(HERE, "build"); shutil.rmtree(B, ignore_errors=True)
for d in ("gen", "classes", "dex"): os.makedirs(os.path.join(B, d))

run(exe("aapt2"), "compile", "--dir", os.path.join(HERE, "res"), "-o", os.path.join(B, "res.zip"))
run(exe("aapt2"), "link", "-o", os.path.join(B, "base.apk"), "-I", android_jar, "--manifest", os.path.join(HERE, "AndroidManifest.xml"),
    "--min-sdk-version", "29", "--target-sdk-version", "35", "--version-code", str(CODE), "--version-name", VERSION,
    "-R", os.path.join(B, "res.zip"), "--java", os.path.join(B, "gen"), "--auto-add-overlay")
srcs = glob.glob(os.path.join(HERE, "src", "**", "*.java"), recursive=True) + glob.glob(os.path.join(B, "gen", "**", "*.java"), recursive=True)
run(java("javac"), "--release", "17", "-encoding", "UTF-8", "-Xlint:-options", "-cp", os.pathsep.join([android_jar] + JARS), "-d", os.path.join(B, "classes"), *srcs)
classes = glob.glob(os.path.join(B, "classes", "**", "*.class"), recursive=True)
run(bat("d8"), "--release", "--min-api", "29", "--lib", android_jar, "--output", os.path.join(B, "dex"), *classes, *JARS)

unsigned = os.path.join(B, "unsigned.apk")
with zipfile.ZipFile(os.path.join(B, "base.apk")) as zin, zipfile.ZipFile(unsigned, "w", zipfile.ZIP_DEFLATED) as zout:
    for it in zin.infolist(): zout.writestr(it, zin.read(it.filename), compress_type=zipfile.ZIP_STORED if it.filename.endswith((".png", ".arsc")) else zipfile.ZIP_DEFLATED)
    zout.write(os.path.join(B, "dex", "classes.dex"), "classes.dex")
aligned = os.path.join(B, "aligned.apk")
run(exe("zipalign"), "-f", "-p", "4", unsigned, aligned)

if not os.path.exists(KEYSTORE):                       # clave de firma local: hay que conservarla para poder actualizar la app
    run(java("keytool"), "-genkeypair", "-keystore", KEYSTORE, "-storepass", KEYPASS, "-keypass", KEYPASS, "-alias", "audiolan",
        "-keyalg", "RSA", "-keysize", "2048", "-validity", "36500", "-dname", "CN=AudioLan")
    print("Clave de firma creada en", KEYSTORE)
os.makedirs(os.path.dirname(OUT), exist_ok=True)
run(bat("apksigner"), "sign", "--ks", KEYSTORE, "--ks-pass", "pass:" + KEYPASS, "--key-pass", "pass:" + KEYPASS, "--out", OUT, aligned)
run(bat("apksigner"), "verify", OUT)
print(f"OK {OUT} ({os.path.getsize(OUT)/1024:.0f} KB)")
