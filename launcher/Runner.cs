// Starts the game with `victory play` (the fork's own launcher, built into victory.exe) and passes
// what it prints to the page. The game itself logs to %LOCALAPPDATA%\victory\logs.
using System.Diagnostics;
using System.Text;

namespace VictoryLauncher;

sealed class Runner : IDisposable
{
    readonly Action<string, string?> output;
    readonly Action<int> ended;
    Process? process;

    public Runner(Action<string, string?> output, Action<int> ended)
    {
        this.output = output;
        this.ended = ended;
    }

    /// Any victory.exe running, ours or not (F1's "save and restart" starts a new one itself).
    public static bool GameRunning()
    {
        try
        {
            foreach (var p in Process.GetProcessesByName("victory"))
            {
                using (p)
                {
                    // `victory play` itself only waits on the game; the game is the one with a window.
                    if (p.MainWindowHandle != IntPtr.Zero) return true;
                }
            }
        }
        catch { }
        return false;
    }

    /// The game's window, or zero.
    public static IntPtr GameWindow()
    {
        try
        {
            foreach (var p in Process.GetProcessesByName("victory"))
                using (p) if (p.MainWindowHandle != IntPtr.Zero) return p.MainWindowHandle;
        }
        catch { }
        return IntPtr.Zero;
    }

    public static bool AnyVictory()
    {
        try { var all = Process.GetProcessesByName("victory"); foreach (var p in all) p.Dispose(); return all.Length > 0; }
        catch { return false; }
    }

    /// A Foxhound start (its preparing steps, then the game) is under way.
    volatile bool chain;

    public bool Busy => chain || process is { HasExited: false };

    /// `victory play <exe> [--preload] [--set NAME=VALUE ...]`, from the repository's folder (its
    /// victory.toml) with NVIDIA's files named. A Foxhound build starts its own way ([`StartFoxhound`]).
    public string? Start(Prefs prefs, bool preload, IEnumerable<string>? oneOff = null)
    {
        if (Busy || AnyVictory()) return "The game is already running.";
        var victory = Paths.VictoryExe(prefs.Build);
        if (victory == null) return prefs.Build == "diag"
            ? "There is no diagnostics build (target\\diag\\victory.exe). Build it first or switch back to the normal build."
            : "victory.exe not found: put it beside the launcher or beside game_scarlett_master.exe (or build VIctory-NVIDIA).";
        if (!File.Exists(prefs.GameExe)) return "Pick your game_scarlett_master.exe in Settings › Launcher.";
        if (prefs.Build != "diag" && Foxhound.Picked(prefs)) return StartFoxhound(prefs, victory, preload);

        var args = new StringBuilder("play ").Append(Quote(prefs.GameExe));
        if (preload) args.Append(" --preload");
        foreach (var set in prefs.Extra.Concat(oneOff ?? []))
        {
            var s = set.Trim();
            if (s.Length == 0 || !s.StartsWith("VICTORY_") || !s.Contains('=')) continue;
            args.Append(" --set ").Append(Quote(s));
        }
        var info = new ProcessStartInfo(victory, args.ToString())
        {
            WorkingDirectory = Paths.Repo ?? Path.GetDirectoryName(victory)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        // Switches left in this process's environment would reach the game: only paths stay.
        foreach (var key in info.Environment.Keys.Where(k => k.StartsWith("VICTORY_") && k is not ("VICTORY_HOME" or "VICTORY_CONFIG")).ToList())
            info.Environment.Remove(key);
        if (Paths.StreamlineDir is { } sl) info.Environment["VICTORY_STREAMLINE_DIR"] = sl;

        output($"> victory {args}\n", "cmd");
        try
        {
            process = new Process { StartInfo = info, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) => { if (e.Data != null) output(e.Data + "\n", null); };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) output(e.Data + "\n", "warn"); };
            process.Exited += (_, _) =>
            {
                int code = 0;
                try { code = process!.ExitCode; } catch { }
                ended(code);
            };
            process.Start();
            // Questions `victory play` asks on a console (fetch NVIDIA's files?) get no answer here:
            // the launcher has its own buttons for them.
            process.StandardInput.Close();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        catch (Exception e)
        {
            process = null;
            return "Could not start: " + e.Message;
        }
        return null;
    }

