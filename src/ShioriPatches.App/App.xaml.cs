// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using Microsoft.UI.Xaml;

namespace ShioriPatches.App;

public partial class App : Application
{
    public static MainWindow? Window { get; private set; }

    /// <summary>Unhandled errors are written here, so a crash can be reported.</summary>
    public static readonly string LogFile = Path.Combine(AppState.DataFolder, "error.log");

    public App()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log(e.ExceptionObject as Exception);
        UnhandledException += (_, e) => Log(e.Exception);
        // WinUI says only "XAML parsing failed" for a missing resource; these say which.
        DebugSettings.XamlResourceReferenceFailed += (_, e) => Log(new InvalidOperationException("XAML resource: " + e.Message));
        DebugSettings.BindingFailed += (_, e) => Log(new InvalidOperationException("Binding: " + e.Message));
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            Window = new MainWindow();
            Window.Activate();
        }
        catch (Exception e)
        {
            Log(e);
            throw;
        }
    }

    public static void Log(Exception? error)
    {
        if (error is null) return;
        try
        {
            Directory.CreateDirectory(AppState.DataFolder);
            File.AppendAllText(LogFile, $"{DateTime.Now:O}\n{error}\n\n");
        }
        catch (IOException) { }
    }
}
