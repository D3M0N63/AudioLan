using System.Security.Cryptography;

namespace AudioLan;

public record VersionInfo(string Version, string? Sha256);
public record UpdateInfo(string Current, string? Host, string? Version, int Reachable);

public static class AppInfo
{
    public static readonly Version Version = typeof(AppInfo).Assembly.GetName().Version ?? new Version(0, 0);

    // Cualquier .exe publicado sirve, sea cual sea su nombre. Con "dotnet run" el proceso es dotnet.exe y no se puede actualizar.
    public static string? ExePath
    {
        get
        {
            var p = Environment.ProcessPath;
            if (string.IsNullOrEmpty(p)) return null;
            return string.Equals(Path.GetFileNameWithoutExtension(p), "dotnet", StringComparison.OrdinalIgnoreCase) ? null : p;
        }
    }

    static readonly Lazy<string?> hash = new(() =>
    {
        var p = ExePath; if (p is null) return null;
        using var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(fs));
    });
    public static string? ExeHash => hash.Value;

    public static void CleanOldExe()
    {
        try { if (ExePath is { } p && File.Exists(p + ".old")) File.Delete(p + ".old"); } catch { }
    }
}
