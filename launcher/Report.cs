// Bug reports: what the player writes, the screenshots and videos they add, and what the launcher
// knows (the run's log, the settings, the build, the PC), sent when the player presses Send to the
// launcher author's private Fluxer channel through a webhook (or saved as a .zip on the desktop).
// The player's Windows user folder is taken out of every text that goes (logs carry paths like
// C:\Users\<name>\...).
using System.Drawing.Imaging;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace VictoryLauncher;

static class Report
{
    public static readonly string[] Images = [".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp"];
    public static readonly string[] Videos = [".mp4", ".mkv", ".webm", ".mov", ".avi"];
    public const string Filter = "Screenshots and videos|*.png;*.jpg;*.jpeg;*.webp;*.gif;*.bmp;*.mp4;*.mkv;*.webm;*.mov;*.avi|All files|*.*";

    /// Room a log gets in the report: its first line (the settings) and its last 8 MB.
    const long LogTail = 8L << 20;

    static string Temp => Path.Combine(Path.GetTempPath(), "victory-report");

    /// A file for the page's list: name, size, kind and, for a picture, a small preview.
    public static JsonObject Describe(string path)
    {
        var f = new FileInfo(path);
        var ext = f.Extension.ToLowerInvariant();
        var o = new JsonObject
        {
            ["path"] = path,
            ["name"] = f.Name,
            ["mb"] = Math.Round(f.Length / 1048576.0, 1),
            ["kind"] = Images.Contains(ext) ? "image" : Videos.Contains(ext) ? "video" : "file",
        };
        if (Images.Contains(ext) && ext != ".webp")
        {
            try
            {
                using var img = Image.FromFile(path);
                var scale = Math.Min(1.0, 240.0 / Math.Max(img.Width, img.Height));
                using var small = new Bitmap(img, new Size(Math.Max(1, (int)(img.Width * scale)), Math.Max(1, (int)(img.Height * scale))));
                using var ms = new MemoryStream();
                small.Save(ms, ImageFormat.Jpeg);
                o["thumb"] = "data:image/jpeg;base64," + Convert.ToBase64String(ms.ToArray());
            }
            catch { }
        }
        return o;
    }

