using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using sWinShortcuts.Models;
using sWinShortcuts.Services;
using sWinShortcuts.Utilities;

namespace sWinShortcuts.ViewModels;

public sealed class SettingsViewModel(ILoggerService loggerService, IInputHookService inputHookService) : INotifyPropertyChanged
{
    private readonly ILoggerService _loggerService = loggerService;
    private readonly IInputHookService _inputHookService = inputHookService;
    private bool _startWithWindows;
    private bool _startAsAdmin;
    private bool _startMinimized;
    private bool _checkForUpdates;
    private bool _enableDebugLogging;
    private KeyChord _colorToggleKey;
    private KeyChord _rapidFireToggleKey;
    private KeyChord _crosshairOffsetToggleKey;
    private bool _hookWatchdogEnabled;
    private bool _advancedModeEnabled;
    private bool _isIniLoaded;
    private bool _isStartupLoaded;
    private bool _isSaving;

    // Whether the current process is elevated. Captured once per dialog (it cannot change while the dialog
    // is open). When false, the "Start as administrator" option is grayed out because a non-elevated user
    // cannot create or remove the HIGHEST scheduled task that option requires (schtasks returns Access
    // Denied). This is UI awareness only — it does NOT implement the deferred F-004/F-005 security tier.
    public bool IsRunningAsAdmin { get; set; } = Elevation.IsRunningAsAdmin();

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set
        {
            if (_startWithWindows != value)
            {
                _startWithWindows = value;
                if (!value)
                {
                    StartAsAdmin = false; // keep consistent
                }
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanChooseAdmin));
            }
        }
    }

    public bool StartAsAdmin
    {
        get => _startAsAdmin;
        set
        {
            // A non-admin process cannot manage the HIGHEST scheduled task. Hard-coerce the value off so a
            // stale saved setting (or a programmatic assignment) can never report a phantom enabled state
            // while the checkbox is grayed out and the option is unusable.
            if (!IsRunningAsAdmin)
            {
                value = false;
            }

            if (_startAsAdmin != value)
            {
                _startAsAdmin = value;
                OnPropertyChanged();
            }
        }
    }

    // Persists as [App] StartMinimized. On launch the main window hides to the tray when this is set, so
    // the app starts silently. This is an explicit, STICKY user preference: minimizing-to-tray or restoring
    // during a session does NOT change it (only this toggle does), so "start minimized" stays on until the
    // user turns it off here.
    public bool StartMinimized
    {
        get => _startMinimized;
        set
        {
            if (_startMinimized != value)
            {
                _startMinimized = value;
                OnPropertyChanged();
            }
        }
    }

    // Persisted as [App] CheckForUpdates by SettingsWindow on Save. Default OFF. MainWindow syncs
    // UpdateCheckService after the dialog closes (incl. firing one check on a false→true flip).
    public bool CheckForUpdates
    {
        get => _checkForUpdates;
        set
        {
            if (_checkForUpdates != value)
            {
                _checkForUpdates = value;
                OnPropertyChanged();
            }
        }
    }

    public bool EnableDebugLogging
    {
        get => _enableDebugLogging;
        set
        {
            if (_enableDebugLogging == value)
            {
                return;
            }

            _enableDebugLogging = value;
            if (value)
            {
                _loggerService.IsEnabled = true; // enable FIRST so the entry is not dropped
                _loggerService.Log("[Settings] Debug logging enabled via settings");
            }
            else
            {
                _loggerService.Log("[Settings] Debug logging disabled via settings"); // while still enabled
                _loggerService.IsEnabled = false;
            }

            OnPropertyChanged();
        }
    }

    // Applies hydration/cancel state without recording a user toggle.
    internal void SetEnableDebugLoggingProgrammatically(bool value)
    {
        _enableDebugLogging = value;
        _loggerService.IsEnabled = value;
        OnPropertyChanged(nameof(EnableDebugLogging));
    }

    // Logs before disabling or after enabling so the rollback entry survives.
    internal void RollBackEnableDebugLogging(bool baseline)
    {
        if (_enableDebugLogging == baseline)
        {
            return;
        }

        if (baseline)
        {
            SetEnableDebugLoggingProgrammatically(true); // enable first so the entry is recorded
            _loggerService.Log("[Settings] Debug logging re-enabled (settings dialog cancelled)");
        }
        else
        {
            _loggerService.Log("[Settings] Debug logging disabled (settings dialog cancelled)");
            SetEnableDebugLoggingProgrammatically(false);
        }
    }

    /// <summary>Capture-box rule shared by the three app toggle keys: None, or optional modifiers plus one key.</summary>
    public static Func<KeyChord, string?> ToggleKeyValidator { get; } = KeyBindingRules.AppToggle;

    /// <summary>
    /// The app-wide shortcut that flips the active profile between its Primary and Secondary color presets.
    /// The hook receives the update immediately; SettingsWindow persists it when the user saves.
    /// </summary>
    public KeyChord ColorToggleKey
    {
        get => _colorToggleKey;
        set
        {
            value = KeyInteropUtilities.NormalizeAppToggle(value);
            if (_colorToggleKey == value)
            {
                return;
            }

            _colorToggleKey = value;
            _inputHookService.SetColorToggleKey(value);
            OnPropertyChanged();
        }
    }

    public KeyChord RapidFireToggleKey
    {
        get => _rapidFireToggleKey;
        set
        {
            value = KeyInteropUtilities.NormalizeAppToggle(value);
            if (_rapidFireToggleKey == value)
            {
                return;
            }

            _rapidFireToggleKey = value;
            _inputHookService.SetRapidFireToggleKey(value);
            OnPropertyChanged();
        }
    }

    public KeyChord CrosshairOffsetToggleKey
    {
        get => _crosshairOffsetToggleKey;
        set
        {
            value = KeyInteropUtilities.NormalizeAppToggle(value);
            if (_crosshairOffsetToggleKey == value) return;

            _crosshairOffsetToggleKey = value;
            _inputHookService.SetCrosshairOffsetToggleKey(value);
            OnPropertyChanged();
        }
    }

    // Applies live, same pattern as EnableDebugLogging (the service reacts on its next watchdog
    // period); persistence happens on Save in SettingsWindow.
    public bool HookWatchdogEnabled
    {
        get => _hookWatchdogEnabled;
        set
        {
            if (_hookWatchdogEnabled != value)
            {
                _hookWatchdogEnabled = value;
                _inputHookService.HookWatchdogEnabled = value;
                OnPropertyChanged();
            }
        }
    }

    // Applies live to the service (same pattern as HookWatchdogEnabled); persistence happens on Save
    // in SettingsWindow. Turning it off makes the service release any held gated state immediately.
    public bool AdvancedModeEnabled
    {
        get => _advancedModeEnabled;
        set
        {
            if (_advancedModeEnabled != value)
            {
                _advancedModeEnabled = value;
                _inputHookService.AdvancedModeEnabled = value;
                OnPropertyChanged();
            }
        }
    }

    internal bool TryLoadIniState(string settingsPath, out string? error)
        => TryLoadIniState(() => IniDocument.Load(settingsPath), out error);

    internal bool TryLoadIniState(IniDocument document, out string? error)
        => TryLoadIniState(() => document, out error);

    private bool TryLoadIniState(Func<IniDocument> load, out string? error)
    {
        error = null;
        IsIniLoaded = false;
        try
        {
            // Read and parse one snapshot before any setter can change a live service.
            var ini = load();
            var enableDebugLogging = ini.GetValue("App", "EnableDebugLogging") == "true";
            var hookWatchdogEnabled = ini.GetValue("App", "HookWatchdog") != "false";
            // A missing upgrade preference keeps the value MainWindow already resolved.
            var advancedRaw = ini.GetValue("App", "AdvancedMode");
            var advancedModeEnabled = advancedRaw is null
                ? _inputHookService.AdvancedModeEnabled
                : advancedRaw == "true";
            var startMinimized = ini.GetValue("App", "StartMinimized") == "true";
            var checkForUpdates = ini.GetValue("App", "CheckForUpdates") == "true";
            var colorToggleKey = AppSettings.GetToggleKey(ini, AppSettings.ColorToggleKeyName);
            var rapidFireToggleKey = AppSettings.GetToggleKey(ini, AppSettings.RapidFireToggleKeyName);
            var crosshairOffsetToggleKey = AppSettings.GetToggleKey(ini, AppSettings.CrosshairOffsetToggleKeyName);

            SetEnableDebugLoggingProgrammatically(enableDebugLogging);
            HookWatchdogEnabled = hookWatchdogEnabled;
            AdvancedModeEnabled = advancedModeEnabled;
            StartMinimized = startMinimized;
            CheckForUpdates = checkForUpdates;
            ColorToggleKey = colorToggleKey;
            RapidFireToggleKey = rapidFireToggleKey;
            CrosshairOffsetToggleKey = crosshairOffsetToggleKey;
            // A fresh VM's default values may already match the file while the live services differ.
            _inputHookService.HookWatchdogEnabled = hookWatchdogEnabled;
            _inputHookService.AdvancedModeEnabled = advancedModeEnabled;
            _inputHookService.SetColorToggleKey(colorToggleKey);
            _inputHookService.SetRapidFireToggleKey(rapidFireToggleKey);
            _inputHookService.SetCrosshairOffsetToggleKey(crosshairOffsetToggleKey);
            IsIniLoaded = true;
            return true;
        }
        catch (Exception ex)
        {
            _loggerService.Log($"[Settings] Failed to load app settings; live settings unchanged: {ex.Message}");
            error = ex.Message;
            return false;
        }
    }

    public bool IsIniLoaded
    {
        get => _isIniLoaded;
        private set
        {
            if (_isIniLoaded != value)
            {
                _isIniLoaded = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanSave));
                OnPropertyChanged(nameof(CanEditSettings));
            }
        }
    }

    // Startup controls need a known Windows state and stay disabled during a save.
    public bool IsStartupLoaded
    {
        get => _isStartupLoaded;
        set
        {
            if (_isStartupLoaded != value)
            {
                _isStartupLoaded = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanEditStartup));
                OnPropertyChanged(nameof(CanChooseAdmin));
            }
        }
    }

    public bool IsSaving
    {
        get => _isSaving;
        set
        {
            if (_isSaving != value)
            {
                _isSaving = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanEditStartup));
                OnPropertyChanged(nameof(CanChooseAdmin));
                OnPropertyChanged(nameof(CanSave));
                OnPropertyChanged(nameof(CanEditSettings));
            }
        }
    }

    public bool CanEditStartup => IsStartupLoaded && !IsSaving;

    public bool CanEditSettings => IsIniLoaded && !IsSaving;

    public bool CanSave => CanEditSettings;

    public bool CanChooseAdmin => IsStartupLoaded && !IsSaving && StartWithWindows && IsRunningAsAdmin;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

