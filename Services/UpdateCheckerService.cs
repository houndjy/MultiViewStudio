using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace MultiViewStudio.Services;

public static class UpdateCheckerService
{
    private const string LatestReleaseApi = "https://api.github.com/repos/houndjy/MultiViewStudio/releases/latest";

    public static string CurrentVersionTag
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v != null ? $"v{v.Major}.{v.Minor}.{v.Build}" : "v1.0.6";
        }
    }

    public static async Task<(bool HasUpdate, string LatestTag, string ReleaseUrl)> CheckAsync()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("MultiViewStudio-UpdateCheck");
            var json = await http.GetStringAsync(LatestReleaseApi);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            var url = root.TryGetProperty("html_url", out var u) ? u.GetString() ?? "https://github.com/houndjy/MultiViewStudio/releases" : "";

            if (IsNewerVersion(tag, CurrentVersionTag))
                return (true, tag, url);
        }
        catch { }

        return (false, CurrentVersionTag, "");
    }

    private static bool IsNewerVersion(string remoteTag, string localTag)
    {
        if (Version.TryParse(remoteTag.TrimStart('v', 'V'), out var r) &&
            Version.TryParse(localTag.TrimStart('v', 'V'), out var l))
        {
            return r > l;
        }
        return false;
    }
}
