// The stats panel over the game (F3): a small window of the launcher's own, on top of the game's,
// that never takes a click or the keyboard. It reads nothing inside the emulator, so it works with
// every build (trustno1's, Foxhound, this launcher's, one started by hand):
//  - the game window's title, which every build writes ("VIctory-NVIDIA 11 fps (frame gen 22 fps)
//    94.2 ms/frame 11310 draws/frame", Foxhound "VIctory 11 fps ..."): frame rate, time, draws;
//  - Windows' own counters for the game's process: video memory, how busy the card is, RAM;
//  - the run's log while it is being written (this launcher's logs and Foxhound's): time spent
//    preparing, draws dropped, pipelines still being made.
// F3 shows or hides it while the game is in front (the key is kept from the game, so a build's own
// panel does not open too). It shows only while the game window is in front.
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace VictoryLauncher;

sealed partial class StatsOverlay : IDisposable
{
    readonly Func<bool> enabled;
    readonly Panel panel = new();
    readonly System.Windows.Forms.Timer timer = new() { Interval = 250 };
    readonly Mutex single;
    bool owner;
    bool shown = true;
    IntPtr hook;
    readonly HookProc hookProc;
    int tick;

    // What is shown, updated from three places at their own pace.
    IntPtr game;
    int gamePid;
    double fps = double.NaN, ms = double.NaN, shownFps = double.NaN;
    long draws;
    readonly List<double> history = new();
    double vramGb = double.NaN, gpuBusy = double.NaN, ramGb = double.NaN, pcUsedGb = double.NaN, pcTotalGb = double.NaN;
    double cardGb = double.NaN;
    JsonObject? logNow;
    double fgRatio = double.NaN;
    volatile bool reading;

    public StatsOverlay(Func<bool> enabled)
    {
        this.enabled = enabled;
        // One panel at a time: the launcher's, or one started on its own (--overlay).
        single = new Mutex(false, @"Local\VIctoryStatsOverlay");
        hookProc = OnKey;
        try { cardGb = (double?)Pc.Describe()["vramGb"] ?? double.NaN; } catch { }
        timer.Tick += (_, _) => Update();
        timer.Start();
    }

    void Update()
    {
        if (!owner)
        {
            try { owner = single.WaitOne(0); } catch (AbandonedMutexException) { owner = true; }
            if (!owner) return;
            hook = SetWindowsHookEx(13, hookProc, GetModuleHandle(null), 0);   // WH_KEYBOARD_LL
        }
        tick++;
        game = FindGame(out gamePid, out var title);
        if (game == IntPtr.Zero) { panel.Hide(); history.Clear(); return; }
        ReadTitle(title);
        if (tick % 4 == 0) ReadCounters();
        if (tick % 8 == 0 && !reading) { reading = true; Task.Run(ReadLog); }
        bool front = GetForegroundWindow() == game && !IsIconic(game);
        if (!enabled() || !shown || !front) { panel.Hide(); return; }
        Place();
        panel.Lines = Lines();
        panel.History = history.ToArray();
        if (!panel.Visible) panel.ShowOver();
        panel.Invalidate();
    }

    // ---------- the game window and its title ----------

    [GeneratedRegex(@"VIctory(?:-NVIDIA)? (\d+) fps(?: \(frame gen (\d+) fps\))? ([\d.]+) ms/frame (\d+) draws/frame")]
    private static partial Regex TitleStats();

