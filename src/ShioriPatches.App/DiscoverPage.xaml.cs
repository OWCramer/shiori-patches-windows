// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using ShioriPatches.Core;

namespace ShioriPatches.App;

/// <summary>The games in the patch list that aren't installed: something to find and buy in Steam.</summary>
public sealed partial class DiscoverPage : Page
{
    public sealed record Args(IReadOnlyList<DiscoverTile> Games, Action<uint> Open);

    private Args? _args;

    public DiscoverPage()
    {
        InitializeComponent();
        Ownership.Changed += () => { if (_args is not null) Show(_args); };
    }

    /// <summary>Showing only the games the Steam account owns.</summary>
    private bool OwnedOnly => Ownership.Owned is not null && View.SelectedItem == OwnedView;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        // Cached: coming back from a game keeps the search, sort and scroll position.
        if (e.Parameter is Args args && !ReferenceEquals(args.Games, _args?.Games)) Show(args);
    }

    public void Show(Args args)
    {
        _args = args;
        View.Visibility = Ownership.Owned is null ? Visibility.Collapsed : Visibility.Visible;
        Apply();
        _ = ScoreAsync(args);
    }

    /// <summary>Adds VNDB's scores once they arrive (published daily; cached for a day).</summary>
    private async Task ScoreAsync(Args args)
    {
        var scores = await AppState.Scores.ScoresAsync();
        if (scores.Count == 0 || !ReferenceEquals(args, _args)) return;
        foreach (var game in args.Games)
            game.Score = scores.TryGetValue(game.AppId, out var score) ? score : null;
        Credit.Visibility = Visibility.Visible;
        Apply();
    }

    private void Apply()
    {
        if (_args is null) return;
        var query = Query.Text.Trim();
        var owned = Ownership.Owned;
        var pool = OwnedOnly && owned is not null ? _args.Games.Where(g => owned.Contains(g.AppId)).ToList() : _args.Games;
        Subtitle.Text = OwnedOnly
            ? $"{Format.Count(pool.Count, "game", "games")} in your Steam library with patches, not installed"
            : $"{Format.Count(_args.Games.Count, "game", "games")} in the patch list that you haven't installed";
        IEnumerable<DiscoverTile> games = pool.Where(g => query.Length == 0 || g.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase));
        var byName = StringComparer.CurrentCultureIgnoreCase;
        games = Sort.SelectedIndex switch
        {
            // VNDB's vote counts and scores; games VNDB doesn't have go last, newest patches first.
            0 => games.OrderByDescending(g => g.Score?.Votes ?? -1).ThenByDescending(g => g.Updated, StringComparer.Ordinal).ThenBy(g => g.Name, byName),
            1 => games.OrderByDescending(g => g.Weighted).ThenByDescending(g => g.Updated, StringComparer.Ordinal).ThenBy(g => g.Name, byName),
            3 => games.OrderByDescending(g => g.Patches).ThenBy(g => g.Name, byName),
            4 => games.OrderBy(g => g.Name, byName),
            _ => games.OrderByDescending(g => g.Updated, StringComparer.Ordinal).ThenBy(g => g.Name, byName),
        };
        var list = games.ToList();
        Games.ItemsSource = list;
        NoResults.Text = OwnedOnly && pool.Count == 0 ? "None of the games you own but haven't installed have patches." : "No games match.";
        NoResults.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnQueryChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) Apply();
    }

    private void OnSortChanged(object sender, SelectionChangedEventArgs e) => Apply();

    private void OnViewChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) => Apply();

    private void OnGameClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is DiscoverTile tile) _args?.Open(tile.AppId);
    }
}
