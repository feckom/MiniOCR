using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace MiniOCR.App.Services;

/// <summary>
/// Manages local .cache assets (llama.cpp Windows CUDA binaries and MiniCPM-OCR 1.0 GGUF weights),
/// automatically downloading missing files on demand.
/// </summary>
public sealed class CacheAssetManager : IDisposable
{
    private const string LlamaReleasesApi = "https://api.github.com/repos/ggml-org/llama.cpp/releases?per_page=15";
    private const string ModelRepoBaseUrl = "https://huggingface.co/openbmb/MiniCPM-OCR-1.0-gguf/resolve/main";
    private const long MinModelBytes = 50L * 1024 * 1024;
    private static readonly TimeSpan StreamReadIdleTimeout = TimeSpan.FromSeconds(60);

    public const string ModelFileName = "MiniCPM-OCR-1_0-Q8_0.gguf";
    public const string MmprojFileName = "mmproj-model-f16-4x.gguf";

    private readonly HttpClient _http;
    private bool _disposed;

    public string CacheDirectory { get; }
    public string LlamaDirectory => Path.Combine(CacheDirectory, "llama");
    public string ModelsDirectory => Path.Combine(CacheDirectory, "models");
    public string LlamaServerExePath => Path.Combine(LlamaDirectory, "llama-server.exe");
    public string ModelPath => Path.Combine(ModelsDirectory, ModelFileName);
    public string MmprojPath => Path.Combine(ModelsDirectory, MmprojFileName);

    public CacheAssetManager()
    {
        CacheDirectory = ResolveCacheDirectory();
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(30),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        _http = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("MiniOCR/1.0");
    }

    /// <summary>
    /// Checks whether llama-server.exe, CUDA runtime DLLs, and both GGUF model files are present and valid.
    /// </summary>
    public bool AreAllAssetsPresent()
    {
        return IsLlamaRuntimeComplete()
            && File.Exists(ModelPath) && new FileInfo(ModelPath).Length > MinModelBytes
            && File.Exists(MmprojPath) && new FileInfo(MmprojPath).Length > MinModelBytes;
    }

    private bool IsLlamaRuntimeComplete()
    {
        if (!File.Exists(LlamaServerExePath) || !Directory.Exists(LlamaDirectory))
        {
            return false;
        }

        // Verify ggml-cuda.dll and CUDA runtime libraries (cudart64_*.dll, cublas64_*.dll) are present
        // so an interrupted extraction between llama.zip and cudart.zip is properly repaired.
        var ggmlCudaPath = Path.Combine(LlamaDirectory, "ggml-cuda.dll");
        if (!File.Exists(ggmlCudaPath))
        {
            return false;
        }

        var hasCudart = Directory.EnumerateFiles(LlamaDirectory, "cudart64_*.dll", SearchOption.TopDirectoryOnly).Any();
        var hasCublas = Directory.EnumerateFiles(LlamaDirectory, "cublas64_*.dll", SearchOption.TopDirectoryOnly).Any();
        return hasCudart && hasCublas;
    }

    /// <summary>
    /// Ensures all required runtime binaries and model files exist in .cache, downloading any missing items.
    /// </summary>
    public async Task EnsureAssetsAsync(
        LocalizationService loc,
        IProgress<string> status,
        IProgress<double?> progress,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        Directory.CreateDirectory(CacheDirectory);
        Directory.CreateDirectory(LlamaDirectory);
        Directory.CreateDirectory(ModelsDirectory);

        if (!IsLlamaRuntimeComplete())
        {
            await DownloadLlamaCppCudaAsync(loc, status, progress, cancellationToken);
        }

        if (!File.Exists(ModelPath) || new FileInfo(ModelPath).Length <= MinModelBytes)
        {
            var url = $"{ModelRepoBaseUrl}/{ModelFileName}";
            await DownloadFileAsync(url, ModelPath, ModelFileName, loc, status, progress, cancellationToken);
        }

        if (!File.Exists(MmprojPath) || new FileInfo(MmprojPath).Length <= MinModelBytes)
        {
            var url = $"{ModelRepoBaseUrl}/{MmprojFileName}";
            await DownloadFileAsync(url, MmprojPath, MmprojFileName, loc, status, progress, cancellationToken);
        }

        progress.Report(100);
        status.Report(loc.Get("CacheAssetsReady"));
    }

