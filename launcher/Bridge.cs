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

    /// The stats panel over the game (F3), for any build: it reads the game window, Windows' counters
    /// and the run's log, nothing inside the emulator.
    readonly StatsOverlay overlay;
    DateTime lastReport = DateTime.MinValue;

    public Bridge(MainForm form)
    {
        this.form = form;
        runner = new Runner(Out, code =>
        {
            Post(new JsonObject { ["type"] = "ended", ["code"] = code });
            SendLast();
        });
        overlay = new StatsOverlay(() => prefs.Overlay);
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
            // Foxhound translates its shaders itself before a run when they are not done yet.
            if (Foxhound.Picked(prefs)) { o["state"] = Foxhound.CacheState(prefs) == "cold" ? "unknown" : "warm"; Post(o); return; }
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
        var o = new JsonObject { ["type"] = "state", ["running"] = running, ["busy"] = runner.Busy || Runner.AnyVictory(), ["phase"] = runner.Phase };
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
            // The version played with: "" the recommended, "newest", a release's id, or "custom".
            ["pick"] = prefs.VictoryPick,
            ["pickId"] = Paths.PickedId(prefs),
            ["recommended"] = prefs.Recommended,
            // false while the picked release is not downloaded yet (Play downloads it first).
            ["pickReady"] = prefs.VictoryPick == "newest" || Paths.PickedVictory(prefs) != null,
        };
    }

    // ---------- victory.exe versions ----------
    List<Updater.Version_>? versions;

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
                ["source"] = v.Source,
                ["downloads"] = v.Downloads,
                ["mb"] = Math.Round(v.Release.Asset!.Size / 1048576.0, 1),
                ["kept"] = File.Exists(Paths.VersionExe(v.Release.Tag)),
            }).ToArray());
        }
        catch (Exception e) { o["error"] = e.Message; }
        Post(o);
    }

    readonly SemaphoreSlim pickLock = new(1, 1);

    /// Downloads the picked release's victory.exe if it is not here yet: true when the game can
    /// start with it. `say` tells the page what is going on.
    async Task<bool> EnsurePicked(bool loud)
    {
        if (prefs.VictoryPick is "newest" or "custom" || Paths.PickedVictory(prefs) != null) return true;
        if (Paths.PickedId(prefs) is not { } id) return true;
        await pickLock.WaitAsync();
        try
        {
            if (Paths.PickedVictory(prefs) != null) return true;
            if (versions?.Any(v => v.Release.Tag == id) != true) await SendVersions();
            var v = versions?.FirstOrDefault(x => x.Release.Tag == id);
            if (v == null) { if (loud) Toast($"victory.exe {Label(id)} is not in the releases (offline?).", "bad"); return false; }
            await Updater.InstallVersion(v.Release, s => { if (loud) Toast(s, null); });
            Post(Build());
            _ = SendVersions();
            SendCache();
            return true;
        }
        catch (Exception e) { if (loud) Toast($"Could not get victory.exe {Label(id)}: {e.Message}", "bad"); return false; }
        finally { pickLock.Release(); }
    }

    static string Label(string id) => id.StartsWith(Updater.OfficialPrefix) ? "trustno1 " + id[Updater.OfficialPrefix.Length..]
        : id.StartsWith(Foxhound.Prefix) ? "Foxhound " + id[Foxhound.Prefix.Length..] : id.Replace("launcher-v", "launcher ");

    /// At the start: what this fork's main recommends now, and that build downloaded ahead of Play.
    async Task RefreshRecommended()
    {
        try
        {
            if (await Updater.RemoteRecommended() is { } id && id != prefs.Recommended)
            {
                lock (prefsLock) { prefs.Recommended = id; prefs.Save(); }
                Post(new JsonObject { ["type"] = "prefs", ["prefs"] = prefs.ToJson() });
            }
        }
        catch { }
        if (prefs.AutoUpdate && !GameBusy) await EnsurePicked(false);
        Post(Build());
    }

    /// Starts the game (or a preload) with the picked victory.exe, downloading it first if needed.
    async Task Play(bool preload, bool quick)
    {
        if (!await EnsurePicked(true)) return;
        var err = runner.Start(prefs, preload, quick ? ["VICTORY_PRELOAD_QUICK=1"] : null);
        if (err != null) { Toast(err, "bad"); return; }
        Post(new JsonObject { ["type"] = "started", ["preload"] = preload, ["quick"] = quick });
        if (prefs.CloseOnPlay && !preload) form.BeginInvoke(() => form.WindowState = FormWindowState.Minimized);
    }

    /// Plays with `pick` from now on: "" the recommended, "newest", "custom" (a victory.exe the
    /// player picks) or a release's id (downloaded once into versions\, checked by its SHA-256).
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
            else
            {
                var old = prefs.VictoryPick;
                lock (prefsLock) { prefs.VictoryPick = pick is "" or "newest" || pick.StartsWith("launcher-v") || pick.StartsWith(Updater.OfficialPrefix) || Foxhound.IsId(pick) ? pick : ""; prefs.Save(); }
                if (!await EnsurePicked(true))
                {
                    lock (prefsLock) { prefs.VictoryPick = old; prefs.Save(); }
                }
                else
                    Toast(pick == "newest" ? "The game now starts with this launcher's newest victory.exe."
                        : $"The game now starts with victory.exe {Label(Paths.PickedId(prefs) ?? pick)}. Another version has its own shader cache: Home says if a preload is needed.", "good");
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
                    _ = RefreshRecommended();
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
                    if (m["overlay"] is JsonNode ov) prefs.Overlay = (bool)ov;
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
                    _ = Play((bool?)m["preload"] ?? false, (bool?)m["quick"] ?? false);
                    return;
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
                    _ = RefreshRecommended();
                    return;
                case "recent":
                    Task.Run(SendRecent);
                    return;
                case "skipWarm":
                    if (!runner.SkipWarm()) Toast("Nothing to skip now.", null);
                    return;
                // ---------- bug report ----------
                case "reportAdd":
                {
                    var files = form.PickFiles("Add screenshots or videos of the bug", Report.Filter);
                    Task.Run(() => Post(new JsonObject { ["type"] = "reportFiles", ["files"] = new JsonArray(files.Select(f => (JsonNode)Report.Describe(f)).ToArray()) }));
                    return;
                }
                case "reportCapture":
                    Task.Run(() =>
                    {
                        if (Report.CaptureGame() is { } shot) Post(new JsonObject { ["type"] = "reportFiles", ["files"] = new JsonArray(Report.Describe(shot)) });
                        else Toast("The game is not open: there is no window to capture.", null);
                    });
                    return;
                case "reportSave":
                    Task.Run(() =>
                    {
                        try
                        {
                            var zip = Report.Save(m, prefs);
                            var mb = new FileInfo(zip).Length / 1048576.0;
                            Post(new JsonObject { ["type"] = "reportSaved", ["path"] = Report.Redact(zip), ["mb"] = Math.Round(mb, 1) });
                            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{zip}\"") { UseShellExecute = true });
                        }
                        catch (Exception e) { Post(new JsonObject { ["type"] = "reportSaved", ["error"] = e.Message }); }
                    });
                    return;
                case "reportSend":
                {
                    // One report every 2 minutes from a launcher: a double click or a loop does not flood the channel.
                    if (DateTime.UtcNow - lastReport < TimeSpan.FromMinutes(2))
                    {
                        Post(new JsonObject { ["type"] = "reportSent", ["error"] = "a report was sent less than 2 minutes ago; wait a moment" });
                        return;
                    }
                    lastReport = DateTime.UtcNow;
                    _ = Task.Run(async () =>
                    {
                        var error = await Report.Send(m, prefs);
                        if (error != null) lastReport = DateTime.MinValue;
                        Post(new JsonObject { ["type"] = "reportSent", ["error"] = error });
                    });
                    return;
                }
                case "runs":
                    // Every run the logs folder still has, for the Stats page's table.
                    Task.Run(() => Post(new JsonObject { ["type"] = "runs", ["runs"] = Stats.Recent(60, Runner.GameRunning()) }));
                    return;
                case "compare":
                {
                    var names = (m["names"] as JsonArray)?.Select(n => (string?)n ?? "").ToList() ?? [];
                    Task.Run(() => Post(new JsonObject { ["type"] = "compare", ["runs"] = Stats.Compare(names) }));
                    return;
                }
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
        overlay.Dispose();
    }
}
