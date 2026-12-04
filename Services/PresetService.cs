using System.IO;
using System.Text.Json;
using MultiViewStudio.Models;

namespace MultiViewStudio.Services;

public static class PresetService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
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
                return s;
            }
        }
        catch { }
        return new AppSettings();
    }

    public static void SaveSettings(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(EmbeddedRuntimeExtractor.AppDataRoot);
            var origKey = settings.HttpApiKey;
            if (!string.IsNullOrEmpty(origKey))
                settings.HttpApiKey = SecretProtector.Protect(origKey);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings, JsonOpts));
            settings.HttpApiKey = origKey;
        }
        catch { }
    }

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
                    foreach (var p in list)
                    {
                        p.EnsureNineSlots();
                        foreach (var s in p.Slots)
                        {
                            if (!string.IsNullOrEmpty(s.SrtPassphrase))
                                s.SrtPassphrase = SecretProtector.Unprotect(s.SrtPassphrase);
                        }
                    }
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
            File.WriteAllText(PresetsPath, JsonSerializer.Serialize(safeCopy, JsonOpts));
        }
        catch { }
    }
}
