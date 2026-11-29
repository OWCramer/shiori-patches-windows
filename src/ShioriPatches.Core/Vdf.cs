// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using System.Text;

namespace ShioriPatches.Core;

/// <summary>
/// A block of Steam's text KeyValues format (libraryfolders.vdf, appmanifest_*.acf). Steam
/// doesn't keep keys' case consistent ("BetaKey" vs "betakey"), so lookups ignore it.
/// </summary>
public sealed class Vdf : Dictionary<string, object>
{
    public Vdf() : base(StringComparer.OrdinalIgnoreCase) { }

    public string? Str(string key) => TryGetValue(key, out var v) ? v as string : null;
    public Vdf? Block(string key) => TryGetValue(key, out var v) ? v as Vdf : null;

    /// <summary>The string at a path of keys, or null.</summary>
    public string? Path(params string[] keys)
    {
        Vdf? node = this;
        for (var i = 0; i < keys.Length - 1; i++) node = node?.Block(keys[i]);
        return node?.Str(keys[^1]);
    }

    public static Vdf Parse(string text)
    {
        var root = new Vdf();
        var stack = new Stack<Vdf>();
        stack.Push(root);
        string? key = null;
        foreach (var (isBrace, token) in Tokens(text))
        {
            if (isBrace && token == "{")
            {
                var block = new Vdf();
                stack.Peek()[key ?? ""] = block;
                stack.Push(block);
                key = null;
            }
            else if (isBrace)
            {
                if (stack.Count > 1) stack.Pop();
                key = null;
            }
            else if (key is null)
            {
                key = token;
            }
            else
            {
                stack.Peek()[key] = token;
                key = null;
            }
        }
        return root;
    }

    public static Vdf Load(string path) => Parse(File.ReadAllText(path));

    private static IEnumerable<(bool IsBrace, string Token)> Tokens(string text)
    {
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                var end = text.IndexOf('\n', i);
                i = end < 0 ? text.Length : end + 1;
                continue;
            }
            if (c is '{' or '}') { yield return (true, c.ToString()); i++; continue; }
            if (c == '"')
            {
                i++;
                var sb = new StringBuilder();
                while (i < text.Length && text[i] != '"')
                {
                    if (text[i] == '\\' && i + 1 < text.Length)
                    {
                        var n = text[i + 1];
                        sb.Append(n switch { 'n' => "\n", 't' => "\t", '\\' => "\\", '"' => "\"", _ => "\\" + n });
                        i += 2;
                    }
                    else sb.Append(text[i++]);
                }
                i++;
                yield return (false, sb.ToString());
                continue;
            }
            var start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] is not ('{' or '}' or '"')) i++;
            yield return (false, text[start..i]);
        }
    }
}
