using System;
using System.ComponentModel;
using System.Windows;
using sWinShortcuts.Models;
using sWinShortcuts.Services;
using sWinShortcuts.Utilities;
using sWinShortcuts.ViewModels;

namespace sWinShortcuts.Views;

public partial class SettingsWindow : Window
{
    private readonly IStartupService _startupService;
    private readonly IInputHookService _inputHookService;
    private readonly ILoggerService _logger;
    private readonly SettingsViewModel _vm;

    // Reuse the same INI storage path pattern used by MainWindow
    private readonly string _settingsPath;

    // F-016: the live-apply settings (debug logging, hook watchdog, advanced mode) are pushed to their
    // services by the VM setters as the user toggles them. Capture the state the dialog OPENED with so
    // Cancel / title-bar close / a failed Save can roll the SERVICES back — otherwise Cancel silently
    // leaves e.g. Advanced Mode disabled (which already released gated input state) or the watchdog off.
    private bool _baselineDebugLogging;
    private bool _baselineWatchdog;
    private KeyChord _baselineColorToggleKey;
    private KeyChord _baselineRapidFireToggleKey;
    private KeyChord _baselineCrosshairOffsetToggleKey;
    private bool _baselineAdvancedMode;
    private bool _baselineVmStartWithWindows;
    private bool _baselineVmStartAsAdmin;
    private bool _applied;
    private bool _closed;

    public SettingsWindow(IStartupService startupService, ILoggerService loggerService, IInputHookService inputHookService)
    {
        InitializeComponent();
        BuildLabel.Text = BuildInfo.Date.Length == 0
            ? $"Build {BuildInfo.Number}"
            : $"Build {BuildInfo.Number} — {BuildInfo.Date}";
        _startupService = startupService;
        _inputHookService = inputHookService;
        _logger = loggerService;
        _vm = new SettingsViewModel(loggerService, inputHookService);
        DataContext = _vm;

        _settingsPath = AppSettings.GetSettingsPath();

        // F-016: the startup checkbox state comes from schtasks (GetState), which can take seconds — load it
        // OFF the dispatcher after the window shows, so opening Settings can't stall the LL-hook thread.
        Loaded += OnLoadedAsync;
    }

