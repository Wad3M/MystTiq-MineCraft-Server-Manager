using ASimpleMinecraftServer.Core;
using ASimpleMinecraftServer.Services;
using System.IO;

namespace ASimpleMinecraftServer.Installers;

/// <summary>
/// Mohist, Youer and Arclight: one launcher JAR (checksum checked) saved as server.jar. It
/// downloads its Forge/NeoForge libraries itself the first time the server starts.
/// </summary>
public sealed class HybridInstaller(DownloadService downloads, VersionManager versions, string serverType) : IServerTypeInstaller
{
    public async Task InstallAsync(ServerInstallRequest request, CancellationToken cancellationToken = default)
    {
        var download = await versions.ResolveDownloadAsync(serverType, request.Version, cancellationToken);
        await downloads.DownloadVerifiedAsync(download, Path.Combine(request.Folder, "server.jar"), cancellationToken);
    }
}
