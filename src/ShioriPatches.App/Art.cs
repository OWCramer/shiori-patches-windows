// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using System.Text.RegularExpressions;
using Microsoft.UI.Xaml.Media.Imaging;

namespace ShioriPatches.App;

public enum ArtKind { Hero, Logo, Header, Capsule, Portrait }

/// <summary>A game's artwork, as Steam's library shows it: the user's custom art first, then
/// Steam's own cache, then Steam's image servers. Each image tries the next source when one fails.</summary>
public static partial class Art
{
    private static readonly string[] Cdns =
    [
        "https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/",
        "https://cdn.cloudflare.steamstatic.com/steam/apps/",
    ];

    private static readonly Dictionary<(uint, ArtKind), List<Uri>> Cache = [];

    private static string? _customGrid;

    /// <summary>Steam's names for each kind: the custom art suffix (userdata/…/config/grid),
    /// the library cache's file name, and the image server's.</summary>
    private static (string Custom, string Cached, string[] Remote) Names(ArtKind kind) => kind switch
    {
        // No library banner: the store page's background art, then the background Steam generates from screenshots.
        ArtKind.Hero => ("_hero", "library_hero.jpg", ["library_hero.jpg", "page_bg_raw.jpg", "page_bg_generated_v6b.jpg"]),
        ArtKind.Logo => ("_logo", "logo.png", ["logo.png"]),
        ArtKind.Portrait => ("p", "library_600x900.jpg", ["library_600x900_2x.jpg", "library_600x900.jpg"]),
        ArtKind.Capsule => ("", "header.jpg", ["capsule_231x87.jpg", "header.jpg"]),
        _ => ("", "header.jpg", ["header.jpg"]),
    };

    public static List<Uri> Sources(uint appId, ArtKind kind)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue((appId, kind), out var cached)) return cached;
        }
        var (custom, cachedName, remote) = Names(kind);
        var sources = new List<Uri>();
        try
        {
            if (CustomGrid() is { } grid)
                foreach (var ext in new[] { ".png", ".jpg", ".jpeg", ".webp" })
                    if (File.Exists(Path.Combine(grid, $"{appId}{custom}{ext}")))
                        sources.Add(new Uri(Path.Combine(grid, $"{appId}{custom}{ext}")));

            var library = Path.Combine(AppState.Steam.Root, "appcache", "librarycache");
            // Steam since 2024: librarycache/<appid>/…/header.jpg; before: librarycache/<appid>_header.jpg.
            var folder = Path.Combine(library, appId.ToString());
            if (Directory.Exists(folder))
                sources.AddRange(Directory.EnumerateFiles(folder, cachedName, SearchOption.AllDirectories).Select(f => new Uri(f)));
            var flat = Path.Combine(library, $"{appId}_{cachedName}");
            if (File.Exists(flat)) sources.Add(new Uri(flat));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

        foreach (var name in remote)
            foreach (var cdn in Cdns)
                sources.Add(new Uri($"{cdn}{appId}/{name}"));
        // A missing portrait or capsule falls back to the store's header, cropped.
        if (kind is ArtKind.Portrait or ArtKind.Capsule)
            sources.AddRange(Cdns.Select(cdn => new Uri($"{cdn}{appId}/header.jpg")));

        lock (Cache) Cache[(appId, kind)] = sources;
        return sources;
    }

    /// <summary>The image, trying each source in turn; <paramref name="failed"/> runs when none load.</summary>
    public static BitmapImage Image(uint appId, ArtKind kind, int decodeWidth = 0, Action? failed = null)
    {
        var sources = Sources(appId, kind);
        var bitmap = new BitmapImage();
        if (decodeWidth > 0) bitmap.DecodePixelWidth = decodeWidth;
        var next = 0;
        bitmap.ImageFailed += (_, _) =>
        {
            if (++next < sources.Count) bitmap.UriSource = sources[next];
            else failed?.Invoke();
        };
        bitmap.UriSource = sources[0];
        return bitmap;
    }

    /// <summary>The custom artwork folder of the Steam account that signed in last (the one with the newest grid folder).</summary>
    private static string? CustomGrid()
    {
        if (_customGrid is not null) return _customGrid.Length == 0 ? null : _customGrid;
        _customGrid = "";
        var userdata = Path.Combine(AppState.Steam.Root, "userdata");
        if (!Directory.Exists(userdata)) return null;
        _customGrid = Directory.EnumerateDirectories(userdata)
            .Where(d => AccountId().IsMatch(Path.GetFileName(d)))
            .Select(d => Path.Combine(d, "config", "grid"))
            .Where(Directory.Exists)
            .OrderByDescending(Directory.GetLastWriteTimeUtc)
            .FirstOrDefault() ?? "";
        return _customGrid.Length == 0 ? null : _customGrid;
    }

    [GeneratedRegex(@"^[1-9]\d*$")]
    private static partial Regex AccountId();
}
