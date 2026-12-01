// Foxhound (readmet3xt-lab/foxhound): another VIctory fork for NVIDIA RTX, offered in the version
// picker beside trustno1's builds. Its victory.exe has no `play` command and no F1 menu of its own:
// it is set up by VICTORY_* variables only and started in three steps, as its own launcher does
// (launcher\Launcher.cs there): `shaders <game folder>` (once per build and switch set), `warm`
// (the pipelines earlier runs asked for), then `run <exe> --console <c> --execute`.
// This launcher's settings (the F1 file) are translated to Foxhound's switches here.
using System.Security.Cryptography;
using System.Text;

namespace VictoryLauncher;

static class Foxhound
{
    public const string Repo = "readmet3xt-lab/foxhound";
    /// What a version id starts with when it is one of Foxhound's releases.
    public const string Prefix = "foxhound-";
    /// The asset each Foxhound release carries (victory.exe and its launcher inside).
    public const string Zip = "foxhound-windows-x64.zip";

    public static bool IsId(string? id) => id != null && id.StartsWith(Prefix + "v");

    /// The picked version is a Foxhound build (it then starts in Foxhound's three steps).
    public static bool Picked(Prefs prefs) => IsId(Paths.PickedId(prefs));

    /// Foxhound's caches apart from trustno1's builds' (both would use %LOCALAPPDATA%\victory\cache).
    public static string CacheDir => Path.Combine(Paths.Home, "cache-foxhound");

    /// The switch set Foxhound's launcher starts every run with (v0.8.2, tested on an RTX 4070 SUPER).
    static readonly string[] Base =
    {
        "VICTORY_THIN=1", "VICTORY_JOIN_PARTS=8", "VICTORY_RELAY=2", "VICTORY_RELAY_COPY=1", "VICTORY_WIDE_BACK=1",
        "VICTORY_CARD_REHASH_RUNS=1", "VICTORY_JOIN_COPIES=1", "VICTORY_CARD_STEPS=2", "VICTORY_CARD_AWAKE=1",
        "VICTORY_CARD_BUFFERS_MIN_KB=64", "VICTORY_INDIRECT_WINDOW=1", "VICTORY_INDIRECT_BATCH=2", "VICTORY_UPLOAD_AHEAD=1",
        "VICTORY_SHOW_AFTER=1", "VICTORY_MAP_THREADS=1", "VICTORY_WC_NO_BACK=1", "VICTORY_WC_NO_BACK_MIN_KB=1024",
        "VICTORY_SOFT_VIEWS=copies", "VICTORY_TEXTURE_POOL=1", "VICTORY_RIPE_BLOCKS=0", "VICTORY_TEXTURE_NO_WAIT=1",
        "VICTORY_TEXTURE_CATCHUP=0", "VICTORY_TEXTURE_STAGE_MS=16", "VICTORY_LEVELS_ON_DEMAND=0", "VICTORY_PRELUDE_UPLOADS=1",
        "VICTORY_SHOW_NEW_LATER=1", "VICTORY_POOL_SMALL=0", "VICTORY_TABLED_REREAD=1", "VICTORY_QUEUE_HOST_TEXTURES=0",
        "VICTORY_TEXSPK_PASS_MS=8", "VICTORY_PASSES_HOT=1",
        "VICTORY_SUBMIT_SPLIT=1", "VICTORY_ASK_FIRST=1", "VICTORY_OFF_LINE=1",
        "VICTORY_FAULT_UNLOCKED=1",
        "VICTORY_STORE_BESIDE=1", "VICTORY_GUARD_HOT=50",
        "VICTORY_HEAP_SYNC_FIRST=1", "VICTORY_SYNC_IN_PLACE=1", "VICTORY_SPANS_QUICK=1", "VICTORY_SYNC_FINE=1",
        "VICTORY_HEAP_SYNC_AT_SUBMIT=1", "VICTORY_HELPER_PRIORITY=1", "VICTORY_AMBIENT=0.8", "VICTORY_AMBIENT_AIR=1.5",
        "VICTORY_AMBIENT_SPECULAR=1", "VICTORY_EARLY_DEPTH=1", "VICTORY_LEAVE_OUT=02384a60fda6f2d0,731a39171b568298",
        "VICTORY_PIPELINE_BOOK=1",
    };

