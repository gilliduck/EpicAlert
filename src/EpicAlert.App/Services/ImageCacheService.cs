using System.Security.Cryptography;
using System.Text;

namespace EpicAlert.App.Services;

public sealed class ImageCacheService
{
    private const long MaxImageBytes = 5 * 1024 * 1024;
    private static readonly TimeSpan CacheRetention = TimeSpan.FromDays(14);

    private readonly HttpClient _httpClient;
    private readonly FileLogger _logger;

    public string CacheDirectory { get; }

    public ImageCacheService(string dataDirectory, HttpClient httpClient, FileLogger logger)
    {
        CacheDirectory = Path.Combine(dataDirectory, "cache");
        _httpClient = httpClient;
        _logger = logger;
    }

    public async Task<string?> GetOrDownloadImageAsync(string? imageUrl, string offerId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(imageUrl) ||
            !Uri.TryCreate(imageUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        try
        {
            Directory.CreateDirectory(CacheDirectory);

            var ext = ResolveExtension(uri.AbsolutePath);
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(imageUrl)))[..12];
            var safeId = SanitizeFileName(offerId);
            var filePath = Path.Combine(CacheDirectory, $"{safeId}_{hash}{ext}");

            if (File.Exists(filePath) && new FileInfo(filePath).Length > 0)
            {
                return filePath;
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

            using var response = await _httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            if (response.Content.Headers.ContentLength is > MaxImageBytes)
            {
                _logger.Warn($"Skipping hero image exceeding size limit ({response.Content.Headers.ContentLength} bytes): {imageUrl}");
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false);
            var tempPath = filePath + ".tmp";

            await using (var fs = File.Create(tempPath))
            {
                var buffer = new byte[81920];
                long totalRead = 0;
                int read;
                while ((read = await stream.ReadAsync(buffer, timeoutCts.Token).ConfigureAwait(false)) > 0)
                {
                    totalRead += read;
                    if (totalRead > MaxImageBytes)
                    {
                        fs.Close();
                        TryDelete(tempPath);
                        _logger.Warn($"Aborted hero image download exceeding size limit: {imageUrl}");
                        return null;
                    }

                    await fs.WriteAsync(buffer.AsMemory(0, read), timeoutCts.Token).ConfigureAwait(false);
                }
            }

            File.Move(tempPath, filePath, overwrite: true);
            return filePath;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Warn($"Failed to cache hero image '{imageUrl}': {ex.Message}");
            return null;
        }
    }

    public void PruneOldImages()
    {
        try
        {
            if (!Directory.Exists(CacheDirectory))
            {
                return;
            }

            var cutoffUtc = DateTime.UtcNow - CacheRetention;
            foreach (var file in Directory.EnumerateFiles(CacheDirectory))
            {
                var info = new FileInfo(file);
                if (info.LastWriteTimeUtc < cutoffUtc)
                {
                    TryDelete(file);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"Failed to prune image cache: {ex.Message}");
        }
    }

    private static string ResolveExtension(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => ".jpg",
            ".png" => ".png",
            ".webp" => ".webp",
            _ => ".jpg"
        };
    }

    private static string SanitizeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = value.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        var sanitized = new string(chars);
        return sanitized.Length > 32 ? sanitized[..32] : sanitized;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}
