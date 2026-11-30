// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

// Writes scores.json (VNDB's scores for every listed game) to the path given. Run daily by
// .github/workflows/scores.yml, which publishes it on the data branch for the app to read.
using System.Text.Json;
using ShioriPatches.Core;

var output = args.Length > 0 ? args[0] : "scores.json";
using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(1) };
http.DefaultRequestHeaders.UserAgent.ParseAdd("ShioriPatches-Scores (+https://github.com/OWCramer/shiori-patches-windows)");
using var index = JsonDocument.Parse(await http.GetStringAsync("https://raw.githubusercontent.com/OWCramer/shiori-patches/main/index.json"));
var ids = index.RootElement.GetProperty("games").EnumerateObject().Select(g => uint.TryParse(g.Name, out var id) ? id : 0).Where(id => id > 0).ToList();
Console.WriteLine($"{ids.Count} listed games");
var scores = await VndbScores.FetchAsync(http, ids, Console.WriteLine);
if (scores.Count == 0) { Console.Error.WriteLine("VNDB scored nothing; keeping the published file"); return 1; }
await File.WriteAllTextAsync(output, VndbScores.Write(scores));
Console.WriteLine($"Wrote {scores.Count} scores to {output}");
return 0;
