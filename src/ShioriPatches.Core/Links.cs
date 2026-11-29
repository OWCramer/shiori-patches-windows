// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using System.Text.RegularExpressions;
using System.Web;

namespace ShioriPatches.Core;

public static partial class Links
{
    /// <summary>Hosts the app downloads from itself.</summary>
    public static readonly HashSet<string> DownloadableHosts = ["direct", "gdrive", "mega", "wetransfer"];

    private static readonly string[] FileExtensions = [".zip", ".7z", ".rar", ".exe", ".rpa", ".xp3", ".001"];

    /// <summary>
    /// The host a link downloads through. The list marks some file links as pages (VNDB's links
    /// mostly come in that way); those that are plainly files are downloaded instead of opened
    /// in the browser: Dropbox shares, MEGA and Google Drive files, WeTransfer transfers, and
    /// links straight to an archive.
    /// </summary>
    public static string Host(string host, string url)
    {
        if (host != "page") return host;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return host;
        var domain = uri.Host.ToLowerInvariant();
        if (DropboxFile(url) is not null) return "direct";
        if (MegaFile().IsMatch(url)) return "mega";
        if (domain == "drive.google.com" && DriveFile().IsMatch(uri.AbsolutePath)) return "gdrive";
        if (domain is "wetransfer.com" or "we.tl" || domain.EndsWith(".wetransfer.com")) return "wetransfer";
        if (FileExtensions.Any(e => uri.AbsolutePath.EndsWith(e, StringComparison.OrdinalIgnoreCase))) return "direct";
        return host;
    }

    /// <summary>A Dropbox share link as the link that answers with the file (dl=1), or null.</summary>
    public static string? DropboxFile(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        var host = uri.Host.ToLowerInvariant();
        if (host.EndsWith("dropboxusercontent.com")) return url;
        if (!(host == "dropbox.com" || host.EndsWith(".dropbox.com"))) return null;
        if (!(uri.AbsolutePath.StartsWith("/s/") || uri.AbsolutePath.StartsWith("/scl/fi/"))) return null;
        var query = HttpUtility.ParseQueryString(uri.Query);
        query.Remove("dl");
        query.Remove("raw");
        query["dl"] = "1";
        return new UriBuilder(uri) { Query = query.ToString() }.Uri.AbsoluteUri;
    }

    [GeneratedRegex(@"mega\.(?:co\.)?nz/(?:file/[\w-]+#|#![\w-]+!)")]
    private static partial Regex MegaFile();

    [GeneratedRegex(@"/file/d/[\w-]+")]
    private static partial Regex DriveFile();
}
