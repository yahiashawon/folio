using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using PdfReader.App.Models;
using PdfReader.App.Services;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace PdfReader.App;

public partial class App : Application
{
    public static ThemePreference CurrentPreference { get; private set; } = ThemePreference.System;

    private Mutex? _instanceMutex;
    private bool _ownsInstanceMutex;
    private CancellationTokenSource? _pipeCts;

    public static bool IsDarkEffective =>
        CurrentPreference == ThemePreference.Dark ||
        (CurrentPreference == ThemePreference.System && IsSystemDark());

    private static bool IsSystemDark()
    {
        try
        {
            var t = ApplicationThemeManager.GetSystemTheme();
            return t == SystemTheme.Dark || t == SystemTheme.CapturedMotion || t == SystemTheme.Glow;
        }
        catch { return false; }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Single instance per signed-in user: a second launch hands its files to the running window and exits.
        string scope = CurrentUserScope();
        string mutexName = $"Local\\Folio.SingleInstance.{scope}";
        string pipeName = $"Folio.Ipc.{scope}";
        _instanceMutex = new Mutex(false, mutexName);
        try { _ownsInstanceMutex = _instanceMutex.WaitOne(0, false); }
        catch (AbandonedMutexException) { _ownsInstanceMutex = true; }
        if (!_ownsInstanceMutex)
        {
            if (ForwardToRunningInstance(e.Args, pipeName))
            {
                Shutdown(0);
                return;
            }
            // The running instance did not answer (for example it is stuck or closing); continue normally.
        }

        _pipeCts = new CancellationTokenSource();
        _ = RunPipeServerAsync(pipeName, _pipeCts.Token);

        AppState.Current.Load();
        CurrentPreference = Enum.TryParse<ThemePreference>(AppState.Current.Settings.Theme, true, out var tp)
            ? tp
            : ThemePreference.System;
        ApplyThemePreference(CurrentPreference, persist: false);

        DispatcherUnhandledException += OnUnhandledException;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
        if (e.Args.Length > 0)
            foreach (var arg in e.Args) window.QueueOpenPath(arg);
        else if (AppState.Current.Settings.ShowHintOnStart) window.ShowStartupHint();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        try { _pipeCts?.Cancel(); } catch { }
        if (_ownsInstanceMutex)
        {
            try { _instanceMutex?.ReleaseMutex(); } catch { }
            _ownsInstanceMutex = false;
        }
        _instanceMutex?.Dispose();
        _instanceMutex = null;
        base.OnExit(e);
    }

    // ------------------------------------------------------------------ single instance plumbing

    private static string CurrentUserScope()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (identity.User is { Value: { Length: > 0 } sid }) return sid;
        }
        catch { }
        var name = Environment.UserName;
        return string.IsNullOrWhiteSpace(name) ? "user" : name;
    }

    /// <summary>Sends this launch's arguments to the instance that already owns the mutex. False if it could not be reached.</summary>
    private static bool ForwardToRunningInstance(string[] args, string pipeName)
    {
        string payload = JsonSerializer.Serialize(args);
        for (int attempt = 0; attempt < 24; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out,
                    PipeOptions.CurrentUserOnly);
                // The mutex can be taken a moment before the pipe server is listening.
                client.Connect(250);
                using var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true };
                writer.WriteLine(payload);
                return true;
            }
            catch (TimeoutException) { Thread.Sleep(120); }
            catch (IOException) { Thread.Sleep(120); }
            catch (UnauthorizedAccessException) { Thread.Sleep(120); }
        }
        return false;
    }

    private async Task RunPipeServerAsync(string pipeName, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(pipeName, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                using var reader = new StreamReader(server, Encoding.UTF8);
                string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(line))
                {
                    string[]? paths = null;
                    try { paths = JsonSerializer.Deserialize<string[]>(line); } catch { }
                    if (paths is not null)
                    {
                        _ = Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (MainWindow is MainWindow w) w.ActivateFromExternalInstance(paths);
                        }));
                    }
                }
            }
            catch (OperationCanceledException) { break; }
            catch
            {
                // Never let a broken pipe kill the listener; rebuild the server after a short pause.
                try { await Task.Delay(200, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General && e.Category != UserPreferenceCategory.Color) return;
        if (CurrentPreference != ThemePreference.System) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (CurrentPreference == ThemePreference.System) ApplyThemePreference(ThemePreference.System, persist: false);
        }));
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(AppState.Current.DataDirectory);
            System.IO.File.AppendAllText(System.IO.Path.Combine(AppState.Current.DataDirectory, "error.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {e.Exception}\n\n");
        }
        catch { }
        try
        {
            System.Windows.MessageBox.Show("Folio ran into an unexpected problem:\n\n" + e.Exception.Message,
                "Folio", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
        }
        catch { }
        e.Handled = true;
    }

    /// <summary>Swaps the palette dictionary and asks WPF-UI to restyle the fluent chrome.</summary>
    public static void ApplyThemePreference(ThemePreference preference, bool persist = true)
    {
        CurrentPreference = preference;
        bool dark = preference == ThemePreference.Dark || (preference == ThemePreference.System && IsSystemDark());

        var merged = Current.Resources.MergedDictionaries;
        var dict = new ResourceDictionary
        {
            Source = new Uri(dark ? "Themes/Palette.Dark.xaml" : "Themes/Palette.Light.xaml", UriKind.Relative),
        };
        int index = -1;
        for (int i = 0; i < merged.Count; i++)
        {
            if (merged[i].Source?.OriginalString.Contains("Palette.", StringComparison.OrdinalIgnoreCase) == true) { index = i; break; }
        }
        if (index >= 0) merged[index] = dict; else merged.Add(dict);

        try
        {
            ApplicationThemeManager.Apply(dark ? ApplicationTheme.Dark : ApplicationTheme.Light, WindowBackdropType.Mica, false);
        }
        catch { }

        if (persist)
        {
            AppState.Current.Settings.Theme = preference.ToString();
            AppState.Current.Save();
        }
    }
}
