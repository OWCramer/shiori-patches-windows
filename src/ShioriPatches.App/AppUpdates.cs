// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ShioriPatches.App;

/// <summary>This copy of the app: its version, its architecture, and whether setup installed it.</summary>
public static class AppUpdates
{
    /// <summary>The installer's AppId (installer/ShioriPatches.iss); Inno Setup adds "_is1".</summary>
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{CD08ABDA-14DF-493C-ADDE-2DB07BE24B78}_is1";

    public static Version Current { get; } = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);

    /// <summary>The newer release found by the last check, if any.</summary>
    public static AppUpdate? Available { get; private set; }

    /// <summary>True when the update can install itself (setup installed this copy and the release has a setup).</summary>
    public static bool CanInstall => InstalledBySetup && Available?.SetupUrl is not null;

    private static bool _cleaned;

    /// <summary>Asks GitHub for the latest release. Throws when GitHub can't be reached.</summary>
    public static async Task<AppUpdate?> CheckAsync()
    {
        if (!_cleaned)
        {
            _cleaned = true;
            // Setups downloaded for earlier updates.
            try { Directory.Delete(Path.Combine(AppState.DataFolder, "updates"), recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        Available = await ShioriPatches.Core.Updater.CheckAsync(AppState.Http, Current, Arch);
        return Available;
    }

    /// <summary>Downloads the setup, starts it and closes the app (setup opens it again), or opens the
    /// release page for a copy setup didn't install. Throws when the download fails.</summary>
    public static async Task InstallAsync(IProgress<double> progress)
    {
        if (Available is not { } update) return;
        if (!CanInstall)
        {
            AppState.Open(update.Page);
            return;
        }
        var setup = await ShioriPatches.Core.Updater.DownloadAsync(AppState.Http, update, Path.Combine(AppState.DataFolder, "updates"), progress);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(setup)
        {
            Arguments = "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /update=1",
            UseShellExecute = true,
        });
        Microsoft.UI.Xaml.Application.Current.Exit();
    }

    public static string Arch => RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";

    /// <summary>True when this copy runs from where setup installed it (not an unzipped portable copy).</summary>
    public static bool InstalledBySetup { get; } = Check();

    private static bool Check()
    {
        var here = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = hive.OpenSubKey(UninstallKey);
                if (key?.GetValue("InstallLocation") is string location &&
                    string.Equals(Path.TrimEndingDirectorySeparator(location), here, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }
        return false;
    }
}
