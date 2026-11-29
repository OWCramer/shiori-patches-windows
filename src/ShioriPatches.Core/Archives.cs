// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using System.Text;
using System.Text.RegularExpressions;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace ShioriPatches.Core;

public sealed class ArchiveException(string message) : Exception(message);

/// <summary>
/// Unpacks zip, 7z and RAR patches (split sets included) with SharpCompress. Names in old zips
/// that aren't UTF-8 are read as Shift-JIS, which Japanese patches use.
/// </summary>
public static partial class Archives
{
    public static readonly string[] Extensions = ["zip", "7z", "rar"];

    static Archives() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static string Extension(string name)
    {
        var lower = name.ToLowerInvariant();
        // Split sets: name.7z.001, name.zip.001.
        foreach (var ext in Extensions)
            if (lower.Contains($".{ext}.") && char.IsDigit(lower[^1]) && lower[(lower.LastIndexOf('.') + 1)..].All(char.IsDigit)) return ext;
        return lower.Contains('.') ? lower[(lower.LastIndexOf('.') + 1)..] : "";
    }

    public static bool IsArchive(string name) => Extensions.Contains(Extension(name));

    /// <summary>Parts after the first of a split archive, which unpack along with the first.</summary>
    public static bool IsLaterPart(string name)
    {
        var lower = name.ToLowerInvariant();
        var m = PartRar().Match(lower);
        if (!m.Success) m = NumberedPart().Match(lower);
        if (m.Success) return int.Parse(m.Groups[1].Value) > 1;
        return OldRarPart().IsMatch(lower) || ZipPart().IsMatch(lower);
    }

    private static string Decode(byte[] data, int index, int count, EncodingType type)
    {
        try { return new UTF8Encoding(false, true).GetString(data, index, count); }
        catch (DecoderFallbackException) { return Encoding.GetEncoding(932).GetString(data, index, count); }
    }

    /// <summary>Unpacks `source` (the first part of a set, if split) into `staging`; returns the
    /// paths written, relative to it, with forward slashes.</summary>
    public static List<string> Extract(string source, string staging, Action<double>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(staging);
        var options = new ReaderOptions { ArchiveEncoding = new ArchiveEncoding { CustomDecoder = Decode } };
        var parts = ArchiveFactory.GetFileParts(source).Select(p => new FileInfo(p)).Where(f => f.Exists).ToList();
        IArchive archive;
        try { archive = parts.Count > 1 ? ArchiveFactory.OpenArchive(parts, options) : ArchiveFactory.OpenArchive(source, options); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or SharpCompressException or InvalidFormatException)
        {
            throw new ArchiveException($"{Path.GetFileName(source)} isn't an archive the app can read: {e.Message}");
        }
        using (archive)
        {
            if (archive.Entries.Any(e => e.IsEncrypted)) throw new ArchiveException($"{Path.GetFileName(source)} is password-protected.");
            var root = Path.GetFullPath(staging);
            var total = Math.Max(1, archive.TotalUncompressedSize);
            long done = 0;
            var written = new List<string>();
            void Write(IEntry entry, Action<Stream> copy)
            {
                ct.ThrowIfCancellationRequested();
                if (entry.IsDirectory || entry.LinkTarget is not null) return;
                var relative = (entry.Key ?? "").Replace('\\', '/').TrimStart('/');
                var target = Path.GetFullPath(Path.Combine(root, relative));
                // Nothing outside the staging folder: no ../ or absolute names.
                if (relative.Length == 0 || !target.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar)) return;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                try
                {
                    using var output = File.Create(target);
                    copy(output);
                }
                catch (Exception e) when (e is InvalidFormatException or SharpCompressException or IncompleteArchiveException or IOException and not FileNotFoundException)
                {
                    throw new ArchiveException($"Couldn't unpack {Path.GetFileName(source)}: {e.Message}");
                }
                written.Add(Path.GetRelativePath(root, target).Replace('\\', '/'));
                done += entry.Size;
                progress?.Invoke((double)done / total);
            }
            // Solid archives and 7z have to be read front to back; the rest entry by entry.
            if (archive.IsSolid || archive.Type == ArchiveType.SevenZip)
            {
                using var reader = archive.ExtractAllEntries();
                while (reader.MoveToNextEntry()) Write(reader.Entry, reader.WriteEntryTo);
            }
            else
            {
                foreach (var entry in archive.Entries)
                    Write(entry, output => { using var input = entry.OpenEntryStream(); input.CopyTo(output); });
            }
            return written;
        }
    }

    [GeneratedRegex(@"\.part0*(\d+)\.rar$")]
    private static partial Regex PartRar();

    [GeneratedRegex(@"\.(?:7z|zip|rar)\.0*(\d+)$")]
    private static partial Regex NumberedPart();

    [GeneratedRegex(@"\.r\d\d$")]
    private static partial Regex OldRarPart();

    [GeneratedRegex(@"\.z\d\d$")]
    private static partial Regex ZipPart();
}
