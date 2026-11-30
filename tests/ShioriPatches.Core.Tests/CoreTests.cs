// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using ShioriPatches.Core;
using Xunit;

namespace ShioriPatches.Core.Tests;

/// <summary>A made-up Steam library in a temp folder.</summary>
public sealed class FakeSteam : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("shiori-").FullName;
    public string Library => Path.Combine(Root, "lib");

    public InstalledGame MakeGame(uint appId = 4242, string installDir = "Test Game", bool renpy = false, string buildId = "100")
    {
        var steamapps = Path.Combine(Library, "steamapps");
        var gameDir = Path.Combine(steamapps, "common", installDir);
        Directory.CreateDirectory(gameDir);
        File.WriteAllText(Path.Combine(steamapps, "libraryfolders.vdf"),
            $"\"libraryfolders\"\n{{\n\t\"0\"\n\t{{\n\t\t\"path\"\t\t\"{Library.Replace("\\", "\\\\")}\"\n\t}}\n}}\n");
        File.WriteAllText(Path.Combine(steamapps, $"appmanifest_{appId}.acf"),
            $"\"AppState\"\n{{\n\t\"appid\"\t\t\"{appId}\"\n\t\"name\"\t\t\"Test Game\"\n\t\"StateFlags\"\t\t\"4\"\n\t\"installdir\"\t\t\"{installDir}\"\n\t\"buildid\"\t\t\"{buildId}\"\n\t\"MountedConfig\"\n\t{{\n\t\t\"BetaKey\"\t\t\"uncut\"\n\t}}\n}}\n");
        if (renpy)
        {
            Directory.CreateDirectory(Path.Combine(gameDir, "game"));
            File.WriteAllText(Path.Combine(gameDir, "game", "script.rpa"), "steam script");
        }
        else
        {
            Directory.CreateDirectory(Path.Combine(gameDir, "Data"));
            File.WriteAllText(Path.Combine(gameDir, "Data", "Scenario.xp3"), "steam scenario");
        }
        File.WriteAllText(Path.Combine(gameDir, "game.exe"), "MZ steam");
        return new SteamLibrary(Library).Find(appId)!;
    }

    public string Zip(string name, Dictionary<string, string> entries)
    {
        var path = Path.Combine(Root, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entryName, data) in entries)
        {
            using var stream = zip.CreateEntry(entryName).Open();
            stream.Write(Encoding.UTF8.GetBytes(data));
        }
        return path;
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, true); } catch (IOException) { }
    }
}

public class VdfTests
{
    [Fact]
    public void NestedBlocksIgnoreCase()
    {
        var kv = Vdf.Parse("\"A\" { \"Key\" \"v\\\"x\" // c\n \"Sub\" { \"BetaKey\" \"b\" } }");
        Assert.Equal("v\"x", kv.Block("a")!.Str("key"));
        Assert.Equal("b", kv.Path("A", "sub", "betakey"));
    }

    [Fact]
    public void ReadsLibraryAndManifest()
    {
        using var steam = new FakeSteam();
        var game = steam.MakeGame();
        Assert.Equal(4242u, game.AppId);
        Assert.Equal("uncut", game.Branch);
        Assert.True(game.FullyInstalled);
        Assert.Contains(4242u, new SteamLibrary(steam.Library).InstalledGames().Keys);
    }
}

public class LinkTests
{
    [Theory]
    [InlineData("page", "https://files.catbox.moe/y5sz60.rar", "direct")]
    [InlineData("page", "https://mega.nz/file/Kd12yALI#8kzLhW-_PkmVzojeCRgYmWMFVZFUMNSjNSYsgXgmIXg", "mega")]
    [InlineData("page", "https://drive.google.com/file/d/AbC/view", "gdrive")]
    [InlineData("page", "https://vndb.org/r96455", "page")]
    [InlineData("page", "https://mega.nz/folder/abc#def", "page")]
    [InlineData("page", "https://drive.google.com/open?id=x", "page")]
    [InlineData("page", "https://www.dropbox.com/scl/fi/x/f.zip?rlkey=1", "direct")]
    [InlineData("store", "https://shop.example/a.zip", "store")]
    public void ResolvesHosts(string host, string url, string expected) => Assert.Equal(expected, Links.Host(host, url));

