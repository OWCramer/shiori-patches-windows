// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;

namespace ShioriPatches.Core;

public sealed class DownloadException(string message) : Exception(message);

public sealed record DownloadResult(string File, string Name, long Size, string Sha256);

/// <summary>
/// Downloads one patch file from a plain link, Google Drive, MEGA or WeTransfer, with progress
/// and resume (a partial file is continued with a Range request). MEGA files are decrypted as
/// they arrive and checked against MEGA's MAC at the end. Every file's SHA-256 is computed.
/// </summary>
public sealed partial class Downloader(HttpClient http, string destination, Action<long, long> progress)
{
    public const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36";

    public Task<DownloadResult> DownloadAsync(string host, string url, CancellationToken ct) => host switch
    {
        "direct" => FetchAsync(Links.DropboxFile(url) ?? url, LastSegment(Links.DropboxFile(url) ?? url), ct),
        "gdrive" => DriveAsync(url, ct),
        "mega" => MegaAsync(url, ct),
        "wetransfer" => WeTransferAsync(url, ct),
        _ => throw new DownloadException("This link can't be downloaded here."),
    };

    /// <summary>A server's or the list's file name as a bare name, or null when nothing usable is left.</summary>
    public static string? SafeFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var last = name.Replace('\\', '/').Split('/')[^1].Replace("\0", "").Trim();
        foreach (var c in Path.GetInvalidFileNameChars()) last = last.Replace(c, '_');
        return last is "" or "." or ".." ? null : last;
    }

    public static async Task<string> Sha256Async(string path, CancellationToken ct = default)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
    }

    private static string LastSegment(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? Uri.UnescapeDataString(u.AbsolutePath.Split('/')[^1]) : "download";

    // MARK: Plain HTTP with resume

    private async Task<DownloadResult> FetchAsync(string url, string name, CancellationToken ct, Func<long, AesCtr>? decrypt = null, long size = 0)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var existing = File.Exists(destination) ? new FileInfo(destination).Length : 0;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd(UserAgent);
        if (existing > 0) request.Headers.Range = new RangeHeaderValue(existing, null);
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct); }
        catch (HttpRequestException e) { throw new DownloadException($"Couldn't connect: {e.Message}"); }
        using (response)
        {
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable) return await ResultAsync(name, ct);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                throw new DownloadException($"The file is no longer there (HTTP {(int)response.StatusCode}).");
            if (!response.IsSuccessStatusCode) throw new DownloadException($"The server returned an error ({(int)response.StatusCode}).");
            if (response.StatusCode == HttpStatusCode.OK && existing > 0) existing = 0; // The server ignored the Range.
            if (response.Content.Headers.ContentType?.MediaType == "text/html")
                throw new DownloadException("The link opened a web page instead of the file.");
            var length = response.Content.Headers.ContentLength ?? 0;
            var expected = size > 0 ? size : length > 0 ? existing + length : 0;
            var served = SafeFileName(response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
            using var ctr = decrypt?.Invoke(existing);
            await using (var output = new FileStream(destination, existing > 0 ? FileMode.Open : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            await using (var input = await response.Content.ReadAsStreamAsync(ct))
            {
                output.SetLength(existing);
                output.Position = existing;
                var buffer = new byte[1 << 20];
                var written = existing;
                int read;
                while ((read = await input.ReadAsync(buffer, ct)) > 0)
                {
                    ctr?.Transform(buffer.AsSpan(0, read));
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                    written += read;
                    progress(written, expected);
                }
                if (expected > 0 && written < expected) throw new DownloadException("The download stopped before the end.");
            }
            return await ResultAsync(served ?? name, ct);
        }
    }

    private async Task<DownloadResult> ResultAsync(string name, CancellationToken ct) =>
        new(destination, SafeFileName(name) ?? "download", new FileInfo(destination).Length, await Sha256Async(destination, ct));

    // MARK: Google Drive

    public static string? DriveFileId(string url)
    {
        var m = DriveFile().Match(url);
        if (m.Success) return m.Groups[1].Value;
        return Uri.TryCreate(url, UriKind.Absolute, out var u) ? HttpUtility.ParseQueryString(u.Query)["id"] : null;
    }

    private async Task<DownloadResult> DriveAsync(string url, CancellationToken ct)
    {
        var id = DriveFileId(url) ?? throw new DownloadException("This link can't be downloaded here.");
        // confirm=t skips the "can't scan this file for viruses" page for large files.
        var direct = $"https://drive.usercontent.google.com/download?id={id}&export=download&confirm=t";
        try { return await FetchAsync(direct, id, ct); }
        catch (DownloadException e) when (e.Message.Contains("web page"))
        {
            var page = await http.GetStringAsync(direct, ct);
            var action = DriveForm().Match(page);
            if (!action.Success) throw new DownloadException("Google Drive didn't give the file (it may be private or over its quota).");
            var fields = string.Join("&", DriveField().Matches(page).Select(m => $"{Uri.EscapeDataString(m.Groups[1].Value)}={Uri.EscapeDataString(m.Groups[2].Value)}"));
            var target = WebUtility.HtmlDecode(action.Groups[1].Value);
            return await FetchAsync(target + (target.Contains('?') ? "&" : "?") + fields, id, ct);
        }
    }

    // MARK: WeTransfer

    private async Task<DownloadResult> WeTransferAsync(string url, CancellationToken ct)
    {
        var resolved = url;
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.Equals("we.tl", StringComparison.OrdinalIgnoreCase))
        {
            using var head = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, url), ct);
            resolved = head.RequestMessage?.RequestUri?.AbsoluteUri ?? url;
        }
        var m = WeTransferLink().Match(resolved);
        if (!m.Success) throw new DownloadException("This link can't be downloaded here.");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://wetransfer.com/api/v4/transfers/{m.Groups[1].Value}/download")
        {
            Content = JsonContent.Create(new { security_hash = m.Groups[2].Value, intent = "entire_transfer" }),
        };
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        using var response = await http.SendAsync(request, ct);
        string? direct = null;
        if (response.IsSuccessStatusCode)
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            direct = doc.RootElement.TryGetProperty("direct_link", out var d) ? d.GetString() : null;
        }
        if (direct is null)
            throw new DownloadException(response.StatusCode == HttpStatusCode.NotFound ? "The transfer has expired." : $"WeTransfer answered {(int)response.StatusCode}.");
        return await FetchAsync(direct, LastSegment(direct), ct);
    }

    // MARK: MEGA

    private async Task<DownloadResult> MegaAsync(string url, CancellationToken ct)
    {
        var link = Mega.ParseLink(url) ?? throw new DownloadException("This link can't be downloaded here.");
        byte[] keyData;
        try { keyData = Mega.Base64Url(link.Key); } catch (FormatException) { keyData = []; }
        if (keyData.Length != 32) throw new DownloadException("This link can't be downloaded here.");
        var (key, nonce, metaMac) = Mega.SplitKey(keyData);
        var api = $"https://g.api.mega.co.nz/cs?id={Random.Shared.Next(1_000_000)}";
        using var response = await http.PostAsJsonAsync(api, new[] { new Dictionary<string, object> { ["a"] = "g", ["g"] = 1, ["ssl"] = 2, ["p"] = link.Id } }, ct);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        var first = root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0 ? root[0] : root;
        if (first.ValueKind == JsonValueKind.Number)
        {
            var code = first.GetInt32();
            throw new DownloadException(code is -17 or -18
                ? "MEGA's download limit for this network is used up; try again in a few hours."
                : $"The file is no longer there (MEGA error {code}).");
        }
        if (first.ValueKind != JsonValueKind.Object || !first.TryGetProperty("g", out var g) || g.GetString() is not { } downloadUrl)
            throw new DownloadException("The file is no longer there (no download link).");
        var size = first.TryGetProperty("s", out var s) ? s.GetInt64() : 0;
        var name = link.Id;
        try
        {
            var plain = Encoding.UTF8.GetString(Mega.CbcDecrypt(Mega.Base64Url(first.GetProperty("at").GetString()!), key)).TrimEnd('\0');
            if (plain.StartsWith("MEGA{"))
                name = SafeFileName(JsonDocument.Parse(plain[4..]).RootElement.GetProperty("n").GetString()) ?? name;
        }
        catch (Exception e) when (e is FormatException or JsonException or KeyNotFoundException or CryptographicException or ArgumentException) { }

        var result = await FetchAsync(downloadUrl, name, ct, offset => new AesCtr(key, nonce, offset), size);
        var mac = await Task.Run(() => Mega.FileMac(result.File, key, nonce), ct);
        if (!mac.AsSpan().SequenceEqual(metaMac))
        {
            File.Delete(result.File);
            throw new DownloadException("The file from MEGA didn't match its checksum; it was discarded.");
        }
        return result with { Name = name };
    }

    [GeneratedRegex(@"/file/d/([\w-]+)")]
    private static partial Regex DriveFile();

    [GeneratedRegex("<form[^>]+action=\"([^\"]+)\"")]
    private static partial Regex DriveForm();

    [GeneratedRegex("name=\"([^\"]+)\" value=\"([^\"]*)\"")]
    private static partial Regex DriveField();

    [GeneratedRegex(@"/downloads/([0-9a-f]+)/(?:[0-9a-f]+/)?([0-9a-f]+)")]
    private static partial Regex WeTransferLink();
}
