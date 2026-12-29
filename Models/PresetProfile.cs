namespace MultiViewStudio.Models;

public class PresetProfile
{
    public string Name { get; set; } = "기본 멀티뷰 (2x2)";
    public LayoutMode Layout { get; set; } = LayoutMode.Grid2x2;
    public List<SlotConfig> Slots { get; set; } = new();

    public static List<PresetProfile> CreateDefaults()
    {
        var baseSlots = new List<SlotConfig>
        {
            new() { Index = 0, Name = "CH 1", Kind = SourceKind.Web, PlatformLabel = "YouTube", Url = "https://www.youtube.com/live" },
            new() { Index = 1, Name = "CH 2", Kind = SourceKind.Web, PlatformLabel = "Twitch", Url = "https://www.twitch.tv/" },
            new() { Index = 2, Name = "CH 3", Kind = SourceKind.Web, PlatformLabel = "SOOP", Url = "https://www.sooplive.co.kr/" },
            new() { Index = 3, Name = "CH 4", Kind = SourceKind.Omt, PlatformLabel = "OMT", Url = "" },
            new() { Index = 4, Name = "CH 5", Kind = SourceKind.Srt, PlatformLabel = "SRT", Url = "" },
            new() { Index = 5, Name = "CH 6", Kind = SourceKind.Rtmp, PlatformLabel = "RTMP", Url = "" },
            new() { Index = 6, Name = "CH 7", Kind = SourceKind.Web, PlatformLabel = "Kick", Url = "https://kick.com/", WebCropEnabled = false },
            new() { Index = 7, Name = "CH 8", Kind = SourceKind.Web, PlatformLabel = "X", Url = "https://x.com/" },
            new() { Index = 8, Name = "CH 9", Kind = SourceKind.Local, PlatformLabel = "LOCAL", Url = "", LocalWatchFolder = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos) }
        };

        return new List<PresetProfile>
        {
            new()
            {
                Name = "기본 멀티뷰 (2x2)",
                Layout = LayoutMode.Grid2x2,
                Slots = baseSlots.Select(s => s.Clone()).ToList()
            },
            new()
            {
                Name = "멀티뷰 관제 (3x3)",
                Layout = LayoutMode.Grid3x3,
                Slots = baseSlots.Select(s => s.Clone()).ToList()
            },
            new()
            {
                Name = "빅2 + 스몰5 관제 (2+5)",
                Layout = LayoutMode.Top2Bottom5,
                Slots = baseSlots.Select(s => s.Clone()).ToList()
            }
        };
    }

    public void EnsureNineSlots()
    {
        Slots ??= new List<SlotConfig>();
        if (Slots.Count > 9)
            Slots.RemoveRange(9, Slots.Count - 9);
        for (int i = 0; i < Slots.Count; i++)
        {
            if (Slots[i] == null)
            {
                Slots[i] = new SlotConfig
                {
                    Index = i,
                    Name = $"CH {i + 1}",
                    Kind = SourceKind.Empty,
                    PlatformLabel = "NONE"
                };
            }
        }
        while (Slots.Count < 9)
        {
            int idx = Slots.Count;
            Slots.Add(new SlotConfig
            {
                Index = idx,
                Name = $"CH {idx + 1}",
                Kind = SourceKind.Empty,
                PlatformLabel = "NONE"
            });
        }
        for (int i = 0; i < 9; i++)
            Slots[i].Index = i;
    }
}
