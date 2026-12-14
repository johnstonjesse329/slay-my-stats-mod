using System.Text;
using System.Text.RegularExpressions;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>What the game's per-mod storage (<c>ModStorage.For(id)</c>) offers, as far as this mod uses it. Names are
/// relative to the mod's own folder and use "/". The game's implementation is <c>GameStore</c>; the self-test uses
/// an in-memory one, so this file needs no game types and the probe can link it.</summary>
public interface IModStore
{
    byte[]? ReadBytes(string name);
    bool WriteBytes(string name, byte[] bytes);
    bool AppendBytes(string name, byte[] bytes);
    bool Exists(string name);
    bool FolderExists(string name);
    bool CreateFolder(string name);
    bool Delete(string name);
    bool Move(string from, string to);
    /// <summary>What is in a folder ("" for the top): file and folder names, however the game spells them; see
    /// <see cref="ModFiles"/>.</summary>
    IReadOnlyList<string> List(string folder);
    /// <summary>A file the mod shipped with (next to its .dll), or null.</summary>
    string? ReadShippedText(string name);
    /// <summary>A file the mod shipped with, as bytes (weights, binary tables), or null. The game's <c>ReadModFolderBytes</c>.</summary>
    byte[]? ReadShippedBytes(string name) => null;
    /// <summary>Whether the mod shipped a file of that name, without reading it.</summary>
    bool ShippedExists(string name) => ReadShippedText(name) != null;
}

/// <summary>
/// The mod's own files (config, upload queue, cache, run checkpoints, backups), kept where Mega Crit's Workshop
/// rules want them: in the mod's storage folder, through <c>ModStorage</c>, never by a path of our own. The calls
/// mirror System.IO's (<c>File.ReadAllText</c> and so on) so the code that uses them stays as it was.
///
/// In the game two virtual folders stand for the places: <see cref="UserRoot"/> (the mod's storage) and
/// <see cref="ShippedRoot"/> (the files the mod shipped with, read-only). A path under either goes to the store;
/// any other path (the probe's temporary folders, the game's own history files) is a plain file path. With no
/// store (the probe) a virtual path is an error, so nothing can reach the real disk by accident.
/// </summary>
public static class ModFiles
{
    public const string UserRoot = "/ModStorage";
    public const string ShippedRoot = "/ModFolder";

    private static IModStore? _store;
    private static readonly HashSet<string> Made = [];

    public static IModStore? Store => _store;

    /// <summary>Use <paramref name="store"/> for virtual paths; null for none.</summary>
    public static void Use(IModStore? store)
    {
        _store = store;
        lock (Made) Made.Clear();
    }

    public static bool IsVirtual(string path) => Name(path) != null;

    /// <summary>Which virtual root a path starts with, however its separator is spelled ("/ModFolder/x", "\\ModFolder\\x": Path.GetDirectoryName
    /// and Path.Combine turn the first into the second on Windows), or null. The root must be followed by a separator or the end.</summary>
    private static string? VirtualRoot(string path)
    {
        if (path.Length == 0 || path[0] is not ('/' or '\\')) return null;
        foreach (string root in new[] { UserRoot, ShippedRoot })
        {
            if (string.Compare(path, 1, root, 1, root.Length - 1, StringComparison.Ordinal) != 0 || path.Length < root.Length) continue;
            if (path.Length == root.Length || path[root.Length] is '/' or '\\') return root;
        }
        return null;
    }