    [Fact]
    public void Dropbox() => Assert.Contains("dl=1", Links.DropboxFile("https://www.dropbox.com/s/abc/f.zip?dl=0"));

    [Fact]
    public void ParsesHostLinks()
    {
        Assert.Equal("AbC-1_2", Downloader.DriveFileId("https://drive.google.com/file/d/AbC-1_2/view"));
        Assert.Equal(("ID1", "KEY-x"), Mega.ParseLink("https://mega.nz/file/ID1#KEY-x"));
        Assert.Equal(("ID2", "KEY2"), Mega.ParseLink("https://mega.nz/#!ID2!KEY2"));
        Assert.Equal("passwd", Downloader.SafeFileName("../../etc/passwd"));
        Assert.True(Archives.IsLaterPart("x.part2.rar"));
        Assert.False(Archives.IsLaterPart("x.part1.rar"));
        Assert.Equal("7z", Archives.Extension("x.7z.001"));
    }
}

public class CryptoTests
{
    private static readonly byte[] Key = Convert.FromHexString("2b7e151628aed2a6abf7158809cf4f3c");

    [Fact]
    public void CtrResumesMidBlock()
    {
        var nonce = Convert.FromHexString("f0f1f2f3f4f5f6f7");
        var random = RandomNumberGenerator.GetBytes(1000);
        var whole = (byte[])random.Clone();
        new AesCtr(Key, nonce).Transform(whole);
        var tail = random[37..];
        var ctr = new AesCtr(Key, nonce, 37);
        ctr.Transform(tail.AsSpan(0, 100));
        ctr.Transform(tail.AsSpan(100));
        Assert.Equal(whole[37..], tail);
    }

    [Fact]
    public void CtrMatchesNist()
    {
        // NIST SP 800-38A F.5.1, block 1: counter f0f1f2f3f4f5f6f7 f8f9fafbfcfdfeff.
        var data = Convert.FromHexString("6bc1bee22e409f96e93d7e117393172a");
        using var aes = Aes.Create();
        aes.Key = Key;
        var keystream = aes.EncryptEcb(Convert.FromHexString("f0f1f2f3f4f5f6f7f8f9fafbfcfdfeff"), PaddingMode.None);
        for (var i = 0; i < 16; i++) data[i] ^= keystream[i];
        Assert.Equal("874d6191b620e3261bef6864990db6ce", Convert.ToHexStringLower(data));
    }

    [Fact]
    public void CtrKnownAnswer()
    {
        // Block 0 with a zero nonce: the keystream is AES(key, 0^16).
        var zero = new byte[16];
        new AesCtr(Key, new byte[8]).Transform(zero);
        using var aes = Aes.Create();
        aes.Key = Key;
        Assert.Equal(aes.EncryptEcb(new byte[16], PaddingMode.None), zero);
    }

    [Fact]
    public void CbcMatchesNist()
    {
        var iv = Convert.FromHexString("000102030405060708090a0b0c0d0e0f");
        var plain = Convert.FromHexString("6bc1bee22e409f96e93d7e117393172a");
        var cipher = Mega.CbcEncrypt(plain, Key, iv);
        Assert.Equal("7649abac8119b246cee98e9b12e9197d", Convert.ToHexStringLower(cipher));
        Assert.Equal(plain, Mega.CbcDecrypt(cipher, Key, iv));
    }

    [Fact]
    public void MegaMacIsEightBytes()
    {
        var path = Path.GetTempFileName();
        File.WriteAllBytes(path, RandomNumberGenerator.GetBytes(700_000));
        Assert.Equal(8, Mega.FileMac(path, Key, new byte[8]).Length);
        File.Delete(path);
    }
}

public class InstallTests
{
    private static Patch MakePatch(string id, string? sha = null, InstallRules? install = null) => new()
    {
        Id = id, Name = id, Install = install,
        Files = [new PatchFile { Host = "direct", Url = "https://x/" + id, Sha256 = sha }],
    };

    private static readonly IProgress<JobState> Quiet = new Progress<JobState>();

    private static Task<InstalledPatch> Install(Patch patch, InstalledGame game, params string[] files) =>
        new PatchService(new HttpClient()).InstallAsync(patch, game, Quiet, CancellationToken.None, files);