    /// A picture of the game's window as it is now, or null when the game is not open.
    public static string? CaptureGame()
    {
        var h = Runner.GameWindow();
        if (h == IntPtr.Zero || !GetWindowRect(h, out var r) || r.Right - r.Left < 10) return null;
        Directory.CreateDirectory(Temp);
        var file = Path.Combine(Temp, $"game-{DateTime.Now:yyyyMMdd-HHmmss}.png");
        using var bmp = new Bitmap(r.Right - r.Left, r.Bottom - r.Top);
        using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, bmp.Size);
        bmp.Save(file, ImageFormat.Png);
        return file;
    }

    /// Text without the player's user folder (also as JSON writes it, with doubled backslashes).
    public static string Redact(string text)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length < 4) return text;
        return text.Replace(home, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase)
                   .Replace(home.Replace("\\", "\\\\"), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase)
                   .Replace(home.Replace('\\', '/'), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
    }

    /// The report's text: what the player wrote, then the build, the settings and the PC as asked.
    public static string Text(JsonObject m, Prefs prefs)
    {
        var b = new StringBuilder();
        b.AppendLine($"# {Clean((string?)m["title"], "Bug report")}");
        b.AppendLine();
        b.AppendLine($"**Kind:** {Clean((string?)m["kind"], "other")}");
        if (Clean((string?)m["contact"], "") is { Length: > 0 } who) b.AppendLine($"**From:** {who}");
        b.AppendLine();
        b.AppendLine("## What happened");
        b.AppendLine(Clean((string?)m["text"], "(not described)"));
        var steps = Clean((string?)m["steps"], "");
        if (steps.Length > 0) { b.AppendLine(); b.AppendLine("## How to make it happen again"); b.AppendLine(steps); }
        b.AppendLine();
        b.AppendLine("## Build");
        b.AppendLine($"- Launcher {Updater.Current.ToString(3)}");
        var picked = prefs.VictoryPick == "custom" ? "own victory.exe" : prefs.VictoryPick == "newest" ? "this launcher's newest"
            : Paths.PickedId(prefs) is { } id ? id + (prefs.VictoryPick == "" ? " (recommended)" : "") : "this launcher's own";
        b.AppendLine($"- victory.exe: {picked}");
        if ((bool?)m["settings"] != false)
        {
            var f = SettingsFile.Load();
            string V(string k) => f.Get(k) is { Length: > 0 } v ? v : "default";
            b.AppendLine($"- Console {V("VICTORY_MENU_CONSOLE")}, size {V("VICTORY_MENU_RES")}, DLSS {V("VICTORY_MENU_DLSS")}, frame gen {V("VICTORY_MENU_FRAMEGEN")}, full screen {V("VICTORY_FULLSCREEN")}");
            if (prefs.Extra.Count > 0) b.AppendLine($"- Extra options: {string.Join(" ", prefs.Extra)}");
        }
        if ((bool?)m["pc"] != false)
        {
            var pc = Pc.Describe();
            b.AppendLine();
            b.AppendLine("## PC");
            b.AppendLine($"- {(string?)pc["gpu"]} ({pc["vramGb"]} GB), driver {(string?)pc["driver"]}");
            b.AppendLine($"- {(string?)pc["cpu"]}, {pc["threads"]} threads, {pc["ramGb"]} GB RAM");
            b.AppendLine($"- Windows {(string?)pc["windows"]}");
        }
        return Redact(b.ToString());
    }

    static string Clean(string? s, string otherwise) => string.IsNullOrWhiteSpace(s) ? otherwise : s.Trim();

    /// Writes the .zip on the desktop: report.md, media\..., the run's log (its settings line and
    /// last 8 MB), the settings files. Its path.
    public static string Save(JsonObject m, Prefs prefs, string? to = null, bool media = true)
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var zip = to ?? Path.Combine(desktop, $"VIctory-bug-report-{DateTime.Now:yyyyMMdd-HHmm}.zip");
        if (to == null && File.Exists(zip)) zip = Path.Combine(desktop, $"VIctory-bug-report-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        if (File.Exists(zip)) File.Delete(zip);
        using (var a = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            Put(a, "report.md", Text(m, prefs));
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in (media ? m["files"] as JsonArray ?? [] : []).Select(n => (string?)n).OfType<string>())
            {
                if (!File.Exists(p)) continue;
                var name = Path.GetFileName(p);
                for (int i = 2; !used.Add(name); i++) name = $"{Path.GetFileNameWithoutExtension(p)} ({i}){Path.GetExtension(p)}";
                // pictures and videos are compressed already
                a.CreateEntryFromFile(p, "media/" + name, CompressionLevel.NoCompression);
            }
            if ((string?)m["log"] is { Length: > 0 } logName && Stats.LogPath(logName) is { } log)
                Put(a, "logs/" + logName, Redact(LogPart(log)), CompressionLevel.Optimal);
            if ((bool?)m["settings"] != false)
            {
                if (File.Exists(Paths.SettingsFile)) Put(a, "settings/victory-settings.txt", Redact(File.ReadAllText(Paths.SettingsFile)));
                if (File.Exists(Paths.Prefs)) Put(a, "settings/launcher.json", Redact(File.ReadAllText(Paths.Prefs)));
            }
        }
        return zip;
    }

    static string LogPart(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(fs, Encoding.UTF8);
        var head = r.ReadLine() ?? "";
        if (fs.Length <= LogTail) return head + "\n" + r.ReadToEnd();
        fs.Seek(fs.Length - LogTail, SeekOrigin.Begin);
        r.DiscardBufferedData();
        r.ReadLine();   // a cut line
        return head + $"\n[... the first {(fs.Length - LogTail) / 1048576} MB left out: the report keeps the last 8 MB ...]\n" + r.ReadToEnd();
    }

    static void Put(ZipArchive a, string name, string text, CompressionLevel level = CompressionLevel.Optimal)
    {
        var e = a.CreateEntry(name, level);
        using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
        w.Write(text);
    }


    // ---------- sending: a message in the author's private Fluxer channel, through a webhook ----------

    /// Fluxer's limit for a file a webhook posts (its own instance, 25 MiB), and the files one
    /// message carries here (the report's .zip and up to 9 pictures or videos).
    const long MaxFile = 25L << 20;
    const int MaxMedia = 9;

    static readonly HttpClient Http = MakeClient();
    static HttpClient MakeClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(150) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd($"VIctoryLauncher/{Updater.Current.ToString(3)}");
        return h;
    }

    /// The author's unlisted gist (its latest version) that names the webhook, as "b64:<address>":
    /// out of the public repository and out of search, and replaced there the moment it is misused,
    /// without a new launcher.
    const string ReportSource = "https://gist.githubusercontent.com/asdaasdsaddf/0391ec18ff232e90c7c3a561c0a19870/raw/report.txt";

    /// Where reports go: the webhook the gist names.
    static (string Url, DateTime At)? webhook;
    static async Task<string?> Webhook()
    {
        // For a test against a server on this PC: VICTORY_REPORT_WEBHOOK=http://127.0.0.1:<port>/webhooks/<id>/<token>
        if (Environment.GetEnvironmentVariable("VICTORY_REPORT_WEBHOOK") is { Length: > 0 } test
            && (test.StartsWith("https://") || test.StartsWith("http://127.0.0.1:"))) return test;
        if (webhook is { } w && DateTime.UtcNow - w.At < TimeSpan.FromMinutes(10)) return w.Url;
        var text = await Http.GetStringAsync($"{ReportSource}?t={DateTime.UtcNow.Ticks}");
        var line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith('#'));
        if (line == null) return null;
        var url = line.StartsWith("b64:") ? Encoding.UTF8.GetString(Convert.FromBase64String(line[4..])) : line;
        if (!url.StartsWith("https://") || !url.Contains("/webhooks/")) return null;
        webhook = (url, DateTime.UtcNow);
        return url;
    }

    /// Sends the report: a short message (what happened, the build, the PC), the pictures and
    /// videos as they are, and a .zip with the full text, the run's log and the settings. What
    /// could not go (a file over 25 MB) is said in the message. Null when it went, else why not.
    public static async Task<string?> Send(JsonObject m, Prefs prefs)
    {
        string? url;
        try { url = await Webhook(); }
        catch (Exception e) { return "the report address could not be read (" + e.Message + ")"; }
        if (url == null) return "sending reports is not set up yet";

        Directory.CreateDirectory(Temp);
        var zip = Path.Combine(Temp, $"report-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        Save(m, prefs, zip, media: false);
        try
        {
            var media = (m["files"] as JsonArray ?? []).Select(n => (string?)n).OfType<string>().Where(File.Exists).ToList();
            var left = new List<string>();
            var send = new List<string>();
            foreach (var p in media)
            {
                var size = new FileInfo(p).Length;
                if (size > MaxFile || send.Count >= MaxMedia) left.Add($"{Path.GetFileName(p)} ({size / 1048576.0:0.0} MB)");
                else send.Add(p);
            }

            using var form = new MultipartFormDataContent();
            var payload = new JsonObject
            {
                ["content"] = Message(m, prefs, left),
                ["username"] = "Bug report",
                // what a player writes never pings anyone
                ["allowed_mentions"] = new JsonObject { ["parse"] = new JsonArray() },
            };
            form.Add(new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"), "payload_json");
            var streams = new List<Stream>();
            try
            {
                int n = 0;
                void Attach(string path, string name)
                {
                    var s = File.OpenRead(path);
                    streams.Add(s);
                    var part = new StreamContent(s);
                    part.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
                    form.Add(part, $"files[{n++}]", name);
                }
                Attach(zip, "report.zip");
                foreach (var p in send) Attach(p, Path.GetFileName(p));
                using var response = await Http.PostAsync(url + (url.Contains('?') ? "&" : "?") + "wait=true", form);
                if (response.IsSuccessStatusCode) return null;
                var body = await response.Content.ReadAsStringAsync();
                return $"the channel refused it ({(int)response.StatusCode}{(body.Length > 0 ? ": " + body[..Math.Min(160, body.Length)] : "")})";
            }
            finally { foreach (var s in streams) s.Dispose(); }
        }
        catch (TaskCanceledException) { return "it took too long (a big video on a slow connection?)"; }
        catch (Exception e) { return e.Message; }
        finally { try { File.Delete(zip); } catch { } }
    }

    /// The message itself: short enough for one post (Fluxer takes 4,000 characters).
    static string Message(JsonObject m, Prefs prefs, List<string> left)
    {
        static string Cut(string s, int max) => s.Length <= max ? s : s[..max] + "…";
        var b = new StringBuilder();
        b.AppendLine($"**🐞 {Cut(Clean((string?)m["title"], "Bug report"), 120)}** · {Clean((string?)m["kind"], "other")}");
        if (Clean((string?)m["contact"], "") is { Length: > 0 } who) b.AppendLine($"From: {Cut(who, 60)}");
        b.AppendLine();
        b.AppendLine(Cut(Clean((string?)m["text"], "(not described)"), 1600));
        if (Clean((string?)m["steps"], "") is { Length: > 0 } steps) { b.AppendLine(); b.AppendLine("**Steps:** " + Cut(steps, 700)); }
        b.AppendLine();
        var picked = prefs.VictoryPick == "custom" ? "own victory.exe" : prefs.VictoryPick == "newest" ? "launcher newest"
            : Paths.PickedId(prefs) ?? "launcher's own";
        var f = SettingsFile.Load();
        string V(string k) => f.Get(k) is { Length: > 0 } v ? v : "default";
        var pc = Pc.Describe();
        b.AppendLine($"`launcher {Updater.Current.ToString(3)} · {picked} · {V("VICTORY_MENU_CONSOLE")} {V("VICTORY_MENU_RES")} · DLSS {V("VICTORY_MENU_DLSS")} · FG {V("VICTORY_MENU_FRAMEGEN")}`");
        b.AppendLine($"`{((string?)pc["gpu"])?.Replace("NVIDIA GeForce ", "")} {pc["vramGb"]} GB · {(string?)pc["cpu"]} · {pc["ramGb"]} GB RAM`");
        if (left.Count > 0) b.AppendLine($"Not attached (over 25 MB or over {MaxMedia} files): {string.Join(", ", left)}");
        return Redact(Cut(b.ToString(), 3900));
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
}
