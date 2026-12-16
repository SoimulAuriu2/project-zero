using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ZeroBuilder.Infrastructure.Paths;

public sealed record RemoteWallpaperEntry(
    string RelativeRepoPath,
    string FileName,
    string DisplayName,
    string CategoryLabel,
    string RawDownloadUrl);

/// <summary>
/// Opt-in, on-demand catalog client for ilyamiro/shell-wallpapers on GitHub.
/// Performs zero network I/O at startup and only fetches when requested by the user.
/// Validates all repository URLs strictly against https://api.github.com and
/// https://raw.githubusercontent.com/ilyamiro/shell-wallpapers/.
/// </summary>
public sealed class GitHubWallpaperCatalogService
{
    public const string RepositoryWebUrl = "https://github.com/ilyamiro/shell-wallpapers";
    private const string TreeApiUrl = "https://api.github.com/repos/ilyamiro/shell-wallpapers/git/trees/master?recursive=1";
    private const string RawRepoMainPrefix = "https://raw.githubusercontent.com/ilyamiro/shell-wallpapers/master/";
    private const long MaxDownloadBytes = 25L * 1024L * 1024L;
    private static readonly TimeSpan IndexCacheTtl = TimeSpan.FromHours(24);
    private static readonly string[] AllowedExtensions = [".png", ".jpg", ".jpeg", ".webp"];

    private static readonly HttpClient SharedClient = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ProjectZero-ZeroBuilder", "1.2"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public static bool IsAllowedDownloadUri(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(uri.Host, "raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase)) return false;
        return uri.AbsolutePath.StartsWith("/ilyamiro/shell-wallpapers/", StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryBuildSafeRawUrl(
        string? relativeRepoPath,
        out string rawUrl,
        out string safeCacheFileName)
    {
        rawUrl = string.Empty;
        safeCacheFileName = string.Empty;
        if (string.IsNullOrWhiteSpace(relativeRepoPath)) return false;

        var normalized = relativeRepoPath.Trim().Replace('\\', '/');
        if (normalized.StartsWith('/') || normalized.Contains('?') || normalized.Contains('#')) return false;
        if (!normalized.StartsWith("images/", StringComparison.OrdinalIgnoreCase)) return false;

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2) return false;
        foreach (var seg in segments)
        {
            if (seg is "." or "..") return false;
        }

        var fileName = segments[^1];
        if (fileName.Equals("preview.png", StringComparison.OrdinalIgnoreCase)) return false;

        var ext = Path.GetExtension(fileName);
        if (!AllowedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase)) return false;

        var encodedSegments = string.Join('/', segments.Select(Uri.EscapeDataString));
        var candidateUrl = RawRepoMainPrefix + encodedSegments;
        if (!IsAllowedDownloadUri(candidateUrl)) return false;

        rawUrl = candidateUrl;
        safeCacheFileName = SanitizeCacheFileName(string.Join('_', segments.Skip(1)));
        return !string.IsNullOrEmpty(safeCacheFileName);
    }

    public static string SanitizeCacheFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        var baseName = Path.GetFileName(name);
        if (string.IsNullOrWhiteSpace(baseName)) return string.Empty;

        var sb = new StringBuilder(baseName.Length);
        foreach (var ch in baseName)
        {
            sb.Append(char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_' ? ch : '_');
        }

        var result = sb.ToString().Trim('_');
        return result.Length > 120 ? result[^120..] : result;
    }

    public static string GetLocalCachePath(string workDirectory, RemoteWallpaperEntry entry)
    {
        if (!TryBuildSafeRawUrl(entry.RelativeRepoPath, out _, out var safeName))
        {
            safeName = SanitizeCacheFileName(entry.FileName);
        }

        return Path.Combine(GetCacheRoot(workDirectory), "images", safeName);
    }

    public async Task<IReadOnlyList<RemoteWallpaperEntry>> FetchCatalogAsync(
        string workDirectory,
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        var cacheRoot = GetCacheRoot(workDirectory);
        var indexPath = Path.Combine(cacheRoot, "index.json");

        if (!forceRefresh && File.Exists(indexPath))
        {
            var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(indexPath);
            if (age >= TimeSpan.Zero && age < IndexCacheTtl)
            {
                try
                {
                    var cachedJson = await File.ReadAllTextAsync(indexPath, ct).ConfigureAwait(false);
                    var cached = JsonSerializer.Deserialize<List<RemoteWallpaperEntry>>(cachedJson);
                    if (cached is { Count: > 0 })
                    {
                        return cached;
                    }
                }
                catch
                {
                    // Fall through cleanly to fresh fetch
                }
            }
        }

        using var response = await SharedClient.GetAsync(TreeApiUrl, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        var entries = new List<RemoteWallpaperEntry>();
        if (doc.RootElement.TryGetProperty("tree", out var treeEl) && treeEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in treeEl.EnumerateArray())
            {
                if (!item.TryGetProperty("type", out var typeEl) || typeEl.GetString() != "blob") continue;
                if (!item.TryGetProperty("path", out var pathEl)) continue;

                var relPath = pathEl.GetString();
                if (!TryBuildSafeRawUrl(relPath, out var rawUrl, out _)) continue;

                var parts = relPath!.Split('/', StringSplitOptions.RemoveEmptyEntries);
                var fileName = parts[^1];
                var subFolder = parts.Length > 2 ? parts[1] : "shell-wallpapers";
                var displayName = WallpaperAssetResolver.FormatDisplayName(fileName);
                var category = $"ilyamiro/{subFolder}";
                entries.Add(new RemoteWallpaperEntry(relPath, fileName, displayName, category, rawUrl));
            }
        }

        entries.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));

        Directory.CreateDirectory(cacheRoot);
        await File.WriteAllTextAsync(indexPath, JsonSerializer.Serialize(entries), Encoding.UTF8, ct).ConfigureAwait(false);
        return entries;
    }

    public async Task<string> EnsureImageCachedAsync(
        string workDirectory,
        RemoteWallpaperEntry entry,
        CancellationToken ct = default)
    {
        if (!IsAllowedDownloadUri(entry.RawDownloadUrl))
        {
            throw new InvalidOperationException($"Blocked disallowed wallpaper download URL: {entry.RawDownloadUrl}");
        }

        var targetPath = GetLocalCachePath(workDirectory, entry);
        if (File.Exists(targetPath) && new FileInfo(targetPath).Length > 0)
        {
            return targetPath;
        }

        var parent = Path.GetDirectoryName(targetPath)!;
        Directory.CreateDirectory(parent);

        using var resp = await SharedClient.GetAsync(entry.RawDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        if (resp.Content.Headers.ContentLength is { } contentLen && contentLen > MaxDownloadBytes)
        {
            throw new InvalidOperationException($"Wallpaper file exceeds maximum allowed size ({MaxDownloadBytes / (1024 * 1024)} MB).");
        }

        var tmpPath = targetPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var remoteStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var fileStream = File.Create(tmpPath))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await remoteStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > MaxDownloadBytes)
                    {
                        throw new InvalidOperationException($"Wallpaper download exceeded {MaxDownloadBytes / (1024 * 1024)} MB limit.");
                    }
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                }
            }

            File.Move(tmpPath, targetPath, overwrite: true);
            return targetPath;
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            throw;
        }
    }

    private static string GetCacheRoot(string workDirectory) =>
        Path.Combine(workDirectory, "cache", "wallpapers", "shell-wallpapers");
}
