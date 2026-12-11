using System.IO;
using System.IO.Compression;

namespace CnfLauncher;

/// <summary>
/// DLSS 5 Neural Rendering for AMD (DLSSNR-AMD with ACO Mode, MIT): larp's kgnr.dll, the model extractor and the
/// network's shaders, in bin\dlssnr. The full package carries them; an update from v1.x does not, because the
/// v1.x launcher's updater copies only larp.exe and the launcher. So they are fetched from this project's own
/// GitHub release as one zip, kept only if its SHA-256 is the one here, and unpacked into bin. No NVIDIA file is
/// in it: the model is made later from the player's own nvngx_dlssnr.dll.
/// </summary>
internal static class NrLibraries
{
    private const string BaseUrl =
        "https://github.com/" + Updater.RepoOwner + "/" + Updater.RepoName + "/releases/download/v2.0.0";

    /// <summary>Download size, for the prompt.</summary>
    internal const string DownloadSize = "23 MB";

    private static readonly (string Name, string Sha256, long Size)[] Files =
    {
        ("CNF-KittyGasm-v2.0.0-dlss5-amd.zip", "6a2a1c14cc5d4b0cf9093b275fbc6f1fd7215c3243a6b987224b16671529eea0", 24_105_330),
    };

    /// <summary>
    /// Downloads the zip into bin\dlssnr-download, checked against its SHA-256 before it is used, unpacks it into
    /// bin (it holds bin\dlssnr\...) and removes the download. Reports progress in percent of the bytes.
    /// </summary>
    internal static async Task DownloadAsync(string cnfRoot, IProgress<int> percent, CancellationToken ct = default)
    {
        var bin = Path.Combine(cnfRoot, "bin");
        var temp = Path.Combine(bin, "dlssnr-download");
        Directory.CreateDirectory(temp);
        await VerifiedDownload.FetchAsync(BaseUrl, Files, temp, percent, ct);
        var zip = Path.Combine(temp, Files[0].Name);
        await Task.Run(() => ZipFile.ExtractToDirectory(zip, bin, overwriteFiles: true), ct);
        try { Directory.Delete(temp, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
