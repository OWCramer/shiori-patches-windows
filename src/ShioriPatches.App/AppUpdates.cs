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
