// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using ShioriPatches.Core;

namespace ShioriPatches.App;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

/// <summary>A listed patch's card.</summary>
public sealed class PatchItem : Observable
{
    public PatchItem(Patch patch) => Patch = patch;

    public Patch Patch { get; }
    public string Name => Patch.Name;
    public string Summary => Format.Summary(Patch);
    public string Notes { get; set => Set(ref field, value); } = "";
    public Visibility NotesVisibility { get; set => Set(ref field, value); } = Visibility.Collapsed;

    public string PrimaryText { get; set => Set(ref field, value); } = "Install";
    public Visibility PrimaryVisibility { get; set => Set(ref field, value); }
    public bool CanAct { get; set => Set(ref field, value); } = true;
    public Visibility FileVisibility { get; set => Set(ref field, value); } = Visibility.Collapsed;
    public string LinkText { get; set => Set(ref field, value); } = "";
    public Visibility LinkVisibility { get; set => Set(ref field, value); } = Visibility.Collapsed;

    public Visibility ButtonsVisibility { get; set => Set(ref field, value); } = Visibility.Visible;
    public Visibility ProgressVisibility { get; set => Set(ref field, value); } = Visibility.Collapsed;
    public double ProgressValue { get; set => Set(ref field, value); }
    public bool ProgressIndeterminate { get; set => Set(ref field, value); }
    public string ProgressText { get; set => Set(ref field, value); } = "";

    public void Show(JobState? state)
    {
        ButtonsVisibility = state is null ? Visibility.Visible : Visibility.Collapsed;
        ProgressVisibility = state is null ? Visibility.Collapsed : Visibility.Visible;
        if (state is null) return;
        var (value, text) = Format.Progress(state);
        ProgressIndeterminate = value is null;
        ProgressValue = value ?? 0;
        ProgressText = text;
    }
}

/// <summary>An installed patch's row.</summary>
public sealed class InstalledItem(InstalledPatch record, PatchHealth health, bool listed) : Observable
{
    public InstalledPatch Record { get; } = record;
    public string Name => Record.Name ?? Record.Id;
    public string Status => health.ReplacedFiles > 0
        ? $"Steam replaced {health.ReplacedFiles} {(health.ReplacedFiles == 1 ? "file" : "files")}"
        : health.UpdatedSince
            ? "The game was updated since"
            : string.Join(" · ", new[] { Record.Version, Record.InstalledAt.ToLocalTime().ToString("d", CultureInfo.CurrentCulture) }.Where(s => !string.IsNullOrEmpty(s)));
    public Visibility ReinstallVisibility => (health.ReplacedFiles > 0 || health.UpdatedSince) && listed ? Visibility.Visible : Visibility.Collapsed;
    public bool CanAct { get; set => Set(ref field, value); } = true;
}

public static class Format
{
    private static readonly Dictionary<string, string> Kinds = new()
    {
        ["adult"] = "18+ Restoration", ["translation"] = "Translation", ["update"] = "Update",
        ["restoration"] = "Restoration", ["voice"] = "Voices", ["other"] = "Patch",
    };

    public static string Bytes(long? n)
    {
        if (n is not > 0) return "";
        string[] units = ["bytes", "KB", "MB", "GB"];
        double value = n.Value;
        var unit = 0;
        while (value >= 1000 && unit < units.Length - 1) { value /= 1000; unit++; }
        return $"{(value >= 100 || unit == 0 ? Math.Round(value).ToString(CultureInfo.CurrentCulture) : value.ToString("0.0", CultureInfo.CurrentCulture))} {units[unit]}";
    }

    public static string Summary(Patch patch)
    {
        var parts = new List<string> { Kinds.GetValueOrDefault(patch.Kind, "Patch"), patch.Official ? $"Official · {patch.By}" : patch.By };
        if (Bytes(patch.TotalSize) is { Length: > 0 } size) parts.Add(size);
        if (patch.Kind == "translation" && patch.Languages.Count > 0)
            parts.Add(string.Join(", ", patch.Languages.Select(Language)));
        return string.Join(" · ", parts);
    }

    private static string Language(string code)
    {
        try { return CultureInfo.GetCultureInfo(code).EnglishName; }
        catch (CultureNotFoundException) { return code; }
    }

    public static (double? Value, string Text) Progress(JobState state) => state switch
    {
        JobState.Downloading d => (d.Total > 0 ? d.Written * 100.0 / d.Total : null,
            "Downloading · " + (d.Parts > 1 ? $"Part {d.Part} of {d.Parts} · " : "") +
            (d.Total > 0 ? $"{Bytes(d.Written)} of {Bytes(d.Total)}" : Bytes(d.Written) is { Length: > 0 } w ? w : "Starting")),
        JobState.Checking => (null, "Checking"),
        JobState.Installing i => (i.Fraction * 100, "Installing"),
        JobState.RunningInstaller r => (null, $"Running {r.Name}"),
        _ => (null, ""),
    };
}