    /// <summary>The store name of a virtual path ("queue/prod/1.json"), "" for the root itself, null for a real path.</summary>
    private static string? Name(string path)
    {
        if (VirtualRoot(path) is not { } root) return null;
        return string.Join('/', path[root.Length..].Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries));
    }

    private static bool Shipped(string path) => VirtualRoot(path) == ShippedRoot;

    private static IModStore Need() => _store ?? throw new IOException("the mod's storage isn't available");

    /// <summary>A path as a person should read it in a log line.</summary>
    public static string Show(string path)
    {
        if (Name(path) is not { } name) return path;
        return (Shipped(path) ? "the mod's folder/" : "the mod's storage/") + name;
    }

    // ---- reading

    public static bool Exists(string path)
    {
        if (Name(path) is not { } name) return File.Exists(path);
        if (Shipped(path)) return _store?.ShippedExists(name) == true;
        return _store != null && name.Length > 0 && _store.Exists(name);
    }

    public static byte[] ReadAllBytes(string path)
    {
        if (Name(path) is not { } name) return File.ReadAllBytes(path);
        if (Shipped(path)) return Need().ReadShippedBytes(name) ?? throw new FileNotFoundException("not in the mod's folder", Show(path));
        return Need().ReadBytes(name) ?? throw new FileNotFoundException("not in the mod's storage", Show(path));
    }

    public static string ReadAllText(string path)
    {
        if (Name(path) is not { } name) return File.ReadAllText(path);
        if (Shipped(path)) return Need().ReadShippedText(name) ?? throw new FileNotFoundException("not in the mod's folder", Show(path));
        return Decode(ReadAllBytes(path));
    }

    public static string[] ReadAllLines(string path)
    {
        List<string> lines = ReadAllText(path).Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return lines.ToArray();
    }

    private static string Decode(byte[] bytes) =>
        bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3) : Encoding.UTF8.GetString(bytes);

    // ---- writing (whole or not at all)

    public static void WriteAllText(string path, string text) => WriteAllBytes(path, Encoding.UTF8.GetBytes(text));

    public static void WriteAllBytes(string path, byte[] bytes)
    {
        if (Name(path) is not { } name)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            string temp = $"{path}.{Environment.ProcessId}.tmp";
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
            return;
        }
        RefuseShipped(path);
        EnsureParent(name);
        if (!Need().WriteBytes(name, bytes)) throw new IOException($"couldn't write {Show(path)}");
    }

    public static void AppendAllText(string path, string text)
    {
        if (Name(path) is not { } name)
        {
            File.AppendAllText(path, text);
            return;
        }
        RefuseShipped(path);
        EnsureParent(name);
        if (!Need().AppendBytes(name, Encoding.UTF8.GetBytes(text))) throw new IOException($"couldn't write {Show(path)}");
    }

    public static void AppendAllLines(string path, IEnumerable<string> lines) =>
        AppendAllText(path, string.Concat(lines.Select(l => l + "\n")));

    /// <summary>The end of a log: adds <paramref name="text"/>, first closing a last line a crash left without its end.</summary>
    public static void AppendLog(string path, string text)
    {
        if (Exists(path))
        {
            byte[] have = ReadAllBytes(path);
            if (have.Length > 0 && have[^1] != (byte)'\n') text = "\n" + text;
        }
        AppendAllText(path, text);
    }

    public static void Delete(string path)
    {
        if (Name(path) is not { } name)
        {
            File.Delete(path);
            return;
        }
        RefuseShipped(path);
        if (_store != null && name.Length > 0 && _store.Exists(name) && !_store.Delete(name))
            throw new IOException($"couldn't delete {Show(path)}");
    }

    public static void Move(string from, string to, bool overwrite = false)
    {
        bool v1 = IsVirtual(from), v2 = IsVirtual(to);
        if (!v1 && !v2)
        {
            File.Move(from, to, overwrite);
            return;
        }
        if (v1 != v2) throw new IOException("a file can't move between the mod's storage and elsewhere");
        RefuseShipped(from);
        RefuseShipped(to);
        string target = Name(to)!;
        if (!overwrite && Need().Exists(target)) throw new IOException($"{Show(to)} exists");
        EnsureParent(target);
        if (!Need().Move(Name(from)!, target)) throw new IOException($"couldn't move {Show(from)}");
    }

    /// <summary>A file's bytes, copied (from anywhere) into the mod's storage.</summary>
    public static void CopyInto(string from, string to)
    {
        if (!IsVirtual(to)) throw new ArgumentException("copies go into the mod's storage", nameof(to));
        WriteAllBytes(to, ReadAllBytes(from));
    }

    public static void CreateDirectory(string path)
    {
        if (Name(path) is not { } name)
        {
            Directory.CreateDirectory(path);
            return;
        }
        RefuseShipped(path);
        if (name.Length > 0) EnsureFolder(name);
    }

    public static bool DirectoryExists(string path)
    {
        if (Name(path) is not { } name) return Directory.Exists(path);
        if (_store == null || Shipped(path)) return false;
        return name.Length == 0 || _store.FolderExists(name);
    }

    // ---- listing

    /// <summary>The files directly in <paramref name="dir"/> (or all under it) whose names match <paramref name="pattern"/>
    /// ("*.json", "advice.*.json"), as paths of the same kind as <paramref name="dir"/>. Sorted by name.</summary>
    public static string[] GetFiles(string dir, string pattern = "*", bool recursive = false)
    {
        if (Name(dir) is not { } folder)
        {
            return Directory.GetFiles(dir, pattern, recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
                .OrderBy(f => f, StringComparer.Ordinal).ToArray();
        }
        IModStore? store = _store;
        if (store == null || Shipped(dir)) return [];

        // The game says what is in a folder; whether it spells a name with its folder in front, and whether it
        // goes down into subfolders by itself, isn't relied on: every name is made whole, and a name that is a
        // folder is opened (once) only when asked to recurse.
        Regex match = Glob(pattern);
        SortedSet<string> files = new(StringComparer.Ordinal);
        HashSet<string> seen = [];
        void Walk(string current)
        {
            if (!seen.Add(current)) return;
            foreach (string entry in store.List(current))
            {
                string name = entry.Replace('\\', '/').Trim('/');
                if (name.Length == 0) continue;
                string full = current.Length > 0 && !name.StartsWith(current + "/", StringComparison.Ordinal) ? current + "/" + name : name;
                if (store.FolderExists(full)) { if (recursive) Walk(full); continue; }
                string rest = full[(folder.Length == 0 ? 0 : folder.Length + 1)..];
                if (!recursive && rest.Contains('/')) continue;
                if (match.IsMatch(rest.Contains('/') ? rest[(rest.LastIndexOf('/') + 1)..] : rest)) files.Add(full);
            }
        }
        Walk(folder);
        string root = RootOf(dir);
        return files.Select(f => root + "/" + f).ToArray();
    }

    private static string RootOf(string dir) => VirtualRoot(dir) ?? ShippedRoot;

    private static Regex Glob(string pattern) =>
        new("^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase);

    // ---- internals

    private static void RefuseShipped(string path)
    {
        if (Shipped(path)) throw new IOException("the mod's own folder is read-only");
    }

    private static void EnsureParent(string name)
    {
        int slash = name.LastIndexOf('/');
        if (slash > 0) EnsureFolder(name[..slash]);
    }

    private static void EnsureFolder(string name)
    {
        lock (Made)
        {
            if (!Made.Add(name)) return;
        }
        string built = "";
        foreach (string part in name.Split('/'))
        {
            built = built.Length == 0 ? part : built + "/" + part;
            Need().CreateFolder(built);
        }
    }

    // ---- one-time move from where the mod used to keep its files

    public const string MigratedMarker = "moved-from-old-folder.txt";

    /// <summary>
    /// Copies every file the mod kept in its old folder (the game's user-data folder, <paramref name="oldFolder"/>) into
    /// the mod's storage, once: files already there are never replaced, and nothing is ever deleted from the old
    /// folder. The marker is written only when every file made it, so a failed copy is tried again next launch.
    /// Returns how many files were copied.
    /// </summary>
    public static int MigrateFrom(string oldFolder, Action<string> log)
    {
        IModStore store = Need();
        if (store.Exists(MigratedMarker)) return 0;
        if (!Directory.Exists(oldFolder))
        {
            store.WriteBytes(MigratedMarker, Encoding.UTF8.GetBytes("Nothing to move.\n"));
            return 0;
        }

        int copied = 0, failed = 0;
        foreach (string file in Directory.GetFiles(oldFolder, "*", SearchOption.AllDirectories))
        {
            if (file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
            string name = string.Join('/', Path.GetRelativePath(oldFolder, file).Split(['/', '\\']));
            try
            {
                if (store.Exists(name)) continue;
                EnsureParent(name);
                if (!store.WriteBytes(name, File.ReadAllBytes(file))) throw new IOException("the game's storage refused it");
                copied++;
            }
            catch (Exception e)
            {
                failed++;
                log($"Storage: couldn't copy {name} from the old folder ({e.Message}).");
            }
        }

        if (failed == 0) store.WriteBytes(MigratedMarker, Encoding.UTF8.GetBytes($"Copied {copied} file(s) from the old folder; the old files were left where they were.\n"));
        log($"Storage: {copied} file(s) copied into the mod's storage from the old folder{(failed > 0 ? $"; {failed} failed and will be tried again next launch" : "")}. The old files are left where they were.");
        return copied;
    }
}
