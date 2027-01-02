using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Hosting;

namespace AudioLan;

// Mantiene abierto el túnel de Cloudflare mientras AudioLan esté abierto: lo arranca oculto, lo vuelve a levantar si se cae
// y lo cierra con AudioLan. Solo actúa si existen, en %LOCALAPPDATA%\AudioLan\tunnel, cloudflared.exe y tunnel.token.
public sealed class TunnelService : BackgroundService
{
    static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AudioLan", "tunnel");
    static readonly string Exe = Path.Combine(Dir, "cloudflared.exe"), TokenFile = Path.Combine(Dir, "tunnel.token");
    IntPtr job;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(Exe) || !File.Exists(TokenFile)) return;
        job = MakeJob();
        int fails = 0;
        while (!ct.IsCancellationRequested)
        {
            Process? p = null; var t0 = DateTime.UtcNow;
            try
            {
                p = Process.Start(new ProcessStartInfo(Exe)
                {
                    Arguments = $"tunnel --no-autoupdate --logfile \"{Path.Combine(Dir, "tunnel.log")}\" run --token-file \"{TokenFile}\"",
                    WorkingDirectory = Dir, UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
                });
                if (p is not null && job != IntPtr.Zero) AssignProcessToJobObject(job, p.Handle);
                Diag.Log($"túnel: cloudflared iniciado (pid {p?.Id})");
                if (p is not null) await p.WaitForExitAsync(ct);
                Diag.Log($"túnel: cloudflared terminó (código {p?.ExitCode})");
            }
            catch (OperationCanceledException) { break; }
            catch (Exception e) { Diag.Log("túnel: " + e.Message); }
            finally { try { if (p is { HasExited: false }) p.Kill(true); p?.Dispose(); } catch { } }
            fails = DateTime.UtcNow - t0 > TimeSpan.FromMinutes(1) ? 0 : Math.Min(fails + 1, 6);      // si se cae enseguida, espera más cada vez (hasta 1 min)
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Min(60, 3 << fails)), ct); } catch { break; }
        }
    }

    public override Task StopAsync(CancellationToken ct) { var t = base.StopAsync(ct); if (job != IntPtr.Zero) { CloseHandle(job); job = IntPtr.Zero; } return t; }

    // Un «trabajo» de Windows con cierre en cascada: si AudioLan termina de cualquier forma, Windows cierra también cloudflared.
    static IntPtr MakeJob()
    {
        var h = CreateJobObject(IntPtr.Zero, null);
        if (h == IntPtr.Zero) return IntPtr.Zero;
        var info = new EXTENDED_LIMIT { Basic = new BASIC_LIMIT { LimitFlags = 0x2000 } };      // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        int len = Marshal.SizeOf<EXTENDED_LIMIT>(); var ptr = Marshal.AllocHGlobal(len);
        try { Marshal.StructureToPtr(info, ptr, false); if (!SetInformationJobObject(h, 9, ptr, (uint)len)) { CloseHandle(h); return IntPtr.Zero; } }
        finally { Marshal.FreeHGlobal(ptr); }
        return h;
    }

    [StructLayout(LayoutKind.Sequential)] struct BASIC_LIMIT { public long PerProcessUserTimeLimit, PerJobUserTimeLimit; public uint LimitFlags; public UIntPtr MinWs, MaxWs; public uint ActiveProcessLimit; public UIntPtr Affinity; public uint Priority, SchedulingClass; }
    [StructLayout(LayoutKind.Sequential)] struct IO_COUNTERS { public ulong A, B, C, D, E, F; }
    [StructLayout(LayoutKind.Sequential)] struct EXTENDED_LIMIT { public BASIC_LIMIT Basic; public IO_COUNTERS Io; public UIntPtr ProcessMem, JobMem, PeakProcess, PeakJob; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr attrs, string? name);
    [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int cls, IntPtr info, uint len);
    [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
}
