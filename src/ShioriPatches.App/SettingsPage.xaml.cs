// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ShioriPatches.Core;

namespace ShioriPatches.App;

/// <summary>The Steam Web API key, updates, and the theme.</summary>
public sealed partial class SettingsPage : Page
{
    private static readonly string[] Themes = ["system", "light", "dark"];
    private bool _ready;

    public SettingsPage()
    {
        InitializeComponent();
        ThemeChoice.SelectedIndex = Math.Max(0, Array.IndexOf(Themes, Settings.Theme));
        AutoCheck.IsOn = Settings.CheckForUpdates;
        VersionText.Text = $"Shiori Patches {AppUpdates.Current.ToString(3)}";
        ShowAccount();
        ShowUpdate();
        _ = ShowCacheAsync();
        _ready = true;
    }

    // MARK: Storage

    private async Task ShowCacheAsync()
    {
        var bytes = await Task.Run(() =>
        {
            try
            {
                return Directory.Exists(Art.CacheFolder)
                    ? new DirectoryInfo(Art.CacheFolder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length)
                    : 0;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
        });
        CacheText.Text = $"{bytes / 1048576.0:0.#} MB of images saved from Steam, so they load at once. Clearing them downloads them again as they're shown.";
        ClearCache.IsEnabled = bytes > 0;
    }

    private async void OnClearCache(object sender, RoutedEventArgs e)
    {
        ClearCache.IsEnabled = false;
        await Task.Run(() =>
        {
            try { Directory.Delete(Art.CacheFolder, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        });
        await ShowCacheAsync();
    }

    // MARK: Steam account

    private void ShowAccount()
    {
        var user = Ownership.User;
        var hasKey = Settings.SteamKey is not null;
        AccountText.Text = user is null
            ? "No Steam account has signed in on this PC."
            : $"Signed in to Steam as {user.Name}.";
        KeyBox.PlaceholderText = hasKey ? "Key saved (enter a new one to replace it)" : "Steam Web API key";
        RemoveKey.IsEnabled = hasKey;
        if (!hasKey) { AccountStatus.IsOpen = false; return; }
        if (Ownership.Owned is { } owned && Ownership.LastStatus is null or OwnedStatus.Found)
            Status(InfoBarSeverity.Success, $"Steam lists {Format.Count(owned.Count, "game", "games")} in your library.");
        else Status(Ownership.LastStatus);
    }

    private void Status(OwnedStatus? status)
    {
        switch (status)
        {
            case OwnedStatus.Found when Ownership.Owned is { } owned:
                Status(InfoBarSeverity.Success, $"Steam lists {Format.Count(owned.Count, "game", "games")} in your library.");
                break;
            case OwnedStatus.Private:
                Status(InfoBarSeverity.Warning, "Steam didn't list your games. In your Steam profile's privacy settings, set Game details to Public, then save the key again.");
                break;
            case OwnedStatus.BadKey:
                Status(InfoBarSeverity.Error, "Steam didn't accept the key. Check it on steamcommunity.com/dev/apikey.");
                break;
            case OwnedStatus.Offline:
                Status(InfoBarSeverity.Warning, "Couldn't reach Steam. Check the internet connection and try again.");
                break;
            default:
                AccountStatus.IsOpen = Ownership.User is null && Settings.SteamKey is not null;
                if (AccountStatus.IsOpen) Status(InfoBarSeverity.Warning, "Sign in to Steam on this PC so the app knows whose games to look up.");
                break;
        }
    }

    private void Status(InfoBarSeverity severity, string message)
    {
        AccountStatus.Severity = severity;
        AccountStatus.Message = message;
        AccountStatus.IsOpen = true;
    }

    private void OnKeyChanged(object sender, RoutedEventArgs e) => SaveKey.IsEnabled = KeyBox.Password.Trim().Length > 0;

    private async void OnSaveKey(object sender, RoutedEventArgs e)
    {
        Settings.SteamKey = KeyBox.Password;
        KeyBox.Password = "";
        SaveKey.IsEnabled = false;
        Status(InfoBarSeverity.Informational, "Asking Steam for your games");
        var status = await Ownership.RefreshAsync(force: true);
        if (status == OwnedStatus.BadKey) Settings.SteamKey = null;
        ShowAccount();
        Status(status);
    }

    private void OnRemoveKey(object sender, RoutedEventArgs e)
    {
        Ownership.Forget();
        Settings.SteamKey = null;
        ShowAccount();
    }

    // MARK: Updates

    private void ShowUpdate()
    {
        if (AppUpdates.Available is { } update)
        {
            UpdateText.Text = AppUpdates.CanInstall
                ? $"Version {update.Version.ToString(3)} is available. Updating closes the app and opens it again when it's done."
                : $"Version {update.Version.ToString(3)} is available. This copy wasn't installed by setup, so the release page opens to download it.";
            InstallButton.Content = AppUpdates.CanInstall ? "Update" : "Open Release";
            InstallButton.Visibility = Visibility.Visible;
        }
        else
        {
            InstallButton.Visibility = Visibility.Collapsed;
        }
    }

    private async void OnCheck(object sender, RoutedEventArgs e)
    {
        CheckButton.IsEnabled = false;
        UpdateText.Text = "Checking";
        try
        {
            var update = await AppUpdates.CheckAsync();
            if (update is null) UpdateText.Text = "This is the latest version.";
            ShowUpdate();
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            UpdateText.Text = "Couldn't reach GitHub. Check the internet connection and try again.";
        }
        CheckButton.IsEnabled = true;
    }

    private async void OnInstall(object sender, RoutedEventArgs e)
    {
        if (AppUpdates.CanInstall && AppState.Jobs.Count > 0)
        {
            UpdateText.Text = "Wait for the patch being installed to finish, then update.";
            return;
        }
        InstallButton.IsEnabled = CheckButton.IsEnabled = false;
        if (AppUpdates.CanInstall)
        {
            UpdateProgress.Visibility = Visibility.Visible;
            UpdateText.Text = "Downloading the update";
        }
        try { await AppUpdates.InstallAsync(new Progress<double>(f => UpdateProgress.Value = f)); }
        catch (Exception error)
        {
            App.Log(error);
            UpdateProgress.Visibility = Visibility.Collapsed;
            UpdateText.Text = $"Couldn't update: {error.Message}";
        }
        InstallButton.IsEnabled = CheckButton.IsEnabled = true;
    }

    private void OnAutoCheck(object sender, RoutedEventArgs e)
    {
        if (_ready) Settings.CheckForUpdates = AutoCheck.IsOn;
    }

    // MARK: Theme

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || ThemeChoice.SelectedIndex < 0) return;
        Settings.Theme = Themes[ThemeChoice.SelectedIndex];
        App.Window?.ApplyTheme();
    }
}
