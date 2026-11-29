// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace ShioriPatches.Core;

/// <summary>A newer release of the app: its version, its page, and the setup for this PC.</summary>
public sealed record AppUpdate(Version Version, string Page, string? SetupUrl, string? SetupName, long SetupSize, string? Sha256);

/// <summary>Checks GitHub for a newer release and downloads its installer.</summary>
public static class Updater
{
    public const string Repository = "OWCramer/shiori-patches-windows";
    private const string LatestRelease = $"https://api.github.com/repos/{Repository}/releases/latest";

    /// <summary>"v0.3.0", "0.3", "v1.2.3-beta" as a Version (the pre-release part dropped), or null.</summary>
    public static Version? ParseVersion(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var text = tag.Trim().TrimStart('v', 'V').Split('-', '+')[0];
        if (!Version.TryParse(text.Contains('.') ? text : text + ".0", out var version)) return null;
        // 0.2 and 0.2.0 are the same release.
        return new Version(version.Major, version.Minor, Math.Max(0, version.Build));
    }

    /// <summary>The latest release when it's newer than <paramref name="current"/>, else null.
    /// <paramref name="arch"/> is "x64" or "arm64".</summary>
    public static AppUpdate? Parse(string json, Version current, string arch)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var pre) && pre.GetBoolean()) return null;
        var version = ParseVersion(root.TryGetProperty("tag_name", out var tag) ? tag.GetString() : null);
        var mine = new Version(current.Major, current.Minor, Math.Max(0, current.Build));
        if (version is null || version <= mine) return null;

        var page = root.TryGetProperty("html_url", out var url) ? url.GetString() ?? "" : $"https://github.com/{Repository}/releases/latest";
        var wanted = $"ShioriPatches-Setup-{arch}.exe";
        if (root.TryGetProperty("assets", out var assets))
            foreach (var asset in assets.EnumerateArray())
            {
                if (!string.Equals(asset.GetProperty("name").GetString(), wanted, StringComparison.OrdinalIgnoreCase)) continue;
                var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
                return new AppUpdate(version, page, asset.GetProperty("browser_download_url").GetString(), wanted,
                    asset.TryGetProperty("size", out var size) ? size.GetInt64() : 0,
                    digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..].ToLowerInvariant() : null);
            }
        return new AppUpdate(version, page, null, null, 0, null);
    }

    public static async Task<AppUpdate?> CheckAsync(HttpClient http, Version current, string arch, CancellationToken cancel = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestRelease);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.UserAgent.Clear();
        request.Headers.UserAgent.ParseAdd("ShioriPatches-Updater");
        using var response = await http.SendAsync(request, cancel);
        if (!response.IsSuccessStatusCode) return null;
        return Parse(await response.Content.ReadAsStringAsync(cancel), current, arch);
    }

    /// <summary>Downloads the update's setup into <paramref name="folder"/> and checks its SHA-256 when GitHub gives one.</summary>
    public static async Task<string> DownloadAsync(HttpClient http, AppUpdate update, string folder, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        if (update.SetupUrl is null || update.SetupName is null) throw new InvalidOperationException("The release has no installer for this PC.");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, update.SetupName);
        using (var response = await http.GetAsync(update.SetupUrl, HttpCompletionOption.ResponseHeadersRead, cancel))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? update.SetupSize;
            await using var source = await response.Content.ReadAsStreamAsync(cancel);
            await using var target = File.Create(path);
            var buffer = new byte[1 << 16];
            long written = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancel)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancel);
                written += read;
                if (total > 0) progress?.Report((double)written / total);
            }
        }
        if (update.Sha256 is { } expected)
        {
            await using var file = File.OpenRead(path);
            var actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, cancel));
            if (actual != expected)
            {
                File.Delete(path);
                throw new InvalidDataException("The downloaded installer didn't match its checksum.");
            }
        }
        return path;
    }
}
