// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using ShioriPatches.Core;

namespace ShioriPatches.App;

/// <summary>The installed games that have patches (or patches installed), and the selected game's page.</summary>
public sealed partial class MainWindow : Window
{
    private sealed record GameEntry(InstalledGame Game, int Listed, int Installed);

    private List<GameEntry> _games = [];

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1200, 800));
        AppState.JobFinished += (appId, _, _) => UpdateCounts(appId);
        _ = LoadAsync(force: false);
    }

    private async Task LoadAsync(bool force)
    {
        ShowEmpty("Loading", null, loading: true);
        Dictionary<uint, PatchList.IndexEntry> index;
        Dictionary<uint, InstalledGame> installed;
        try
        {
            index = await AppState.List.IndexAsync(force);
            installed = await Task.Run(() =>
            {
                Installer.ForgetUninstalled(AppState.Steam, AppState.Jobs.Keys.ToHashSet());
                return AppState.Steam.InstalledGames();
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowEmpty("Steam Not Found", e.Message, loading: false);
            return;
        }

        _games = installed.Values
            .Select(g => new GameEntry(g, index.TryGetValue(g.AppId, out var entry) ? entry.Patches : 0, Installer.Load(g).Count))
            .Where(g => g.Listed > 0 || g.Installed > 0)
            .OrderBy(g => g.Game.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        Fill();
        if (_games.Count == 0)
            ShowEmpty(index.Count == 0 ? "Patch List Unavailable" : "No Games with Patches",
                index.Count == 0 ? "Check the internet connection, then Refresh." : "None of the games installed in Steam have patches in the list.", loading: false);
        else if (ContentFrame.Content is null)
            ShowEmpty("Select a Game", null, loading: false);

        // `--game <appid>` opens a game's page at launch (used by the build's screenshot check).
        var args = Environment.GetCommandLineArgs();
        var at = Array.IndexOf(args, "--game");
        if (at >= 0 && at + 1 < args.Length && uint.TryParse(args[at + 1], out var appId) &&
            Nav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => Equals(i.Tag, appId)) is { } item)
            Nav.SelectedItem = item;
    }

    private void Fill()
    {
        var selected = (Nav.SelectedItem as NavigationViewItem)?.Tag;
        var query = Search.Text.Trim();
        Nav.MenuItems.Clear();
        foreach (var entry in _games.Where(g => query.Length == 0 || g.Game.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
        {
            var item = new NavigationViewItem { Content = entry.Game.Name, Tag = entry.Game.AppId };
            ToolTipService.SetToolTip(item, entry.Game.Name);
            if (entry.Installed > 0)
                item.InfoBadge = new InfoBadge { Value = entry.Installed };
            Nav.MenuItems.Add(item);
            if (Equals(item.Tag, selected)) Nav.SelectedItem = item;
        }
    }

    private void UpdateCounts(uint appId)
    {
        var index = _games.FindIndex(g => g.Game.AppId == appId);
        if (index < 0) return;
        _games[index] = _games[index] with { Installed = Installer.Load(_games[index].Game).Count };
        Fill();
    }

    private void ShowEmpty(string title, string? detail, bool loading)
    {
        EmptyState.Visibility = Visibility.Visible;
        EmptyTitle.Text = title;
        EmptyDetail.Text = detail ?? "";
        EmptyDetail.Visibility = detail is null ? Visibility.Collapsed : Visibility.Visible;
        Loading.IsActive = loading;
        Loading.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem { Tag: uint appId }) return;
        if (ContentFrame.Content is GamePage page && page.AppId == appId) return;
        EmptyState.Visibility = Visibility.Collapsed;
        ContentFrame.Navigate(typeof(GamePage), appId, new EntranceNavigationTransitionInfo());
    }

    private void OnItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer?.Tag as string == "refresh") _ = LoadAsync(force: true);
    }

    private void OnSearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) Fill();
    }
}
