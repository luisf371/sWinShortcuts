using System.IO;
using System.Reflection;
using System.Windows.Input;
using sWinShortcuts.Models;
using sWinShortcuts.Services;
using sWinShortcuts.Utilities;
using sWinShortcuts.ViewModels;
using Tests.Fakes;
using Xunit;

namespace Tests;

public sealed class SettingsViewModelTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CrosshairOffsetToggleKey_AssignmentAndHydration_NormalizesAndPublishes(bool hydrate)
    {
        var hook = new FakeInputHookService();
        var vm = new SettingsViewModel(new NullLoggerService(), hook);
        foreach (var (key, expected) in new[]
        {
            (Key.F13, Key.F13), (Key.ImeProcessed, Key.ImeProcessed),
            (Key.LeftCtrl, Key.None), (Key.System, Key.None), ((Key)9999, Key.None),
            (Key.None, Key.None)
        })
        {
            if (hydrate)
            {
                hook.SetCrosshairOffsetToggleKey(KeyChord.FromKey(Key.F9));
                var ini = new IniDocument();
                ini.SetValue("App", AppSettings.CrosshairOffsetToggleKeyName, key.ToString());
                Assert.True(vm.TryLoadIniState(ini, out var error));
                Assert.Null(error);
            }
            else
            {
                vm.CrosshairOffsetToggleKey = KeyChord.FromKey(Key.F9);
                vm.CrosshairOffsetToggleKey = KeyChord.FromKey(key);
            }

            Assert.Equal(KeyChord.FromKey(expected), vm.CrosshairOffsetToggleKey);
            Assert.Equal(KeyChord.FromKey(expected), hook.LastCrosshairOffsetToggleKey);
        }
    }

    [Fact]
    public void CrosshairOffsetToggleKey_CaptureSettings_ContainsCurrentAssignment()
    {
        var vm = new SettingsViewModel(new NullLoggerService(), new FakeInputHookService())
        {
            CrosshairOffsetToggleKey = KeyChord.FromKey(Key.F13, ModifierKeys.Control | ModifierKeys.Alt, ModifierKeys.Alt)
        };
        var snapshot = (IniDocument)typeof(sWinShortcuts.Views.SettingsWindow)
            .GetMethod("CaptureIniState", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [vm])!;

        Assert.Equal("F13", snapshot.GetValue("App", AppSettings.CrosshairOffsetToggleKeyName));
        Assert.Equal("Alt+Control", snapshot.GetValue("App", "CrosshairOffsetToggleModifiers"));
        Assert.Equal("Alt", snapshot.GetValue("App", "CrosshairOffsetToggleRightModifiers"));
        Assert.Equal("None", snapshot.GetValue("App", "ColorToggleModifiers"));
    }

    [Fact]
    public void ColorToggleKey_UpdatesHookImmediately_AndNoneClearsIt()
    {
        var inputHook = new FakeInputHookService();
        var viewModel = new SettingsViewModel(new NullLoggerService(), inputHook);

        viewModel.ColorToggleKey = KeyChord.FromKey(Key.F8);
        Assert.Equal(KeyChord.FromKey(Key.F8), inputHook.LastColorToggleKey);

        viewModel.ColorToggleKey = KeyChord.None;
        Assert.Equal(KeyChord.None, inputHook.LastColorToggleKey);
    }

    [Fact]
    public void RapidFireToggleKey_UpdatesHookImmediately_AndNoneClearsIt()
    {
        var inputHook = new FakeInputHookService();
        var viewModel = new SettingsViewModel(new NullLoggerService(), inputHook);

        viewModel.RapidFireToggleKey = KeyChord.FromKey(Key.F8);
        Assert.Equal(KeyChord.FromKey(Key.F8), inputHook.LastRapidFireToggleKey);

        viewModel.RapidFireToggleKey = KeyChord.None;
        Assert.Equal(KeyChord.None, inputHook.LastRapidFireToggleKey);
    }

    // The capture field's rule accepts exactly the keys both runtimes honor, with or without modifier prefixes, and
    // rejects a modifier as the key itself.
    [Fact]
    public void ToggleKeyValidator_AcceptsOnlyKeysAcceptedByBothRuntimes()
    {
        using var hook = new InputHookService(new NullLoggerService(), new RecordingInputSender());
        Assert.Null(SettingsViewModel.ToggleKeyValidator(KeyChord.None));
        Assert.Null(SettingsViewModel.ToggleKeyValidator(KeyChord.FromKey(Key.F8)));
        Assert.Null(SettingsViewModel.ToggleKeyValidator(
            KeyChord.FromKey(Key.F8, ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt | ModifierKeys.Windows, ModifierKeys.Shift)));
        Assert.Equal(KeyBindingRules.AppToggleModifierMessage,
            SettingsViewModel.ToggleKeyValidator(KeyChord.FromKey(Key.LeftShift, ModifierKeys.Control)));
        Assert.NotNull(SettingsViewModel.ToggleKeyValidator(
            KeyChord.FromTrigger(InputTrigger.FromMouseButton(sWinShortcuts.Models.MouseButton.Middle), ModifierKeys.Control)));
        foreach (var modifier in new[]
        {
            Key.LeftShift, Key.RightShift, Key.LeftCtrl, Key.RightCtrl, Key.LeftAlt, Key.RightAlt, Key.LWin, Key.RWin
        })
        {
            Assert.Equal(KeyBindingRules.AppToggleModifierMessage, SettingsViewModel.ToggleKeyValidator(KeyChord.FromKey(modifier)));
        }
        foreach (var modifier in new[] { Key.LeftShift, Key.RightShift, Key.LeftCtrl, Key.RightCtrl, Key.LeftAlt, Key.RightAlt })
        {
            Assert.Contains(modifier, KeyCatalog.GetCommonKeys());
        }
        foreach (var key in KeyCatalog.AssignableKeys.Where(key => SettingsViewModel.ToggleKeyValidator(KeyChord.FromKey(key)) is null))
        {
            hook.SetColorToggleKey(KeyChord.FromKey(key));
            hook.SetRapidFireToggleKey(KeyChord.FromKey(key));
            AssertRuntimeToggleKeys(hook, key);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ToggleKeys_AssignmentAndHydration_NormalizeUnsupportedKeys(bool hydrate)
    {
        using var hook = new InputHookService(new NullLoggerService(), new RecordingInputSender());
        foreach (var (key, expected) in new[]
        {
            (Key.LeftShift, Key.None), (Key.RightShift, Key.None),
            (Key.LeftCtrl, Key.None), (Key.RightCtrl, Key.None),
            (Key.LeftAlt, Key.None), (Key.RightAlt, Key.None),
            (Key.LWin, Key.None), (Key.RWin, Key.None),
            (Key.System, Key.None), (Key.DeadCharProcessed, Key.None),
            ((Key)9999, Key.None), (Key.None, Key.None),
            (Key.F8, Key.F8), (Key.F13, Key.F13), (Key.ImeProcessed, Key.ImeProcessed)
        })
        {
            hook.SetColorToggleKey(KeyChord.FromKey(Key.F9));
            hook.SetRapidFireToggleKey(KeyChord.FromKey(Key.F9));
            var vm = new SettingsViewModel(new NullLoggerService(), hook);
            if (hydrate)
            {
                var ini = new IniDocument();
                ini.SetValue("App", AppSettings.ColorToggleKeyName, key.ToString());
                ini.SetValue("App", AppSettings.RapidFireToggleKeyName, key.ToString());
                Assert.True(vm.TryLoadIniState(ini, out var error));
                Assert.Null(error);
            }
            else
            {
                vm.ColorToggleKey = KeyChord.FromKey(Key.F9);
                vm.RapidFireToggleKey = KeyChord.FromKey(Key.F9);
                vm.ColorToggleKey = KeyChord.FromKey(key);
                vm.RapidFireToggleKey = KeyChord.FromKey(key);
            }

            Assert.Equal(KeyChord.FromKey(expected), vm.ColorToggleKey);
            Assert.Equal(KeyChord.FromKey(expected), vm.RapidFireToggleKey);
            AssertRuntimeToggleKeys(hook, expected);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ToggleKeys_KeysOutsideTheOldList_AreAssignedAndNotifiedOnce(bool hydrate)
    {
        var vm = new SettingsViewModel(new NullLoggerService(), new FakeInputHookService());
        var notifications = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is { } name) notifications.Add(name);
        };

        if (hydrate)
        {
            var ini = new IniDocument();
            ini.SetValue("App", AppSettings.ColorToggleKeyName, "F13");
            ini.SetValue("App", AppSettings.RapidFireToggleKeyName, "ImeProcessed");
            Assert.True(vm.TryLoadIniState(ini, out var error));
            Assert.Null(error);
        }
        else
        {
            vm.ColorToggleKey = KeyChord.FromKey(Key.F13);
            vm.RapidFireToggleKey = KeyChord.FromKey(Key.ImeProcessed);
        }

        Assert.Equal(KeyChord.FromKey(Key.F13), vm.ColorToggleKey);
        Assert.Equal(KeyChord.FromKey(Key.ImeProcessed), vm.RapidFireToggleKey);
        Assert.Equal(1, notifications.Count(name => name == nameof(vm.ColorToggleKey)));
        Assert.Equal(1, notifications.Count(name => name == nameof(vm.RapidFireToggleKey)));

        notifications.Clear();
        vm.ColorToggleKey = KeyChord.FromKey(Key.LeftCtrl);
        vm.RapidFireToggleKey = KeyChord.FromKey(Key.System);
        Assert.Equal(KeyChord.None, vm.ColorToggleKey);
        Assert.Equal(KeyChord.None, vm.RapidFireToggleKey);
        Assert.Equal(new[] { nameof(vm.ColorToggleKey), nameof(vm.RapidFireToggleKey) },
            notifications.Where(name => name is nameof(vm.ColorToggleKey) or nameof(vm.RapidFireToggleKey)));
    }

    private static void AssertRuntimeToggleKeys(InputHookService hook, Key expected)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var rapidFire = typeof(InputHookService).GetField("_rapidFire", flags)!.GetValue(hook)!;
        Assert.Equal(KeyInterop.VirtualKeyFromKey(expected),
            typeof(InputHookService).GetField("_colorToggleCode", flags)!.GetValue(hook));
        Assert.Equal(KeyInterop.VirtualKeyFromKey(expected),
            rapidFire.GetType().GetField("_toggleVk", flags)!.GetValue(rapidFire));
    }

    [Fact]
    public void StartMinimized_RoundTripsAndNotifies()
    {
        var viewModel = new SettingsViewModel(new NullLoggerService(), new FakeInputHookService());
        Assert.False(viewModel.StartMinimized);

        var fired = 0;
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.StartMinimized)) fired++;
        };

        viewModel.StartMinimized = true;
        Assert.True(viewModel.StartMinimized);
        Assert.Equal(1, fired);

        // Setting the same value must not re-fire (avoids spurious autosave/etc. churn).
        viewModel.StartMinimized = true;
        Assert.Equal(1, fired);

        viewModel.StartMinimized = false;
        Assert.False(viewModel.StartMinimized);
        Assert.Equal(2, fired);
    }

    [Fact]
    public void CheckForUpdates_RoundTripsAndNotifies()
    {
        // Default OFF (card requirement): a fresh view model must report disabled.
        var viewModel = new SettingsViewModel(new NullLoggerService(), new FakeInputHookService());
        Assert.False(viewModel.CheckForUpdates);

        var fired = 0;
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.CheckForUpdates)) fired++;
        };

        viewModel.CheckForUpdates = true;
        Assert.True(viewModel.CheckForUpdates);
        Assert.Equal(1, fired);

        // Setting the same value must not re-fire.
        viewModel.CheckForUpdates = true;
        Assert.Equal(1, fired);

        viewModel.CheckForUpdates = false;
        Assert.False(viewModel.CheckForUpdates);
        Assert.Equal(2, fired);
    }

    [Fact]
    public void CanChooseAdmin_RequiresElevationEvenWhenStartupLoadedAndStartWithWindows()
    {
        var viewModel = new SettingsViewModel(new NullLoggerService(), new FakeInputHookService())
        {
            IsRunningAsAdmin = false,
            IsStartupLoaded = true,
            StartWithWindows = true
        };

        // Non-admin: the option is grayed out regardless of the other conditions.
        Assert.False(viewModel.CanChooseAdmin);

        // Elevating re-enables it.
        viewModel.IsRunningAsAdmin = true;
        Assert.True(viewModel.CanChooseAdmin);
    }

    [Fact]
    public void StartAsAdmin_CoercedOffWhenNonAdmin()
    {
        var viewModel = new SettingsViewModel(new NullLoggerService(), new FakeInputHookService())
        {
            IsRunningAsAdmin = false,
            IsStartupLoaded = true,
            StartWithWindows = true
        };

        // A non-admin process cannot manage the HIGHEST task; assigning true must NOT stick.
        viewModel.StartAsAdmin = true;
        Assert.False(viewModel.StartAsAdmin);

        // Elevating allows it again.
        viewModel.IsRunningAsAdmin = true;
        viewModel.StartAsAdmin = true;
        Assert.True(viewModel.StartAsAdmin);
    }

    [Fact]
    public void EnableDebugLogging_UserToggle_RecordsEntryWithLoggerStateOrdering()
    {
        var logger = new NullLoggerService();
        var viewModel = new SettingsViewModel(logger, new FakeInputHookService());

        // Enable: the logger is switched on BEFORE the entry is written (it would otherwise be
        // dropped by the logger's own gating — a recorded entry proves the ordering).
        viewModel.EnableDebugLogging = true;
        Assert.True(logger.IsEnabled);
        Assert.Single(logger.Messages, m => m == "[Settings] Debug logging enabled via settings");

        // Same-value reassignment records nothing.
        viewModel.EnableDebugLogging = true;
        Assert.Single(logger.Messages);

        // Disable: the entry is written while the logger is still enabled, then it goes off.
        viewModel.EnableDebugLogging = false;
        Assert.False(logger.IsEnabled);
        Assert.Equal("[Settings] Debug logging disabled via settings", logger.Messages[^1]);
    }

    [Fact]
    public void EnableDebugLogging_ProgrammaticApply_ChangesStateWithoutViaSettingsEntry()
    {
        var logger = new NullLoggerService { IsEnabled = true };
        var viewModel = new SettingsViewModel(logger, new FakeInputHookService());
        viewModel.EnableDebugLogging = true;
        logger.Messages.Clear();

        // INI hydration to a DIFFERING value: the live state flips with no "via settings" entry —
        // hydration is not a user toggle.
        viewModel.SetEnableDebugLoggingProgrammatically(false);
        Assert.False(viewModel.EnableDebugLogging);
        Assert.False(logger.IsEnabled);
        Assert.Empty(logger.Messages);

        viewModel.SetEnableDebugLoggingProgrammatically(true);
        Assert.True(viewModel.EnableDebugLogging);
        Assert.True(logger.IsEnabled);
        Assert.Empty(logger.Messages);
    }

    [Fact]
    public void RollBackEnableDebugLogging_RecordsRollbackWithCauseAndOrdering()
    {
        var logger = new NullLoggerService { IsEnabled = true };
        var viewModel = new SettingsViewModel(logger, new FakeInputHookService());
        viewModel.EnableDebugLogging = true;
        logger.Messages.Clear();

        // Baseline equal to the current value: nothing recorded, no state touched.
        viewModel.RollBackEnableDebugLogging(true);
        Assert.True(logger.IsEnabled);
        Assert.Empty(logger.Messages);

        // Roll back to disabled: the entry is written while the logger still holds the enabled
        // state being described.
        viewModel.RollBackEnableDebugLogging(false);
        Assert.False(viewModel.EnableDebugLogging);
        Assert.False(logger.IsEnabled);
        Assert.Single(logger.Messages, m => m == "[Settings] Debug logging disabled (settings dialog cancelled)");

        // Roll back to enabled: the logger is re-enabled FIRST so the entry is recorded.
        viewModel.RollBackEnableDebugLogging(true);
        Assert.True(viewModel.EnableDebugLogging);
        Assert.True(logger.IsEnabled);
        Assert.Single(logger.Messages, m => m == "[Settings] Debug logging re-enabled (settings dialog cancelled)");
    }

    [Fact]
    public void TryLoadIniState_ReadFails_PreservesLiveSettingsAndDisablesSave()
    {
        var path = Path.GetTempFileName();
        try
        {
            var logger = new NullLoggerService { IsEnabled = true };
            var hook = new FakeInputHookService { HookWatchdogEnabled = false };
            var vm = new SettingsViewModel(logger, hook)
            {
                ColorToggleKey = KeyChord.FromKey(Key.F8),
                RapidFireToggleKey = KeyChord.FromKey(Key.F9),
                IsStartupLoaded = true
            };
            using var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

            Assert.False(vm.TryLoadIniState(path, out var error));
            Assert.False(string.IsNullOrWhiteSpace(error));
            Assert.True(logger.IsEnabled);
            Assert.False(hook.HookWatchdogEnabled);
            Assert.Equal(KeyChord.FromKey(Key.F8), hook.LastColorToggleKey);
            Assert.Equal(KeyChord.FromKey(Key.F9), hook.LastRapidFireToggleKey);
            Assert.False(vm.IsIniLoaded);
            Assert.False(vm.CanSave);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TryLoadIniState_DirectoryPath_PreservesLiveSettingsAndDisablesSave()
    {
        var directory = Directory.CreateTempSubdirectory("sWinShortcuts-settings-");
        try
        {
            var logger = new NullLoggerService { IsEnabled = true };
            var hook = new FakeInputHookService { HookWatchdogEnabled = false };
            var vm = new SettingsViewModel(logger, hook)
            {
                ColorToggleKey = KeyChord.FromKey(Key.F8),
                RapidFireToggleKey = KeyChord.FromKey(Key.F9),
                IsStartupLoaded = true
            };

            Assert.False(vm.TryLoadIniState(directory.FullName, out var error));
            Assert.False(string.IsNullOrWhiteSpace(error));
            Assert.False(vm.IsIniLoaded);
            Assert.False(vm.CanSave);
            Assert.True(logger.IsEnabled);
            Assert.False(hook.HookWatchdogEnabled);
            Assert.Equal(KeyChord.FromKey(Key.F8), hook.LastColorToggleKey);
            Assert.Equal(KeyChord.FromKey(Key.F9), hook.LastRapidFireToggleKey);
        }
        finally
        {
            directory.Delete();
        }
    }

    [Fact]
    public void TryLoadIniState_DefaultValues_ReplaceDifferentLiveSettings()
    {
        var hook = new FakeInputHookService { HookWatchdogEnabled = true, AdvancedModeEnabled = true };
        hook.SetColorToggleKey(KeyChord.FromKey(Key.F8));
        hook.SetRapidFireToggleKey(KeyChord.FromKey(Key.F9));
        var vm = new SettingsViewModel(new NullLoggerService(), hook);
        var ini = new sWinShortcuts.Utilities.IniDocument();
        ini.SetValue("App", "HookWatchdog", "false");
        ini.SetValue("App", "AdvancedMode", "false");
        ini.SetValue("App", "ColorToggleKey", "None");
        ini.SetValue("App", "RapidFireToggleKey", "None");

        Assert.True(vm.TryLoadIniState(ini, out var error));

        Assert.Null(error);
        Assert.False(hook.HookWatchdogEnabled);
        Assert.False(vm.HookWatchdogEnabled);
        Assert.False(hook.AdvancedModeEnabled);
        Assert.False(vm.AdvancedModeEnabled);
        Assert.Equal(KeyChord.None, hook.LastColorToggleKey);
        Assert.Equal(KeyChord.None, vm.ColorToggleKey);
        Assert.Equal(KeyChord.None, hook.LastRapidFireToggleKey);
        Assert.Equal(KeyChord.None, vm.RapidFireToggleKey);
    }

    [Fact]
    public void TryLoadIniState_ReadSucceeds_AppliesCapturedSettingsWithoutUserToggleLog()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
                [App]
                EnableDebugLogging=true
                HookWatchdog=true
                AdvancedMode=true
                StartMinimized=true
                CheckForUpdates=true
                ColorToggleKey=F6
                ColorToggleModifiers=Control+Shift
                ColorToggleRightModifiers=Shift
                RapidFireToggleKey=F7
                """);
            var logger = new NullLoggerService();
            var hook = new FakeInputHookService { HookWatchdogEnabled = false };
            var vm = new SettingsViewModel(logger, hook) { IsStartupLoaded = true };

            Assert.True(vm.TryLoadIniState(path, out var error));

            Assert.Null(error);
            Assert.True(vm.IsIniLoaded);
            Assert.True(vm.CanSave);
            Assert.True(vm.EnableDebugLogging);
            Assert.True(logger.IsEnabled);
            Assert.True(vm.HookWatchdogEnabled);
            Assert.True(hook.HookWatchdogEnabled);
            Assert.True(vm.AdvancedModeEnabled);
            Assert.True(hook.AdvancedModeEnabled);
            Assert.True(vm.StartMinimized);
            Assert.True(vm.CheckForUpdates);
            var colorChord = KeyChord.FromKey(Key.F6, ModifierKeys.Control | ModifierKeys.Shift, ModifierKeys.Shift);
            Assert.Equal(colorChord, vm.ColorToggleKey);
            Assert.Equal(colorChord, hook.LastColorToggleKey);
            Assert.Equal(KeyChord.FromKey(Key.F7), hook.LastRapidFireToggleKey);
            Assert.Empty(logger.Messages);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TryLoadIniState_MissingFile_LoadsDefaultsAndKeepsLiveAdvancedMode(bool advancedMode)
    {
        var path = Path.Combine(Path.GetTempPath(), $"sWinShortcuts-settings-{Guid.NewGuid():N}.ini");
        var logger = new NullLoggerService { IsEnabled = true };
        var hook = new FakeInputHookService { AdvancedModeEnabled = advancedMode, HookWatchdogEnabled = false };
        var vm = new SettingsViewModel(logger, hook)
        {
            ColorToggleKey = KeyChord.FromKey(Key.F8),
            RapidFireToggleKey = KeyChord.FromKey(Key.F9),
            StartMinimized = true,
            CheckForUpdates = true
        };

        Assert.True(vm.TryLoadIniState(path, out var error));

        Assert.Null(error);
        Assert.True(vm.IsIniLoaded);
        Assert.True(vm.CanSave);
        Assert.False(logger.IsEnabled);
        Assert.True(hook.HookWatchdogEnabled);
        Assert.Equal(advancedMode, hook.AdvancedModeEnabled);
        Assert.Equal(advancedMode, vm.AdvancedModeEnabled);
        Assert.False(vm.StartMinimized);
        Assert.False(vm.CheckForUpdates);
        Assert.Equal(KeyChord.None, vm.ColorToggleKey);
        Assert.Equal(KeyChord.None, vm.RapidFireToggleKey);
        Assert.Equal(KeyChord.None, hook.LastColorToggleKey);
        Assert.Equal(KeyChord.None, hook.LastRapidFireToggleKey);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void TryLoadIniState_RetryAfterUnlock_EnablesSaveAndNotifiesReadiness()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "[App]\nColorToggleKey=F6\nRapidFireToggleKey=F7\n");
            var hook = new FakeInputHookService();
            var vm = new SettingsViewModel(new NullLoggerService(), hook) { IsStartupLoaded = true };
            var changed = new List<string?>();
            vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
            using (var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.False(vm.TryLoadIniState(path, out _));
                Assert.False(vm.CanSave);
            }

            Assert.True(vm.TryLoadIniState(path, out var error));

            Assert.Null(error);
            Assert.True(vm.IsIniLoaded);
            Assert.True(vm.CanSave);
            Assert.Equal(KeyChord.FromKey(Key.F6), hook.LastColorToggleKey);
            Assert.Equal(KeyChord.FromKey(Key.F7), hook.LastRapidFireToggleKey);
            Assert.Contains(nameof(SettingsViewModel.IsIniLoaded), changed);
            Assert.Contains(nameof(SettingsViewModel.CanSave), changed);

            changed.Clear();
            using var lockedAgain = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.False(vm.TryLoadIniState(path, out _));
            Assert.False(vm.CanSave);
            Assert.Equal(KeyChord.FromKey(Key.F6), hook.LastColorToggleKey);
            Assert.Equal(KeyChord.FromKey(Key.F7), hook.LastRapidFireToggleKey);
            Assert.Contains(nameof(SettingsViewModel.IsIniLoaded), changed);
            Assert.Contains(nameof(SettingsViewModel.CanSave), changed);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, false, true)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, false)]
    public void CanSave_RequiresIniReadiness_AndNoSaveInFlight(
        bool iniLoaded, bool startupLoaded, bool saving, bool expected)
    {
        var vm = new SettingsViewModel(new NullLoggerService(), new FakeInputHookService());
        if (iniLoaded)
        {
            var missingPath = Path.Combine(Path.GetTempPath(), $"sWinShortcuts-settings-{Guid.NewGuid():N}.ini");
            Assert.True(vm.TryLoadIniState(missingPath, out _));
        }
        vm.IsStartupLoaded = startupLoaded;
        vm.IsSaving = saving;

        Assert.Equal(expected, vm.CanSave);
    }

}
