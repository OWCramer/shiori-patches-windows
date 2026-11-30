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
    private List<GameTile> _games = [];
    private List<DiscoverTile> _discoverGames = [];
    private readonly NavigationViewItem _home = new()
    {
        Content = "Library", Tag = "home", Icon = new FontIcon { Glyph = "\uE8F1" },
    };
    private readonly NavigationViewItem _discover = new()
    {
        Content = "Discover", Tag = "discover", Icon = new FontIcon { Glyph = "\uE774" },
    };

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        // 1200×800, or less on a small screen, so the window's right side isn't off it.
        var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary).WorkArea;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(Math.Min(1200, area.Width - 32), Math.Min(800, area.Height - 32)));
        // The mouse's back button, and Alt+Left, return from a game opened in Discover.
        ((UIElement)Content).AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) =>
        {
            if (Nav.IsBackEnabled && e.GetCurrentPoint(null).Properties.IsXButton1Pressed)
            {
                BackToDiscover();
                e.Handled = true;
            }
        }), handledEventsToo: true);
        var back = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.Left, Modifiers = Windows.System.VirtualKeyModifiers.Menu };
        back.Invoked += (_, e) =>
        {
            if (Nav.IsBackEnabled) BackToDiscover();
            e.Handled = Nav.IsBackEnabled;
        };
        // Hidden: otherwise WinUI shows "Alt+Left" as a tooltip over the sidebar.
        Nav.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        Nav.KeyboardAccelerators.Add(back);
        AppState.JobFinished += (appId, _, _) => UpdateCounts(appId);
        ApplyTheme();
        _ = LoadAsync(force: false);
        _ = CheckForUpdateAsync();
        _ = RefreshOwnedAsync(force: false);
    }

    /// <summary>The theme chosen in Settings, for the window's content and its caption buttons.</summary>
    public void ApplyTheme()
    {
        if (Content is FrameworkElement root) root.RequestedTheme = Settings.ElementTheme;
        AppWindow.TitleBar.PreferredTheme = Settings.Theme switch
        {
            "light" => Microsoft.UI.Windowing.TitleBarTheme.Light,
            "dark" => Microsoft.UI.Windowing.TitleBarTheme.Dark,
            _ => Microsoft.UI.Windowing.TitleBarTheme.UseDefaultAppMode,
        };
    }

    private static async Task RefreshOwnedAsync(bool force)
    {
        try { await Ownership.RefreshAsync(force); }
        catch (Exception e) { App.Log(e); }
    }

    // MARK: Updates

    private bool _updateDismissed;

    private async Task CheckForUpdateAsync()
    {
        if (_updateDismissed || !Settings.CheckForUpdates) return;
        AppUpdate? update;
        try { update = AppUpdates.Available ?? await AppUpdates.CheckAsync(); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { return; }
        if (update is null || ContentFrame.Content is SettingsPage) return;
        UpdateBar.Title = $"Shiori Patches {update.Version.ToString(3)} is available";
        UpdateBar.Message = AppUpdates.CanInstall
            ? $"You have {AppUpdates.Current.ToString(3)}. Updating closes the app and opens it again when it's done."
            : $"You have {AppUpdates.Current.ToString(3)}. This copy wasn't installed by setup, so the release page opens to download it.";
        UpdateButton.Content = AppUpdates.CanInstall ? "Update" : "Open Release";
        UpdateBar.IsOpen = true;
    }

    private async void OnUpdate(object sender, RoutedEventArgs e)
    {
        if (AppUpdates.CanInstall && AppState.Jobs.Count > 0)
        {
            UpdateBar.Severity = InfoBarSeverity.Warning;
            UpdateBar.Message = "Wait for the patch being installed to finish, then update.";
            return;
        }
        UpdateButton.IsEnabled = false;
        UpdateBar.IsClosable = false;
        UpdateBar.Severity = InfoBarSeverity.Informational;
        if (AppUpdates.CanInstall)
        {
            UpdateProgress.Visibility = Visibility.Visible;
            UpdateBar.Message = "Downloading the update";
        }
        try
        {
            await AppUpdates.InstallAsync(new Progress<double>(f => UpdateProgress.Value = f));
            UpdateButton.IsEnabled = true;
            UpdateBar.IsClosable = true;
        }
        catch (Exception error)
        {
            App.Log(error);
            UpdateProgress.Visibility = Visibility.Collapsed;
            UpdateButton.IsEnabled = true;
            UpdateBar.IsClosable = true;
            UpdateBar.Severity = InfoBarSeverity.Error;
            UpdateBar.Message = $"Couldn't update: {error.Message}";
        }
    }

    private void OnUpdateBarClosed(InfoBar sender, InfoBarClosedEventArgs args) => _updateDismissed = true;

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
            .Select(g => new GameTile(g, index.TryGetValue(g.AppId, out var entry) ? entry.Patches : 0, Installer.Load(g).Count))
            .Where(g => g.Listed > 0 || g.Installed > 0)
            .OrderBy(g => g.Game.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        _discoverGames = index.Where(kv => !installed.ContainsKey(kv.Key))
            .Select(kv => new DiscoverTile(kv.Key, kv.Value.Title, kv.Value.Patches, kv.Value.Updated))
            .ToList();
        Fill();
        if (ContentFrame.Content is DiscoverPage discover) discover.Show(DiscoverArgs());
        if (ContentFrame.Content is DiscoverPage or SettingsPage || ShowingDiscoverGame)
            EmptyState.Visibility = Visibility.Collapsed;
        else if (_games.Count == 0)
            ShowEmpty(index.Count == 0 ? "Patch List Unavailable" : "No Games with Patches",
                index.Count == 0 ? "Check the internet connection, then Refresh." : "None of the games installed in Steam have patches in the list.", loading: false);
        else if (ContentFrame.Content is HomePage home)
        {
            EmptyState.Visibility = Visibility.Collapsed;
            home.Show(HomeArgs());
        }
        else if (ContentFrame.Content is null)
        {
            // `--game <appid>` opens a game's page at launch (the build's screenshot check uses it).
            var args = Environment.GetCommandLineArgs();
            var at = Array.IndexOf(args, "--game");
            if (at >= 0 && at + 1 < args.Length && uint.TryParse(args[at + 1], out var appId))
            {
                if (Item(appId) is { } item) Nav.SelectedItem = item;
                else
                {
                    Nav.SelectedItem = _discover;
                    DiscoverArgs().Open(appId);
                }
            }
            else if (args.Contains("--discover"))
                Nav.SelectedItem = _discover;
            else if (args.Contains("--settings"))
                Nav.SelectedItem = Nav.SettingsItem;
            else
                Nav.SelectedItem = _home;
        }
        else
            EmptyState.Visibility = Visibility.Collapsed;
    }

    private HomePage.Args HomeArgs() => new(_games, appId =>
    {
        if (Item(appId) is { } item) Nav.SelectedItem = item;
    });

    private DiscoverPage.Args DiscoverArgs() => new(_discoverGames, appId =>
    {
        // Installed since the list was read: its own page in the sidebar.
        if (Item(appId) is { } item) { Nav.SelectedItem = item; return; }
        ContentFrame.Navigate(typeof(GamePage), appId, new DrillInNavigationTransitionInfo());
        Nav.IsBackEnabled = true;
    });

    /// <summary>A game's page opened from Discover (the page under it).</summary>
    private bool ShowingDiscoverGame => ContentFrame.Content is GamePage && ContentFrame.BackStack.Count > 0 &&
        ContentFrame.BackStack[^1].SourcePageType == typeof(DiscoverPage);

    private void OnBackRequested(NavigationView sender, NavigationViewBackRequestedEventArgs args) => BackToDiscover();

    private void BackToDiscover()
    {
        if (ShowingDiscoverGame) ContentFrame.GoBack();
        else ContentFrame.Navigate(typeof(DiscoverPage), DiscoverArgs(), new EntranceNavigationTransitionInfo());
        Nav.IsBackEnabled = false;
    }

    private NavigationViewItem? Item(uint appId) =>
        Nav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => Equals(i.Tag, appId));

    private void Fill()
    {
        var selected = (Nav.SelectedItem as NavigationViewItem)?.Tag;
        var query = Search.Text.Trim();
        Nav.MenuItems.Clear();
        Nav.MenuItems.Add(_home);
        Nav.MenuItems.Add(_discover);
        Nav.MenuItems.Add(new NavigationViewItemHeader { Content = "Games" });
        foreach (var tile in _games.Where(g => query.Length == 0 || g.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
        {
            var item = new NavigationViewItem { Content = GameRow(tile), Tag = tile.AppId, Height = 52 };
            ToolTipService.SetToolTip(item, tile.Name);
            Nav.MenuItems.Add(item);
            if (Equals(item.Tag, selected)) Nav.SelectedItem = item;
        }
        if (Equals(selected, "home")) Nav.SelectedItem = _home;
        if (Equals(selected, "discover")) Nav.SelectedItem = _discover;
    }

    /// <summary>The sidebar row's layout. Its colours are ThemeResources, so they follow the theme
    /// chosen in Settings (brushes looked up in code keep the app's starting theme).</summary>
    private const string RowXaml = """
        <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" ColumnSpacing="12" Margin="-6,0,0,0">
            <Grid.ColumnDefinitions>
                <ColumnDefinition Width="Auto" />
                <ColumnDefinition Width="*" />
            </Grid.ColumnDefinitions>
            <Border Width="72" Height="34" CornerRadius="4" VerticalAlignment="Center"
                    BorderBrush="{ThemeResource CardStrokeColorDefaultBrush}" BorderThickness="1">
                <Border.Background>
                    <ImageBrush Stretch="UniformToFill" />
                </Border.Background>
            </Border>
            <StackPanel Grid.Column="1" VerticalAlignment="Center">
                <TextBlock TextTrimming="CharacterEllipsis" />
                <TextBlock Style="{ThemeResource CaptionTextBlockStyle}" Foreground="{ThemeResource TextFillColorSecondaryBrush}" TextTrimming="CharacterEllipsis" />
            </StackPanel>
        </Grid>
        """;

    /// <summary>A sidebar row: the game's capsule art, its name, and its patch counts.</summary>
    private static Grid GameRow(GameTile tile)
    {
        var row = (Grid)Microsoft.UI.Xaml.Markup.XamlReader.Load(RowXaml);
        var art = (Border)row.Children[0];
        ((Microsoft.UI.Xaml.Media.ImageBrush)art.Background).ImageSource = tile.Capsule;
        var text = (StackPanel)row.Children[1];
        ((TextBlock)text.Children[0]).Text = tile.Name;
        ((TextBlock)text.Children[1]).Text = tile.Counts;
        return row;
    }

    private void UpdateCounts(uint appId)
    {
        var index = _games.FindIndex(g => g.Game.AppId == appId);
        if (index < 0) return;
        _games[index] = _games[index].WithInstalled(Installer.Load(_games[index].Game).Count);
        Fill();
        if (ContentFrame.Content is HomePage home) home.Show(HomeArgs());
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
        if (args.IsSettingsSelected)
        {
            Nav.IsBackEnabled = false;
            if (ContentFrame.Content is SettingsPage) return;
            EmptyState.Visibility = Visibility.Collapsed;
            UpdateBar.IsOpen = false;
            ContentFrame.Navigate(typeof(SettingsPage), null, new EntranceNavigationTransitionInfo());
            return;
        }
        if (args.SelectedItem is NavigationViewItem { Tag: "discover" })
        {
            // The sidebar refilling (a search, a refresh) reselects Discover: stay on its game.
            if (ContentFrame.Content is DiscoverPage) return;
            if (ShowingDiscoverGame) { Nav.IsBackEnabled = true; return; }
            EmptyState.Visibility = Visibility.Collapsed;
            ContentFrame.Navigate(typeof(DiscoverPage), DiscoverArgs(), new EntranceNavigationTransitionInfo());
            return;
        }
        Nav.IsBackEnabled = false;
        if (args.SelectedItem is NavigationViewItem { Tag: "home" })
        {
            if (ContentFrame.Content is HomePage) return;
            EmptyState.Visibility = _games.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_games.Count > 0) ContentFrame.Navigate(typeof(HomePage), HomeArgs(), new EntranceNavigationTransitionInfo());
            return;
        }
        if (args.SelectedItem is not NavigationViewItem { Tag: uint appId }) return;
        if (ContentFrame.Content is GamePage page && page.AppId == appId) return;
        EmptyState.Visibility = Visibility.Collapsed;
        ContentFrame.Navigate(typeof(GamePage), appId, new EntranceNavigationTransitionInfo());
    }

    private void OnItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        // Discover is already selected while one of its games is open.
        if (args.InvokedItemContainer?.Tag as string == "discover" && ContentFrame.Content is GamePage) BackToDiscover();
        if (args.InvokedItemContainer?.Tag as string == "refresh")
        {
            _ = LoadAsync(force: true);
            _ = CheckForUpdateAsync();
            _ = RefreshOwnedAsync(force: true);
        }
    }

    private void OnSearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) Fill();
    }
}