    /// Switches that do not change a shader's translation (Foxhound's own list): left out of the stamp
    /// that decides whether the shaders are gone through again.
    static readonly HashSet<string> NotOfShaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "VICTORY_DLSS", "VICTORY_DLSS_MODE", "VICTORY_FRAMEGEN", "VICTORY_STREAMLINE_DIR", "VICTORY_VRAM_BUDGET_MB",
        "VICTORY_FRAME_INTERVAL_MS", "VICTORY_RECORD", "VICTORY_LOG", "VICTORY_GAME_DIR", "VICTORY_LEVELS_ON_DEMAND", "VICTORY_RIPE_BLOCKS",
        "VICTORY_AMBIENT", "VICTORY_AMBIENT_AIR", "VICTORY_AMBIENT_SPECULAR", "VICTORY_DISPLAY", "VICTORY_LAUNCHER_KEYS", "VICTORY_CONTROLS_FILE",
        "VICTORY_PLACED_ORDER", "VICTORY_FRAMEGEN_FRAMES", "VICTORY_DATA_DIR", "VICTORY_GAMERTAG", "VICTORY_TEARING", "VICTORY_FSR_FRAMEGEN",
        "VICTORY_LEAVE_OUT", "VICTORY_HELPER_PRIORITY", "VICTORY_FG_RECT", "VICTORY_FG_BARS_CLEAR",
    };

    public sealed record Setup(Dictionary<string, string> Env, string Console, List<string> Notes);

    /// Foxhound's switches from this launcher's settings (the F1 file): console and size, DLSS, frame
    /// generation, full screen and dark areas. What has no counterpart in Foxhound is left out.
    public static Setup Translate(Prefs prefs)
    {
        var f = SettingsFile.Load();
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in Base) { var at = kv.IndexOf('='); env[kv[..at]] = kv[(at + 1)..]; }
        var notes = new List<string>();

        var console = f.Get("VICTORY_MENU_CONSOLE") == "series-s" ? "series-s" : "series-x";
        // Series X: native 1440p unless 4K is chosen (Foxhound has no 1080p-to-1440p mode).
        if (console == "series-x" && f.Get("VICTORY_MENU_RES") != "4k") env["VICTORY_NATIVE_1440P"] = "1";

        var dlss = f.Get("VICTORY_MENU_DLSS") is { Length: > 0 } d ? d : "balanced";
        var fgType = f.Get("VICTORY_MENU_FG_TYPE") ?? "auto";
        int.TryParse(f.Get("VICTORY_MENU_FRAMEGEN") ?? "0", out var frames);
        var fullscreen = f.Get("VICTORY_FULLSCREEN") == "1";
        if (dlss != "off")
        {
            if (Paths.StreamlineDir is { } sl)
            {
                env["VICTORY_DLSS"] = "1";
                env["VICTORY_DLSS_MODE"] = dlss;
                env["VICTORY_STREAMLINE_DIR"] = sl;
                if (frames >= 2 && fgType != "fsr")
                {
                    env["VICTORY_FRAMEGEN"] = "1";
                    // 3x and 4x: Multi Frame Generation (RTX 50; the layer asks no more than the card can).
                    if (frames > 2) env["VICTORY_FRAMEGEN_FRAMES"] = Math.Min(frames, 4).ToString();
                    if (!fullscreen) notes.Add("Foxhound shows generated frames in full screen only: turn on Full screen for frame generation.");
                }
            }
            else notes.Add("DLSS is off: NVIDIA's files are not there (Settings › Launcher › Download DLSS).");
        }
        if (frames >= 2 && fgType == "fsr")
        {
            env["VICTORY_FSR_FRAMEGEN"] = "1";
            env["VICTORY_FG_RECT"] = "auto";
            env["VICTORY_FG_BARS_CLEAR"] = "1";
        }
        env["VICTORY_DISPLAY"] = fullscreen ? "fullscreen" : "windowed";
        if (f.Get("VICTORY_AMBIENT") is { Length: > 0 } ambient) env["VICTORY_AMBIENT"] = ambient;
        env["VICTORY_CACHE_DIR"] = CacheDir;
        if (Path.GetDirectoryName(prefs.GameExe) is { } game) env["VICTORY_GAME_DIR"] = game;
        return new Setup(env, console, notes);
    }

    /// The variables for the two preparing steps: NVIDIA and Intel cards run waves of 32 lanes (the
    /// tools cannot ask the card as a run does), AMD cards the console's 64.
    public static Dictionary<string, string> ToolEnv(Setup setup)
    {
        var env = new Dictionary<string, string>(setup.Env, StringComparer.OrdinalIgnoreCase);
        var gpu = (string?)Pc.Describe()["gpu"] ?? "";
        if (!gpu.Contains("AMD", StringComparison.OrdinalIgnoreCase) && !gpu.Contains("Radeon", StringComparison.OrdinalIgnoreCase))
            env["VICTORY_HOST_WAVE"] = "32";
        return env;
    }

    /// What the shaders were last translated for: this victory.exe (size and time), the game folder
    /// and the switches that change a translation.
    public static string Stamp(string victory, Dictionary<string, string> toolEnv, string gameExe)
    {
        var parts = toolEnv.Where(p => !NotOfShaders.Contains(p.Key)).Select(p => p.Key + "=" + p.Value).OrderBy(s => s, StringComparer.Ordinal);
        var exe = new FileInfo(victory);
        return $"{exe.Length} {exe.LastWriteTimeUtc.Ticks} {Path.GetDirectoryName(gameExe)} {string.Join(" ", parts)}";
    }

    static string StampFile(string victory) =>
        Path.Combine(CacheDir, "prepared-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(victory.ToLowerInvariant())))[..12] + ".txt");

    public static bool Prepared(string victory, string stamp)
    {
        try { return File.Exists(StampFile(victory)) && File.ReadAllText(StampFile(victory)) == stamp; }
        catch { return false; }
    }

    public static void MarkPrepared(string victory, string stamp)
    {
        try { Directory.CreateDirectory(CacheDir); File.WriteAllText(StampFile(victory), stamp); }
        catch { }
    }

    /// The lists trustno1's builds keep of every pipeline and shader the title made (the title's own
    /// records, the same files in both forks: Foxhound's launcher reads them from that folder itself),
    /// copied into Foxhound's cache when it has none yet: `warm` then makes all of them before the
    /// first run, instead of the game making them as scenes need them (missing objects, 3 fps for
    /// minutes: run of 2026-11-30). Says what it did, or null.
    public static string? SeedPipelines()
    {
        var from = Path.Combine(Paths.Home, "cache", "pipelines");
        var to = Path.Combine(CacheDir, "pipelines");
        if (File.Exists(Path.Combine(to, "known-pipelines.bin")) || !File.Exists(Path.Combine(from, "known-pipelines.bin"))) return null;
        try
        {
            Directory.CreateDirectory(to);
            long bytes = 0;
            foreach (var name in new[] { "known-shaders.bin", "known-pipelines.bin", "early-pipelines.txt" })
            {
                var src = Path.Combine(from, name);
                if (!File.Exists(src)) continue;
                File.Copy(src, Path.Combine(to, name + ".part"), true);
                File.Move(Path.Combine(to, name + ".part"), Path.Combine(to, name), true);
                bytes += new FileInfo(src).Length;
            }
            return $"Foxhound: took over the list of pipelines your earlier runs made ({bytes / 1048576} MB), so they are all compiled now.";
        }
        catch (Exception e) { return "Foxhound: could not take over the earlier pipeline list: " + e.Message; }
    }

    /// Whether the picked Foxhound build still needs its shaders translated ("cold"), or "warm".
    public static string CacheState(Prefs prefs)
    {
        if (Paths.PickedVictory(prefs) is not { } victory || !File.Exists(prefs.GameExe)) return "unknown";
        var setup = Translate(prefs);
        return Prepared(victory, Stamp(victory, ToolEnv(setup), prefs.GameExe)) ? "warm" : "cold";
    }
}
