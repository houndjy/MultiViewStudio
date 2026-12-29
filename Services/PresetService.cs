using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using MultiViewStudio.Models;

namespace MultiViewStudio.Services;

public static class PresetService
{
    public static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: true) }
    };

    private static string SettingsPath => Path.Combine(EmbeddedRuntimeExtractor.AppDataRoot, "settings.json");
    private static string PresetsPath => Path.Combine(EmbeddedRuntimeExtractor.AppDataRoot, "presets.json");

    public static AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var s = JsonSerializer.Deserialize<AppSettings>(json, JsonOpts) ?? new AppSettings();
                if (!string.IsNullOrEmpty(s.HttpApiKey))
                    s.HttpApiKey = SecretProtector.Unprotect(s.HttpApiKey);
                s.Normalize();
                return s;
            }
        }
        catch { }
        return new AppSettings();
    }

    public static void SaveSettings(AppSettings settings)
    {
        var origKey = settings.HttpApiKey;
        try
        {
            Directory.CreateDirectory(EmbeddedRuntimeExtractor.AppDataRoot);
            if (!string.IsNullOrEmpty(origKey))
                settings.HttpApiKey = SecretProtector.Protect(origKey);
            WriteAllTextAtomic(SettingsPath, JsonSerializer.Serialize(settings, JsonOpts));
        }
        catch { }
        finally
        {
            settings.HttpApiKey = origKey;
        }
    }

    private static void WriteAllTextAtomic(string targetPath, string content)
    {
        var tmp = targetPath + $".{Guid.NewGuid():N}.tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, targetPath, overwrite: true);
    }

    private static readonly HashSet<string> LegacyDefaultSlotNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CH 1 · YouTube", "CH 2 · Twitch", "CH 3 · SOOP",
        "CH 4 · OMT (LAN)", "CH 5 · SRT Feed", "CH 6 · RTMP Feed",
        "CH 7 · Kick", "CH 8 · X (Twitter)", "CH 8 · X",
        "CH 9 · Local Video", "빈 슬롯"
    };

    public static List<PresetProfile> LoadPresets()
    {
        try
        {
            if (File.Exists(PresetsPath))
            {
                var json = File.ReadAllText(PresetsPath);
                var list = JsonSerializer.Deserialize<List<PresetProfile>>(json, JsonOpts);
                if (list is { Count: > 0 })
                {
                    bool migrated = false;
                    foreach (var p in list)
                    {
                        if (p.Layout == LayoutMode.Top2Bottom4)
                        {
                            p.Layout = LayoutMode.Top2Bottom5;
                            migrated = true;
                        }
                        if (p.Name == "빅2 + 스몰4 관제 (2+4)")
                        {
                            p.Name = "빅2 + 스몰5 관제 (2+5)";
                            migrated = true;
                        }
                        p.EnsureNineSlots();
                        for (int i = 0; i < p.Slots.Count; i++)
                        {
                            var s = p.Slots[i];
                            // Keep SrtPassphrase DPAPI-protected at rest in memory; upgrade legacy plaintext on load
                            if (!string.IsNullOrEmpty(s.SrtPassphrase) && !SecretProtector.IsProtected(s.SrtPassphrase))
                            {
                                s.SrtPassphrase = SecretProtector.Protect(s.SrtPassphrase);
                                migrated = true;
                            }

                            if (string.IsNullOrWhiteSpace(s.Name) || LegacyDefaultSlotNames.Contains(s.Name.Trim()))
                            {
                                s.Name = $"CH {i + 1}";
                                migrated = true;
                            }
                        }
                    }

                    // Reorder untouched legacy default presets from [3x3, 2x2, 2+4] to [2x2, 3x3, 2+5]
                    if (list.Count >= 2 &&
                        list[0].Name == "기본 멀티뷰 (3x3)" && list[0].Layout == LayoutMode.Grid3x3 &&
                        list[1].Name == "웹 플랫폼 관제 (2x2)" && list[1].Layout == LayoutMode.Grid2x2)
                    {
                        (list[0], list[1]) = (list[1], list[0]);
                        list[0].Name = "기본 멀티뷰 (2x2)";
                        list[1].Name = "멀티뷰 관제 (3x3)";
                        migrated = true;
                    }

                    if (migrated) SavePresets(list);
                    return list;
                }
            }
        }
        catch { }
        return PresetProfile.CreateDefaults();
    }

    public static void SavePresets(List<PresetProfile> presets)
    {
        try
        {
            Directory.CreateDirectory(EmbeddedRuntimeExtractor.AppDataRoot);
            // Encrypt SRT passphrases using Windows DPAPI before writing to disk
            var safeCopy = presets.Select(p => new PresetProfile
            {
                Name = p.Name,
                Layout = p.Layout,
                Slots = p.Slots.Select(s =>
                {
                    var c = s.Clone();
                    if (!string.IsNullOrEmpty(c.SrtPassphrase))
                        c.SrtPassphrase = SecretProtector.Protect(c.SrtPassphrase);
                    return c;
                }).ToList()
            }).ToList();
            WriteAllTextAtomic(PresetsPath, JsonSerializer.Serialize(safeCopy, JsonOpts));
        }
        catch { }
    }
}
