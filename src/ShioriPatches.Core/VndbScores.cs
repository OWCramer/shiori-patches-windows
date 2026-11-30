// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ShioriPatches.Core;

/// <summary>A visual novel's score on VNDB: the mean vote (10–100) and how many people voted.</summary>
public readonly record struct VnScore(double Rating, int Votes);

/// <summary>
/// VNDB's scores for the listed games. VNDB limits how much query time each client gets, so the app
/// doesn't ask it: a daily GitHub Action (tools/ShioriPatches.Scores) asks once for everyone and
/// publishes scores.json on this repository's <c>data</c> branch, which the app reads, cached for a day.
/// </summary>
public sealed class VndbScores(string cacheFolder, HttpClient http)
{
    public const string Published = "https://raw.githubusercontent.com/OWCramer/shiori-patches-windows/data/scores.json";
    private const string Api = "https://api.vndb.org/kana/release";
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromDays(1);

    private string CacheFile => Path.Combine(cacheFolder, "scores.json");

    /// <summary>The published scores, by Steam app id; empty when they can't be had.</summary>
    public async Task<Dictionary<uint, VnScore>> ScoresAsync(CancellationToken ct = default)
    {
        if (!File.Exists(CacheFile) || DateTime.UtcNow - File.GetLastWriteTimeUtc(CacheFile) > RefreshInterval)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                var data = await http.GetByteArrayAsync(Published, timeout.Token);
                Read(data);
                Directory.CreateDirectory(cacheFolder);
                await File.WriteAllBytesAsync(CacheFile + ".tmp", data, ct);
                File.Move(CacheFile + ".tmp", CacheFile, overwrite: true);
            }
            catch (Exception e) when (e is HttpRequestException or JsonException or IOException or TaskCanceledException or UnauthorizedAccessException) { }
        }
        try { return Read(await File.ReadAllBytesAsync(CacheFile, ct)); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException) { return []; }
    }

    /// <summary>scores.json: <c>{"updated": "…", "games": {"&lt;appid&gt;": {"rating": 74, "votes": 457}}}</c>.</summary>
    public static Dictionary<uint, VnScore> Read(ReadOnlySpan<byte> json)
    {
        var games = JsonNode.Parse(json)?["games"]?.AsObject() ?? throw new JsonException("No games");
        var scores = new Dictionary<uint, VnScore>();
        foreach (var (key, value) in games)
            if (uint.TryParse(key, out var id) && value?["rating"]?.GetValue<double>() is { } rating && value["votes"]?.GetValue<int>() is { } votes)
                scores[id] = new VnScore(rating, votes);
        return scores;
    }

    public static string Write(IReadOnlyDictionary<uint, VnScore> scores)
    {
        var games = new JsonObject();
        foreach (var (id, score) in scores.OrderBy(kv => kv.Key))
            games[id.ToString()] = new JsonObject { ["rating"] = score.Rating, ["votes"] = score.Votes };
        return new JsonObject { ["updated"] = DateTime.UtcNow.ToString("yyyy-MM-dd"), ["source"] = "https://vndb.org", ["games"] = games }
            .ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Asks VNDB about every game, a few at a time, waiting out its throttle. Used by the daily Action.</summary>
    public static async Task<Dictionary<uint, VnScore>> FetchAsync(HttpClient http, IReadOnlyCollection<uint> appIds, Action<string> log, CancellationToken ct = default)
    {
        var scores = new Dictionary<uint, VnScore>();
        foreach (var chunk in appIds.Chunk(20))
        {
            var filters = new JsonArray { "or" };
            foreach (var id in chunk) filters.Add(new JsonArray { "extlink", "=", new JsonArray { "steam", id } });
            for (var page = 1; ; page++)
            {
                var body = new JsonObject
                {
                    ["filters"] = filters.DeepClone(),
                    ["fields"] = "extlinks.name,extlinks.id,vns.rating,vns.votecount",
                    ["results"] = 100,
                    ["page"] = page,
                };
                string? json = null;
                for (var attempt = 1; json is null; attempt++)
                {
                    using var response = await http.PostAsJsonAsync(Api, body, ct);
                    if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < 30)
                    {
                        log($"Throttled; waiting ({attempt})");
                        await Task.Delay(TimeSpan.FromSeconds(20), ct);
                        continue;
                    }
                    response.EnsureSuccessStatusCode();
                    json = await response.Content.ReadAsStringAsync(ct);
                }
                if (!Parse(json, chunk, scores)) break;
            }
            log($"{scores.Count} scored so far");
        }
        return scores;
    }

    /// <summary>Adds one page of VNDB's answer to <paramref name="scores"/>, keeping each game's most-voted
    /// visual novel. True when VNDB has more pages.</summary>
    public static bool Parse(string json, IReadOnlyCollection<uint> appIds, Dictionary<uint, VnScore> scores)
    {
        var root = JsonNode.Parse(json) ?? throw new JsonException("Empty answer");
        foreach (var release in root["results"]?.AsArray() ?? [])
        {
            VnScore? best = null;
            foreach (var vn in release?["vns"]?.AsArray() ?? [])
            {
                var rating = vn?["rating"]?.GetValue<double?>();
                var votes = vn?["votecount"]?.GetValue<int>() ?? 0;
                if (rating is { } r && votes > 0 && (best is null || votes > best.Value.Votes)) best = new VnScore(r, votes);
            }
            if (best is not { } score) continue;
            foreach (var link in release?["extlinks"]?.AsArray() ?? [])
            {
                if (link?["name"]?.GetValue<string>() != "steam" || !uint.TryParse(link["id"]?.ToString(), out var id)) continue;
                if (!appIds.Contains(id)) continue;
                if (!scores.TryGetValue(id, out var known) || score.Votes > known.Votes) scores[id] = score;
            }
        }
        return root["more"]?.GetValue<bool>() == true;
    }
}
