// The game's save, and copies of it the launcher keeps: back up, load, rename, delete, export
// to a zip and import one (a zip another player shares, Project Neptune VI's starter saves too).
//
// The game's save is the `saves` folder under %LOCALAPPDATA%\victory\data\7952987A (the folder
// that holds a 16-hex-digit user folder such as 0009000000000001). A kept copy is a folder under
// %LOCALAPPDATA%\victory\launcher-saves with that `saves` folder and a save.json (name, note,
// when). Nothing here runs while the game does: it writes its save as it plays.
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace VictoryLauncher;

static partial class Saves
{
    /// The game's save folder.
    public static string Live => Path.Combine(Paths.SaveData, "saves");
    /// The kept copies.
    public static string Kept => Path.Combine(Paths.Home, "launcher-saves");

    [GeneratedRegex("^[0-9A-Fa-f]{16}$")]
    private static partial Regex UserFolder();

    sealed record Meta(string Name, string Note, DateTime Made);

    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// Whether `dir` is a save folder: it holds a user folder.
    static bool IsSave(string dir) =>
        Directory.Exists(dir) && Directory.EnumerateDirectories(dir).Any(d => UserFolder().IsMatch(Path.GetFileName(d)));

    static (long Bytes, int Files, DateTime Newest) Measure(string dir)
    {
        long bytes = 0; int files = 0; var newest = DateTime.MinValue;
        if (!Directory.Exists(dir)) return (0, 0, newest);
        foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories))
        {
            bytes += f.Length; files++;
            if (f.LastWriteTime > newest) newest = f.LastWriteTime;
        }
        return (bytes, files, newest);
    }

    static Meta ReadMeta(string folder)
    {
        try
        {
            var json = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "save.json")))!;
            return new Meta((string?)json["name"] ?? Path.GetFileName(folder), (string?)json["note"] ?? "",
                (DateTime?)json["made"] ?? Directory.GetCreationTime(folder));
        }
        catch { return new Meta(Path.GetFileName(folder), "", Directory.GetCreationTime(folder)); }
    }

    static void WriteMeta(string folder, Meta meta) =>
        File.WriteAllText(Path.Combine(folder, "save.json"), new JsonObject
        {
            ["name"] = meta.Name,
            ["note"] = meta.Note,
            ["made"] = meta.Made,
        }.ToJsonString(Options));

    /// The page's view: the game's save and the kept copies, newest first.
    public static JsonObject Describe()
    {
        var (bytes, files, newest) = Measure(Live);
        var list = new JsonArray();
        if (Directory.Exists(Kept))
        {
            foreach (var dir in Directory.GetDirectories(Kept)
                         .Select(d => (Dir: d, Meta: ReadMeta(d)))
                         .OrderByDescending(x => x.Meta.Made))
            {
                var (b, n, _) = Measure(Path.Combine(dir.Dir, "saves"));
                list.Add(new JsonObject
                {
                    ["id"] = Path.GetFileName(dir.Dir),
                    ["name"] = dir.Meta.Name,
                    ["note"] = dir.Meta.Note,
                    ["made"] = dir.Meta.Made.ToString("yyyy-MM-dd HH:mm"),
                    ["bytes"] = b,
                    ["files"] = n,
                });
            }
        }
        return new JsonObject
        {
            ["type"] = "saves",
            ["live"] = new JsonObject
            {
                ["exists"] = IsSave(Live),
                ["bytes"] = bytes,
                ["files"] = files,
                ["changed"] = newest == DateTime.MinValue ? null : newest.ToString("yyyy-MM-dd HH:mm"),
                ["path"] = Live,
            },
            ["kept"] = list,
        };
    }

    /// A new kept folder's id: the time, and a number if two are made in the same second.
    static string NewFolder()
    {
        Directory.CreateDirectory(Kept);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var id = stamp;
        for (var i = 2; Directory.Exists(Path.Combine(Kept, id)); i++) id = $"{stamp}-{i}";
        return Path.Combine(Kept, id);
    }

    static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), true);
    }

    /// The kept folder of `id`, which must be one of ours.
    static string Folder(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id is "." or "..")
            throw new InvalidOperationException("No such save.");
        var folder = Path.Combine(Kept, id);
        if (!Directory.Exists(Path.Combine(folder, "saves"))) throw new InvalidOperationException("No such save.");
        return folder;
    }

    static string Clean(string? name, string fallback)
    {
        name = (name ?? "").Trim();
        if (name.Length > 60) name = name[..60];
        return name.Length > 0 ? name : fallback;
    }

    /// Copies the game's save into a new kept one; its name.
    public static string Backup(string? name, string note = "")
    {
        if (!IsSave(Live)) throw new InvalidOperationException("There is no game save yet: play once and save in the game.");
        var folder = NewFolder();
        try
        {
            CopyTree(Live, Path.Combine(folder, "saves"));
            var meta = new Meta(Clean(name, "Save " + DateTime.Now.ToString("dd MMM HH:mm")), note, DateTime.Now);
            WriteMeta(folder, meta);
            return meta.Name;
        }
        catch { TryDelete(folder); throw; }
    }

    /// Puts a kept save in the game's place. The game's own goes first into a kept copy (named so),
    /// so loading never loses anything.
    public static string Load(string id)
    {
        var folder = Folder(id);
        var meta = ReadMeta(folder);
        if (IsSave(Live)) Backup("Before loading " + meta.Name, "Made by the launcher when another save was loaded.");
        // In beside it first, then swapped: a failed copy leaves the game's save as it was.
        var parent = Path.GetDirectoryName(Live)!;
        Directory.CreateDirectory(parent);
        var incoming = Path.Combine(parent, "saves.loading");
        var outgoing = Path.Combine(parent, "saves.old");
        TryDelete(incoming);
        TryDelete(outgoing);
        CopyTree(Path.Combine(folder, "saves"), incoming);
        if (Directory.Exists(Live)) Directory.Move(Live, outgoing);
        Directory.Move(incoming, Live);
        TryDelete(outgoing);
        return meta.Name;
    }

    public static void Rename(string id, string? name)
    {
        var folder = Folder(id);
        var meta = ReadMeta(folder);
        WriteMeta(folder, meta with { Name = Clean(name, meta.Name) });
    }

    /// To the Recycle Bin.
    public static string Delete(string id)
    {
        var folder = Folder(id);
        var name = ReadMeta(folder).Name;
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(folder,
            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        return name;
    }

    /// A zip laid out as %LOCALAPPDATA% wants it: `<name>\victory\data\7952987A\saves\...`, the layout
    /// Project Neptune VI's saves have, so it can also be put in by hand.
    public static void Export(string id, string zip)
    {
        var folder = Folder(id);
        var name = string.Concat(ReadMeta(folder).Name.Split(Path.GetInvalidFileNameChars())).Trim();
        if (name.Length == 0) name = "VIctory save";
        if (File.Exists(zip)) File.Delete(zip);
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        var saves = Path.Combine(folder, "saves");
        foreach (var file in Directory.EnumerateFiles(saves, "*", SearchOption.AllDirectories))
        {
            var inside = Path.Combine(name, "victory", "data", "7952987A", "saves", Path.GetRelativePath(saves, file)).Replace('\\', '/');
            archive.CreateEntryFromFile(file, inside, CompressionLevel.Optimal);
        }
        var readme = archive.CreateEntry(name + "/Readme.txt");
        using var w = new StreamWriter(readme.Open());
        w.WriteLine("A GTA VI save for VIctory, exported by the VIctory NVIDIA launcher.");
        w.WriteLine("With the launcher: Saves > Import, then Load.");
        w.WriteLine("By hand: copy the \"victory\" folder into %LOCALAPPDATA% (replace the files), with the game closed.");
    }

    /// Takes a zip with a save folder in it (anywhere inside) as a new kept save named after the zip.
    public static string Import(string zip)
    {
        var temp = Path.Combine(Path.GetTempPath(), "victory-save-" + Guid.NewGuid().ToString("N"));
        try
        {
            ZipFile.ExtractToDirectory(zip, temp);
            var found = Directory.EnumerateDirectories(temp, "*", SearchOption.AllDirectories).Prepend(temp).FirstOrDefault(IsSave)
                ?? throw new InvalidOperationException("No game save in that zip (no folder with a user folder such as 0009000000000001).");
            var folder = NewFolder();
            try
            {
                CopyTree(found, Path.Combine(folder, "saves"));
                var name = Clean(Path.GetFileNameWithoutExtension(zip), "Imported save");
                WriteMeta(folder, new Meta(name, "Imported from " + Path.GetFileName(zip), DateTime.Now));
                return name;
            }
            catch { TryDelete(folder); throw; }
        }
        finally { TryDelete(temp); }
    }

    static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }
}
