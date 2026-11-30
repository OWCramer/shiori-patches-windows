# Shiori Patches for Windows

A Windows app that installs patches for your Steam visual novels from the [Shiori patch list](https://github.com/OWCramer/shiori-patches): 18+ restorations, translations, updates and fixes, matched to the games Steam has installed by app ID. It reads the same list as Shiori on iOS and the [Steam Deck plugin](https://github.com/OWCramer/shiori-patches-deck). **Discover** browses the rest of the list: the games with patches that you haven't installed, each with its patches and a link to its Steam store page, sorted by how many people have rated it on [VNDB](https://vndb.org) or by its score there. With your own [Steam Web API key](https://steamcommunity.com/dev/apikey) in **Settings**, it also lists the patched games you own but haven't installed, and game pages offer Install instead of the store page. The key stays on the PC, encrypted for your Windows account, and is only sent to Steam. Settings also has updates and the theme.

## Installing

Download `ShioriPatches-Setup-x64.exe` (or `-arm64` for ARM PCs) from the latest release and run it. It installs for your account only, with no admin prompt, into `%LOCALAPPDATA%\Programs\Shiori Patches`, adds a Start menu shortcut, and uninstalls from Windows Settings → Apps. Running a newer setup updates it in place. The installer isn't code-signed, so SmartScreen may ask first: **More info → Run anyway**.

Prefer no installer? `ShioriPatches-win-x64.zip` is the same app: unzip it anywhere and run **Shiori Patches.exe**. Either way it carries its own .NET and Windows App SDK.

## How it installs

Patches are written into the game's own folder. Before replacing a Steam file the app moves the original aside, on the same drive as the game:

```
<library>\steamapps\shiori-patches\<appid>\record.json   which patch wrote which files
<library>\steamapps\shiori-patches\<appid>\originals\    the Steam files they replaced
```

Remove deletes the patch's files and puts the originals back.

- **Downloads.** Plain links (Dropbox and catbox included), Google Drive, MEGA (decrypted as it arrives and checked against MEGA's MAC) and WeTransfer, trying mirrors in the list's order. Downloads resume, and every file is checked against the list's SHA-256.
- **Archives.** zip, 7z and RAR, split sets included, through SharpCompress. Names in old Japanese zips are read as Shift-JIS.
- **Placement.** Same rules as Shiori: wrapper folders are skipped, Ren'Py files go into `game\`, and the list's `install.into` / `install.strip` are followed.
- **Windows installers.** `.exe` patches run as they are. Inno Setup and NSIS installers run silently into the game's folder; others open their own window. The app compares the folder before and after, so Remove can delete what an installer added. Files it changed are restored by Steam's Verify Integrity of Game Files, which the app opens.
- **Steam's own changes.** An update or Verify Files can put Steam's files back. The game's page shows this and offers Reinstall. Remove leaves alone any file Steam has since replaced. Uninstalled games' records are cleared.
- **Shops and pages.** Steam DLC opens its store page. Shop and web-page patches open in the browser, then **Install from File…** takes the download.

## Building

The core library builds and tests anywhere with the .NET 10 SDK:

```
dotnet test --project tests/ShioriPatches.Core.Tests
```

The app (WinUI 3, Windows App SDK 2.6) builds on Windows:

```
dotnet publish src/ShioriPatches.App -c Release -r win-x64 -p:Platform=x64 -o out/x64
```

The installer is `installer/ShioriPatches.iss`, built with [Inno Setup](https://jrsoftware.org/isinfo.php) 6: `iscc /DArch=x64 /DVersion=0.2.0 /DSource=out\x64 installer\ShioriPatches.iss`.

VNDB's scores come from `tools/ShioriPatches.Scores`, which a daily Action runs and publishes as `scores.json` on the `data` branch, so the app never queries VNDB itself.

GitHub Actions does all of this on every push, installs the x64 setup and screenshots the installed app, and publishes the installers and zips for `v*` tags.

## Licence

MPL-2.0, like Shiori.
