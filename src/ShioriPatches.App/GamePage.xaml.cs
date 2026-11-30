// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using ShioriPatches.Core;
using Windows.Storage.Pickers;

namespace ShioriPatches.App;

/// <summary>A game's patches: what's installed, what the list has, and installs under way.</summary>
public sealed partial class GamePage : Page
{
    public uint AppId { get; private set; }
    private InstalledGame? _game;
    private readonly ObservableCollection<PatchItem> _patches = [];
    private readonly ObservableCollection<InstalledItem> _installed = [];
    private Job? _watched;

    public GamePage()
    {
        InitializeComponent();
        PatchesList.ItemsSource = _patches;
        InstalledList.ItemsSource = _installed;
        AppState.JobFinished += OnJobFinished;
        Unloaded += (_, _) =>
        {
            AppState.JobFinished -= OnJobFinished;
            if (_watched is not null) _watched.Changed -= OnJobChanged;
        };
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        AppId = (uint)e.Parameter;
        await LoadAsync(force: false);
    }

    private async Task LoadAsync(bool force)
    {
        _game = await Task.Run(() => AppState.Steam.Find(AppId));
        var listed = await AppState.List.GameAsync(AppId, force);
        var name = _game?.Name ?? listed?.Title ?? $"App {AppId}";
        ShowArt(name);
        FolderText.Text = _game?.InstallPath ?? "";
        FolderLink.Visibility = _game is null ? Visibility.Collapsed : Visibility.Visible;
        // Not installed: Install when the account owns it, else the store page to buy it. Whether it's
        // owned is known only with a Steam Web API key (Settings); without one, both buttons stay.
        var owned = _game is not null || Ownership.Owned?.Contains(AppId) != false;
        _canInstall = _game is null && Ownership.Owned?.Contains(AppId) == true;
        PlayText.Text = _game is not null ? "Play" : _canInstall ? "Install" : "Store Page";
        PlayIcon.Glyph = _game is not null ? "\uE768" : _canInstall ? "\uE896" : "\uE719";
        PlayButton.IsEnabled = _game is null || _game.FullyInstalled;
        LibraryButton.Visibility = owned ? Visibility.Visible : Visibility.Collapsed;

        List<InstalledPatch> records = _game is null ? [] : await Task.Run(() => Installer.Load(_game));
        var listedIds = (listed?.Patches ?? []).Select(p => p.Id).ToHashSet();
        _installed.Clear();
        foreach (var record in records)
            _installed.Add(new InstalledItem(record, Installer.Health(_game!, record), listedIds.Contains(record.Id)));
        InstalledHeader.Visibility = InstalledList.Visibility = _installed.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        _patches.Clear();
        foreach (var patch in listed?.Patches ?? [])
            _patches.Add(Describe(new PatchItem(patch), records.FirstOrDefault(r => r.Id == patch.Id)));
        NoPatches.Visibility = _patches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        Notice.IsOpen = true;
        if (_game is null) { Notice.Severity = InfoBarSeverity.Informational; Notice.Title = owned ? "Install the game in Steam to install its patches." : "Get the game on Steam and install it to install its patches."; }
        else if (!_game.FullyInstalled) { Notice.Severity = InfoBarSeverity.Warning; Notice.Title = "Steam is updating this game."; }
        else Notice.IsOpen = false;

        Watch(AppState.Jobs.GetValueOrDefault(AppId));
    }