    /// Foxhound's three steps, as its own launcher takes them: the title's shaders translated (when
    /// this build and switch set have not done it yet, or for a preload), the pipelines earlier runs
    /// asked for compiled (`warm`), then `run <exe> --console <c> --execute`. What the game prints goes
    /// to a log in the logs folder (Recent runs and the stats read it); warnings also to the page.
    string? StartFoxhound(Prefs prefs, string victory, bool preload)
    {
        var setup = Foxhound.Translate(prefs);
        var toolEnv = Foxhound.ToolEnv(setup);
        var stamp = Foxhound.Stamp(victory, toolEnv, prefs.GameExe);
        var gameDir = Path.GetDirectoryName(prefs.GameExe)!;
        var folder = Path.GetDirectoryName(victory)!;
        var id = Paths.PickedId(prefs) ?? "foxhound";
        foreach (var note in setup.Notes) output(note + "\n", "warn");
        chain = true;
        skip = false;
        Task.Run(() =>
        {
            int code = 0;
            try
            {
                var began = DateTime.Now;
                if (preload || !Foxhound.Prepared(victory, stamp))
                {
                    Phase = "shaders";
                    output("Foxhound: translating the title's shaders (once per build and set of switches; a few minutes)…\n", "cmd");
                    code = Step(victory, $"shaders {Quote(gameDir)}", folder, toolEnv, null, null);
                    if (code != 0) { output($"Foxhound: the shaders step stopped (code {code}). Is the game folder right?\n", "warn"); return; }
                    Foxhound.MarkPrepared(victory, stamp);
                }
                // A first Foxhound run starts from the list of pipelines trustno1's builds already
                // know (the same title, the same records): all of them are made now, not in the game.
                if (Foxhound.SeedPipelines() is { } seeded) output(seeded + "\n", "cmd");
                Phase = "warm";
                output("Foxhound: compiling the pipelines earlier runs asked for (seconds when they are done; up to an hour the first time or after a driver update). Skip starts the game now: the rest are compiled as scenes need them.\n", "cmd");
                code = Step(victory, "warm", folder, toolEnv, null, null);
                if (skip) { output("Foxhound: pipelines skipped; the game starts now.\n", "cmd"); code = 0; }
                if (code != 0) { output($"Foxhound: the pipelines step stopped (code {code}); the game was not started.\n", "warn"); return; }
                if (preload) output($"Shaders preloaded in {(DateTime.Now - began).TotalMinutes:0.0} min (Foxhound).\n", null);
                var header = $"# {id} console={setup.Console} switches: "
                    + string.Join(" ", setup.Env.Where(p => p.Key != "VICTORY_GAME_DIR").OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value))
                    + (setup.Env.ContainsKey("VICTORY_FRAMEGEN") ? " VICTORY_FRAMEGEN_X=" + (setup.Env.TryGetValue("VICTORY_FRAMEGEN_FRAMES", out var n) ? n : "2") : "");
                output("Foxhound: starting the game (its window appears in about half a minute).\n", "cmd");
                Phase = "game";
                code = Step(victory, $"run {Quote(prefs.GameExe)} --console {setup.Console} --execute", folder, setup.Env,
                    // (UTC in the name, as the game's own logs: Recent runs reads the start from it)
                    pid => Path.Combine(Paths.Logs, $"victory-foxhound-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{pid}.log"), header);
            }
            catch (Exception e) { output("Foxhound: " + e.Message + "\n", "warn"); code = -1; }
            finally { chain = false; Phase = ""; ended(code); }
        });
        return null;
    }

    /// Where a Foxhound start is: "shaders", "warm" (the pipelines step, which Skip ends), "game", or "".
    public volatile string Phase = "";
    volatile bool skip;

    /// Ends Foxhound's pipelines step and starts the game at once (as its own launcher's Skip).
    public bool SkipWarm()
    {
        if (Phase != "warm" || process is not { } p) return false;
        skip = true;
        // `warm` runs its compiles in child processes; they end with it.
        try { p.Kill(true); } catch { }
        return true;
    }

    /// One Foxhound step to its end. With `log`, everything it prints goes to that file and only
    /// lines that are not INFO to the page; without, all of it to the page.
    int Step(string victory, string arguments, string folder, Dictionary<string, string> env, Func<int, string>? log, string? header)
    {
        var info = new ProcessStartInfo(victory, arguments)
        {
            WorkingDirectory = folder,
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var key in info.Environment.Keys.Where(k => k.StartsWith("VICTORY_") && k is not ("VICTORY_HOME" or "VICTORY_CONFIG")).ToList())
            info.Environment.Remove(key);
        foreach (var (k, v) in env) info.Environment[k] = v;
        output($"> victory {arguments}\n", "cmd");
        using var p = new Process { StartInfo = info };
        StreamWriter? file = null;
        var gate = new object();
        void Line(string? text, bool err)
        {
            if (text == null) return;
            if (file != null)
            {
                lock (gate) { try { file.WriteLine(text); } catch (ObjectDisposedException) { } }
                if (!text.Contains(" INFO ")) output(text + "\n", err ? "warn" : null);
            }
            else output(text + "\n", err ? "warn" : null);
        }
        p.OutputDataReceived += (_, e) => Line(e.Data, false);
        p.ErrorDataReceived += (_, e) => Line(e.Data, true);
        p.Start();
        process = p;
        if (log != null)
        {
            Directory.CreateDirectory(Paths.Logs);
            file = new StreamWriter(log(p.Id), false, new UTF8Encoding(false)) { AutoFlush = true };
            if (header != null) file.WriteLine(header);
        }
        p.StandardInput.Close();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        p.WaitForExit();
        int code = p.ExitCode;
        process = null;
        if (file != null) lock (gate) file.Dispose();
        return code;
    }

    /// Runs another `victory` command (get-dlss, get-fsr) with its output on the page.
    public string? RunTool(string build, string command)
    {
        if (Busy) return "Wait for the current command to finish.";
        var victory = Paths.VictoryExe(build) ?? Paths.VictoryExe("release");
        if (victory == null) return "victory.exe not found.";
        var info = new ProcessStartInfo(victory, command)
        {
            WorkingDirectory = Paths.Repo ?? Path.GetDirectoryName(victory)!,
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
        };
        output($"> victory {command}\n", "cmd");
        process = new Process { StartInfo = info, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => { if (e.Data != null) output(e.Data + "\n", null); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) output(e.Data + "\n", "warn"); };
        process.Exited += (_, _) => { int c = 0; try { c = process!.ExitCode; } catch { } ended(c); };
        process.Start();
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return null;
    }

    /// Asks the game's window to close, as its own X would (the game saves its settings, then ends).
    public static bool CloseGame(bool force)
    {
        bool any = false;
        foreach (var p in Process.GetProcessesByName("victory"))
        {
            using (p)
            {
                any = true;
                try
                {
                    if (force) p.Kill(true);
                    else if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow();
                }
                catch { }
            }
        }
        return any;
    }

    static string Quote(string s) => "\"" + s.Replace("\"", "\\\"") + "\"";

    public void Dispose()
    {
        try { process?.Dispose(); } catch { }
    }
}
