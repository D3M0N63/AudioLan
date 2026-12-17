using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace AudioLan;

// ------------------------------------------------------------------------------------------------------------
// Control de ventanas de administrador. Un programa normal no puede ver ni controlar los avisos de UAC ni los
// programas elevados: viven en otro escritorio. Para eso se instala, una vez y con permiso de administrador, un
// componente que corre como SISTEMA:
//   · tarea programada «AudioLanHelper» (al arrancar Windows) -> AudioLanHelper.exe --launcher
//   · el lanzador abre en la sesión del usuario un proceso --helper con permisos de sistema
//   · el ayudante captura y controla el escritorio ACTIVO (también el protegido) y habla con AudioLan por una
//     tubería local que solo puede abrir el usuario de esa sesión, y solo si es este mismo programa.
// El ejecutable se copia a Archivos de programa (solo escribible por administradores), nunca se ejecuta desde una
// carpeta del usuario con permisos de sistema.
// ------------------------------------------------------------------------------------------------------------

// Seguir al escritorio que recibe la entrada (normal, UAC, bloqueo).
public static class DesktopSwitch
{
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] static extern bool SetThreadDesktop(IntPtr h);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr h);
    [ThreadStatic] static IntPtr current;

    public static bool Attach()
    {
        var h = OpenInputDesktop(0, false, 0x10000000 /* GENERIC_ALL */);
        if (h == IntPtr.Zero) return false;
        if (!SetThreadDesktop(h)) { CloseDesktop(h); return false; }
        if (current != IntPtr.Zero) CloseDesktop(current);
        current = h; return true;
    }

    // Sin permisos de sistema, el escritorio protegido no se puede abrir: así se detecta que hay un aviso de UAC.
    public static bool InputAccessible()
    {
        var h = OpenInputDesktop(0, false, 0x0100 /* DESKTOP_SWITCHDESKTOP */);
        if (h == IntPtr.Zero) return false;
        CloseDesktop(h); return true;
    }
}

public static class HelperAdmin
{
    public const string PipeName = "AudioLanHelper";
    const string TaskName = "AudioLanHelper";
    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AudioLan");
    public static string Exe => Path.Combine(Dir, "AudioLanHelper.exe");
    static string Self => Environment.ProcessPath ?? "";

