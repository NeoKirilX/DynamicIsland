using System.IO;
using System.Text.Json;

namespace DynamicIsland;

enum IslandAlign { Center, Left, Right }
enum MaterialStyle { Liquid, Matte }

[Flags]
enum LyricSource
{
    None = 0,
    Lrclib = 1,
    Deezer = 2,
    NetEase = 4,
    QqMusic = 8,
    Kugou = 16,
    Paxsenix = 32,
    All = Lrclib | Deezer | NetEase | QqMusic | Kugou | Paxsenix,
}

static class Settings
{
    static readonly string ConfigDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DynamicIsland");
    static readonly string ConfigPath = Path.Combine(ConfigDir, "settings.json");

    sealed class Data
    {
        public string Language { get; set; } = "ru";
        public bool Notch { get; set; } = false;
        public IslandAlign IslandAlign { get; set; } = IslandAlign.Center;
        public int Scale { get; set; } = 100;
        public int Gap { get; set; } = 8;
        public int Radius { get; set; } = 34;
        public int MaxIslandWidth { get; set; } = 650;
        public int PosX { get; set; } = 0;
        public int PosY { get; set; } = 8;
        public bool Glass { get; set; } = true;
        public MaterialStyle Material { get; set; } = MaterialStyle.Liquid;
        public bool Rim { get; set; } = true;
        public bool Shadow { get; set; } = true;
        public bool Lyrics { get; set; } = true;
        public bool Weather { get; set; } = true;
        public bool SystemStats { get; set; } = true;
        public bool InterceptNotifications { get; set; } = true;
        public bool CompactEqualizer { get; set; } = true;
        public bool ShowTrackArtist { get; set; } = true;
        public bool InvertMediaGesture { get; set; } = false;
        public string? PlaceName { get; set; }
        public double PlaceLat { get; set; }
        public double PlaceLon { get; set; }
    }

    static Data _data = Load();

    static Data Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
                return JsonSerializer.Deserialize<Data>(File.ReadAllText(ConfigPath)) ?? new Data();
        }
        catch { }
        return new Data();
    }

    static void Save()
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(_data, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public static string Language { get => _data.Language; set { _data.Language = value; Save(); } }
    public static bool Notch { get => _data.Notch; set { _data.Notch = value; Save(); } }
    public static IslandAlign IslandAlign { get => _data.IslandAlign; set { _data.IslandAlign = value; Save(); } }
    public static int Scale { get => _data.Scale; set { _data.Scale = value; Save(); } }
    public static int Gap { get => _data.Gap; set { _data.Gap = value; Save(); } }
    public static int Radius { get => _data.Radius; set { _data.Radius = value; Save(); } }
    public static int MaxIslandWidth { get => _data.MaxIslandWidth; set { _data.MaxIslandWidth = value; Save(); } }
    public static int PosX { get => _data.PosX; set { _data.PosX = value; Save(); } }
    public static int PosY { get => _data.PosY; set { _data.PosY = value; Save(); } }
    public static bool Glass { get => _data.Glass; set { _data.Glass = value; Save(); } }
    public static MaterialStyle Material { get => _data.Material; set { _data.Material = value; Save(); } }
    public static bool Rim { get => _data.Rim; set { _data.Rim = value; Save(); } }
    public static bool Shadow { get => _data.Shadow; set { _data.Shadow = value; Save(); } }
    public static bool Lyrics { get => _data.Lyrics; set { _data.Lyrics = value; Save(); } }
    public static bool Weather { get => _data.Weather; set { _data.Weather = value; Save(); } }
    public static bool SystemStats { get => _data.SystemStats; set { _data.SystemStats = value; Save(); } }
    public static bool InterceptNotifications { get => _data.InterceptNotifications; set { _data.InterceptNotifications = value; Save(); } }
    public static bool CompactEqualizer { get => _data.CompactEqualizer; set { _data.CompactEqualizer = value; Save(); } }
    public static bool ShowTrackArtist { get => _data.ShowTrackArtist; set { _data.ShowTrackArtist = value; Save(); } }
    public static bool InvertMediaGesture { get => _data.InvertMediaGesture; set { _data.InvertMediaGesture = value; Save(); } }
    public static string? PlaceName { get => _data.PlaceName; set { _data.PlaceName = value; Save(); } }
    public static double PlaceLat { get => _data.PlaceLat; set { _data.PlaceLat = value; Save(); } }
    public static double PlaceLon { get => _data.PlaceLon; set { _data.PlaceLon = value; Save(); } }
    public static Place? Place => string.IsNullOrEmpty(_data.PlaceName) ? null : new Place(_data.PlaceName, "", _data.PlaceLat, _data.PlaceLon);
    public static LyricSource LyricSources { get; set; } = LyricSource.All;
    public static string LyricSourceRatings { get; set; } = "";
}
