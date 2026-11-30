// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using ShioriPatches.Core;

namespace ShioriPatches.App;

/// <summary>The app's settings, in settings.json beside its other data. The Steam Web API key is
/// encrypted for the Windows account (DPAPI), so another account on the PC can't read it.</summary>
public static class Settings
{
    private sealed class Stored
    {
        public string Theme { get; set; } = "system";
        public bool CheckForUpdates { get; set; } = true;
        public string? SteamKey { get; set; }
    }

    private static readonly string File = Path.Combine(AppState.DataFolder, "settings.json");
    private static readonly Stored Values = Load();

    /// <summary>"system", "light" or "dark".</summary>
    public static string Theme
    {
        get => Values.Theme;
        set { Values.Theme = value; Save(); }
    }

    public static ElementTheme ElementTheme => Theme switch
    {
        "light" => ElementTheme.Light,
        "dark" => ElementTheme.Dark,
        _ => ElementTheme.Default,
    };

    public static bool CheckForUpdates
    {
        get => Values.CheckForUpdates;
        set { Values.CheckForUpdates = value; Save(); }
    }

    public static string? SteamKey
    {
        get
        {
            if (Values.SteamKey is null) return null;
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(Values.SteamKey), null, DataProtectionScope.CurrentUser)); }
            catch (Exception e) when (e is CryptographicException or FormatException) { return null; }
        }
        set
        {
            Values.SteamKey = string.IsNullOrWhiteSpace(value) ? null
                : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value.Trim()), null, DataProtectionScope.CurrentUser));
            Save();
        }
    }

    private static Stored Load()
    {
        try { return JsonSerializer.Deserialize<Stored>(System.IO.File.ReadAllBytes(File)) ?? new Stored(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new Stored(); }
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(AppState.DataFolder);
            System.IO.File.WriteAllBytes(File + ".tmp", JsonSerializer.SerializeToUtf8Bytes(Values, new JsonSerializerOptions { WriteIndented = true }));
            System.IO.File.Move(File + ".tmp", File, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); }
    }
}

/// <summary>The games the signed-in Steam account owns, when the user has given a Web API key.</summary>
public static class Ownership
{
    private static readonly OwnedLibrary Library = new(Path.Combine(AppState.DataFolder, "patch-list"), AppState.Http);

    public static SteamUser? User { get; private set; } = SteamUser.SignedIn(AppState.Steam.Root);

    /// <summary>The owned app ids; null when unknown (no key, or Steam hasn't answered).</summary>
    public static IReadOnlySet<uint>? Owned { get; private set; } = Settings.SteamKey is not null && User is not null ? Library.Cached(User.SteamId) : null;

    public static OwnedStatus? LastStatus { get; private set; }

    /// <summary>Fires on the UI thread when <see cref="Owned"/> changes.</summary>
    public static event Action? Changed;

    /// <summary>Asks Steam again (when the list is old, or always when forced).</summary>
    public static async Task<OwnedStatus?> RefreshAsync(bool force)
    {
        User = SteamUser.SignedIn(AppState.Steam.Root);
        var key = Settings.SteamKey;
        if (key is null || User is null)
        {
            Set(null);
            LastStatus = null;
            return null;
        }
        if (!force && !Library.Stale(User.SteamId) && Owned is not null) return LastStatus ?? OwnedStatus.Found;
        var result = await Library.FetchAsync(key, User.SteamId);
        LastStatus = result.Status;
        if (result.Status == OwnedStatus.Found) Set(result.AppIds);
        else if (result.Status is OwnedStatus.BadKey or OwnedStatus.Private) Set(null);
        return result.Status;
    }

    public static void Forget()
    {
        if (User is not null) Library.Forget(User.SteamId);
        LastStatus = null;
        Set(null);
    }

    private static void Set(IReadOnlySet<uint>? owned)
    {
        if (ReferenceEquals(owned, Owned)) return;
        Owned = owned;
        Changed?.Invoke();
    }
}