    private async Task DownloadLlamaCppCudaAsync(
        LocalizationService loc,
        IProgress<string> status,
        IProgress<double?> progress,
        CancellationToken cancellationToken)
    {
        status.Report(loc.Get("QueryingLlamaRelease"));
        progress.Report(null);

        using var apiCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        apiCts.CancelAfter(TimeSpan.FromSeconds(45));

        using var response = await _http.GetAsync(LlamaReleasesApi, apiCts.Token);
        response.EnsureSuccessStatusCode();

        await using var jsonStream = await response.Content.ReadAsStreamAsync(apiCts.Token);
        using var doc = await JsonDocument.ParseAsync(jsonStream, cancellationToken: apiCts.Token);

        var releases = doc.RootElement.EnumerateArray();
        var matchingAssets = releases
            .Select(r => r.GetProperty("assets").EnumerateArray()
                .Select(a => new
                {
                    Name = a.GetProperty("name").GetString() ?? string.Empty,
                    Url = a.GetProperty("browser_download_url").GetString() ?? string.Empty
                })
                .ToList())
            .Select(assets => new
            {
                Assets = assets,
                LlamaAsset = assets
                    .Where(a => a.Name.StartsWith("llama-", StringComparison.OrdinalIgnoreCase)
                             && a.Name.Contains("-bin-win-cuda-", StringComparison.OrdinalIgnoreCase)
                             && a.Name.EndsWith("-x64.zip", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(a => a.Name.Contains("12.4", StringComparison.OrdinalIgnoreCase))
                    .FirstOrDefault()
            })
            .FirstOrDefault(x => x.LlamaAsset is not null);

        if (matchingAssets?.LlamaAsset is null)
        {
            throw new InvalidOperationException("Could not find a Windows CUDA x64 binary archive in recent llama.cpp releases.");
        }

        var llamaAsset = matchingAssets.LlamaAsset;
        var assets = matchingAssets.Assets;

        var cudaMarkerIdx = llamaAsset.Name.IndexOf("bin-win-cuda-", StringComparison.OrdinalIgnoreCase);
        var expectedSuffix = llamaAsset.Name[cudaMarkerIdx..];
        var cudartAsset = assets
            .FirstOrDefault(a => a.Name.StartsWith("cudart-llama-", StringComparison.OrdinalIgnoreCase)
                              && a.Name.EndsWith(expectedSuffix, StringComparison.OrdinalIgnoreCase));

        var tempDir = Path.Combine(CacheDirectory, "_tmp");
        if (Directory.Exists(tempDir))
        {
            Directory.Delete(tempDir, recursive: true);
        }
        Directory.CreateDirectory(tempDir);

        try
        {
            if (!File.Exists(LlamaServerExePath) || !File.Exists(Path.Combine(LlamaDirectory, "ggml-cuda.dll")))
            {
                var llamaZip = Path.Combine(tempDir, llamaAsset.Name);
                await DownloadFileAsync(llamaAsset.Url, llamaZip, llamaAsset.Name, loc, status, progress, cancellationToken);

                status.Report(loc.Format("ExtractingArchiveFormat", llamaAsset.Name));
                progress.Report(null);
                await ExtractZipAsync(llamaZip, LlamaDirectory, cancellationToken);
            }

            if (cudartAsset is not null)
            {
                var cudartZip = Path.Combine(tempDir, cudartAsset.Name);
                await DownloadFileAsync(cudartAsset.Url, cudartZip, cudartAsset.Name, loc, status, progress, cancellationToken);

                status.Report(loc.Format("ExtractingArchiveFormat", cudartAsset.Name));
                progress.Report(null);
                await ExtractZipAsync(cudartZip, LlamaDirectory, cancellationToken);
            }

            await Task.Run(FlattenNestedLlamaDirectoryIfNeeded, cancellationToken);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
            catch
            {
                // Ignore best-effort temporary folder cleanup errors.
            }
        }

        if (!File.Exists(LlamaServerExePath))
        {
            throw new FileNotFoundException("llama-server.exe was not found after extracting the llama.cpp archive.", LlamaServerExePath);
        }
    }

    private static Task ExtractZipAsync(string zipPath, string destinationDirectory, CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            using var archive = ZipFile.OpenRead(zipPath);
            var fullDestRoot = Path.GetFullPath(destinationDirectory);
            if (!fullDestRoot.EndsWith(Path.DirectorySeparatorChar))
            {
                fullDestRoot += Path.DirectorySeparatorChar;
            }

            foreach (var entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var targetPath = Path.GetFullPath(Path.Combine(destinationDirectory, entry.FullName));
                if (!targetPath.StartsWith(fullDestRoot, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException($"Archive entry '{entry.FullName}' points outside target directory.");
                }

                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(targetPath);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                entry.ExtractToFile(targetPath, overwrite: true);
            }
        }, cancellationToken);
    }

    private void FlattenNestedLlamaDirectoryIfNeeded()
    {
        if (File.Exists(LlamaServerExePath))
        {
            return;
        }

        var nestedExe = Directory.GetFiles(LlamaDirectory, "llama-server.exe", SearchOption.AllDirectories).FirstOrDefault();
        if (nestedExe is null)
        {
            return;
        }

        var nestedRoot = Path.GetDirectoryName(nestedExe)!;
        foreach (var dir in Directory.GetDirectories(nestedRoot, "*", SearchOption.AllDirectories))
        {
            var relDir = Path.GetRelativePath(nestedRoot, dir);
            Directory.CreateDirectory(Path.Combine(LlamaDirectory, relDir));
        }

        foreach (var file in Directory.GetFiles(nestedRoot, "*", SearchOption.AllDirectories))
        {
            var relFile = Path.GetRelativePath(nestedRoot, file);
            var destFile = Path.Combine(LlamaDirectory, relFile);
            Directory.CreateDirectory(Path.GetDirectoryName(destFile)!);
            File.Move(file, destFile, overwrite: true);
        }

        try
        {
            Directory.Delete(nestedRoot, recursive: true);
        }
        catch
        {
            // Ignore cleanup failure of empty nested folder.
        }
    }

    private async Task DownloadFileAsync(
        string url,
        string destinationPath,
        string assetName,
        LocalizationService loc,
        IProgress<string> status,
        IProgress<double?> progress,
        CancellationToken cancellationToken)
    {
        var partPath = destinationPath + ".part";
        if (File.Exists(partPath))
        {
            File.Delete(partPath);
        }

        status.Report(loc.Format("DownloadingAssetFormat", assetName));

        using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        headerCts.CancelAfter(TimeSpan.FromSeconds(45));

        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, headerCts.Token);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength;
        await using var sourceStream = await response.Content.ReadAsStreamAsync(cancellationToken);

        var rentedBuffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            await using (var targetStream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                long totalRead = 0;
                var lastReportTick = Stopwatch.GetTimestamp();
                var reportIntervalTicks = (long)(Stopwatch.Frequency * 0.15);

                while (true)
                {
                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    readCts.CancelAfter(StreamReadIdleTimeout);

                    int bytesRead;
                    try
                    {
                        bytesRead = await sourceStream.ReadAsync(rentedBuffer.AsMemory(0, 65536), readCts.Token);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        throw new TimeoutException($"Network connection stalled while downloading {assetName}.");
                    }

                    if (bytesRead == 0)
                    {
                        break;
                    }

                    await targetStream.WriteAsync(rentedBuffer.AsMemory(0, bytesRead), cancellationToken);
                    totalRead += bytesRead;

                    var nowTick = Stopwatch.GetTimestamp();
                    if (nowTick - lastReportTick >= reportIntervalTicks)
                    {
                        lastReportTick = nowTick;
                        if (totalBytes is > 0)
                        {
                            var pct = (double)totalRead / totalBytes.Value * 100.0;
                            progress.Report(pct);
                            status.Report(loc.Format(
                                "DownloadingProgressKnownFormat",
                                assetName,
                                totalRead / 1048576.0,
                                totalBytes.Value / 1048576.0,
                                pct));
                        }
                        else
                        {
                            progress.Report(null);
                            status.Report(loc.Format(
                                "DownloadingProgressUnknownFormat",
                                assetName,
                                totalRead / 1048576.0));
                        }
                    }
                }
            }

            File.Move(partPath, destinationPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(partPath))
                {
                    File.Delete(partPath);
                }
            }
            catch
            {
                // Best-effort cleanup of incomplete .part file.
            }
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rentedBuffer);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _http.Dispose();
    }

    /// <summary>
    /// The cache always lives in ".cache" next to the executable, so the application folder
    /// (MiniOCR.exe + .cache) can be copied or moved as a single portable unit.
    /// </summary>
    private static string ResolveCacheDirectory()
    {
        return Path.Combine(AppContext.BaseDirectory, ".cache");
    }
}
