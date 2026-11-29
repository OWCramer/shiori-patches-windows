// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShioriPatches.Core;

/// <summary>A game's file in the patch list (patches/&lt;appid&gt;.json).</summary>
public sealed class ListedGame
{
    public uint AppId { get; set; }
    public string Title { get; set; } = "";
    public List<Patch> Patches { get; set; } = [];
}

public sealed class Patch
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "other";
    public bool Official { get; set; }
    public string By { get; set; } = "";
    public PatchSource Source { get; set; } = new();
    public string? Version { get; set; }
    public List<string> Languages { get; set; } = [];
    public bool Adult { get; set; }
    public string? Branch { get; set; }
    public string Status { get; set; } = "ok";
    /// <summary>`false` in the list, or who checked the patch in Shiori and when.</summary>
    [JsonConverter(typeof(VerifiedConverter))]
    public Verified? Verified { get; set; }
    public string? Notes { get; set; }
    public InstallRules? Install { get; set; }
    public List<PatchFile> Files { get; set; } = [];

    /// <summary>Every part downloads in the app (Windows installers included: they run here).</summary>
    [JsonIgnore] public bool IsDownloadable => Files.Count > 0 && Files.All(f => f.DownloadSources.Count > 0);

    /// <summary>Identifies the installed version: the files' hashes, or their links when not hashed.</summary>
    [JsonIgnore] public string Fingerprint => string.Join(",", Files.Select(f => f.Sha256 ?? f.Url));

    [JsonIgnore] public long? TotalSize => Files.Count > 0 && Files.All(f => f.Size is not null) ? Files.Sum(f => f.Size!.Value) : null;
}

public sealed class PatchSource
{
    public string Site { get; set; } = "";
    public string Page { get; set; } = "";
    public string? Key { get; set; }
    public string? Origin { get; set; }
}

public sealed class Verified
{
    public string By { get; set; } = "";
    public string Date { get; set; } = "";
    public string? Engine { get; set; }
    public string? Note { get; set; }
}

public sealed class InstallRules
{
    public string? Into { get; set; }
    public string? Strip { get; set; }
}

public sealed class Mirror
{
    public string Host { get; set; } = "";
    public string Url { get; set; } = "";
}

public sealed class PatchFile
{
    public string Host { get; set; } = "";
    public string Url { get; set; } = "";
    public string? Name { get; set; }
    public long? Size { get; set; }
    public string? Sha256 { get; set; }
    public string? Format { get; set; }
    public bool? Installer { get; set; }
    public uint? Dlc { get; set; }
    public string? Price { get; set; }
    public List<Mirror>? Mirrors { get; set; }

    /// <summary>The host this link really downloads through (see <see cref="Links.Host"/>).</summary>
    [JsonIgnore] public string ResolvedHost => Links.Host(Host, Url);

    /// <summary>Where the app can download the file, in order: its link, then its mirrors.</summary>
    [JsonIgnore]
    public IReadOnlyList<(string Host, string Url)> DownloadSources =>
        new[] { (Host, Url) }.Concat((Mirrors ?? []).Select(m => (m.Host, m.Url)))
            .Select(s => (Host: Links.Host(s.Item1, s.Item2), Url: s.Item2))
            .Where(s => Links.DownloadableHosts.Contains(s.Host))
            .ToList();
}

internal sealed class VerifiedConverter : JsonConverter<Verified?>
{
    public override Verified? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.StartObject) return JsonSerializer.Deserialize<Verified>(ref reader, options);
        reader.Skip();
        return null;
    }

    public override void Write(Utf8JsonWriter writer, Verified? value, JsonSerializerOptions options)
    {
        if (value is null) writer.WriteBooleanValue(false);
        else JsonSerializer.Serialize(writer, value, options);
    }
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}
