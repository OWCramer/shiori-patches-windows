// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Text.Json;

namespace ShioriPatches.Core;

public sealed class InstallException(string message) : Exception(message);

/// <summary>One patch's entry in a game's record.json.</summary>
public sealed class InstalledPatch
{
    public string Id { get; set; } = "";
    public string? Name { get; set; }
    public string? Version { get; set; }
    public string Fingerprint { get; set; } = "";
    public DateTime InstalledAt { get; set; }
    /// <summary>"files" (unpacked into the folder) or "installer" (a Windows setup program ran).</summary>
    public string Method { get; set; } = "files";
    public string BuildId { get; set; } = "";
    public string? Branch { get; set; }
    /// <summary>Paths relative to the game's folder, with forward slashes, that this patch wrote.</summary>
    public List<string> Files { get; set; } = [];
    /// <summary>Those of its files that replaced a Steam file, saved in originals/.</summary>
    public List<string> Originals { get; set; } = [];
    /// <summary>Folders the patch created, removed again when empty.</summary>
    public List<string> Dirs { get; set; } = [];
    /// <summary>Steam files a Windows installer changed in place (only Verify Files restores them).</summary>
    public List<string> Changed { get; set; } = [];
    /// <summary>Size and last-write time of each file as installed, to notice Steam replacing it.</summary>
    public Dictionary<string, long[]> Stamps { get; set; } = [];
    public string? InstallerKind { get; set; }
}

public sealed record PatchHealth(bool UpdatedSince, int ReplacedFiles);

/// <summary>
/// Installs patches into a game's real folder. Every Steam file a patch replaces is moved aside
/// first, next to the game's library:
///
///     &lt;library&gt;\steamapps\shiori-patches\&lt;appid&gt;\record.json   which patches wrote which files
///     &lt;library&gt;\steamapps\shiori-patches\&lt;appid&gt;\originals\    the Steam files they replaced
///
/// so Remove puts the game back as Steam delivered it. Windows installers (.exe) run as they
/// are; their changes are found by comparing the folder before and after.
/// </summary>
public static class Installer
{
    public static string WorkRoot(InstalledGame game) => Path.Combine(game.SteamApps, "shiori-patches");
    public static string GameRoot(InstalledGame game) => Path.Combine(WorkRoot(game), game.AppId.ToString());
    public static string OriginalsFolder(InstalledGame game) => Path.Combine(GameRoot(game), "originals");
    private static string RecordFile(InstalledGame game) => Path.Combine(GameRoot(game), "record.json");

    private static string Native(string relative) => relative.Replace('/', Path.DirectorySeparatorChar);
    private static string Portable(string relative) => relative.Replace('\\', '/');

    public static long[]? Stamp(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? [info.Length, info.LastWriteTimeUtc.Ticks] : null;
    }

    // MARK: Records

