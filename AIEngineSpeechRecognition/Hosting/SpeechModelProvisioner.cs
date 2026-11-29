using AIEngineConnectivity.Constants;
using AIEngineConnectivity.SpeechRecognition;
using Microsoft.Extensions.Logging;

namespace AIEngineSpeechRecognition.Hosting;

public sealed class SpeechModelProvisioner : ISpeechModelProvisioner
{
    private static readonly SemaphoreSlim DownloadLock = new(1, 1);
    private readonly ILogger<SpeechModelProvisioner> _logger;
    private StreamingModelPaths? _cachedPaths;

    public SpeechModelProvisioner(ILogger<SpeechModelProvisioner> logger)
    {
        _logger = logger;
    }

    public async Task<StreamingModelPaths> InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_cachedPaths is not null)
        {
            return _cachedPaths;
        }

        var modelDirectory = Path.GetFullPath(ResolvePath(STTConstants.ModelFolder));
        var paths = new StreamingModelPaths(
            EncoderPath: Path.Combine(modelDirectory, STTConstants.EncoderFileName),
            DecoderPath: Path.Combine(modelDirectory, STTConstants.DecoderFileName),
            JoinerPath: Path.Combine(modelDirectory, STTConstants.JoinerFileName),
            TokensPath: Path.Combine(modelDirectory, STTConstants.TokensFileName));

        if (AllFilesReady(paths))
        {
            _logger.LogInformation("Sherpa speech model ready at {Path}.", modelDirectory);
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
            var baseUrl = STTConstants.ModelBaseDownloadUrl.TrimEnd('/');

            using var httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };

            var files = new (string FileName, string LocalPath)[]
            {
                (STTConstants.EncoderFileName, paths.EncoderPath),
                (STTConstants.DecoderFileName, paths.DecoderPath),
                (STTConstants.JoinerFileName, paths.JoinerPath),
                (STTConstants.TokensFileName, paths.TokensPath)
            };

            foreach (var (fileName, localPath) in files)
            {
                if (IsValidFile(localPath))
                {
                    continue;
                }

                await DownloadFileAsync(httpClient, $"{baseUrl}/{fileName}", localPath, cancellationToken);
            }

            _logger.LogInformation("Sherpa speech model provisioned at {Path}.", modelDirectory);
            _cachedPaths = paths;
            return paths;
        }
        finally
        {
            DownloadLock.Release();
        }
    }

    private async Task DownloadFileAsync(
        HttpClient httpClient,
        string url,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        // Write to a unique sibling .tmp file and atomically rename on completion
        // so interrupted downloads never leave a corrupted model file behind.
        var tempPath = $"{destinationPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            _logger.LogInformation("Downloading {FileName} from {Url}...", Path.GetFileName(destinationPath), url);

            using var response = await httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();

            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var target = new FileStream(
                tempPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                options: FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await source.CopyToAsync(target, cancellationToken);
                await target.FlushAsync(cancellationToken);
            }

            var downloadedLength = new FileInfo(tempPath).Length;
            if (downloadedLength <= 0)
            {
                throw new InvalidDataException($"Downloaded model file is empty: {destinationPath}");
            }

            if (response.Content.Headers.ContentLength is long expectedLength && downloadedLength != expectedLength)
            {
                throw new InvalidDataException($"Incomplete download for {Path.GetFileName(destinationPath)}: expected {expectedLength} bytes, got {downloadedLength}.");
            }

            File.Move(tempPath, destinationPath, overwrite: true);
            _logger.LogInformation("Downloaded {FileName} ({Bytes:N0} bytes).", Path.GetFileName(destinationPath), downloadedLength);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    private static bool AllFilesReady(StreamingModelPaths paths) =>
        IsValidFile(paths.EncoderPath) &&
        IsValidFile(paths.DecoderPath) &&
        IsValidFile(paths.JoinerPath) &&
        IsValidFile(paths.TokensPath);

    private static bool IsValidFile(string path) =>
        File.Exists(path) && new FileInfo(path).Length > 0;

    public static string ResolvePath(string configuredPath) =>
        Path.IsPathRooted(configuredPath) ? configuredPath
            : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, configuredPath);
}
