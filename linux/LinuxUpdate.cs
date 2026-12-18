using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace AudioLan;

// Actualización desde GitHub Releases: solo de este repositorio, con la suma SHA-256 publicada junto al .deb.
public static class LinuxUpdate
{
    public const string Repo = "D3M0N63/AudioLan", GhHost = "@github";
    static readonly string Prefix = $"https://github.com/{Repo}/releases/download/";

    public record Latest(Version V, string DebUrl, string Sha);

    public static async Task<Latest?> LatestAsync()
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/latest");
            req.Headers.UserAgent.ParseAdd("AudioLan-updater"); req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            using var r = await http.SendAsync(req);
            if (!r.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
            return Parse(doc.RootElement) is { } l ? l with { Sha = (await http.GetStringAsync(l.Sha)).Trim().Split(' ', '\t', '\r', '\n')[0] } : null;
        }
        catch { return null; }
    }

    // Lee el JSON de la release; `Sha` sale con la URL del .sha256 (se sustituye por la suma al descargarlo).
    public static Latest? Parse(JsonElement root)
    {
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean()) return null;
        if (!Version.TryParse(root.GetProperty("tag_name").GetString()?.TrimStart('v', 'V'), out var v)) return null;
        string? deb = null, sha = null;
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            var name = a.GetProperty("name").GetString(); var url = a.GetProperty("browser_download_url").GetString();
            if (name is null || url is null || !url.StartsWith(Prefix, StringComparison.Ordinal)) continue;
            if (name.EndsWith("_amd64.deb")) deb = url; else if (name.EndsWith("_amd64.deb.sha256")) sha = url;
        }
        return deb is null || sha is null ? null : new Latest(v, deb, sha);
    }

    public static async Task<UpdateInfo> CheckAsync()
    {
        var cur = AppInfo.Version;
        var l = await LatestAsync();
        return l is not null && l.V > cur ? new UpdateInfo(cur.ToString(3), GhHost, l.V.ToString(3), 1) : new UpdateInfo(cur.ToString(3), null, null, l is null ? 0 : 1);
    }

    // Descarga, comprueba la suma e instala con apt (pkexec pide la contraseña con el cuadro de Windows... el de la sesión).
    public static async Task<(bool Ok, string Msg)> ApplyAsync(Action restart)
    {
        var l = await LatestAsync();
        if (l is null) return (false, "No se pudo consultar GitHub (o la release no trae el .deb con su .sha256).");
        if (l.V <= AppInfo.Version) return (false, "Ya tienes la última versión.");
        var dir = Path.Combine(Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } c ? c : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache"), "audiolan");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"audiolan_{l.V.ToString(3)}_amd64.deb");
        try
        {
            using var dl = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            dl.DefaultRequestHeaders.UserAgent.ParseAdd("AudioLan-updater");
            await using (var fs = new FileStream(file, FileMode.Create, FileAccess.Write)) await (await dl.GetStreamAsync(l.DebUrl)).CopyToAsync(fs);
            string sum; await using (var fs = File.OpenRead(file)) sum = Convert.ToHexString(await SHA256.HashDataAsync(fs));
            if (!sum.Equals(l.Sha, StringComparison.OrdinalIgnoreCase)) { File.Delete(file); return (false, "La descarga llegó dañada. Inténtalo de nuevo."); }
        }
        catch (Exception e) { try { File.Delete(file); } catch { } return (false, "Falló la descarga: " + e.Message); }

        try
        {
            var psi = new ProcessStartInfo("pkexec") { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
            foreach (var a in new[] { "env", "DEBIAN_FRONTEND=noninteractive", "apt-get", "install", "-y", file }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            var err = p.StandardError.ReadToEndAsync(); var outp = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(600_000)) { try { p.Kill(true); } catch { } return (false, "La instalación tardó demasiado."); }
            if (p.ExitCode is 126 or 127) return (false, "Se canceló la petición de permisos (o falta pkexec/polkit).");
            if (p.ExitCode != 0) { var last = (await err + await outp).Trim().Split('\n').LastOrDefault() ?? "error"; return (false, "apt no pudo instalar: " + last); }
        }
        catch (Exception e) { return (false, "No se pudo instalar: " + e.Message); }
        try { File.Delete(file); } catch { }
        restart();
        return (true, "");
    }

    // Arranca la versión nueva cuando esta se cierre.
    public static void Relaunch(string[] args)
    {
        try
        {
            var exe = Environment.ProcessPath ?? "audiolan";
            var a = string.Join(" ", args.Select(x => $"'{x.Replace("'", "'\\''")}'"));
            Process.Start(new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", $"sleep 2; exec '{exe}' {a}" }, UseShellExecute = false, CreateNoWindow = true });
        }
        catch { }
    }
}