    public static List<InstalledPatch> Load(InstalledGame game)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(RecordFile(game)));
            return doc.RootElement.GetProperty("patches").Deserialize<List<InstalledPatch>>(Json.Options) ?? [];
        }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or UnauthorizedAccessException) { return []; }
    }

    public static void Save(InstalledGame game, List<InstalledPatch> patches)
    {
        var file = RecordFile(game);
        if (patches.Count == 0) { File.Delete(file); return; }
        Directory.CreateDirectory(GameRoot(game));
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(new { appid = game.AppId, patches }, Json.Options));
        File.Move(tmp, file, overwrite: true);
    }

    /// <summary>Whether Steam has since replaced the patch's files (an update, or Verify Files).</summary>
    public static PatchHealth Health(InstalledGame game, InstalledPatch entry)
    {
        var replaced = entry.Stamps.Count(kv => Stamp(Path.Combine(game.InstallPath, Native(kv.Key))) is not { } now || !now.SequenceEqual(kv.Value));
        return new PatchHealth(entry.BuildId.Length > 0 && entry.BuildId != game.BuildId, replaced);
    }

    /// <summary>`relative` under `root`, matching existing names whatever their case.</summary>
    public static string ResolveCaseInsensitive(string root, string relative)
    {
        var current = root;
        foreach (var part in relative.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == "..") throw new InstallException($"{relative} points outside the game's folder.");
            var candidate = Path.Combine(current, part);
            if (Directory.Exists(current))
            {
                var names = Directory.EnumerateFileSystemEntries(current).Select(Path.GetFileName).ToList();
                if (!names.Contains(part, StringComparer.Ordinal) && names.FirstOrDefault(n => string.Equals(n, part, StringComparison.OrdinalIgnoreCase)) is { } match)
                    candidate = Path.Combine(current, match);
            }
            current = candidate;
        }
        return current;
    }

    private static bool HasChild(string folder, string name) =>
        Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any(e => string.Equals(Path.GetFileName(e), name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Steps into a lone wrapper folder (MyPatch-v2/), but not into Ren'Py's `game` or a
    /// folder the game itself has (a patch holding only Data/scenario.xp3 means Data/).</summary>
    private static string ContentRoot(string folder, string install)
    {
        var root = folder;
        while (true)
        {
            var items = Directory.EnumerateFileSystemEntries(root).Where(p => !Path.GetFileName(p).StartsWith('.') && Path.GetFileName(p) != "__MACOSX").ToList();
            if (items.Count != 1 || !Directory.Exists(items[0])) return root;
            var name = Path.GetFileName(items[0]);
            if (name.Equals("game", StringComparison.OrdinalIgnoreCase) || HasChild(install, name)) return root;
            root = items[0];
        }
    }

    /// <summary>
    /// Moves an unpacked patch from `staging` into the game's folder, as Shiori places one
    /// (`into`: "root" or Ren'Py's "game"; `strip`: a wrapper folder to step into). Returns
    /// (files written, Steam files moved to originals, folders created).
    /// </summary>
    public static (List<string> Written, List<string> Originals, List<string> Dirs) Place(
        string staging, InstalledGame game, List<InstalledPatch> records, string patchId, string? into, string? strip)
    {
        var install = game.InstallPath;
        var root = ContentRoot(staging, install);
        if (strip is not null && Directory.EnumerateDirectories(root).FirstOrDefault(d => string.Equals(Path.GetFileName(d), strip, StringComparison.OrdinalIgnoreCase)) is { } inner)
            root = inner;
        var hasGame = HasChild(root, "game");
        var baseHasGame = HasChild(install, "game");
        var intoGame = into switch
        {
            "game" => !hasGame,
            "root" => false,
            _ => !(hasGame || !baseHasGame),
        };
        var prefix = intoGame ? "game/" : "";

        var owners = new Dictionary<string, InstalledPatch>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in records) foreach (var f in p.Files) owners[f] = p;
        var originals = OriginalsFolder(game);
        var written = new List<string>();
        var moved = new List<string>();
        var dirs = new List<string>();
        var undo = new Stack<Action>();
        try
        {
            foreach (var source in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var parts = Path.GetRelativePath(root, source).Split(Path.DirectorySeparatorChar);
                if (parts.Any(p => p.StartsWith('.') || p == "__MACOSX")) continue;
                if (new FileInfo(source).LinkTarget is not null) continue;
                var target = ResolveCaseInsensitive(install, prefix + string.Join('/', parts));
                var rel = Portable(Path.GetRelativePath(install, target));
                // Folders the patch adds, so Remove can take them out again.
                var missing = new List<string>();
                for (var parent = Path.GetDirectoryName(target)!; !string.Equals(parent, install, StringComparison.OrdinalIgnoreCase) && !Directory.Exists(parent); parent = Path.GetDirectoryName(parent)!)
                    missing.Add(parent);
                missing.Reverse();
                foreach (var folder in missing)
                {
                    Directory.CreateDirectory(folder);
                    dirs.Add(Portable(Path.GetRelativePath(install, folder)));
                    undo.Push(() => Directory.Delete(folder));
                }
                if (File.Exists(target))
                {
                    owners.TryGetValue(rel, out var owner);
                    var backup = Path.Combine(originals, Native(rel));
                    if (owner is not null && owner.Id != patchId)
                    {
                        // An earlier patch's file: this one owns it now, Steam's original with it.
                        owner.Files.Remove(rel);
                        owner.Stamps.Remove(rel);
                        if (owner.Originals.Remove(rel)) moved.Add(rel);
                    }
                    else if (owner is null && !File.Exists(backup))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                        File.Move(target, backup);
                        moved.Add(rel);
                        undo.Push(() => File.Move(backup, target, overwrite: true));
                    }
                    else if (owner is not null && owner.Originals.Contains(rel))
                    {
                        moved.Add(rel); // Reinstalling: keep the original it already saved.
                    }
                    if (File.Exists(target)) File.Delete(target);
                }
                File.Move(source, target);
                written.Add(rel);
                undo.Push(() => File.Delete(target));
            }
        }
        catch
        {
            while (undo.Count > 0) { try { undo.Pop()(); } catch (IOException) { } }
            throw;
        }
        return (written, moved, dirs);
    }

    // MARK: Windows installers

    /// <summary>inno, nsis or other, from the markers each setup builder leaves in the .exe.</summary>
    public static string InstallerType(string path)
    {
        var markers = new (byte[] Bytes, string Kind)[] { ("Inno Setup Setup Data"u8.ToArray(), "inno"), ("NullsoftInst"u8.ToArray(), "nsis") };
        using var stream = File.OpenRead(path);
        var buffer = new byte[8 << 20];
        var tail = Array.Empty<byte>();
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            var data = tail.Concat(buffer.Take(read)).ToArray();
            foreach (var (bytes, kind) in markers)
                if (data.AsSpan().IndexOf(bytes) >= 0) return kind;
            tail = data[^Math.Min(32, data.Length)..];
        }
        return "other";
    }

    public static string ChooseExe(IEnumerable<string> paths) =>
        paths.OrderByDescending(p => new[] { "setup", "install", "patch" }.Any(w => Path.GetFileName(p).Contains(w, StringComparison.OrdinalIgnoreCase)))
            .ThenBy(p => Path.GetFileName(p).Contains("uninst", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(p => new FileInfo(p).Length)
            .First();

    public static Dictionary<string, long[]> Snapshot(string folder)
    {
        var result = new Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            if (Stamp(file) is { } s) result[Portable(Path.GetRelativePath(folder, file))] = s;
        return result;
    }

    /// <summary>Runs a Windows patch installer. Inno Setup and NSIS installers run silently into
    /// the game's folder; others open their own window. Windows asks for permission first when
    /// the installer needs it. Returns (kind, exit code).</summary>
    public static async Task<(string Kind, int Code)> RunInstallerAsync(string exe, InstalledGame game, CancellationToken ct)
    {
        var kind = InstallerType(exe);
        var start = new ProcessStartInfo(exe)
        {
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            UseShellExecute = true, // Lets Windows show the installer's own elevation prompt.
        };
        if (kind == "inno") start.Arguments = $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /DIR=\"{game.InstallPath}\"";
        else if (kind == "nsis") start.Arguments = $"/S /D={game.InstallPath}"; // /D= must come last, unquoted.
        using var process = Process.Start(start) ?? throw new InstallException($"{Path.GetFileName(exe)} didn't start.");
        try { await process.WaitForExitAsync(ct); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            throw;
        }
        return (kind, process.ExitCode);
    }

    // MARK: Removing

    /// <summary>
    /// Takes a patch's files out and puts back the Steam files it replaced. Files Steam has since
    /// replaced itself are left alone. Returns whether Steam's Verify Files is needed: an
    /// installer's changes to Steam's files can only be undone that way.
    /// </summary>
    public static bool Remove(string patchId, InstalledGame game)
    {
        var records = Load(game);
        var entry = records.FirstOrDefault(p => p.Id == patchId);
        if (entry is null) return false;
        var originals = OriginalsFolder(game);
        foreach (var rel in entry.Files)
        {
            var target = Path.Combine(game.InstallPath, Native(rel));
            var ours = entry.Stamps.TryGetValue(rel, out var stamp) ? Stamp(target) is { } now && now.SequenceEqual(stamp) : File.Exists(target);
            var backup = Path.Combine(originals, Native(rel));
            if (ours)
            {
                File.Delete(target);
                if (entry.Originals.Contains(rel) && File.Exists(backup)) File.Move(backup, target);
            }
            else if (File.Exists(backup))
            {
                File.Delete(backup); // Steam already put its own file back.
            }
        }
        foreach (var rel in entry.Dirs.OrderByDescending(d => d.Count(c => c == '/')))
        {
            var folder = Path.Combine(game.InstallPath, Native(rel));
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
        Prune(originals);
        records.Remove(entry);
        Save(game, records);
        if (records.Count == 0 && Directory.Exists(GameRoot(game)) && !(Directory.Exists(originals) && Directory.EnumerateFiles(originals, "*", SearchOption.AllDirectories).Any()))
            Directory.Delete(GameRoot(game), recursive: true);
        return entry.Changed.Count > 0;
    }

    private static void Prune(string folder)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var dir in Directory.EnumerateDirectories(folder, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
            if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
    }

    /// <summary>
    /// Deletes the records and saved originals of games Steam has uninstalled (their app manifest
    /// is gone), so a reinstall starts clean. A game Steam moved to another library takes its
    /// record along. Returns the app IDs whose patches were forgotten.
    /// </summary>
    public static List<uint> ForgetUninstalled(SteamLibrary steam, IReadOnlySet<uint> busy)
    {
        var forgotten = new List<uint>();
        var installed = steam.InstalledGames();
        foreach (var library in steam.Libraries())
        {
            var work = Path.Combine(library, "steamapps", "shiori-patches");
            if (!Directory.Exists(work)) continue;
            foreach (var folder in Directory.EnumerateDirectories(work))
            {
                if (!uint.TryParse(Path.GetFileName(folder), out var appId) || busy.Contains(appId)) continue;
                if (File.Exists(Path.Combine(library, "steamapps", $"appmanifest_{appId}.acf"))) continue;
                if (installed.TryGetValue(appId, out var movedTo) && !string.Equals(Path.GetFullPath(movedTo.Library), Path.GetFullPath(library), StringComparison.OrdinalIgnoreCase))
                {
                    if (!Directory.Exists(GameRoot(movedTo)))
                    {
                        Directory.CreateDirectory(WorkRoot(movedTo));
                        CopyThenDelete(folder, GameRoot(movedTo));
                    }
                    continue;
                }
                Directory.Delete(folder, recursive: true);
                var downloads = Path.Combine(work, ".downloads");
                if (Directory.Exists(downloads))
                    foreach (var part in Directory.EnumerateFiles(downloads, $"{appId}-*.part")) File.Delete(part);
                forgotten.Add(appId);
            }
        }
        return forgotten;
    }

    /// <summary>Directory.Move can't cross drives; libraries usually are on different ones.</summary>
    private static void CopyThenDelete(string from, string to)
    {
        if (string.Equals(Path.GetPathRoot(from), Path.GetPathRoot(to), StringComparison.OrdinalIgnoreCase)) { Directory.Move(from, to); return; }
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        Directory.Delete(from, recursive: true);
    }
}