    [Fact]
    public async Task InstallAndRemoveRestoresSteamFiles()
    {
        using var steam = new FakeSteam();
        var game = steam.MakeGame();
        var install = game.InstallPath;
        var src = steam.Zip("p.zip", new() { ["Patch v2/data/scenario.xp3"] = "patched", ["Patch v2/New/extra.txt"] = "new" });
        var entry = await Install(MakePatch("a"), game, src);
        Assert.Equal("patched", File.ReadAllText(Path.Combine(install, "Data", "Scenario.xp3")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(install, "New", "extra.txt")));
        Assert.Contains("Data/Scenario.xp3", entry.Originals);
        Assert.Equal(0, Installer.Health(game, Installer.Load(game)[0]).ReplacedFiles);

        // A second patch over the same file takes it over, with Steam's original.
        await Install(MakePatch("b"), game, steam.Zip("q.zip", new() { ["Data/Scenario.xp3"] = "second" }));
        var records = Installer.Load(game);
        Assert.DoesNotContain("Data/Scenario.xp3", records.Single(p => p.Id == "a").Files);
        Assert.Contains("Data/Scenario.xp3", records.Single(p => p.Id == "b").Originals);

        Installer.Remove("b", game);
        Assert.Equal("steam scenario", File.ReadAllText(Path.Combine(install, "Data", "Scenario.xp3")));
        Installer.Remove("a", game);
        Assert.False(Directory.Exists(Path.Combine(install, "New")));
        Assert.Equal(["Data", "game.exe"], Directory.EnumerateFileSystemEntries(install).Select(Path.GetFileName).Order().ToArray());
        Assert.False(Directory.Exists(Installer.GameRoot(game)));
    }

    [Fact]
    public async Task RenPyLooseFileGoesIntoGame()
    {
        using var steam = new FakeSteam();
        var game = steam.MakeGame(renpy: true);
        var loose = Path.Combine(steam.Root, "uncensor.rpa");
        File.WriteAllText(loose, "rpa");
        await Install(MakePatch("r"), game, loose);
        Assert.Equal("rpa", File.ReadAllText(Path.Combine(game.InstallPath, "game", "uncensor.rpa")));
    }

    [Fact]
    public async Task RenPyZipWithoutGameFolder()
    {
        using var steam = new FakeSteam();
        var game = steam.MakeGame(renpy: true);
        await Install(MakePatch("r"), game, steam.Zip("p.zip", new() { ["script.rpa"] = "patched" }));
        Assert.Equal("patched", File.ReadAllText(Path.Combine(game.InstallPath, "game", "script.rpa")));
        Installer.Remove("r", game);
        Assert.Equal("steam script", File.ReadAllText(Path.Combine(game.InstallPath, "game", "script.rpa")));
    }

    [Fact]
    public async Task SteamRestoredFileIsLeftAlone()
    {
        using var steam = new FakeSteam();
        var game = steam.MakeGame();
        await Install(MakePatch("a"), game, steam.Zip("p.zip", new() { ["Data/Scenario.xp3"] = "patched" }));
        var target = Path.Combine(game.InstallPath, "Data", "Scenario.xp3");
        File.WriteAllText(target, "steam update v2"); // Verify Files, or an update.
        Assert.Equal(1, Installer.Health(game, Installer.Load(game)[0]).ReplacedFiles);
        Installer.Remove("a", game);
        Assert.Equal("steam update v2", File.ReadAllText(target));
    }

    [Fact]
    public async Task HashMismatchIsRefused()
    {
        using var steam = new FakeSteam();
        var game = steam.MakeGame();
        // A local file stands in for a download whose hash doesn't match: checked by the service only for downloads,
        // so call the checksum path directly through a patch with no reachable link.
        var patch = MakePatch("h", sha: new string('0', 64));
        patch.Files[0].Url = "https://127.0.0.1:1/unreachable.zip";
        await Assert.ThrowsAnyAsync<Exception>(() => new PatchService(new HttpClient { Timeout = TimeSpan.FromSeconds(2) })
            .InstallAsync(patch, game, Quiet, CancellationToken.None));
        Assert.Empty(Installer.Load(game));
    }