    /// The game's window: a visible top-level window whose title carries the emulator's numbers
    /// (a process named victory first).
    static IntPtr FindGame(out int pid, out string title)
    {
        IntPtr found = IntPtr.Zero; int foundPid = 0; string foundTitle = "";
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            var len = GetWindowTextLength(h);
            if (len < 10) return true;
            var sb = new StringBuilder(len + 1);
            GetWindowText(h, sb, sb.Capacity);
            var t = sb.ToString();
            if (!TitleStats().IsMatch(t)) return true;
            GetWindowThreadProcessId(h, out var p);
            found = h; foundPid = (int)p; foundTitle = t;
            return false;
        }, IntPtr.Zero);
        pid = foundPid; title = foundTitle;
        return found;
    }

    void ReadTitle(string title)
    {
        var m = TitleStats().Match(title);
        if (!m.Success) return;
        fps = double.Parse(m.Groups[1].Value);
        shownFps = m.Groups[2].Success ? double.Parse(m.Groups[2].Value) : double.NaN;
        ms = double.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
        draws = long.Parse(m.Groups[4].Value);
        history.Add(fps);
        if (history.Count > 240) history.RemoveAt(0);   // a minute at 4 a second
    }

    // ---------- Windows' counters ----------

    IntPtr query, memCounter, engCounter;

    void ReadCounters()
    {
        try
        {
            using (var p = Process.GetProcessById(gamePid)) ramGb = p.PrivateMemorySize64 / 1073741824.0;
            var ms_ = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            if (GlobalMemoryStatusEx(ref ms_)) { pcTotalGb = ms_.TotalPhys / 1073741824.0; pcUsedGb = (ms_.TotalPhys - ms_.AvailPhys) / 1073741824.0; }
        }
        catch { }
        try
        {
            if (query == IntPtr.Zero)
            {
                if (PdhOpenQuery(null, IntPtr.Zero, out query) != 0) { query = IntPtr.Zero; return; }
                PdhAddEnglishCounter(query, @"\GPU Process Memory(*)\Dedicated Usage", IntPtr.Zero, out memCounter);
                PdhAddEnglishCounter(query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out engCounter);
                PdhCollectQueryData(query);
                return;   // rates need two samples
            }
            if (PdhCollectQueryData(query) != 0) return;
            var prefix = $"pid_{gamePid}_";
            double mem = 0;
            foreach (var (name, v) in Values(memCounter)) if (name.StartsWith(prefix)) mem += v;
            vramGb = mem / 1073741824.0;
            // As Task Manager: each kind of engine summed, the busiest kind shown.
            var byType = new Dictionary<string, double>();
            foreach (var (name, v) in Values(engCounter))
            {
                if (!name.StartsWith(prefix)) continue;
                var at = name.IndexOf("engtype_", StringComparison.Ordinal);
                var type = at >= 0 ? name[(at + 8)..] : "?";
                byType[type] = byType.GetValueOrDefault(type) + v;
            }
            gpuBusy = byType.Count > 0 ? Math.Min(100, byType.Values.Max()) : double.NaN;
        }
        catch { }
    }

    static List<(string, double)> Values(IntPtr counter)
    {
        var list = new List<(string, double)>();
        uint size = 0, count = 0;
        const uint Double = 0x00000200, NoCap = 0x00008000;
        if (PdhGetFormattedCounterArray(counter, Double | NoCap, ref size, ref count, IntPtr.Zero) != unchecked((int)0x800007D2) || size == 0) return list;
        var buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArray(counter, Double | NoCap, ref size, ref count, buf) != 0) return list;
            var item = 8 + 16;   // name pointer, then { status, padding, double }
            for (int i = 0; i < count; i++)
            {
                var at = buf + i * item;
                var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(at)) ?? "";
                var status = Marshal.ReadInt32(at + 8);
                if (status != 0) continue;
                list.Add((name, BitConverter.Int64BitsToDouble(Marshal.ReadInt64(at + 16))));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return list;
    }

    // ---------- the run's log ----------

    void ReadLog()
    {
        try
        {
            var dirs = new[] { Paths.Logs, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "foxhound", "logs") };
            var newest = dirs.Where(Directory.Exists).SelectMany(d => new DirectoryInfo(d).GetFiles("*.log"))
                .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            // Only a log being written now (an older one is another run's).
            if (newest == null || DateTime.UtcNow - newest.LastWriteTimeUtc > TimeSpan.FromSeconds(20)) { logNow = null; fgRatio = double.NaN; return; }
            var s = Stats.Session(newest.FullName, 1L << 20);
            logNow = s["now"] as JsonObject;
            fgRatio = s["fgRatio"] is JsonNode r ? (double)r : double.NaN;
        }
        catch { }
        finally { reading = false; }
    }

    // ---------- what the panel says ----------

    static string F(double v, int d = 0) => double.IsNaN(v) ? "–" : v.ToString("N" + d, System.Globalization.CultureInfo.InvariantCulture);

    List<(string Text, Color Color, bool Big)> Lines()
    {
        var dim = Color.FromArgb(0x8C, 0x95, 0xA8);
        var fpsColor = fps >= 30 ? Color.FromArgb(0x9B, 0xE8, 0x36) : fps >= 15 ? Color.FromArgb(0xFF, 0xB5, 0x47) : Color.FromArgb(0xFF, 0x7A, 0x90);
        var lines = new List<(string, Color, bool)>
        {
            ($"{F(fps)} FPS   {F(ms, 1)} MS", fpsColor, true),
        };
        var shown = !double.IsNaN(shownFps) ? shownFps : !double.IsNaN(fgRatio) && fgRatio > 1 ? fps * fgRatio : double.NaN;
        lines.Add((double.IsNaN(shown) ? "FRAME GEN OFF" : $"SHOWN {F(shown)} FPS WITH FRAME GEN", dim, false));
        if (history.Count > 8)
        {
            var recent = history.TakeLast(120).OrderBy(x => x).ToList();
            lines.Add(($"LAST 30 S  LOW {F(recent[recent.Count / 10])}  MEDIAN {F(recent[recent.Count / 2])}", Color.White, false));
        }
        var drop = logNow?["dropped"] is JsonNode d ? (double)d : double.NaN;
        var making = logNow?["making"] is JsonNode k ? (double)k : double.NaN;
        lines.Add(($"DRAWS {F(draws)}" + (double.IsNaN(drop) ? "" : $"   DROPPED {F(drop)}") + (making > 0 ? $"   COMPILING {F(making)}" : ""), Color.White, false));
        if (logNow?["prep"] is JsonNode prep)
            lines.Add(($"PREPARING {F((double)prep, 1)} MS OF {F(ms, 1)}", Color.White, false));
        lines.Add(($"GPU {F(gpuBusy)}%   VRAM {F(vramGb, 1)}" + (double.IsNaN(cardGb) ? "" : $" / {F(cardGb)}") + " GB", Color.White, false));
        lines.Add(($"RAM GAME {F(ramGb, 1)} GB   PC {F(pcUsedGb, 1)} / {F(pcTotalGb)} GB", Color.White, false));
        lines.Add(("F3 HIDES", dim, false));
        return lines;
    }

    void Place()
    {
        if (!GetClientRect(game, out var r)) return;
        var pt = new POINT { X = r.Left, Y = r.Top };
        ClientToScreen(game, ref pt);
        panel.Location = new Point(pt.X + 12, pt.Y + 12);
    }

    // F3 with the game in front: the panel on or off; the key does not reach the game.
    IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && Marshal.ReadInt32(lParam) == 0x72 && game != IntPtr.Zero && GetForegroundWindow() == game && enabled())
        {
            if (wParam == 0x100 || wParam == 0x104) { shown = !shown; Update(); }
            return 1;
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    public void Dispose()
    {
        timer.Dispose();
        if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
        if (query != IntPtr.Zero) PdhCloseQuery(query);
        panel.Dispose();
        if (owner) try { single.ReleaseMutex(); } catch { }
        single.Dispose();
    }

    /// The window: no frame, no taskbar button, see-through to clicks, never active, on top.
    sealed class Panel : Form
    {
        public List<(string Text, Color Color, bool Big)> Lines = new();
        public double[] History = [];
        readonly Font big = new("Consolas", 17f, FontStyle.Bold, GraphicsUnit.Pixel);
        readonly Font small = new("Consolas", 12.5f, FontStyle.Bold, GraphicsUnit.Pixel);

        public Panel()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(0x0B, 0x0E, 0x13);
            Opacity = 0.86;
            DoubleBuffered = true;
            Size = new Size(330, 190);
            TopMost = true;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                // layered, clicks pass through, tool window, never activated, topmost
                cp.ExStyle |= 0x80000 | 0x20 | 0x80 | 0x08000000 | 0x8;
                return cp;
            }
        }

        public void ShowOver()
        {
            Show();
            SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);   // HWND_TOPMOST, no size/move/activate
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float y = 8, w = 0;
            foreach (var (text, color, isBig) in Lines)
            {
                var f = isBig ? big : small;
                using var brush = new SolidBrush(color);
                g.DrawString(text, f, brush, 10, y);
                w = Math.Max(w, g.MeasureString(text, f).Width);
                y += isBig ? 24 : 17;
                if (isBig && History.Length > 1)
                {
                    // the last minute of frame rate under the big line
                    var top = Math.Max(30, History.Max());
                    var pts = History.Select((v, i) => new PointF(10 + 300f * i / Math.Max(1, History.Length - 1), y + 34 - 32f * (float)(v / top))).ToArray();
                    using var pen = new Pen(Color.FromArgb(0x9B, 0xE8, 0x36), 1.6f);
                    using var grid = new Pen(Color.FromArgb(40, 255, 255, 255), 1f);
                    g.DrawLine(grid, 10, y + 34 - 32f * (float)(30 / top), 310, y + 34 - 32f * (float)(30 / top));
                    g.DrawLines(pen, pts);
                    y += 40;
                }
            }
            var want = new Size((int)Math.Max(330, w + 22), (int)y + 8);
            if (want != Size) Size = want;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { big.Dispose(); small.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // ---------- Windows ----------

    delegate bool EnumProc(IntPtr h, IntPtr l);
    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus { public uint Length, MemoryLoad; public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual; }

    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int max);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus m);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQuery(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint size, ref uint count, IntPtr buffer);
    [DllImport("pdh.dll")] static extern int PdhCloseQuery(IntPtr query);
}