    // "none" no instalado · "outdated" instalado de otra versión · "starting" instalado pero aún sin responder · "active"
    public static string Status()
    {
        if (!File.Exists(Exe)) return "none";
        try
        {
            var v = FileVersionInfo.GetVersionInfo(Exe).FileVersion;
            if (v is null || !Version.TryParse(v, out var iv) || iv != AppInfo.Version) return "outdated";
        }
        catch { return "outdated"; }
        try { return File.Exists(@"\\.\pipe\" + PipeName) ? "active" : "starting"; } catch { return "starting"; }
    }

    public static string NoticeText(string why) => why switch
    {
        "rejected" => "Hay una ventana de administrador. El componente de administrador de este equipo es de otra versión: reactívalo en Ajustes > Remoto.",
        "none" or "outdated" or "starting" => "Hay una ventana de administrador (permisos de Windows). Para verla y usarla, activa «Control de ventanas de administrador» en Ajustes > Remoto de esa PC.",
        _ => "Hay una ventana de administrador que no se puede mostrar. Puedes aceptarla en esa PC o activar el control de administrador en Ajustes > Remoto."
    };

    static bool Elevated() { using var id = WindowsIdentity.GetCurrent(); return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator); }

    // Pide permiso de administrador (aviso de UAC en esa PC) y vuelve a lanzar este mismo programa con la orden.
    public static bool Request(string flag)
    {
        try { Process.Start(new ProcessStartInfo(Self, flag) { Verb = "runas", UseShellExecute = true }); return true; }
        catch (Win32Exception) { return false; }                                  // el usuario canceló el aviso
    }

    static void Ps(string script)
    {
        var enc = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        using var p = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand {enc}") { CreateNoWindow = true, UseShellExecute = false });
        p?.WaitForExit(60000);
    }

    static void KillHelpers()
    {
        foreach (var p in Process.GetProcesses())
        {
            try { if (string.Equals(p.MainModule?.FileName, Exe, StringComparison.OrdinalIgnoreCase)) { p.Kill(); p.WaitForExit(5000); } } catch { } finally { p.Dispose(); }
        }
    }

    // Se ejecuta ya con permisos de administrador.
    static void InstallElevated()
    {
        if (!Elevated()) return;
        Ps($"Stop-ScheduledTask -TaskName '{TaskName}' -ErrorAction SilentlyContinue");
        KillHelpers();
        Directory.CreateDirectory(Dir);
        for (int i = 0; ; i++)
        {
            try { File.Copy(Self, Exe, true); break; } catch (IOException) when (i < 10) { Thread.Sleep(300); }
        }
        Ps($@"$a = New-ScheduledTaskAction -Execute '{Exe}' -Argument '--launcher'
$t = New-ScheduledTaskTrigger -AtStartup
$p = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
$s = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -RestartCount 5 -RestartInterval (New-TimeSpan -Minutes 1)
Register-ScheduledTask -TaskName '{TaskName}' -Action $a -Trigger $t -Principal $p -Settings $s -Force | Out-Null
Start-ScheduledTask -TaskName '{TaskName}'");
    }

    static void RemoveElevated()
    {
        if (!Elevated()) return;
        Ps($"Stop-ScheduledTask -TaskName '{TaskName}' -ErrorAction SilentlyContinue; Unregister-ScheduledTask -TaskName '{TaskName}' -Confirm:$false -ErrorAction SilentlyContinue");
        KillHelpers();
        for (int i = 0; i < 10 && Directory.Exists(Dir); i++) { try { Directory.Delete(Dir, true); } catch { Thread.Sleep(300); } }
    }

    // Órdenes internas. Devuelve true si se atendió una.
    public static bool Handle(string[] args)
    {
        string? A(string n) { int i = Array.FindIndex(args, a => a.Equals(n, StringComparison.OrdinalIgnoreCase)); return i >= 0 ? (i + 1 < args.Length ? args[i + 1] : "") : null; }
        try
        {
            if (A("--install-helper") is not null) { InstallElevated(); return true; }
            if (A("--remove-helper") is not null) { RemoveElevated(); return true; }
            if (A("--launcher") is not null) { Launcher.Run(); return true; }
            if (A("--helper") is { } _ && A("--sid") is { Length: > 0 } sid) { HelperHost.Run(sid).GetAwaiter().GetResult(); return true; }
        }
        catch (Exception e) { Diag.Log("helper: " + e); }
        return false;
    }
}

// Corre como SISTEMA en la sesión 0: mantiene un ayudante con permisos de sistema dentro de la sesión del usuario activo.
static class Launcher
{
    [DllImport("kernel32.dll")] static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("wtsapi32.dll", SetLastError = true)] static extern bool WTSQueryUserToken(uint session, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr proc, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool DuplicateTokenEx(IntPtr existing, uint access, IntPtr attrs, int level, int type, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool SetTokenInformation(IntPtr token, int cls, ref uint info, int len);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool CreateProcessAsUser(IntPtr token, string? app, string cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string? dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO { public int cb; public string? lpReserved, lpDesktop, lpTitle; public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags; public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError; }
    [StructLayout(LayoutKind.Sequential)] struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    static Process? Spawn(uint session, string sid)
    {
        if (!OpenProcessToken(GetCurrentProcess(), 0xF01FF, out var self)) return null;
        try
        {
            if (!DuplicateTokenEx(self, 0x2000000, IntPtr.Zero, 2, 1, out var tok)) return null;
            try
            {
                if (!SetTokenInformation(tok, 12 /* TokenSessionId */, ref session, sizeof(uint))) return null;
                var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), lpDesktop = @"winsta0\default" };
                var cmd = $"\"{Environment.ProcessPath}\" --helper --sid {sid}";
                if (!CreateProcessAsUser(tok, null, cmd, IntPtr.Zero, IntPtr.Zero, false, 0x08000000 /* CREATE_NO_WINDOW */, IntPtr.Zero, null, ref si, out var pi)) { Diag.Log("lanzador: CreateProcessAsUser " + Marshal.GetLastWin32Error()); return null; }
                CloseHandle(pi.hThread); CloseHandle(pi.hProcess);
                return Process.GetProcessById(pi.dwProcessId);
            }
            finally { CloseHandle(tok); }
        }
        finally { CloseHandle(self); }
    }

    public static void Run()
    {
        Process? helper = null; uint last = 0xFFFFFFFF;
        while (true)
        {
            try
            {
                uint sess = WTSGetActiveConsoleSessionId();
                bool alive = helper is { HasExited: false };
                if (!(alive && sess == last))
                {
                    if (alive) { try { helper!.Kill(); } catch { } }
                    helper = null;
                    if (sess != 0xFFFFFFFF && WTSQueryUserToken(sess, out var ut))
                    {
                        string sid; using (var id = new WindowsIdentity(ut)) sid = id.User!.Value;
                        CloseHandle(ut);
                        helper = Spawn(sess, sid); last = sess;
                    }
                }
            }
            catch (Exception e) { Diag.Log("lanzador: " + e.Message); }
            Thread.Sleep(2000);
        }
    }
}

// Ayudante con permisos de sistema dentro de la sesión del usuario.
static class HelperHost
{
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out uint pid);
    static readonly Dictionary<string, (long Len, DateTime Time, string Hash)> hashes = new();

    // Solo se atiende a este mismo programa (mismo contenido): otro proceso del usuario no puede manejar el escritorio protegido.
    static bool Trusted(NamedPipeServerStream s)
    {
        try
        {
            if (!GetNamedPipeClientProcessId(s.SafePipeHandle.DangerousGetHandle(), out var pid)) return false;
            using var p = Process.GetProcessById((int)pid);
            var path = p.MainModule?.FileName; if (path is null) return false;
            var fi = new FileInfo(path);
            if (!hashes.TryGetValue(path, out var c) || c.Len != fi.Length || c.Time != fi.LastWriteTimeUtc)
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                c = (fi.Length, fi.LastWriteTimeUtc, Convert.ToHexString(SHA256.HashData(fs)));
                hashes[path] = c;
            }
            return string.Equals(c.Hash, AppInfo.ExeHash, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static async Task Run(string sidText)
    {
        InputInjector.AttachDesktop = true;
        var ps = new PipeSecurity();
        ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(sidText), PipeAccessRights.ReadWrite, System.Security.AccessControl.AccessControlType.Allow));
        ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
        while (true)
        {
            using var server = NamedPipeServerStreamAcl.Create(HelperAdmin.PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, ps);
            await server.WaitForConnectionAsync();
            if (!Trusted(server)) { Diag.Log("ayudante: cliente no autorizado"); try { server.Disconnect(); } catch { } continue; }
            try { await Session(server); } catch (Exception e) { Diag.Log("ayudante: " + e.Message); }
        }
    }

    static async Task Session(NamedPipeServerStream pipe)
    {
        var target = CaptureTarget.Create(); var r = target.Current();
        var inj = new InputInjector { Target = target };
        using var cts = new CancellationTokenSource();
        ScreenGrab.Send(pipe, 9, Encoding.UTF8.GetBytes($"{r.Width} {r.Height} {AppInfo.Version.ToString(3)}"));
        ScreenGrab.Send(pipe, 4, Encoding.UTF8.GetBytes(target.Describe()));
        var stream = Task.Run(() => ScreenGrab.StreamLoop(pipe, target, true, () => "", cts.Token));
        var input = Task.Run(() => DesktopServer.ReadInput(pipe, inj, null, target, null, cts.Token));
        await Task.WhenAny(stream, input);
        cts.Cancel();
        try { await Task.WhenAll(stream, input); } catch { }
        inj.ReleaseAll();
        try { pipe.Disconnect(); } catch { }
    }
}

// Lado de AudioLan: abre la tubería del ayudante, si existe.
public static class HelperClient
{
    public record Open(Stream? Pipe, int W, int H, string Why);