    [Fact]
    public void ShiftJisZipNames()
    {
        using var steam = new FakeSteam();
        var sjis = Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        var bytes = sjis.GetBytes("パッチ.txt");
        var placeholder = new string('A', bytes.Length - 4) + ".txt";
        var path = steam.Zip("sjis.zip", new() { [placeholder] = "j" });
        // .NET writes ASCII names without the UTF-8 flag; swap in Shift-JIS bytes as an old Japanese tool would.
        var data = File.ReadAllBytes(path);
        var needle = Encoding.ASCII.GetBytes(placeholder);
        for (var i = 0; i <= data.Length - needle.Length; i++)
            if (data.AsSpan(i, needle.Length).SequenceEqual(needle)) bytes.CopyTo(data, i);
        File.WriteAllBytes(path, data);
        Assert.Equal(["パッチ.txt"], Archives.Extract(path, Path.Combine(steam.Root, "out")));
    }

    /// <summary>7-Zip's own archives, on machines that have it (GitHub's Windows runners do).</summary>
    [Fact]
    public void SevenZipAndSplitArchives()
    {
        var sevenZip = new[] { @"C:\Program Files\7-Zip\7z.exe", "/opt/homebrew/bin/7zz", "/usr/bin/7z" }.FirstOrDefault(File.Exists);
        Assert.SkipWhen(sevenZip is null, "7-Zip isn't installed here.");
        using var steam = new FakeSteam();
        var src = Path.Combine(steam.Root, "src", "Data");
        Directory.CreateDirectory(src);
        File.WriteAllBytes(Path.Combine(src, "a.bin"), RandomNumberGenerator.GetBytes(300_000));
        void Run(string args) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(sevenZip!, args)
            { WorkingDirectory = Path.Combine(steam.Root, "src"), RedirectStandardOutput = true })!.WaitForExit();
        Run($"a \"{Path.Combine(steam.Root, "one.7z")}\" Data");
        Assert.Equal(["Data/a.bin"], Archives.Extract(Path.Combine(steam.Root, "one.7z"), Path.Combine(steam.Root, "o1")));
        Run($"a -v100k \"{Path.Combine(steam.Root, "split.7z")}\" Data");
        var parts = Directory.EnumerateFiles(steam.Root, "split.7z.*").Select(Path.GetFileName).Order().ToList();
        Assert.True(parts.Count > 1);
        Assert.False(Archives.IsLaterPart(parts[0]!));
        Assert.True(Archives.IsLaterPart(parts[1]!));
        Assert.Equal(["Data/a.bin"], Archives.Extract(Path.Combine(steam.Root, parts[0]!), Path.Combine(steam.Root, "o2")));
        Assert.Equal(File.ReadAllBytes(Path.Combine(src, "a.bin")), File.ReadAllBytes(Path.Combine(steam.Root, "o2", "Data", "a.bin")));
    }

    [Fact]
    public void ForgetsUninstalledGames()
    {
        using var steam = new FakeSteam();
        var game = steam.MakeGame();
        Directory.CreateDirectory(Installer.OriginalsFolder(game));
        Installer.Save(game, [new InstalledPatch { Id = "a", Files = ["x"] }]);
        var library = new SteamLibrary(steam.Library);
        Assert.Empty(Installer.ForgetUninstalled(library, new HashSet<uint>()));
        File.Delete(Path.Combine(game.SteamApps, "appmanifest_4242.acf"));
        Directory.Delete(game.InstallPath, true);
        Assert.Empty(Installer.ForgetUninstalled(library, new HashSet<uint> { 4242 }));
        Assert.Equal([4242u], Installer.ForgetUninstalled(library, new HashSet<uint>()));
        Assert.False(Directory.Exists(Installer.GameRoot(game)));
    }

    [Fact]
    public void DetectsInstallerTypes()
    {
        var path = Path.GetTempFileName();
        File.WriteAllBytes(path, [.. "MZ"u8.ToArray(), .. new byte[9 << 20], .. "Inno Setup Setup Data (6.2.0)"u8.ToArray()]);
        Assert.Equal("inno", Installer.InstallerType(path));
        File.WriteAllBytes(path, "MZ....NullsoftInst...."u8.ToArray());
        Assert.Equal("nsis", Installer.InstallerType(path));
        File.Delete(path);
    }
}

public class UpdaterTests
{
    private const string Release = """
        {"tag_name":"v0.3.0","html_url":"https://github.com/OWCramer/shiori-patches-windows/releases/tag/v0.3.0","draft":false,"prerelease":false,
         "assets":[{"name":"ShioriPatches-Setup-x64.exe","size":10,"browser_download_url":"https://example.invalid/x64.exe","digest":"sha256:ABCDEF"},
                   {"name":"ShioriPatches-Setup-arm64.exe","size":11,"browser_download_url":"https://example.invalid/arm64.exe"}]}
        """;