    private async void OnLoadedAsync(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoadedAsync;
        try
        {
            var document = await AppSettings.LoadAsync(_settingsPath);
            if (_closed) return;
            if (_vm.TryLoadIniState(document, out _))
            {
                _baselineColorToggleKey = _vm.ColorToggleKey;
                _baselineRapidFireToggleKey = _vm.RapidFireToggleKey;
                _baselineCrosshairOffsetToggleKey = _vm.CrosshairOffsetToggleKey;
                _baselineDebugLogging = _vm.EnableDebugLogging;
                _baselineWatchdog = _vm.HookWatchdogEnabled;
                _baselineAdvancedMode = _vm.AdvancedModeEnabled;
            }
        }
        catch (Exception ex)
        {
            _logger.Log($"[Settings] Failed to load app settings: {ex.Message}");
        }
        if (_closed) return;

        if (!_vm.IsIniLoaded)
        {
            System.Windows.MessageBox.Show(this,
                "Could not read app settings. Settings have not been changed. Close and reopen Settings to try again.",
                "Settings",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        try
        {
            var state = await Task.Run(() => _startupService.GetState());
            if (_closed)
            {
                return;
            }

            _vm.StartWithWindows = state.StartWithWindows;
            _vm.StartAsAdmin = state.StartAsAdmin;
            // Capture the POST-COERCION VM values (a non-admin session hard-coerces StartAsAdmin to
            // false): this is exactly what an untouched dialog presents at Save time, so comparing
            // against it lets Save skip the schtasks apply entirely when startup was not edited.
            _baselineVmStartWithWindows = _vm.StartWithWindows;
            _baselineVmStartAsAdmin = _vm.StartAsAdmin;
            _vm.IsStartupLoaded = true;
        }
        catch (Exception ex)
        {
            // Recorded before the _closed early-return so the diagnostic exists even when the window
            // closed before the await resumed (the MessageBox below is skipped in that case).
            _logger.Log($"[Settings] Failed to read startup state: {ex.Message}");
            if (_closed)
            {
                return;
            }

            System.Windows.MessageBox.Show(this,
                $"Could not read the current startup settings: {ex.Message}\n\nYou can save other settings. Close and reopen Settings to retry startup options.",
                "Settings",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private static IniDocument CaptureIniState(SettingsViewModel vm)
    {
        var ini = new IniDocument();
        ini.SetValue("App", "StartMinimized", vm.StartMinimized ? "true" : "false");
        ini.SetValue("App", "EnableDebugLogging", vm.EnableDebugLogging ? "true" : "false");
        ini.SetValue("App", "HookWatchdog", vm.HookWatchdogEnabled ? "true" : "false");
        ini.SetValue("App", "AdvancedMode", vm.AdvancedModeEnabled ? "true" : "false");
        // Always a literal true/false: a null/whitespace value would REMOVE the key (IniDocument
        // SetValue treats it as a delete), resurrecting the absent-key default on reload.
        ini.SetValue("App", "CheckForUpdates", vm.CheckForUpdates ? "true" : "false");
        AppSettings.SetColorToggleKey(ini, vm.ColorToggleKey);
        AppSettings.SetRapidFireToggleKey(ini, vm.RapidFireToggleKey);
        AppSettings.SetCrosshairOffsetToggleKey(ini, vm.CrosshairOffsetToggleKey);
        return ini;
    }

    internal static async Task<(string? SaveError, string? StartupWarning)> SaveSettingsAsync(
        string settingsPath, IniDocument snapshot, IStartupService startupService, StartupState? requestedStartup)
    {
        try
        {
            await AppSettings.UpdateAsync(settingsPath, document =>
            {
                foreach (var entry in snapshot.GetSection("App"))
                {
                    document.SetValue("App", entry.Key, entry.Value);
                }
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return (ex.Message, null);
        }

        if (requestedStartup is null) return (null, null);

        try
        {
            var warning = await Task.Run(() => startupService.Apply(
                requestedStartup.StartWithWindows, requestedStartup.StartAsAdmin, out var error)
                ? null
                : error ?? "Unable to apply startup settings.").ConfigureAwait(false);
            return (null, warning);
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    // Startup options are OS state; only (re)apply them when the user actually changed one. An
    // unchanged save must not run schtasks at all — in a non-admin session with an existing elevated
    // HIGHEST task the unconditional apply always fails Access-Denied and shows a misleading "run as
    // administrator" warning for a save that never touched startup. The skip also means an unchanged
    // save no longer re-asserts startup state against external drift (e.g. the task edited in Task
    // Scheduler while the dialog was open); Apply itself keeps the Run key and the scheduled task
    // mutually exclusive whenever a change IS applied.
    internal static bool ShouldApplyStartup(
        bool startupLoaded,
        bool currentStartWithWindows,
        bool currentStartAsAdmin,
        bool baselineStartWithWindows,
        bool baselineStartAsAdmin) =>
        startupLoaded && (currentStartWithWindows != baselineStartWithWindows ||
                          currentStartAsAdmin != baselineStartAsAdmin);

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (!_vm.CanSave)
        {
            return;
        }

        _vm.IsSaving = true;
        try
        {
            var startWithWindows = _vm.StartWithWindows;
            var startAsAdmin = _vm.StartAsAdmin;
            var requestedStartup = ShouldApplyStartup(
                _vm.IsStartupLoaded, startWithWindows, startAsAdmin, _baselineVmStartWithWindows, _baselineVmStartAsAdmin)
                ? new StartupState(startWithWindows, startAsAdmin)
                : null;
            var (saveError, startupWarning) = await SaveSettingsAsync(
                _settingsPath, CaptureIniState(_vm), _startupService, requestedStartup);

            if (_closed) return;

            if (saveError is not null)
            {
                _logger.Log($"[Settings] Failed to save app settings: {saveError}");
                System.Windows.MessageBox.Show(this,
                    saveError,
                    "Settings",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return; // keep the dialog open; do NOT report success — user can retry or Cancel.
            }

            _applied = true; // committed — OnClosing must not roll back the live services.

            if (startupWarning is not null)
            {
                System.Windows.MessageBox.Show(this,
                    startupWarning + "\n\nYour other settings were saved.",
                    "Settings",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }

            DialogResult = true;
            Close();
        }
        finally
        {
            _vm.IsSaving = false;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel)
        {
            return; // close vetoed by another handler — keep the previewed state.
        }

        if (_vm.IsSaving && !_applied)
        {
            // F-016: an async Apply is in flight (and this isn't the completed-Save close). Don't close
            // mid-apply — the background schtasks Apply would otherwise keep mutating startup config after
            // the dialog is gone (codex #3). The window closes once the apply finishes.
            e.Cancel = true;
            return;
        }

        _closed = true; // an in-flight async Save/Load must not touch this window after it closes.

        // Closing before a successful save undoes the dialog's live previews.
        if (!_applied && _vm.IsIniLoaded)
        {
            RollBackLiveSettings();
        }
    }

    private void RollBackLiveSettings()
    {
        // The VM setters ARE the live-apply path, so reassigning the baseline reverts both the VM and the
        // underlying service (each setter no-ops if already equal). Debug logging rolls back through its
        // own non-user path so the rollback is logged with its actual cause, never "via settings".
        _vm.RollBackEnableDebugLogging(_baselineDebugLogging);
        _vm.HookWatchdogEnabled = _baselineWatchdog;
        _vm.AdvancedModeEnabled = _baselineAdvancedMode;
        _vm.ColorToggleKey = _baselineColorToggleKey;
        _vm.RapidFireToggleKey = _baselineRapidFireToggleKey;
        _vm.CrosshairOffsetToggleKey = _baselineCrosshairOffsetToggleKey;
    }
}
