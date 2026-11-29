// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace ShioriPatches.App;

/// <summary>Every installed game with patches, as a grid of Steam library portraits.</summary>
public sealed partial class HomePage : Page
{
    public sealed record Args(IReadOnlyList<GameTile> Games, Action<uint> Open);

    private Args? _args;

    public HomePage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e) => Show((Args)e.Parameter);

    public void Show(Args args)
    {
        _args = args;
        Games.ItemsSource = args.Games;
        var installed = args.Games.Sum(g => g.Installed);
        Subtitle.Text = $"{Format.Count(args.Games.Count, "game", "games")} with patches" +
            (installed > 0 ? $" · {installed} installed" : "");
    }

    private void OnGameClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is GameTile tile) _args?.Open(tile.AppId);
    }
}