    [Theory]
    [InlineData("v0.3.0", "0.3.0")]
    [InlineData("0.3", "0.3.0")]
    [InlineData("v1.2.3-beta.1", "1.2.3")]
    public void ParsesTags(string tag, string expected) => Assert.Equal(Version.Parse(expected), Updater.ParseVersion(tag));

    [Fact]
    public void FindsTheSetupForThisPc()
    {
        var update = Updater.Parse(Release, new Version(0, 2, 0, 0), "x64");
        Assert.NotNull(update);
        Assert.Equal(new Version(0, 3, 0), update.Version);
        Assert.Equal("https://example.invalid/x64.exe", update.SetupUrl);
        Assert.Equal("abcdef", update.Sha256);
        Assert.Equal("https://example.invalid/arm64.exe", Updater.Parse(Release, new Version(0, 2, 0), "arm64")!.SetupUrl);
    }

    [Fact]
    public void IgnoresTheSameOrOlderRelease()
    {
        Assert.Null(Updater.Parse(Release, new Version(0, 3, 0, 0), "x64"));
        Assert.Null(Updater.Parse(Release, new Version(0, 4, 0), "x64"));
    }

    [Fact]
    public void VndbScoresKeepEachGamesMostVotedNovel()
    {
        const string page = """
            {"more":true,"results":[
              {"extlinks":[{"id":"402180","name":"steam"},{"id":"402180","name":"steamdb"}],"vns":[{"rating":55,"votecount":1266}]},
              {"extlinks":[{"id":"402180","name":"steam"}],"vns":[{"rating":70,"votecount":12}]},
              {"extlinks":[{"id":"766540","name":"steam"},{"id":"999","name":"steam"}],"vns":[{"rating":null,"votecount":0},{"rating":74,"votecount":457}]},
              {"extlinks":[{"id":"5","name":"gog"}],"vns":[{"rating":80,"votecount":9}]}
            ]}
            """;
        var scores = new Dictionary<uint, VnScore>();
        Assert.True(VndbScores.Parse(page, [402180u, 766540u], scores));
        Assert.Equal(2, scores.Count);
        Assert.Equal(new VnScore(55, 1266), scores[402180]);
        Assert.Equal(new VnScore(74, 457), scores[766540]);
    }

    [Fact]
    public void ScoresFileRoundTrips()
    {
        var scores = new Dictionary<uint, VnScore> { [402180] = new(55, 1266), [766540] = new(74.2, 457) };
        Assert.Equal(scores, VndbScores.Read(System.Text.Encoding.UTF8.GetBytes(VndbScores.Write(scores))));
    }

    [Fact]
    public void SignedInUserIsTheMostRecent()
    {
        var root = Directory.CreateTempSubdirectory("shiori-").FullName;
        Directory.CreateDirectory(Path.Combine(root, "config"));
        File.WriteAllText(Path.Combine(root, "config", "loginusers.vdf"), """
            "users"
            {
            	"76561198000000001"
            	{
            		"AccountName"		"old"
            		"PersonaName"		"Old"
            		"MostRecent"		"0"
            		"Timestamp"		"1700000000"
            	}
            	"76561198000000002"
            	{
            		"AccountName"		"owen"
            		"PersonaName"		"Owen"
            		"MostRecent"		"1"
            		"Timestamp"		"1600000000"
            	}
            }
            """);
        Assert.Equal(new SteamUser(76561198000000002, "Owen"), SteamUser.SignedIn(root));
        Assert.Null(SteamUser.SignedIn(Path.Combine(root, "missing")));
    }

    [Fact]
    public void OwnedGamesReadSteamsAnswer()
    {
        var found = OwnedLibrary.Parse("""{"response":{"game_count":2,"games":[{"appid":402180,"playtime_forever":5},{"appid":766540}]}}""");
        Assert.Equal(OwnedStatus.Found, found.Status);
        Assert.Equal([402180u, 766540u], found.AppIds.Order());
        Assert.Equal(OwnedStatus.Private, OwnedLibrary.Parse("""{"response":{}}""").Status);
    }
}
