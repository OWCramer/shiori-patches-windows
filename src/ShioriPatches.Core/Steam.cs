// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using System.Runtime.Versioning;

namespace ShioriPatches.Core;

/// <summary>A game Steam has installed: its manifest's fields and where its files are.</summary>
public sealed record InstalledGame(uint AppId, string Name, string Library, string InstallDir, string BuildId, string? Branch, bool FullyInstalled)
{
    public string SteamApps => System.IO.Path.Combine(Library, "steamapps");
    public string InstallPath => System.IO.Path.Combine(SteamApps, "common", InstallDir);
}

/// <summary>Steam's libraries on this PC and the games installed in them.</summary>
public sealed class SteamLibrary(string root)
{
    public string Root { get; } = root;

    /// <summary>Steam's folder: from the registry on Windows, else the usual places.</summary>
    public static string FindRoot()
    {
        if (OperatingSystem.IsWindows() && RegistryRoot() is { } fromRegistry && Directory.Exists(fromRegistry))
            return fromRegistry;
        foreach (var candidate in new[]
                 {
                     @"C:\Program Files (x86)\Steam",
                     System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/share/Steam"),
                 })
            if (Directory.Exists(System.IO.Path.Combine(candidate, "steamapps"))) return candidate;
        return @"C:\Program Files (x86)\Steam";
    }

    [SupportedOSPlatform("windows")]
    private static string? RegistryRoot()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        return (key?.GetValue("SteamPath") as string)?.Replace('/', '\\');
    }

    public IReadOnlyList<string> Libraries()
    {
        var found = new List<string>();
        foreach (var file in new[] { System.IO.Path.Combine(Root, "steamapps", "libraryfolders.vdf"), System.IO.Path.Combine(Root, "config", "libraryfolders.vdf") })
        {
            if (!File.Exists(file)) continue;
            var folders = Vdf.Load(file).Block("libraryfolders");
            foreach (var entry in folders?.Values.OfType<Vdf>() ?? [])
            {
                var path = entry.Str("path")?.Replace("\\\\", "\\");
                if (path is null || !Directory.Exists(System.IO.Path.Combine(path, "steamapps"))) continue;
                var full = System.IO.Path.GetFullPath(path);
                if (!found.Any(f => string.Equals(System.IO.Path.GetFullPath(f), full, StringComparison.OrdinalIgnoreCase))) found.Add(path);
            }
            break;
        }
        if (found.Count == 0 && Directory.Exists(System.IO.Path.Combine(Root, "steamapps"))) found.Add(Root);
        return found;
    }

    public static InstalledGame? ReadManifest(string library, string file)
    {
        Vdf? state;
        try { state = Vdf.Load(file).Block("AppState"); }
        catch (IOException) { return null; }
        if (state?.Str("appid") is not { } id || !uint.TryParse(id, out var appId) || state.Str("installdir") is not { } dir) return null;
        // StateFlags 4 is fully installed; other bits mean updating, validating and so on.
        var fully = int.TryParse(state.Str("StateFlags"), out var flags) && flags == 4;
        var branch = state.Path("MountedConfig", "BetaKey") ?? state.Path("UserConfig", "BetaKey");
        return new InstalledGame(appId, state.Str("name") ?? dir, library, dir, state.Str("buildid") ?? "",
            string.IsNullOrEmpty(branch) ? null : branch, fully);
    }

    public Dictionary<uint, InstalledGame> InstalledGames()
    {
        var games = new Dictionary<uint, InstalledGame>();
        foreach (var library in Libraries())
        foreach (var file in Directory.EnumerateFiles(System.IO.Path.Combine(library, "steamapps"), "appmanifest_*.acf").Order())
            if (ReadManifest(library, file) is { } game && Directory.Exists(game.InstallPath))
                games[game.AppId] = game;
        return games;
    }

    public InstalledGame? Find(uint appId)
    {
        foreach (var library in Libraries())
        {
            var file = System.IO.Path.Combine(library, "steamapps", $"appmanifest_{appId}.acf");
            if (File.Exists(file) && ReadManifest(library, file) is { } game && Directory.Exists(game.InstallPath)) return game;
        }
        return null;
    }
}
