using System.IO;
using System.IO.Compression;
using System.Net.Http;

namespace CnfLauncher;

/// <summary>
/// DLSS 5 Neural Rendering for AMD (DLSSNR-AMD with ACO Mode, MIT): larp's kgnr.dll, the model extractor and the
/// network's shaders, in bin\dlssnr. The full package carries them; an update from v1.x does not, because the
/// v1.x launcher's updater copies only larp.exe and the launcher. So they are fetched from this project's own
/// GitHub release as one zip, kept only if its SHA-256 is the one here, and unpacked into bin. No NVIDIA file is
/// in it: the runtime DLL can be downloaded separately on demand into nvidia-dlss\ and then extracted into
/// bin\dlssnr\dlssnr-amd.
/// </summary>
internal static class NrLibraries
{
    private const string BaseUrl =
        "https://github.com/" + Updater.RepoOwner + "/" + Updater.RepoName + "/releases/download/v2.0.0";

    /// <summary>On-demand download URL for nvngx_dlssnr.dll (downloaded only when the user clicks Download Runtime).</summary>
    internal const string RuntimeUrl =
        "https://huggingface.co/Bandukids/DLSS-Runtimes/resolve/main/nvngx_dlssnr.dll";

    internal const string RuntimeFileName = "nvngx_dlssnr.dll";

    /// <summary>Where Download Runtime saves nvngx_dlssnr.dll before Find &amp; Inject extracts the model.</summary>
    internal static string RuntimePath(string cnfRoot) => Path.Combine(cnfRoot, "nvidia-dlss", RuntimeFileName);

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

    /// <summary>
    /// Downloads nvngx_dlssnr.dll into nvidia-dlss\ via a temporary .part file, checks the PE header, and moves it
    /// into place atomically. Reports live progress text.
    /// </summary>
    internal static async Task<string> DownloadRuntimeAsync(string cnfRoot, IProgress<string> status, CancellationToken ct = default)
    {
        var final = RuntimePath(cnfRoot);
        var dir = Path.GetDirectoryName(final)!;
        Directory.CreateDirectory(dir);
        var part = final + ".part";

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"CNF-KittyGasm-Launcher/{Updater.LauncherVersion}");

        try
        {
            using (var resp = await http.GetAsync(RuntimeUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                var total = resp.Content.Headers.ContentLength ?? 0;
                await using var input = await resp.Content.ReadAsStreamAsync(ct);
                await using var output = File.Create(part);
                var buffer = new byte[81920];
                long done = 0;
                int n, lastPct = -1;
                long lastMb = -1;
                while ((n = await input.ReadAsync(buffer, ct)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, n), ct);
                    done += n;
                    if (total > 0)
                    {
                        var pct = (int)Math.Clamp(done * 100 / total, 0, 99);
                        if (pct != lastPct)
                        {
                            lastPct = pct;
                            status.Report($"Downloading {RuntimeFileName}… {pct}% ({done >> 20} / {total >> 20} MB)");
                        }
                    }
                    else
                    {
                        var mb = done >> 20;
                        if (mb != lastMb)
                        {
                            lastMb = mb;
                            status.Report($"Downloading {RuntimeFileName}… {mb} MB");
                        }
                    }
                }
            }

            var info = new FileInfo(part);
            if (info.Length < 1_000_000)
                throw new InvalidDataException($"{RuntimeFileName} download was unexpectedly small ({info.Length:N0} bytes).");
            var magic = new byte[2];
            await using (var check = File.OpenRead(part))
            {
                if (await check.ReadAsync(magic, ct) < 2 || magic[0] != (byte)'M' || magic[1] != (byte)'Z')
                    throw new InvalidDataException($"{RuntimeFileName} is not a valid Windows DLL.");
            }

            File.Move(part, final, overwrite: true);
            return final;
        }
        finally
        {
            if (File.Exists(part))
            {
                try { File.Delete(part); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }
}
