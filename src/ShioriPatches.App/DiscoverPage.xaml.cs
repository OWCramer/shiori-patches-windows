// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace ShioriPatches.App;

/// <summary>The games in the patch list that aren't installed: something to find and buy in Steam.</summary>
public sealed partial class DiscoverPage : Page
{
    public sealed record Args(IReadOnlyList<DiscoverTile> Games, Action<uint> Open);

    private Args? _args;

    public DiscoverPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        // Cached: coming back from a game keeps the search, sort and scroll position.
        if (e.Parameter is Args args && !ReferenceEquals(args.Games, _args?.Games)) Show(args);
    }

    public void Show(Args args)
    {
        _args = args;
        Subtitle.Text = $"{Format.Count(args.Games.Count, "game", "games")} in the patch list that you haven't installed";
        Apply();
    }

    private void Apply()
    {
        if (_args is null) return;
        var query = Query.Text.Trim();
        IEnumerable<DiscoverTile> games = _args.Games.Where(g => query.Length == 0 || g.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase));
        games = Sort.SelectedIndex switch
        {
            1 => games.OrderByDescending(g => g.Patches).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase),
            2 => games.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => games.OrderByDescending(g => g.Updated, StringComparer.Ordinal).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase),
        };
        var list = games.ToList();
        Games.ItemsSource = list;
        NoResults.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnQueryChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) Apply();
    }

    private void OnSortChanged(object sender, SelectionChangedEventArgs e) => Apply();

    private void OnGameClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is DiscoverTile tile) _args?.Open(tile.AppId);
    }
}
