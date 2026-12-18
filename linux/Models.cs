namespace AudioLan;

// Mismos contratos JSON que la versión de Windows, para que ambas se entiendan por la red.
public record MediaInfo(string? App, string? Title, string? Artist, string Status, string? Album = null, double? Position = null, double? Duration = null)
{
    public static string? FriendlyApp(string? app) => string.IsNullOrWhiteSpace(app) ? null : app;      // en Linux ya viene con nombre legible
}
public record AppSession(string Id, string Name, int Volume, bool Muted, bool Playing);
public record AudioState(string Host, int Volume, bool Muted, MediaInfo? Media, bool AudioServer = false, string? Alias = null);
public record ListenState(string? Host, string State);
public record PeerView(string Host, bool Online, string? Error, AudioState? State);

record VolumeReq(int Value);
record MuteReq(bool Muted);
record AliasReq(string? Name);
record ListenReq(string Host);
record AppVolumeReq(string Id, int Value);
record AppMuteReq(string Id, bool Muted);
record StopReq(string? Host);
record ApplyReq(string Host);
record AddPeerReq(string Url, string Token);
