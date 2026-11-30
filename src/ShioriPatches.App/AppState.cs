// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using ShioriPatches.Core;

namespace ShioriPatches.App;

/// <summary>One patch on its way: its state, and how to stop it. Lives while the user moves between pages.</summary>
public sealed class Job(uint appId, Patch patch)
{
    public uint AppId { get; } = appId;
    public Patch Patch { get; } = patch;
    public CancellationTokenSource Cancel { get; } = new();
    public JobState State { get; private set; } = new JobState.Downloading(0, patch.TotalSize ?? 0, 1, Math.Max(1, patch.Files.Count));
    public event Action<Job>? Changed;

    private long _lastReport;

    public void Report(JobState state)
    {
        State = state;
        // Downloads report every megabyte; the UI needs at most ten updates a second.
        var now = Stopwatch.GetTimestamp();
        if (state is JobState.Downloading && Stopwatch.GetElapsedTime(_lastReport, now) < TimeSpan.FromMilliseconds(100)) return;
        _lastReport = now;
        Changed?.Invoke(this);
    }
}

/// <summary>Everything the windows share: the list, Steam, and the installs under way.</summary>
public static class AppState
{
    public static readonly HttpClient Http = CreateHttp();
    public static readonly string DataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Shiori Patches");
    public static readonly PatchList List = new(Path.Combine(DataFolder, "patch-list"), Http);
    public static readonly PatchService Service = new(Http);
    public static readonly VndbScores Scores = new(Path.Combine(DataFolder, "patch-list"), Http);
    public static SteamLibrary Steam { get; } = new(SteamLibrary.FindRoot());
    public static readonly Dictionary<uint, Job> Jobs = [];

    /// <summary>Fires when a job finishes (the app id, and the error when it failed).</summary>
    public static event Action<uint, Patch, Exception?>? JobFinished;

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(Downloader.UserAgent);
        return http;
    }

    /// <summary>Starts installing; progress and the result arrive on the UI thread (the caller's).</summary>
    public static Job Start(Patch patch, InstalledGame game, IReadOnlyList<string>? localFiles = null)
    {
        var job = new Job(game.AppId, patch);
        Jobs[game.AppId] = job;
        var progress = new Progress<JobState>(job.Report);
        _ = RunAsync();
        return job;

        async Task RunAsync()
        {
            Exception? error = null;
            try { await Service.InstallAsync(patch, game, progress, job.Cancel.Token, localFiles); }
            catch (OperationCanceledException) { }
            catch (Exception e) { error = e; }
            Jobs.Remove(game.AppId);
            JobFinished?.Invoke(game.AppId, patch, job.Cancel.IsCancellationRequested ? null : error);
        }
    }

    public static void Open(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }
}
