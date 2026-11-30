// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ShioriPatches.Core;

/// <summary>The Steam account that signed in last on this PC, from Steam's config/loginusers.vdf.</summary>
public sealed record SteamUser(ulong SteamId, string Name)
{
    public static SteamUser? SignedIn(string steamRoot)
    {
        try
        {
            var file = Path.Combine(steamRoot, "config", "loginusers.vdf");
            if (!File.Exists(file)) return null;
            var users = Vdf.Load(file).Block("users");
            if (users is null) return null;
            var found = users
                .Where(kv => kv.Value is Vdf && ulong.TryParse(kv.Key, out _))
                .Select(kv => (Id: ulong.Parse(kv.Key), User: (Vdf)kv.Value))
                .OrderByDescending(u => u.User.Str("MostRecent") == "1")
                .ThenByDescending(u => long.TryParse(u.User.Str("Timestamp"), out var t) ? t : 0)
                .FirstOrDefault();
            if (found.User is null) return null;
            return new SteamUser(found.Id, found.User.Str("PersonaName") ?? found.User.Str("AccountName") ?? found.Id.ToString());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException) { return null; }
    }
}

public enum OwnedStatus { Found, Private, BadKey, Offline }

/// <summary>What Steam said about the account's games. <see cref="AppIds"/> is empty unless Found.</summary>
public sealed record OwnedGames(OwnedStatus Status, IReadOnlySet<uint> AppIds);

/// <summary>
/// The games a Steam account owns, from Steam's Web API (IPlayerService/GetOwnedGames) with the user's
/// own key. Steam's community pages no longer show game lists without signing in. Cached on disk so
/// the list is there at once, and fetched again after six hours.
/// </summary>
public sealed class OwnedLibrary(string cacheFolder, HttpClient http)
{
    private const string Api = "https://api.steampowered.com/IPlayerService/GetOwnedGames/v1/";
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(6);

    private string CacheFile(ulong steamId) => Path.Combine(cacheFolder, $"owned-{steamId}.json");

    /// <summary>The last list fetched for this account, or null.</summary>
    public IReadOnlySet<uint>? Cached(ulong steamId)
    {
        try
        {
            var games = JsonSerializer.Deserialize<uint[]>(File.ReadAllBytes(CacheFile(steamId)));
            return games is null ? null : games.ToHashSet();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    public bool Stale(ulong steamId) =>
        !File.Exists(CacheFile(steamId)) || DateTime.UtcNow - File.GetLastWriteTimeUtc(CacheFile(steamId)) > RefreshInterval;

    public async Task<OwnedGames> FetchAsync(string key, ulong steamId, CancellationToken ct = default)
    {
        string json;
        try
        {
            var query = $"{Api}?steamid={steamId}&include_played_free_games=1&skip_unvetted_apps=0";
            // The key goes in Steam's header rather than the address; the query parameter is the fallback.
            using var response = await SendAsync(query, request => request.Headers.Add("x-webapi-key", key), ct);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                using var retry = await SendAsync($"{query}&key={Uri.EscapeDataString(key)}", _ => { }, ct);
                if (retry.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return new(OwnedStatus.BadKey, new HashSet<uint>());
                retry.EnsureSuccessStatusCode();
                json = await retry.Content.ReadAsStringAsync(ct);
            }
            else
            {
                response.EnsureSuccessStatusCode();
                json = await response.Content.ReadAsStringAsync(ct);
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return new(OwnedStatus.Offline, new HashSet<uint>()); }

        var result = Parse(json);
        if (result.Status == OwnedStatus.Found)
        {
            try
            {
                Directory.CreateDirectory(cacheFolder);
                await File.WriteAllBytesAsync(CacheFile(steamId), JsonSerializer.SerializeToUtf8Bytes(result.AppIds.Order().ToArray()), ct);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return result;
    }

    public void Forget(ulong steamId)
    {
        try { File.Delete(CacheFile(steamId)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private async Task<HttpResponseMessage> SendAsync(string url, Action<HttpRequestMessage> configure, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        configure(request);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        return await http.SendAsync(request, timeout.Token);
    }

    /// <summary>Steam answers <c>{"response": {}}</c>, with no games, when the profile's game details are private.</summary>
    public static OwnedGames Parse(string json)
    {
        var response = JsonNode.Parse(json)?["response"]?.AsObject();
        if (response?["games"]?.AsArray() is not { } games) return new(OwnedStatus.Private, new HashSet<uint>());
        var ids = new HashSet<uint>();
        foreach (var game in games)
            if (game?["appid"]?.GetValue<uint>() is { } id) ids.Add(id);
        return new(OwnedStatus.Found, ids);
    }
}