    public static async Task<Open> TryOpen()
    {
        bool up; try { up = File.Exists(@"\\.\pipe\" + HelperAdmin.PipeName); } catch { up = false; }
        if (!up) return new(null, 0, 0, HelperAdmin.Status());
        NamedPipeClientStream? c = null;
        try
        {
            c = new NamedPipeClientStream(".", HelperAdmin.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await c.ConnectAsync(600);
            using var cts = new CancellationTokenSource(4000);
            var hdr = new byte[5]; await DesktopServer.ReadExact(c, hdr, 5, cts.Token);
            int len = BitConverter.ToInt32(hdr, 1);
            if (hdr[0] != 9 || len is < 3 or > 100) { c.Dispose(); return new(null, 0, 0, "rejected"); }
            var data = new byte[len]; await DesktopServer.ReadExact(c, data, len, cts.Token);
            var p = Encoding.UTF8.GetString(data).Split(' ');
            if (p.Length < 3 || p[2] != AppInfo.Version.ToString(3)) { c.Dispose(); return new(null, 0, 0, "rejected"); }
            return new(c, int.Parse(p[0]), int.Parse(p[1]), "ok");
        }
        catch { c?.Dispose(); return new(null, 0, 0, HelperAdmin.Status() == "active" ? "rejected" : "starting"); }
    }

    // Reenvía los fotogramas del ayudante al visor.
    public static void Pump(Stream pipe, NetworkStream ns, CancellationToken ct)
    {
        var hdr = new byte[5];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                ReadFull(pipe, hdr, 5);
                int len = BitConverter.ToInt32(hdr, 1);
                if (len < 0 || len > 64_000_000) return;
                var data = new byte[len]; ReadFull(pipe, data, len);
                lock (ns) { ns.Write(hdr, 0, 5); ns.Write(data, 0, len); }
            }
        }
        catch { }
    }

    static void ReadFull(Stream s, byte[] b, int n)
    {
        int got = 0;
        while (got < n) { int r = s.Read(b, got, n - got); if (r == 0) throw new EndOfStreamException(); got += r; }
    }
}
