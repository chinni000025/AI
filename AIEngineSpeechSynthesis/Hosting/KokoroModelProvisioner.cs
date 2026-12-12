using AIEngineConnectivity.Constants;
using AIEngineConnectivity.Synthesis;
using Microsoft.Extensions.Logging;

namespace AIEngineSpeechSynthesis.Hosting;

public sealed class KokoroModelProvisioner : ITtsModelProvisioner
{
    private static readonly SemaphoreSlim DownloadLock = new(1, 1);
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<KokoroModelProvisioner> _logger;
    private KokoroModelPaths? _cachedPaths;

    public KokoroModelProvisioner(
        IHttpClientFactory httpClientFactory,
        ILogger<KokoroModelProvisioner> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<KokoroModelPaths> InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_cachedPaths is not null && AllFilesReady(_cachedPaths))
            return _cachedPaths;

        var modelDirectory = Path.GetFullPath(ResolvePath(TTSConstants.ModelFolder));
        var paths = new KokoroModelPaths(
            ModelPath: Path.Combine(modelDirectory, TTSConstants.ModelFileName),
            VoicePath: Path.Combine(modelDirectory, TTSConstants.VoicesFileName));

        if (AllFilesReady(paths))
        {
            _logger.LogInformation("Kokoro TTS model ready at {Path}.", modelDirectory);
            _cachedPaths = paths;
            return paths;
        }

        await DownloadLock.WaitAsync(cancellationToken);
        try
        {
            if (AllFilesReady(paths))
            {
                _cachedPaths = paths;
                return paths;
            }

            Directory.CreateDirectory(modelDirectory);
            var baseUrl = TTSConstants.ModelBaseDownloadUrl.TrimEnd('/');
            var httpClient = _httpClientFactory.CreateClient(nameof(KokoroModelProvisioner));
            httpClient.Timeout = TimeSpan.FromMinutes(15);

            var files = new (string FileName, string LocalPath)[]
            {
                (TTSConstants.ModelFileName, paths.ModelPath),
                (TTSConstants.VoicesFileName, paths.VoicePath)
            };

            foreach (var (fileName, localPath) in files)
            {
                if (IsValidFile(localPath))
                    continue;

                await DownloadWithRetryAsync(httpClient, $"{baseUrl}/{fileName}", localPath, cancellationToken);
            }

            _logger.LogInformation("Kokoro TTS model provisioned at {Path}.", modelDirectory);
            _cachedPaths = paths;
            return paths;
        }
        finally
        {
            DownloadLock.Release();
        }
    }

    private async Task DownloadWithRetryAsync(HttpClient httpClient,
        string url, string destinationPath,
        CancellationToken cancellationToken)
    {
        const int maxAttempts = 3;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await DownloadFileAsync(httpClient, url, destinationPath, cancellationToken);
                return;
            }
            catch (Exception ex) when (attempt < maxAttempts && !cancellationToken.IsCancellationRequested)
            {
                var delay = TimeSpan.FromSeconds(Math.Pow(2, attempt));

                _logger.LogWarning(ex, "Attempt {Attempt}/{Max} downloading {FileName} failed. Retrying in {DelaySeconds}s...",
                    attempt, maxAttempts, Path.GetFileName(destinationPath), delay.TotalSeconds);

                await Task.Delay(delay, cancellationToken);
            }
        }
    }

    private async Task DownloadFileAsync(HttpClient httpClient, string url, string destinationPath, CancellationToken cancellationToken)
    {
        var tempPath = $"{destinationPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            _logger.LogInformation("Downloading {FileName} from {Url}...", Path.GetFileName(destinationPath), url);

            using var response = await httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();

            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var target = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None,
                bufferSize: 81920, options: FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await source.CopyToAsync(target, cancellationToken);
                await target.FlushAsync(cancellationToken);
            }

            var downloadedLength = new FileInfo(tempPath).Length;
            if (downloadedLength <= 0)
                throw new InvalidDataException($"Downloaded model file is empty: {destinationPath}");

            if (response.Content.Headers.ContentLength is long expectedLength && downloadedLength != expectedLength)
            {
                throw new InvalidDataException(
                    $"Incomplete download for {Path.GetFileName(destinationPath)}: expected {expectedLength} bytes, got {downloadedLength}.");
            }

            File.Move(tempPath, destinationPath, overwrite: true);
            _logger.LogInformation("Downloaded {FileName} ({Bytes:N0} bytes).", Path.GetFileName(destinationPath), downloadedLength);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* ignore cleanup failure */ }
            }
        }
    }

    private static bool AllFilesReady(KokoroModelPaths paths) =>
        IsValidFile(paths.ModelPath) && IsValidFile(paths.VoicePath);

    private static bool IsValidFile(string path) =>
        File.Exists(path) && new FileInfo(path).Length > 0;

    public static string ResolvePath(string configuredPath) =>
        Path.IsPathRooted(configuredPath) ? configuredPath
            : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, configuredPath);
}