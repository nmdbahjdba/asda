// Messages between the page and the launcher. The page sends {cmd, ...}; the launcher answers with
// {type, ...}. The settings file is re-read for every answer, so a change F1 made while the game ran
// shows up here.
using System.Diagnostics;
using System.Text.Json.Nodes;

namespace VictoryLauncher;

sealed class Bridge : IDisposable
{
    readonly MainForm form;
    readonly Runner runner;
    readonly Catalog catalog = Catalog.Load();
    Prefs prefs = Prefs.Load();
    readonly System.Threading.Timer ticker;
    readonly object outLock = new();
    readonly List<JsonObject> pending = new();
    bool wasRunning;

    public Bridge(MainForm form)
    {
        this.form = form;
        runner = new Runner(Out, code =>
        {
            Post(new JsonObject { ["type"] = "ended", ["code"] = code });
            SendLast();
        });
        ticker = new System.Threading.Timer(_ => Tick(), null, 1500, 2000);
    }

    void Post(JsonObject o) => form.Post(o.ToJsonString());

    // What the game prints comes in bursts: sent to the page in batches.
    void Out(string text, string? kind)
    {
        lock (outLock) pending.Add(new JsonObject { ["text"] = text, ["kind"] = kind });
    }

    void Flush()
    {
        JsonArray batch;
        lock (outLock)
        {
            if (pending.Count == 0) return;
            batch = new JsonArray(pending.TakeLast(300).Select(p => (JsonNode)p).ToArray());
            pending.Clear();
        }
        Post(new JsonObject { ["type"] = "out", ["lines"] = batch });
    }

    void Tick()
    {
        Flush();
        var running = Runner.GameRunning();
        var o = new JsonObject { ["type"] = "state", ["running"] = running, ["busy"] = runner.Busy || Runner.AnyVictory() };
        if (running && Stats.NewestLog() is { } log)
        {
            // The live run: the last 2 MB of its log (about the last minute or two).
            o["live"] = Stats.Session(log, 2 << 20);
        }
        Post(o);
        if (wasRunning && !running) SendLast();
        wasRunning = running;
    }

    void SendLast()
    {
        if (Stats.NewestLog() is { } log)
            Post(new JsonObject { ["type"] = "last", ["session"] = Stats.Session(log, 48L << 20) });
    }

    JsonObject Settings() => new() { ["type"] = "settings", ["values"] = SettingsFile.Load().ToJson() };

    JsonObject Build()
    {
        var release = Paths.VictoryExe("release");
        var diag = Paths.VictoryExe("diag");
        return new JsonObject
        {
            ["type"] = "build",
            ["repo"] = Paths.Repo,
            ["release"] = release != null ? File.GetLastWriteTime(release).ToString("yyyy-MM-dd HH:mm") : null,
            ["diag"] = diag != null ? File.GetLastWriteTime(diag).ToString("yyyy-MM-dd HH:mm") : null,
            ["dlss"] = Paths.StreamlineDir,
            ["home"] = Paths.Home,
        };
    }

