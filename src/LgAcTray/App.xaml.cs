// The app: a single instance, with no main window. Wires up the tray, the panel, the global
// shortcuts and the periodic state reads.
//
// Command line:
//   --demo              fake units (DemoApi), alongside a normal instance if there is one
//   --open              opens the panel at startup
//   --lang pt|en        the UI language for this run only (e.g. --demo --lang en)
//   --make-icon <path>  writes the app's .ico and exits (scripts/make-icon.ps1)
//   --tray              what "Start with Windows" passes; starts in the tray (the default)

using System.Threading;
using System.Windows;
using System.Windows.Threading;
using LgAcTray.Services;
using LgAcTray.UI;
using Microsoft.Win32;

namespace LgAcTray;

public partial class App : Application
{
    const string MutexName = "LgAcTray.Instance";
    const string ShowSignalName = "LgAcTray.Show";

    Mutex? _mutex;
    EventWaitHandle? _showSignal;
    AppConfig _config = null!;
    AcService _svc = null!;
    PanelWindow _panel = null!;
    TrayIcon _tray = null!;
    HotKeys _hotKeys = null!;
    DispatcherTimer _refreshTimer = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var iconArg = Array.IndexOf(e.Args, "--make-icon");
        if (iconArg >= 0 && iconArg + 1 < e.Args.Length)
        {
            IconRenderer.SaveIco(e.Args[iconArg + 1]);
            Shutdown();
            return;
        }

        var demo = e.Args.Contains("--demo");
        var suffix = demo ? ".Demo" : "";

        // A single instance: the second one asks the first to open the panel and exits.
        _mutex = new Mutex(true, MutexName + suffix, out var first);
        if (!first)
        {
            try { EventWaitHandle.OpenExisting(ShowSignalName + suffix).Set(); }
            catch (WaitHandleCannotBeOpenedException) { }
            Shutdown();
            return;
        }
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSignalName + suffix);
        ThreadPool.RegisterWaitForSingleObject(_showSignal, (_, _) => Dispatcher.BeginInvoke(() => _panel.Open(nearCursor: false)), null, Timeout.Infinite, false);

        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Error("unhandled error", ex.Exception);
            ex.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, ex) =>
        {
            Log.Error("task", ex.Exception);
            ex.SetObserved();
        };

        // The tray menu is Windows Forms: without this bridge, the WPF message loop skips the Forms
        // filters, and the menu neither opens its submenus nor closes when clicking outside.
        System.Windows.Forms.Integration.WindowsFormsHost.EnableWindowsFormsInterop();

        _config = AppConfig.Load();
        try { AutoStart.Fix(); }
        catch (Exception ex) { Log.Error("autostart", ex); }

        var langArg = Array.IndexOf(e.Args, "--lang");
        L.Current = L.FromConfig(langArg >= 0 && langArg + 1 < e.Args.Length ? e.Args[langArg + 1] : _config.Language);
        _svc = new AcService(_config, demo);
        _hotKeys = new HotKeys();
        _panel = NewPanel();
        _tray = new TrayIcon(_svc, settings => _panel.Open(nearCursor: false, settings), () => _panel.Toggle(nearCursor: true), Quit);

        _hotKeys.Pressed += OnShortcut;
        var failures = _hotKeys.Register(_config.Shortcuts);
        if (failures.Count > 0) _tray.ShowBalloon(string.Join("\n", failures), ok: false);

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(_config.RefreshIntervalSeconds) };
        _refreshTimer.Tick += (_, _) => _ = _svc.RefreshAsync();
        _refreshTimer.Start();
        SystemEvents.PowerModeChanged += (_, ev) =>
        {
            // After waking up, the network takes a moment to come back.
            if (ev.Mode == PowerModes.Resume)
                Dispatcher.BeginInvoke(async () =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(8));
                    await _svc.RefreshAsync();
                });
        };

        Log.Info(demo ? "started (demo)" : "started");
        _ = _svc.RefreshAsync(reloadList: true);
        if (!_svc.HasToken) _panel.Open(nearCursor: false, settings: true);
        else if (demo || e.Args.Contains("--open")) _panel.Open(nearCursor: false);
    }

    PanelWindow NewPanel() =>
        new(_svc, _config, new SettingsView(_svc, _config, _hotKeys.Register, OnLanguageChanged));

    /// <summary>
    /// The language changed in Settings: the panel (built in the old language) gives way to a new
    /// one, opened on the settings. The tray builds its menu each time it opens and only needs the
    /// new tooltip.
    /// </summary>
    void OnLanguageChanged()
    {
        var old = _panel;
        _panel = NewPanel();
        old.Close();
        _panel.Open(nearCursor: false, settings: true);
        _tray.Refresh();
        // The stored failures came in the old language: a new read rewrites them.
        _ = _svc.RefreshAsync();
    }

    async void OnShortcut(Shortcut s)
    {
        if (s.Action == ShortcutAction.Panel)
        {
            if (_panel.IsVisible) _panel.HidePanel();
            else _panel.Open(nearCursor: false);
            return;
        }
        var (text, ok) = await _svc.RunAsync(s.Action, s.Device);
        _tray.ShowBalloon(text, ok);
    }

    void Quit()
    {
        _refreshTimer.Stop();
        _hotKeys.Dispose();
        _tray.Dispose();
        _panel.Close();
        Log.Info("exited");
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _showSignal?.Dispose();
        if (_mutex is not null)
        {
            try { _mutex.ReleaseMutex(); }
            catch (ApplicationException) { }
            _mutex.Dispose();
        }
        base.OnExit(e);
    }
}
