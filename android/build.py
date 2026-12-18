#!/usr/bin/env python3
"""Compila la APK sin Gradle: aapt2 + javac + d8 + zipalign + apksigner (SDK de Android y JDK de Android Studio)."""
import glob, os, shutil, subprocess, sys, zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
SDK = os.environ.get("ANDROID_HOME") or os.path.expandvars(r"%LOCALAPPDATA%\Android\Sdk")
JBR = os.environ.get("JAVA_HOME") or r"C:\Program Files\Android\Android Studio\jbr"
VERSION, CODE = "1.18.0", 1018000
OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, "build", "AudioLan.apk")
KEYSTORE = os.environ.get("AUDIOLAN_KEYSTORE") or os.path.join(os.path.expanduser("~"), ".audiolan-android.keystore")
KEYPASS = os.environ.get("AUDIOLAN_KEYPASS", "audiolan-local")

ZXING = os.path.join(HERE, "libs", "zxing-core-3.5.3.jar")       # lector de QR; se descarga de Maven Central (y se verifica) si falta
ZXING_SHA1 = "ca1349214a356cd7958651b2d5a0e1f3811a9c4b"
if not os.path.exists(ZXING):
    import hashlib, urllib.request
    os.makedirs(os.path.dirname(ZXING), exist_ok=True)
    data = urllib.request.urlopen("https://repo1.maven.org/maven2/com/google/zxing/core/3.5.3/core-3.5.3.jar", timeout=60).read()
    if hashlib.sha1(data).hexdigest() != ZXING_SHA1: sys.exit("La suma SHA-1 de zxing no coincide; no se usa.")
    open(ZXING, "wb").write(data)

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
run(java("javac"), "--release", "17", "-encoding", "UTF-8", "-Xlint:-options", "-cp", android_jar + os.pathsep + ZXING, "-d", os.path.join(B, "classes"), *srcs)
classes = glob.glob(os.path.join(B, "classes", "**", "*.class"), recursive=True)
run(bat("d8"), "--release", "--min-api", "29", "--lib", android_jar, "--output", os.path.join(B, "dex"), *classes, ZXING)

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
