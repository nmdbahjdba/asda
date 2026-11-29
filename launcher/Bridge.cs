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
        // Updates: a first look a few seconds after the start, then every 6 hours.
        updTimer = new System.Threading.Timer(_ => _ = CheckUpdates(false), null, TimeSpan.FromSeconds(4), TimeSpan.FromHours(6));
    }

    // ---------- updates ----------
    readonly System.Threading.Timer updTimer;
    readonly SemaphoreSlim updLock = new(1, 1);
    Release? victoryRel, launcherRel;
    bool victoryNew, launcherNew, autoFailed;
    string updState = "idle";
    string? updNote, updError, updChecked;

    string VictoryTagNow() => prefs.VictoryTag.Length > 0 ? prefs.VictoryTag : Prefs.BundledVictoryTag();

    JsonObject UpdateInfo() => new()
    {
        ["type"] = "update",
        ["state"] = updState,
        ["note"] = updNote,
        ["error"] = updError,
        ["checked"] = updChecked,
        ["auto"] = prefs.AutoUpdate,
        ["launcher"] = new JsonObject
        {
            ["current"] = Updater.Current.ToString(3),
            ["latest"] = launcherRel is { } l ? Updater.LauncherVersion(l)?.ToString(3) : null,
            ["available"] = launcherNew,
            ["updatable"] = Updater.LauncherUpdatable,
            ["page"] = launcherRel?.Page,
        },
        ["victory"] = new JsonObject
        {
            ["current"] = VictoryTagNow() is { Length: > 0 } t ? t : null,
            ["latest"] = victoryRel?.Tag,
            ["available"] = victoryNew,
            ["updatable"] = Updater.UpdatableVictory() != null,
            ["page"] = victoryRel?.Page,
        },
    };

    async Task CheckUpdates(bool asked)
    {
        if (!await updLock.WaitAsync(0)) return;
        try
        {
            updState = "checking"; updError = null; Post(UpdateInfo());
            var victoryTask = Updater.LatestVictory();
            var launcherTask = Updater.LatestLauncher();
            try { victoryRel = await victoryTask; } catch (Exception e) { updError = "VIctory-NVIDIA releases: " + e.Message; }
            try { launcherRel = await launcherTask; } catch (Exception e) { updError ??= "Launcher releases: " + e.Message; }

            victoryNew = false;
            if (victoryRel?.Asset is { Sha256: not null } va && Updater.UpdatableVictory() is { } exe)
            {
                if (Updater.Sha256Of(exe) == va.Sha256)
                {
                    // The same file as that release: remember where it came from.
                    if (prefs.VictoryTag != victoryRel.Tag) { prefs.VictoryTag = victoryRel.Tag; prefs.Save(); }
                }
                else victoryNew = Updater.VictoryNewer(victoryRel.Tag, VictoryTagNow());
            }
            launcherNew = Updater.LauncherUpdatable && launcherRel?.Asset != null
                && Updater.LauncherVersion(launcherRel) is { } lv && lv > Updater.Current;
            updChecked = DateTime.Now.ToString("HH:mm");
            autoFailed = false;
            if (asked && !victoryNew && !launcherNew && updError == null) Toast("Everything is up to date.", "good");
        }
        finally
        {
            updState = "idle";
            updLock.Release();
            Post(UpdateInfo());
        }
        if (prefs.AutoUpdate && (victoryNew || launcherNew) && !GameBusy) await ApplyUpdates(false);
    }

    bool GameBusy => runner.Busy || Runner.AnyVictory();

    async Task ApplyUpdates(bool asked)
    {
        if (GameBusy) { if (asked) Toast("Close the game first: nothing is replaced while it runs.", "bad"); return; }
        if (!await updLock.WaitAsync(0)) return;
        bool restart = false;
        try
        {
            updState = "installing"; updError = null;
            void Say(string s) { updNote = s; Post(UpdateInfo()); }
            if (victoryNew && victoryRel != null && Updater.UpdatableVictory() is { } exe)
            {
                await Updater.InstallVictory(victoryRel, exe, Say);
                prefs.VictoryTag = victoryRel.Tag; prefs.Save();
                victoryNew = false;
                Post(Build());
                SendCache();
                Toast($"victory.exe updated to {victoryRel.Tag}. A new version rebuilds its shader cache: a preload helps.", "good");
            }
            if (launcherNew && launcherRel != null)
            {
                await Updater.InstallLauncher(launcherRel, Say);
                restart = true;
            }
        }
        catch (Exception e)
        {
            updError = e.Message;
            autoFailed = true;
            Toast("Update failed: " + e.Message, "bad");
        }
        finally
        {
            updState = "idle"; updNote = null;
            updLock.Release();
            Post(UpdateInfo());
        }
        // The new launcher waits for this one to close.
        if (restart) form.BeginInvoke(() => Application.Exit());
    }

    void Post(JsonObject o) => form.Post(o.ToJsonString());

    // What the game prints comes in bursts: sent to the page in batches.
    void Out(string text, string? kind)
    {
        lock (outLock) pending.Add(new JsonObject { ["text"] = text, ["kind"] = kind });
        // A preload that finished: what runs before it said about the cache no longer holds.
        if (text.StartsWith("Shaders preloaded in"))
        {
            lock (prefsLock) { prefs.PreloadedAt = DateTime.UtcNow; prefs.Save(); }
            SendCache();
        }
    }

    readonly object prefsLock = new();

    /// Whether the shader and pipeline cache suits this victory.exe, as the newest run since it
    /// (and since the last preload) found it: "cold" (a preload is due), "warm", or "unknown".
    void SendCache() => Task.Run(() =>
    {
        var o = new JsonObject { ["type"] = "cache", ["state"] = "unknown" };
        try
        {
            var exe = Paths.VictoryExe(prefs.Build);
            var since = exe != null ? File.GetLastWriteTimeUtc(exe) : DateTime.MinValue;
            if (prefs.PreloadedAt > since) since = prefs.PreloadedAt;
            o["newExe"] = exe != null && prefs.PreloadedAt != default && File.GetLastWriteTimeUtc(exe) > prefs.PreloadedAt;
            var dir = new DirectoryInfo(Paths.Logs);
            if (dir.Exists)
                foreach (var f in dir.GetFiles("victory-nvidia-play-*.log").Where(f => f.LastWriteTimeUtc > since)
                             .OrderByDescending(f => f.LastWriteTimeUtc).Take(4))
                {
                    var (verdict, hits, misses, world, making) = Stats.CacheVerdict(f.FullName);
                    if (verdict == null) continue;
                    o["state"] = verdict;
                    o["hits"] = hits; o["misses"] = misses; o["world"] = world; o["making"] = Math.Round(making, 1);
                    o["log"] = f.Name;
                    break;
                }
        }
        catch (Exception e) { o["error"] = e.Message; }
        Post(o);
    });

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
        // An update that waited for the game installs once it has closed.
        if (prefs.AutoUpdate && !autoFailed && (victoryNew || launcherNew) && updState == "idle" && !GameBusy)
            _ = ApplyUpdates(false);
    }

    void SendLast()
    {
        if (Stats.NewestLog() is { } log)
            Post(new JsonObject { ["type"] = "last", ["session"] = Stats.Session(log, 48L << 20) });
        SendRecent();
        SendCache();
    }

    void SendRecent() => Post(new JsonObject { ["type"] = "recent", ["runs"] = Stats.Recent(8, Runner.GameRunning()) });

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
            ["exe"] = release,
            // The version played with: the newest, an older release's tag, or the player's own.
            ["pick"] = Paths.PickedVictory(prefs) != null ? prefs.VictoryPick : "",
        };
    }

    // ---------- victory.exe versions ----------
    List<(Release Release, string Date)>? versions;

    async Task SendVersions()
    {
        var o = new JsonObject { ["type"] = "versions" };
        try
        {
            versions = await Updater.VictoryVersions();
            o["list"] = new JsonArray(versions.Select(v => (JsonNode)new JsonObject
            {
                ["tag"] = v.Release.Tag,
                ["date"] = v.Date,
                ["mb"] = Math.Round(v.Release.Asset!.Size / 1048576.0, 1),
                ["kept"] = File.Exists(Paths.VersionExe(v.Release.Tag)),
            }).ToArray());
        }
        catch (Exception e) { o["error"] = e.Message; }
        Post(o);
    }

    /// Plays with `pick` from now on: "" the newest, "custom" a victory.exe the player picks, or a
    /// release's tag (downloaded once into versions\, checked by its SHA-256).
    async Task PickVersion(string pick)
    {
        if (GameBusy) { Toast("Close the game first.", "bad"); Post(Build()); return; }
        try
        {
            if (pick == "custom")
            {
                var file = form.PickFile("Pick a victory.exe", "victory.exe|victory.exe|Programs (*.exe)|*.exe");
                if (file == null) { Post(Build()); return; }
                lock (prefsLock) { prefs.VictoryCustom = file; prefs.VictoryPick = "custom"; prefs.Save(); }
                Toast("The game now starts with your own victory.exe.", "good");
            }
            else if (pick.StartsWith("launcher-v"))
            {
                if (versions == null) await SendVersions();
                var v = versions?.FirstOrDefault(x => x.Release.Tag == pick);
                if (v?.Release is not { } release) { Toast("That version is not in the list of releases.", "bad"); Post(Build()); return; }
                await Updater.InstallVersion(release, s => Toast(s, null));
                lock (prefsLock) { prefs.VictoryPick = pick; prefs.Save(); }
                Toast($"The game now starts with victory.exe from {pick["launcher-v".Length..]}. It keeps its own shader cache: a preload may be needed.", "good");
            }
            else
            {
                lock (prefsLock) { prefs.VictoryPick = ""; prefs.Save(); }
                Toast("The game now starts with the newest victory.exe.", "good");
            }
        }
        catch (Exception e) { Toast("Could not switch: " + e.Message, "bad"); }
        Post(new JsonObject { ["type"] = "prefs", ["prefs"] = prefs.ToJson() });
        Post(Build());
        _ = SendVersions();
        SendCache();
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
                    Post(UpdateInfo());
                    Tick();
                    return;
                case "updCheck":
                    _ = CheckUpdates(true);
                    return;
                case "updApply":
                    _ = ApplyUpdates(true);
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
                    if (m["autoUpdate"] is JsonNode au) { prefs.AutoUpdate = (bool)au; autoFailed = false; }
                    prefs.Save();
                    Post(new JsonObject { ["type"] = "prefs", ["prefs"] = prefs.ToJson() });
                    Post(UpdateInfo());
                    return;
                }
                case "versions":
                    _ = SendVersions();
                    return;
                case "pickVersion":
                    _ = PickVersion((string?)m["pick"] ?? "");
                    return;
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
                    var quick = (bool?)m["quick"] ?? false;
                    var err = runner.Start(prefs, preload, quick ? ["VICTORY_PRELOAD_QUICK=1"] : null);
                    if (err != null) Toast(err, "bad");
                    else
                    {
                        Post(new JsonObject { ["type"] = "started", ["preload"] = preload, ["quick"] = quick });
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
                case "recent":
                    Task.Run(SendRecent);
                    return;
                case "openLog":
                {
                    var path = Stats.LogPath((string?)m["name"] ?? "");
                    if (path == null) { Toast("That log is not there any more.", null); return; }
                    if ((string?)m["how"] == "folder") Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
                    else Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true });
                    return;
                }
                case "saves":
                    Task.Run(() => Post(Saves.Describe()));
                    return;
                case "saveBackup":
                {
                    var name = Saves.Backup((string?)m["name"]);
                    Toast($"Backed up as \"{name}\".", "good");
                    Post(Saves.Describe());
                    return;
                }
                case "saveLoad":
                {
                    if (GameBusy) { Toast("Close the game first: it writes its save while it runs.", "bad"); return; }
                    var name = Saves.Load((string?)m["id"] ?? "");
                    Toast($"\"{name}\" is the game's save now. The one before it was kept.", "good");
                    Post(Saves.Describe());
                    return;
                }
                case "saveSlot":
                {
                    if (GameBusy) { Toast("Close the game first: it writes its save while it runs.", "bad"); return; }
                    var title = Saves.RestoreSlot((string?)m["id"] ?? "", (string?)m["container"] ?? "");
                    Toast($"\"{title}\" is back in the game's save. The save before it was kept.", "good");
                    Post(Saves.Describe());
                    return;
                }
                case "saveRename":
                    Saves.Rename((string?)m["id"] ?? "", (string?)m["name"]);
                    Post(Saves.Describe());
                    return;
                case "saveDelete":
                {
                    var name = Saves.Delete((string?)m["id"] ?? "");
                    Toast($"\"{name}\" went to the Recycle Bin.", null);
                    Post(Saves.Describe());
                    return;
                }
                case "saveExport":
                {
                    var id = (string?)m["id"] ?? "";
                    var zip = form.PickSaveFile("Export the save", "Zip (*.zip)|*.zip", ((string?)m["name"] ?? "VIctory save") + ".zip");
                    if (zip == null) return;
                    Saves.Export(id, zip);
                    Toast("Exported: " + Path.GetFileName(zip), "good");
                    return;
                }
                case "saveImport":
                {
                    var zip = form.PickFile("Import a save (zip)", "Zip (*.zip)|*.zip");
                    if (zip == null) return;
                    var name = Saves.Import(zip);
                    Toast($"Imported \"{name}\". Press Load to play it.", "good");
                    Post(Saves.Describe());
                    return;
                }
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
            "kept" => Directory.CreateDirectory(Saves.Kept).FullName,
            "repo" => Paths.Repo,
            "log" => Stats.NewestLog(),
            "game" => File.Exists(prefs.GameExe) ? Path.GetDirectoryName(prefs.GameExe) : null,
            "sound" => "ms-settings:sound",
            // Windows' Performance Options, where the page file (virtual memory) is set.
            "pagefile" => Path.Combine(Environment.SystemDirectory, "SystemPropertiesPerformance.exe"),
            "github" => "https://github.com/trustno1-coder/VIctory-NVIDIA",
            "fork" => "https://github.com/" + Updater.LauncherRepo,
            "author" => "https://github.com/asdaasdsaddf",
            "releases" => $"https://github.com/{Updater.LauncherRepo}/releases",
            _ => null,
        };
        if (target == null) { Toast("It does not exist yet.", null); return; }
        if (what is "settings" or "bindings" or "log")
        {
            if (!File.Exists(target)) { Toast("It does not exist yet: " + Path.GetFileName(target), null); return; }
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{target}\"") { UseShellExecute = true });
            return;
        }
        if (what is "github" or "sound" or "author" or "releases" or "pagefile") { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); return; }
        if (!Directory.Exists(target)) { Toast("It does not exist yet: " + target, null); return; }
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{target}\"") { UseShellExecute = true });
    }

    void Toast(string text, string? kind) => Post(new JsonObject { ["type"] = "toast", ["text"] = text, ["kind"] = kind });

    public void Dispose()
    {
        ticker.Dispose();
        updTimer.Dispose();
        runner.Dispose();
    }
}