    /// <summary>At most 1000 wide, centred in the page.</summary>
    private void OnScrollerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = Math.Min(1000, e.NewSize.Width);
        Body.Width = width;
        Body.Margin = new Thickness(Math.Floor((e.NewSize.Width - width) / 2), 0, 0, 0);
    }

    private bool _artShown;

    /// <summary>The hero banner with the game's logo, as in Steam's library; the name in text when either is missing.</summary>
    private void ShowArt(string name)
    {
        Title.Text = HeroTitle.Text = name;
        if (_artShown) return;
        _artShown = true;
        HeroBrush.ImageSource = Art.Image(AppId, ArtKind.Hero, decodeWidth: 2000, failed: () =>
        {
            Hero.Visibility = Visibility.Collapsed;
            Title.Visibility = Visibility.Visible;
        });
        Logo.Source = Art.Image(AppId, ArtKind.Logo, decodeWidth: 760, failed: () =>
        {
            Logo.Visibility = Visibility.Collapsed;
            HeroTitle.Visibility = Visibility.Visible;
        });
    }

    private PatchItem Describe(PatchItem item, InstalledPatch? installed)
    {
        var patch = item.Patch;
        var file = patch.Files.FirstOrDefault();
        var notes = new List<string>();
        if (patch.Branch is { } branch && branch != _game?.Branch) notes.Add($"Needs the “{branch}” beta");
        if (patch.Status == "dead") notes.Add("Link may be down");
        if (patch.Verified is { } verified) notes.Add($"Tested by {verified.By}");
        if (!string.IsNullOrWhiteSpace(patch.Notes)) notes.Add(patch.Notes!);
        item.Notes = string.Join(" · ", notes);
        item.NotesVisibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var isUpdate = installed is not null && installed.Fingerprint != patch.Fingerprint;
        item.PrimaryText = isUpdate ? "Update" : "Install";
        item.PrimaryVisibility = patch.IsDownloadable && (installed is null || isUpdate) ? Visibility.Visible : Visibility.Collapsed;
        var host = file?.ResolvedHost;
        item.FileVisibility = !patch.IsDownloadable && host != "steam" ? Visibility.Visible : Visibility.Collapsed;
        (item.LinkText, item.LinkVisibility) = host switch
        {
            "steam" when file!.Dlc is not null => ("View DLC", Visibility.Visible),
            "store" => (file!.Price is { } price ? $"Shop · {price}" : "Shop", Visibility.Visible),
            "page" => ("Open Page", Visibility.Visible),
            _ => ("", Visibility.Collapsed),
        };
        item.CanAct = _game is { FullyInstalled: true } && !AppState.Jobs.ContainsKey(AppId);
        return item;
    }

    // MARK: Jobs

    private void Watch(Job? job)
    {
        if (_watched is not null) _watched.Changed -= OnJobChanged;
        _watched = job;
        if (job is null) return;
        job.Changed += OnJobChanged;
        OnJobChanged(job);
    }

    private void OnJobChanged(Job job)
    {
        foreach (var item in _patches) item.Show(item.Patch.Id == job.Patch.Id ? job.State : null);
        foreach (var item in _patches) item.CanAct = false;
        foreach (var item in _installed) item.CanAct = false;
    }

    private async void OnJobFinished(uint appId, Patch patch, Exception? error)
    {
        if (appId != AppId) return;
        Watch(null);
        if (error is not null) await ShowErrorAsync("Couldn't Install Patch", error.Message);
        await LoadAsync(force: false);
    }

    private void StartInstall(Patch patch, IReadOnlyList<string>? files = null)
    {
        if (_game is null || AppState.Jobs.ContainsKey(AppId)) return;
        Watch(AppState.Start(patch, _game, files));
    }

    // MARK: Buttons

    private static T Item<T>(object sender) => (T)((FrameworkElement)sender).DataContext;

    private void OnInstall(object sender, RoutedEventArgs e) => StartInstall(Item<PatchItem>(sender).Patch);

    private void OnCancel(object sender, RoutedEventArgs e) => AppState.Jobs.GetValueOrDefault(AppId)?.Cancel.Cancel();

    private void OnReinstall(object sender, RoutedEventArgs e)
    {
        var id = Item<InstalledItem>(sender).Record.Id;
        if (_patches.FirstOrDefault(p => p.Patch.Id == id) is { } item) StartInstall(item.Patch);
    }

    private async void OnInstallFromFile(object sender, RoutedEventArgs e)
    {
        var patch = Item<PatchItem>(sender).Patch;
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.Downloads };
        foreach (var type in new[] { ".zip", ".7z", ".rar", ".exe", ".rpa", ".xp3", ".001" }) picker.FileTypeFilter.Add(type);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.Window));
        if (await picker.PickSingleFileAsync() is { } file) StartInstall(patch, (string[])[file.Path]);
    }

    private void OnOpenLink(object sender, RoutedEventArgs e)
    {
        var file = Item<PatchItem>(sender).Patch.Files.FirstOrDefault();
        if (file is null) return;
        AppState.Open(file.ResolvedHost == "steam" && file.Dlc is { } dlc ? $"steam://store/{dlc}" : file.Url);
    }

    private void OnOpenSource(object sender, RoutedEventArgs e) => AppState.Open(Item<PatchItem>(sender).Patch.Source.Page);

    private bool _canInstall;

    private void OnPlay(object sender, RoutedEventArgs e) =>
        AppState.Open(_game is not null ? $"steam://rungameid/{AppId}" : _canInstall ? $"steam://install/{AppId}" : $"steam://store/{AppId}");

    private void OnOpenSteam(object sender, RoutedEventArgs e) => AppState.Open($"steam://nav/games/details/{AppId}");

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        if (_game is not null) AppState.Open(_game.InstallPath);
    }

    private async void OnRemove(object sender, RoutedEventArgs e)
    {
        var item = Item<InstalledItem>(sender);
        if (_game is null) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"Remove {item.Name}?",
            Content = item.Record.Method == "installer"
                ? "Files the installer added are deleted. Files it changed are restored by Steam's Verify Integrity of Game Files."
                : "The game's original files are put back.",
            PrimaryButtonText = "Remove",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        try
        {
            var game = _game;
            var needsVerify = await Task.Run(() =>
            {
                var verify = Installer.Remove(item.Record.Id, game);
                PatchService.CleanDownloads(game, item.Record.Id);
                return verify;
            });
            if (needsVerify) AppState.Open($"steam://validate/{AppId}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            await ShowErrorAsync("Couldn't Remove Patch", error.Message);
        }
        await LoadAsync(force: false);
    }

    private async Task ShowErrorAsync(string title, string message)
    {
        if (XamlRoot is null) return;
        await new ContentDialog { XamlRoot = XamlRoot, Title = title, Content = message, CloseButtonText = "OK" }.ShowAsync();
    }
}
