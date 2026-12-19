using AIEngineConnectivity.Constants;
using AIEngineConnectivity.Synthesis;
using Microsoft.Extensions.Logging;
using System.Diagnostics;

namespace AIEngineSpeechSynthesis.Hosting;

public sealed class PiperModelProvisioner : ITtsModelProvisioner
{
    private static readonly SemaphoreSlim DownloadLock = new(1, 1);
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<PiperModelProvisioner> _logger;
    private KokoroModelPaths? _cachedPaths;

    public PiperModelProvisioner(
        IHttpClientFactory httpClientFactory,
        ILogger<PiperModelProvisioner> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<KokoroModelPaths> InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_cachedPaths is not null && AllFilesReady(_cachedPaths))
            return _cachedPaths;

        var modelDirectory = Path.GetFullPath(ResolvePath(TTSConstants.ModelFolder));
        var espeakDataDirectory = Path.Combine(modelDirectory, TTSConstants.VoicesFileName);
        var paths = new KokoroModelPaths(
            ModelPath: Path.Combine(modelDirectory, TTSConstants.ModelFileName),
            VoicePath: espeakDataDirectory);

        if (AllFilesReady(paths))
        {
            _logger.LogInformation("Piper TTS model ready at {Path}.", modelDirectory);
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

            var modelsRoot = Path.GetDirectoryName(modelDirectory)
                ?? throw new InvalidOperationException($"Invalid TTS model folder path: {modelDirectory}");
            Directory.CreateDirectory(modelsRoot);

            var baseUrl = TTSConstants.ModelBaseDownloadUrl.TrimEnd('/');
            var archiveUrl = $"{baseUrl}/{TTSConstants.ArchiveFileName}";
            var archiveTempPath = Path.Combine(modelsRoot, $"{TTSConstants.ArchiveFileName}.{Guid.NewGuid():N}.tmp");
            var extractTempDir = Path.Combine(modelsRoot, $"piper-extract-{Guid.NewGuid():N}");

            try
            {
                var httpClient = _httpClientFactory.CreateClient(nameof(PiperModelProvisioner));
                httpClient.Timeout = TimeSpan.FromMinutes(10);

                await DownloadWithRetryAsync(httpClient, archiveUrl, archiveTempPath, cancellationToken);
                Directory.CreateDirectory(extractTempDir);
                await ExtractTarAsync(archiveTempPath, extractTempDir, cancellationToken);

                var extractedModelDir = LocateExtractedModelDir(extractTempDir);
                if (Directory.Exists(modelDirectory))
                {
                    Directory.Delete(modelDirectory, recursive: true);
                }

                Directory.Move(extractedModelDir, modelDirectory);
            }
            finally
            {
                if (File.Exists(archiveTempPath))
                {
                    try { File.Delete(archiveTempPath); } catch { /* ignore cleanup failure */ }
                }
                if (Directory.Exists(extractTempDir))
                {
                    try { Directory.Delete(extractTempDir, recursive: true); } catch { /* ignore cleanup failure */ }
                }
            }

            if (!AllFilesReady(paths))
            {
                throw new InvalidDataException($"Extracted Piper TTS model at {modelDirectory} is missing required files.");
            }

            _logger.LogInformation("Piper TTS model provisioned at {Path}.", modelDirectory);
            _cachedPaths = paths;
            return paths;
        }
        finally
        {
            DownloadLock.Release();
        }
    }

    private async Task DownloadWithRetryAsync(HttpClient httpClient, string url, string destinationPath,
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
                    attempt, maxAttempts, TTSConstants.ArchiveFileName, delay.TotalSeconds);
                await Task.Delay(delay, cancellationToken);
            }
        }
    }

    private async Task DownloadFileAsync(HttpClient httpClient, string url, string destinationPath,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation("Downloading {FileName} from {Url}...", TTSConstants.ArchiveFileName, url);
        using var response = await httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
        await using (var target = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None,
            bufferSize: 81920, options: FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            await source.CopyToAsync(target, cancellationToken);
            await target.FlushAsync(cancellationToken);
        }

        var downloadedLength = new FileInfo(destinationPath).Length;
        if (downloadedLength <= 0)
            throw new InvalidDataException($"Downloaded archive is empty: {TTSConstants.ArchiveFileName}");

        if (response.Content.Headers.ContentLength is long expectedLength && downloadedLength != expectedLength)
        {
            throw new InvalidDataException(
                $"Incomplete download for {TTSConstants.ArchiveFileName}: expected {expectedLength} bytes, got {downloadedLength}.");
        }

        _logger.LogInformation("Downloaded {FileName} ({Bytes:N0} bytes).", TTSConstants.ArchiveFileName, downloadedLength);
    }

    private static async Task ExtractTarAsync(string archivePath, string destinationDir, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo("tar")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-xf");
        startInfo.ArgumentList.Add(archivePath);
        startInfo.ArgumentList.Add("-C");
        startInfo.ArgumentList.Add(destinationDir);

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start 'tar' to extract Piper TTS model.");

        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        var stderr = await stderrTask;

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Extracting Piper TTS archive failed (exit {process.ExitCode}): {stderr}");
        }
    }

    private static string LocateExtractedModelDir(string extractTempDir)
    {
        var expectedSubDir = Path.Combine(extractTempDir, Path.GetFileName(TTSConstants.ModelFolder));
        if (Directory.Exists(expectedSubDir))
            return expectedSubDir;

        var firstDir = Directory.GetDirectories(extractTempDir).FirstOrDefault();
        return firstDir ?? extractTempDir;
    }

    private static bool AllFilesReady(KokoroModelPaths paths)
    {
        var modelDir = Path.GetDirectoryName(paths.ModelPath);
        if (string.IsNullOrEmpty(modelDir))
            return false;

        var tokensPath = Path.Combine(modelDir, TTSConstants.TokensFileName);
        return IsValidFile(paths.ModelPath)
            && IsValidFile(tokensPath)
            && Directory.Exists(paths.VoicePath);
    }

    private static bool IsValidFile(string path) =>
        File.Exists(path) && new FileInfo(path).Length > 0;

    public static string ResolvePath(string configuredPath) =>
        Path.IsPathRooted(configuredPath) ? configuredPath
            : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, configuredPath);
}
