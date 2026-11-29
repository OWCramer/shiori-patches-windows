// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

namespace ShioriPatches.Core;

/// <summary>Where an install is: what the progress bar shows.</summary>
public abstract record JobState
{
    public sealed record Downloading(long Written, long Total, int Part, int Parts) : JobState;
    public sealed record Checking : JobState;
    public sealed record Installing(double Fraction) : JobState;
    public sealed record RunningInstaller(string Name) : JobState;
}

/// <summary>Downloads (or takes local files), checks and installs one listed patch.</summary>
public sealed class PatchService(HttpClient http)
{
    public async Task<InstalledPatch> InstallAsync(Patch patch, InstalledGame game, IProgress<JobState> progress,
        CancellationToken ct, IReadOnlyList<string>? localFiles = null)
    {
        var work = Installer.WorkRoot(game);
        var downloads = Path.Combine(work, ".downloads");
        Directory.CreateDirectory(downloads);
        var got = new List<(string Path, string Name)>();

        if (localFiles is { Count: > 0 })
        {
            got.AddRange(localFiles.Select(f => (f, Path.GetFileName(f))));
        }
        else
        {
            for (var n = 0; n < patch.Files.Count; n++)
            {
                var file = patch.Files[n];
                var partial = Path.Combine(downloads, $"{game.AppId}-{patch.Id}-{n}.part");
                var result = await DownloadFileAsync(file, partial, progress, n + 1, patch.Files.Count, ct);
                progress.Report(new JobState.Checking());
                if (file.Sha256 is { } expected && !string.Equals(expected, result.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(partial);
                    throw new InstallException($"{result.Name} didn't match the patch list's checksum, so it wasn't installed.");
                }
                got.Add((result.File, Downloader.SafeFileName(file.Name) ?? result.Name));
            }
        }

        var staging = Path.Combine(work, $".staging-{Guid.NewGuid():N}");
        var unpacked = Path.Combine(staging, "unpacked");
        var parts = Path.Combine(staging, "parts");
        try
        {
            Directory.CreateDirectory(unpacked);
            Directory.CreateDirectory(parts);
            var named = new List<string>();
            foreach (var (path, name) in got)
            {
                var target = Path.Combine(parts, Downloader.SafeFileName(name) ?? Path.GetFileName(path));
                if (localFiles is { Count: > 0 }) File.Copy(path, target); else File.Move(path, target);
                named.Add(target);
            }

            progress.Report(new JobState.Installing(0));
            var exes = new List<string>();
            var firsts = named.Where(p => !Archives.IsLaterPart(Path.GetFileName(p))).ToList();
            var gameHasGameFolder = Directory.Exists(game.InstallPath) &&
                Directory.EnumerateDirectories(game.InstallPath).Any(d => string.Equals(Path.GetFileName(d), "game", StringComparison.OrdinalIgnoreCase));
            for (var i = 0; i < firsts.Count; i++)
            {
                var path = firsts[i];
                var index = i;
                if (Archives.IsArchive(Path.GetFileName(path)))
                {
                    await Task.Run(() => Archives.Extract(path, unpacked, f => progress.Report(new JobState.Installing((index + f) / firsts.Count * 0.5)), ct), ct);
                }
                else if (Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    exes.Add(path);
                }
                else
                {
                    // A loose file (an .rpa, an .xp3): into Ren'Py's game\ when the game has one.
                    var into = gameHasGameFolder ? Path.Combine(unpacked, "game") : unpacked;
                    Directory.CreateDirectory(into);
                    File.Move(path, Path.Combine(into, Path.GetFileName(path)));
                }
            }

            var unpackedFiles = Directory.EnumerateFiles(unpacked, "*", SearchOption.AllDirectories).ToList();
            var unpackedExes = unpackedFiles.Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)).ToList();
            if (exes.Count == 0 && unpackedExes.Count > 0 && unpackedExes.Count * 2 >= unpackedFiles.Count) exes = unpackedExes;

            var records = Installer.Load(game);
            InstalledPatch entry;
            if (exes.Count > 0)
            {
                var exe = Installer.ChooseExe(exes);
                progress.Report(new JobState.RunningInstaller(Path.GetFileName(exe)));
                var before = Installer.Snapshot(game.InstallPath);
                var (kind, code) = await Installer.RunInstallerAsync(exe, game, ct);
                var after = Installer.Snapshot(game.InstallPath);
                var added = after.Keys.Where(k => !before.ContainsKey(k)).ToList();
                var changed = after.Where(kv => before.TryGetValue(kv.Key, out var old) && !old.SequenceEqual(kv.Value)).Select(kv => kv.Key).ToList();
                if (added.Count == 0 && changed.Count == 0)
                    throw new InstallException($"{Path.GetFileName(exe)} finished (code {code}) without changing the game's files." +
                        (kind == "other" ? $" If it asked for a folder, choose {game.InstallPath}." : ""));
                entry = NewEntry(patch, game, "installer", added, [], [], changed);
                foreach (var rel in changed) entry.Stamps[rel] = after[rel];
                entry.InstallerKind = kind;
            }
            else
            {
                var (written, originals, dirs) = Installer.Place(unpacked, game, records, patch.Id, patch.Install?.Into, patch.Install?.Strip);
                if (records.FirstOrDefault(p => p.Id == patch.Id) is { } previous)
                {
                    // Reinstalling: files it wrote before and doesn't now still come out with it.
                    written.AddRange(previous.Files.Where(f => !written.Contains(f)));
                    originals = originals.Union(previous.Originals).ToList();
                    dirs = previous.Dirs.Union(dirs).ToList();
                }
                entry = NewEntry(patch, game, "files", written, originals, dirs, []);
            }
            records.RemoveAll(p => p.Id == patch.Id);
            records.Add(entry);
            Installer.Save(game, records);
            progress.Report(new JobState.Installing(1));
            return entry;
        }
        finally
        {
            try { Directory.Delete(staging, recursive: true); } catch (IOException) { }
        }
    }

    private static InstalledPatch NewEntry(Patch patch, InstalledGame game, string method, List<string> files, List<string> originals,
        List<string> dirs, List<string> changed) => new()
    {
        Id = patch.Id, Name = patch.Name, Version = patch.Version, Fingerprint = patch.Fingerprint, InstalledAt = DateTime.UtcNow,
        Method = method, BuildId = game.BuildId, Branch = game.Branch,
        Files = files.Order(StringComparer.Ordinal).ToList(), Originals = originals.Order(StringComparer.Ordinal).ToList(),
        Dirs = dirs, Changed = changed.Order(StringComparer.Ordinal).ToList(),
        Stamps = files.Select(f => (f, Installer.Stamp(Path.Combine(game.InstallPath, f.Replace('/', Path.DirectorySeparatorChar)))))
            .Where(x => x.Item2 is not null).ToDictionary(x => x.f, x => x.Item2!),
    };

    /// <summary>The link, then each mirror in the list's order, whatever the list says of the link.</summary>
    private async Task<DownloadResult> DownloadFileAsync(PatchFile file, string partial, IProgress<JobState> progress, int part, int parts, CancellationToken ct)
    {
        Exception last = new DownloadException("This patch can't be downloaded here.");
        foreach (var (host, url) in file.DownloadSources)
        {
            try
            {
                var downloader = new Downloader(http, partial, (written, total) =>
                    progress.Report(new JobState.Downloading(written, total > 0 ? total : file.Size ?? 0, part, parts)));
                return await downloader.DownloadAsync(host, url, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e) when (e is DownloadException or IOException or HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                last = e;
                File.Delete(partial); // A mirror is a different file; don't resume into it.
            }
        }
        throw last;
    }

    /// <summary>Deletes leftover partial downloads for a patch.</summary>
    public static void CleanDownloads(InstalledGame game, string patchId)
    {
        var folder = Path.Combine(Installer.WorkRoot(game), ".downloads");
        if (!Directory.Exists(folder)) return;
        foreach (var file in Directory.EnumerateFiles(folder, $"{game.AppId}-*.part"))
            if (Path.GetFileName(file).StartsWith($"{game.AppId}-{patchId}-", StringComparison.Ordinal)) File.Delete(file);
    }
}