    public void OnMessage(string raw)
    {
        JsonObject m;
        try { m = JsonNode.Parse(raw)!.AsObject(); } catch { return; }
        var cmd = (string?)m["cmd"] ?? "";
        try
        {
            switch (cmd)
            {
                case "init":
                    Post(new JsonObject { ["type"] = "app", ["frame"] = form.CustomFrame });
                    Post(Settings());
                    Post(new JsonObject { ["type"] = "prefs", ["prefs"] = prefs.ToJson() });
                    Post(Build());
                    Task.Run(() => Post(new JsonObject { ["type"] = "pc", ["pc"] = Pc.Describe() }));
                    Task.Run(SendLast);
                    Tick();
                    return;
                case "win":
                    form.BeginInvoke(() => form.WindowCommand((string?)m["do"] ?? ""));
                    return;
                case "set":
                {
                    var key = (string?)m["key"] ?? "";
                    var value = (string?)m["value"] ?? "";
                    if (!catalog.Allows(key, value)) { Toast($"Value not allowed: {key}={value}", "bad"); return; }
                    var file = SettingsFile.Load();
                    file.Set(key, value);
                    // Linked choices, as F1 keeps them: the Series S picture is DLSS's mode.
                    if (m["also"] is JsonObject also)
                        foreach (var (k, v) in also)
                            if (catalog.Allows(k, (string?)v ?? "")) file.Set(k, (string?)v ?? "");
                    file.Save();
                    Post(Settings());
                    return;
                }
                case "reset":
                {
                    var file = SettingsFile.Load();
                    file.Remove(catalog.Keys);
                    file.Save();
                    Post(Settings());
                    Toast("Everything is back to the VIctory-NVIDIA defaults.", "good");
                    return;
                }
                case "prefs":
                {
                    if (m["build"] is JsonNode b && (string?)b is "release" or "diag") prefs.Build = (string)b!;
                    if (m["extra"] is JsonNode e)
                        prefs.Extra = ((string?)e ?? "").Split('\n').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
                    if (m["closeOnPlay"] is JsonNode c) prefs.CloseOnPlay = (bool)c;
                    prefs.Save();
                    Post(new JsonObject { ["type"] = "prefs", ["prefs"] = prefs.ToJson() });
                    return;
                }
                case "pickGame":
                {
                    var picked = form.PickFile("Pick your game_scarlett_master.exe", "game_scarlett_master.exe|game_scarlett_master.exe|Programs (*.exe)|*.exe");
                    if (picked != null) { prefs.GameExe = picked; prefs.Save(); }
                    Post(new JsonObject { ["type"] = "prefs", ["prefs"] = prefs.ToJson() });
                    return;
                }
                case "play":
                {
                    var preload = (bool?)m["preload"] ?? false;
                    var err = runner.Start(prefs, preload);
                    if (err != null) Toast(err, "bad");
                    else
                    {
                        Post(new JsonObject { ["type"] = "started", ["preload"] = preload });
                        if (prefs.CloseOnPlay && !preload) form.BeginInvoke(() => form.WindowState = FormWindowState.Minimized);
                    }
                    return;
                }
                case "close":
                    if (!Runner.CloseGame((bool?)m["force"] ?? false)) Toast("The game is not running.", null);
                    return;
                case "tool":
                {
                    var what = (string?)m["what"];
                    if (what is not ("get-dlss" or "get-fsr")) return;
                    var err = runner.RunTool(prefs.Build, what);
                    if (err != null) Toast(err, "bad");
                    return;
                }
                case "open":
                    Open((string?)m["what"] ?? "");
                    return;
                case "refresh":
                    Post(Build());
                    Task.Run(SendLast);
                    return;
            }
        }
        catch (Exception e) { Toast(e.Message, "bad"); }
    }

    void Open(string what)
    {
        string? target = what switch
        {
            "logs" => Paths.Logs,
            "home" => Paths.Home,
            "settings" => Paths.SettingsFile,
            "bindings" => Paths.Bindings,
            "saves" => Paths.SaveData,
            "repo" => Paths.Repo,
            "log" => Stats.NewestLog(),
            "game" => File.Exists(prefs.GameExe) ? Path.GetDirectoryName(prefs.GameExe) : null,
            "sound" => "ms-settings:sound",
            "github" => "https://github.com/trustno1-coder/VIctory-NVIDIA",
            "author" => "https://github.com/asdaasdsaddf",
            _ => null,
        };
        if (target == null) { Toast("It does not exist yet.", null); return; }
        if (what is "settings" or "bindings" or "log")
        {
            if (!File.Exists(target)) { Toast("It does not exist yet: " + Path.GetFileName(target), null); return; }
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{target}\"") { UseShellExecute = true });
            return;
        }
        if (what is "github" or "sound") { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); return; }
        if (!Directory.Exists(target)) { Toast("It does not exist yet: " + target, null); return; }
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{target}\"") { UseShellExecute = true });
    }

    void Toast(string text, string? kind) => Post(new JsonObject { ["type"] = "toast", ["text"] = text, ["kind"] = kind });

    public void Dispose()
    {
        ticker.Dispose();
        runner.Dispose();
    }
}
