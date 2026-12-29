using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace MultiViewStudio.Services;

/// <summary>
/// Non-blocking GitHub Releases update checker with 6-hour local disk caching,
/// strict SemVer comparison (major.minor.patch + prerelease), and silent offline/rate-limit handling.
/// </summary>
public static class UpdateCheckerService
{
    private const string LatestReleaseApi = "https://api.github.com/repos/houndjy/MultiViewStudio/releases/latest";
    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(6);

    private sealed class UpdateCacheEntry
    {
        public DateTime CheckedUtc { get; set; }
        public string LatestTag { get; set; } = string.Empty;
        public string ReleaseUrl { get; set; } = string.Empty;
    }

    private static string CacheFilePath =>
        Path.Combine(EmbeddedRuntimeExtractor.AppDataRoot, "update_cache.json");

    public static string CurrentVersionTag
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v != null ? $"v{v.Major}.{v.Minor}.{v.Build}" : "v1.0.7";
        }
    }

    public static bool IsTrustedReleaseUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url) &&
        Uri.TryCreate(url, UriKind.Absolute, out var u) &&
        u.Scheme == Uri.UriSchemeHttps &&
        u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase);

    public static async Task<(bool HasUpdate, string LatestTag, string ReleaseUrl)> CheckAsync()
    {
        try
        {
            // 1. Serve from 6-hour cache if fresh (zero network overhead on repeated launches)
            var cached = TryReadCache();
            if (cached != null && (DateTime.UtcNow - cached.CheckedUtc) < CacheTtl)
            {
                if (!string.IsNullOrWhiteSpace(cached.LatestTag) &&
                    CompareSemVer(cached.LatestTag, CurrentVersionTag) > 0)
                {
                    var safeCachedUrl = IsTrustedReleaseUrl(cached.ReleaseUrl)
                        ? cached.ReleaseUrl
                        : "https://github.com/houndjy/MultiViewStudio/releases";
                    return (true, cached.LatestTag, safeCachedUrl);
                }
                return (false, CurrentVersionTag, "");
            }

            // 2. Non-blocking HTTP request with short timeout; silently ignore offline/403/429
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("MultiViewStudio-UpdateCheck");
            using var resp = await http.GetAsync(LatestReleaseApi).ConfigureAwait(false);

            if (resp.StatusCode == HttpStatusCode.Forbidden || (int)resp.StatusCode == 429)
            {
                // Rate-limited: write negative cache so we don't keep hitting GitHub API
                TryWriteCache(new UpdateCacheEntry { CheckedUtc = DateTime.UtcNow });
                return (false, CurrentVersionTag, "");
            }

            if (!resp.IsSuccessStatusCode)
                return (false, CurrentVersionTag, "");

            var json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            var rawUrl = root.TryGetProperty("html_url", out var u) ? u.GetString() ?? "" : "";
            var url = IsTrustedReleaseUrl(rawUrl) ? rawUrl : "https://github.com/houndjy/MultiViewStudio/releases";

            TryWriteCache(new UpdateCacheEntry
            {
                CheckedUtc = DateTime.UtcNow,
                LatestTag = tag,
                ReleaseUrl = url
            });

            if (CompareSemVer(tag, CurrentVersionTag) > 0)
                return (true, tag, url);
        }
        catch
        {
            // Offline, DNS failure, timeout, or invalid JSON: ignore silently
        }

        return (false, CurrentVersionTag, "");
    }

    private static UpdateCacheEntry? TryReadCache()
    {
        try
        {
            if (!File.Exists(CacheFilePath)) return null;
            var json = File.ReadAllText(CacheFilePath);
            return JsonSerializer.Deserialize<UpdateCacheEntry>(json);
        }
        catch { return null; }
    }

    private static void TryWriteCache(UpdateCacheEntry entry)
    {
        try
        {
            Directory.CreateDirectory(EmbeddedRuntimeExtractor.AppDataRoot);
            File.WriteAllText(CacheFilePath, JsonSerializer.Serialize(entry));
        }
        catch { }
    }

    /// <summary>
    /// Compares two SemVer 2.0.0 version tags (optional leading 'v', optional -prerelease, ignores +build metadata).
    /// Returns &gt;0 if a &gt; b, 0 if equal, &lt;0 if a &lt; b.
    /// </summary>
    public static int CompareSemVer(string a, string b)
    {
        if (!TryParseSemVer(a, out var va) || !TryParseSemVer(b, out var vb))
            return 0;

        int c = va.Major.CompareTo(vb.Major);
        if (c != 0) return c;
        c = va.Minor.CompareTo(vb.Minor);
        if (c != 0) return c;
        c = va.Patch.CompareTo(vb.Patch);
        if (c != 0) return c;

        bool aPre = va.PreRelease.Length > 0;
        bool bPre = vb.PreRelease.Length > 0;
        if (!aPre && !bPre) return 0;
        if (!aPre && bPre) return 1;  // 1.0.7 > 1.0.7-rc.1
        if (aPre && !bPre) return -1; // 1.0.7-rc.1 < 1.0.7

        int len = Math.Min(va.PreRelease.Length, vb.PreRelease.Length);
        for (int i = 0; i < len; i++)
        {
            var pa = va.PreRelease[i];
            var pb = vb.PreRelease[i];
            bool na = int.TryParse(pa, out int ia);
            bool nb = int.TryParse(pb, out int ib);
            if (na && nb) c = ia.CompareTo(ib);
            else if (na != nb) c = na ? -1 : 1; // numeric identifiers have lower precedence than non-numeric
            else c = string.CompareOrdinal(pa, pb);
            if (c != 0) return c;
        }
        return va.PreRelease.Length.CompareTo(vb.PreRelease.Length);
    }

    private static bool TryParseSemVer(string raw, out (int Major, int Minor, int Patch, string[] PreRelease) parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var s = raw.Trim().TrimStart('v', 'V');
        int plusIdx = s.IndexOf('+');
        if (plusIdx >= 0) s = s[..plusIdx];

        string[] pre = Array.Empty<string>();
        int dashIdx = s.IndexOf('-');
        if (dashIdx >= 0)
        {
            pre = s[(dashIdx + 1)..].Split('.', StringSplitOptions.RemoveEmptyEntries);
            s = s[..dashIdx];
        }

        var nums = s.Split('.');
        if (nums.Length < 2 || nums.Length > 3) return false;
        if (!int.TryParse(nums[0], out int maj) || !int.TryParse(nums[1], out int min)) return false;
        int pat = 0;
        if (nums.Length == 3 && !int.TryParse(nums[2], out pat)) return false;

        parsed = (maj, min, pat, pre);
        return true;
    }
}
