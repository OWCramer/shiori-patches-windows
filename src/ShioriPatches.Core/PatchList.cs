// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using System.Text.Json;

namespace ShioriPatches.Core;

/// <summary>
/// The public patch list (github.com/OWCramer/shiori-patches), read as Shiori reads it:
/// index.json at most every six hours, a game's file when its page opens, both cached on disk.
/// </summary>
public sealed class PatchList(string cacheFolder, HttpClient http)
{
    public const string Repository = "https://github.com/OWCramer/shiori-patches";
    private const string Raw = "https://raw.githubusercontent.com/OWCramer/shiori-patches/main/";
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(6);

    public sealed record IndexEntry(string Title, int Patches, string Updated);

    private string IndexFile => Path.Combine(cacheFolder, "index.json");
    private string GameFile(uint appId) => Path.Combine(cacheFolder, $"{appId}.json");

    private static bool Fresh(string path) => File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < RefreshInterval;

    public async Task<Dictionary<uint, IndexEntry>> IndexAsync(bool force = false, CancellationToken ct = default)
    {
        Directory.CreateDirectory(cacheFolder);
        if (force || !Fresh(IndexFile)) await FetchAsync(Raw + "index.json", IndexFile, ct);
        try
        {
            using var doc = JsonDocument.Parse(await File.ReadAllBytesAsync(IndexFile, ct));
            var result = new Dictionary<uint, IndexEntry>();
            foreach (var game in doc.RootElement.GetProperty("games").EnumerateObject())
                if (uint.TryParse(game.Name, out var id))
                    result[id] = new IndexEntry(game.Value.GetProperty("title").GetString() ?? "",
                        game.Value.GetProperty("patches").GetInt32(), game.Value.GetProperty("updated").GetString() ?? "");
            return result;
        }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return [];
        }
    }

    public async Task<ListedGame?> GameAsync(uint appId, bool force = false, CancellationToken ct = default)
    {
        var index = await IndexAsync(ct: ct);
        if (index.Count > 0 && !index.ContainsKey(appId)) return null;
        var file = GameFile(appId);
        if (force || !Fresh(file)) await FetchAsync(Raw + $"patches/{appId}.json", file, ct);
        try { return JsonSerializer.Deserialize<ListedGame>(await File.ReadAllBytesAsync(file, ct), Json.Options); }
        catch (Exception e) when (e is IOException or JsonException) { return null; }
    }

    /// <summary>Saves a JSON file from GitHub when it answers with valid JSON; keeps the cache otherwise.</summary>
    private async Task FetchAsync(string url, string path, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.CacheControl = new() { NoCache = true };
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) return;
            var data = await response.Content.ReadAsByteArrayAsync(ct);
            using (JsonDocument.Parse(data)) { }
            var tmp = path + ".tmp";
            await File.WriteAllBytesAsync(tmp, data, ct);
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or IOException or TaskCanceledException) { }
    }
}
