using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Windows.Input;
using sWinShortcuts.Interop;
using sWinShortcuts.Models;
using sWinShortcuts.Services;
using sWinShortcuts.Services.Input;
using Tests.Fakes;
using Xunit;
using MouseButton = sWinShortcuts.Models.MouseButton;

namespace Tests;

public sealed class MacroPlaybackTests
{
    [Fact]
    public void Playback_Wait_ReportsTimeLeftAndKeepsFinalElapsed()
    {
        using var service = Create(new RecordingInputSender(), out _,
            new MacroStep { Kind = MacroStepKind.Wait, DurationMs = 350 });
        var completedWait = new System.Collections.Concurrent.ConcurrentQueue<MacroSessionSnapshot>();
        service.MacroSessionChanged += (_, _) => completedWait.Enqueue(service.GetMacroSession());

        Press(service, 0x75);
        WaitUntil(() => service.GetMacroSession() is { SessionId: 1, Mode: MacroSessionMode.Idle, PlaybackCompleted: true });

        Assert.Contains(completedWait, session => session is { Mode: MacroSessionMode.Playing, RowCount: 1, RemainingWaitMs: > 0 and <= 350 });
        var completed = service.GetMacroSession();
        Assert.True(completed.Elapsed >= TimeSpan.FromMilliseconds(350));
        Assert.Null(completed.RemainingWaitMs);
        Assert.Equal(completed.Elapsed, service.GetMacroSession().Elapsed);
    }

    [Theory]
    [InlineData(MacroStepKind.WaitForColor, 0x112237, null)]
    [InlineData(MacroStepKind.WaitForColor, 0x112238, "timed out")]
    [InlineData(MacroStepKind.WaitForColor, null, "could not read")]
    [InlineData(MacroStepKind.WaitForColorMismatch, 0x112238, null)]
    [InlineData(MacroStepKind.WaitForColorMismatch, 0x112237, "differ from")]
    [InlineData(MacroStepKind.WaitForColorMismatch, null, "could not read")]
    public void Playback_WaitForColor_ContinuesOnlyWhenConditionIsMetAndReleasesHeldInput(MacroStepKind kind, int? pixel, string? failure)
    {
        var transport = FakeAutoRunTransport.MatchingForeground();
        var runtime = new InputRuntimeState(transport);
        runtime.SetRunning(true);
        runtime.SetAdvancedMode(true);
        var profile = new Profile { Name = "Game", Executable = "game.exe" };
        profile.Macros.IsEnabled = true;
        profile.Macros.Definitions = [new MacroDefinition
        {
            IsEnabled = true, ShortcutKey = Key.F6,
            Steps =
            [
                new() { Kind = MacroStepKind.KeyDown, Key = Key.A },
                new() { Kind = kind, X = -20, Y = 80, ColorRgb = 0x112233, ColorTolerance = 4, MaxWaitMs = 300 },
                new() { Kind = MacroStepKind.KeyUp, Key = Key.A },
                .. MacroPresses.Press(Key.B)
            ]
        }];
        runtime.SetActiveProfile(profile, 1);
        runtime.SetForegroundIdentity((IntPtr)100, 42, "game.exe", 1);
        var sender = new RecordingInputSender();
        var physical = new MacroPhysicalState();
        var logger = new NullLoggerService();
        using var executor = new InputExecutor(runtime, sender, logger, macroInputContext: physical);
        executor.Start();
        using var random = new ThreadLocal<Random>(() => new Random(1));
        var autoRun = new AutoRunStateMachine(runtime, executor, random, logger, transport);
        var firstPixel = kind == MacroStepKind.WaitForColor ? 0x112239 : 0x112237;
        var samples = 0;
        using var macros = new MacroStateMachine(runtime, executor, physical, autoRun, logger, () => { },
            action => { action(); return Task.CompletedTask; },
            monitors: () => [new Rectangle(-100, -100, 300, 300)],
            readScreenPixel: (x, y) =>
            {
                Assert.Equal((-20, 80), (x, y));
                return ++samples == 1 ? firstPixel : pixel;
            });
        macros.Rebuild(profile, null, 0, 0, 0);
        Assert.True(macros.HandleKey(0x75, true, physical.KeyState(0x75)));
        Assert.True(macros.HandleKey(0x75, false, physical.KeyState(0x75)));
        WaitUntil(() => macros.GetSession() is { SessionId: 1, Mode: MacroSessionMode.Idle } && !macros.IsBusy);

        Assert.True(samples >= 2);
        Assert.Equal(new[] { true, false }, sender.Transitions.Where(entry => entry.Key == Key.A).Select(entry => entry.IsDown));
        if (failure is null)
        {
            Assert.Null(macros.GetSession().FailureReason);
            Assert.Contains(sender.Transitions, entry => entry.Key == Key.B && entry.IsDown);
        }
        else
        {
            Assert.Contains("Step 2/", macros.GetSession().FailureReason);
            Assert.Contains(failure, macros.GetSession().FailureReason, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(sender.Transitions, entry => entry.Key == Key.B);
        }
    }

    [Fact]
    public void Playback_InputFails_RetainsFailingStepAfterCleanup()
    {
        var sender = new RecordingInputSender(failFirstDown: true);
        using var service = Create(sender, out _,
            [new MacroStep { Kind = MacroStepKind.Wait },
            .. MacroPresses.Press(Key.A)]);

        Press(service, 0x75);
        WaitUntil(() => service.GetMacroSession() is { SessionId: 1, Mode: MacroSessionMode.Idle });

        Assert.Equal("Step 2/4 (KeyDown): Macro input was refused or could not be inserted.",
            service.GetMacroSession().FailureReason);
    }

    [Theory]
    [InlineData(Key.LeftAlt, false, false)]
    [InlineData(Key.RightAlt, false, false)]
    [InlineData(Key.LeftAlt, true, false)]
    [InlineData(Key.RightAlt, true, false)]
    [InlineData(Key.LeftAlt, true, true)]
    [InlineData(Key.RightAlt, true, true)]
    public void Playback_PhysicalAltTakeover_PreservesAltMouseUntilPhysicalRelease(Key alt, bool macroActive, bool retireBeforeGesture)
    {
        var sender = new RecordingInputSender();
        using var service = Create(sender, out var profile,
            new MacroStep { Kind = MacroStepKind.KeyDown, Key = alt },
            new MacroStep { Kind = MacroStepKind.Wait, DurationMs = 30000 },
            new MacroStep { Kind = MacroStepKind.KeyUp, Key = alt });
        profile.AltMouse.IsEnabled = true;
        profile.AltMouse.Bindings[MouseButton.Left] = new MouseButtonBinding { TapKey = Key.B };
        service.ReconcileProfileSettings(profile, ProfileChangeKind.AltMouse);
        var vk = KeyInterop.VirtualKeyFromKey(alt);
        try
        {
            if (macroActive)
            {
                Press(service, 0x75);
                WaitUntil(() => sender.Transitions.Any(edge => edge.Key == alt && edge.IsDown));
            }
            Assert.False(service.DispatchDecodedKeyboardEvent(vk, true, false));
            service.SetWindowsKeyDownForTesting(vk, true);
            if (retireBeforeGesture)
            {
                Press(service, 0x7B);
                WaitUntil(() => service.GetMacroSession().Mode == MacroSessionMode.Idle);
            }
            Assert.True(service.DispatchDecodedMouseEvent(NativeMethods.WM_LBUTTONDOWN, 0));
            Assert.True(service.DispatchDecodedMouseEvent(NativeMethods.WM_LBUTTONUP, 0));
            WaitUntil(() => sender.Transitions.Any(edge => edge.Key == Key.B && !edge.IsDown));

            // Windows can still report the macro's own hold here; only the physical release counts.
            Assert.False(service.DispatchDecodedKeyboardEvent(vk, false, true));
            Assert.False(service.DispatchDecodedMouseEvent(NativeMethods.WM_LBUTTONDOWN, 0));
            Assert.False(service.DispatchDecodedMouseEvent(NativeMethods.WM_LBUTTONUP, 0));
        }
        finally
        {
            service.DispatchDecodedKeyboardEvent(vk, false, true);
            if (macroActive && service.GetMacroSession().Mode != MacroSessionMode.Idle)
            {
                Press(service, 0x7B);
                WaitUntil(() => service.GetMacroSession().Mode == MacroSessionMode.Idle);
            }
        }
    }

    [Theory]
    [InlineData(Key.LeftAlt)]
    [InlineData(Key.RightAlt)]
    public void Shortcut_ConsumedAlt_DoesNotActivateAltMouse(Key alt)
    {
        var sender = new RecordingInputSender();
        using var service = Create(sender, out var profile, MacroPresses.Press(Key.A));
        profile.Macros.Definitions = [profile.Macros.Definitions[0] with { ShortcutKey = alt }];
        profile.AltMouse.IsEnabled = true;
        profile.AltMouse.Bindings[MouseButton.Left] = new MouseButtonBinding { TapKey = Key.B };
        service.ReconcileProfileSettings(profile, ProfileChangeKind.Macros | ProfileChangeKind.AltMouse);
        var vk = KeyInterop.VirtualKeyFromKey(alt);
        Assert.True(service.DispatchDecodedKeyboardEvent(vk, true, false));
        Assert.False(service.DispatchDecodedMouseEvent(NativeMethods.WM_LBUTTONDOWN, 0));
        Assert.False(service.DispatchDecodedMouseEvent(NativeMethods.WM_LBUTTONUP, 0));
        Assert.True(service.DispatchDecodedKeyboardEvent(vk, false, true));
        WaitUntil(() => sender.Transitions.Any(edge => edge.Key == Key.A && !edge.IsDown));
        Assert.DoesNotContain(sender.Transitions, edge => edge.Key == Key.B);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Playback_PhysicalModifierOverlapsNativeDelivery_RestoresBeforeNextKey(bool overlapRestoration)
    {
        var sender = new RecordingInputSender();
        using var service = Create(sender, out _,
            [new MacroStep { Kind = MacroStepKind.KeyDown, Key = Key.LeftCtrl },
            .. MacroPresses.Press(Key.S),
            new MacroStep { Kind = MacroStepKind.KeyUp, Key = Key.LeftCtrl }]);
        var downCount = 0;
        sender.KeyResult = (key, down, _) =>
        {
            if (key == Key.LeftCtrl && down)
            {
                var attempt = Interlocked.Increment(ref downCount);
                if (attempt == 1 || (overlapRestoration && attempt == 2))
                {
                    Assert.False(service.DispatchDecodedKeyboardEvent(0xA2, true, false));
                    // The second overlap completes entirely inside restoration's native call.
                    if (attempt == 2) Assert.False(service.DispatchDecodedKeyboardEvent(0xA2, false, true));
                }
            }
            return true;
        };
        Press(service, 0x75);
        WaitUntil(() => service.GetMacroSession().Mode == MacroSessionMode.WaitingForPhysicalModifiers);
        Assert.False(service.DispatchDecodedKeyboardEvent(0xA2, false, true));
        WaitUntil(() => service.GetMacroSession().Mode == MacroSessionMode.Idle);
        var expected = overlapRestoration
            ? new[] { Key.LeftCtrl, Key.LeftCtrl, Key.LeftCtrl, Key.S }
            : new[] { Key.LeftCtrl, Key.LeftCtrl, Key.S };
        Assert.Equal(expected, sender.Transitions.Where(edge => edge.IsDown).Select(edge => edge.Key));
        Assert.Null(service.GetMacroSession().FailureReason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Playback_BusyShortcutStillHeld_DoesNotBlockSameKeyOutput(bool control)
    {
        var sender = new RecordingInputSender();
        using var service = Create(sender, out var profile,
            [.. MacroPresses.Press(Key.A),
            new MacroStep { Kind = MacroStepKind.Wait, DurationMs = 250 },
            .. MacroPresses.Press(Key.F6)]);
        if (control)
        {
            profile.Macros.Definitions = [profile.Macros.Definitions[0] with { ShortcutModifiers = ModifierKeys.Control }];
            service.ReconcileProfileSettings(profile, ProfileChangeKind.Macros);
            service.DispatchDecodedKeyboardEvent(0xA2, true, false);
        }
        Press(service, 0x75);
        if (control) service.DispatchDecodedKeyboardEvent(0xA2, false, true);
        WaitUntil(() => sender.Transitions.Any(x => x.Key == Key.A && !x.IsDown));
        var id = service.GetMacroSession().SessionId;
        if (control) service.DispatchDecodedKeyboardEvent(0xA2, true, false);
        Assert.True(service.DispatchDecodedKeyboardEvent(0x75, true, false));
        if (control) service.DispatchDecodedKeyboardEvent(0xA2, false, true);
        WaitUntil(() => service.GetMacroSession().SessionId == id && service.GetMacroSession().Mode == MacroSessionMode.Idle);
        Assert.Null(service.GetMacroSession().FailureReason);
        Assert.Single(sender.Transitions, x => x.Key == Key.F6 && x.IsDown);
        Assert.True(service.DispatchDecodedKeyboardEvent(0x75, false, true));
        Assert.Single(sender.Transitions, x => x.Key == Key.A && x.IsDown);
    }

    [Fact]
    public async Task Retirement_NativeDownInFlight_AwaitsAccountingAndRelease()
    {
        var sender = new RecordingInputSender(blockFirstDown: true);
        using var service = Create(sender, out _,
            new MacroStep { Kind = MacroStepKind.KeyDown, Key = Key.A },
            new MacroStep { Kind = MacroStepKind.Wait, DurationMs = 30000 },
            new MacroStep { Kind = MacroStepKind.KeyUp, Key = Key.A });
        Press(service, 0x75);
        Assert.True(sender.DownEntered.Wait(TimeSpan.FromSeconds(2)));
        var retirement = service.RetireMacroSessionAsync();
        Assert.False(retirement.IsCompleted);
        sender.ReleaseDown.Set();
        Assert.True(await retirement.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Single(sender.KeyReleases, x => x.Key == Key.A && x.MacroRelease);
    }

    [Fact]
    public async Task Playback_LongWait_DoesNotBlockUnrelatedExecutorRelease()
    {
        var sender = new RecordingInputSender();
        using var service = Create(sender, out _,
            new MacroStep { Kind = MacroStepKind.KeyDown, Key = Key.A },
            new MacroStep { Kind = MacroStepKind.Wait, DurationMs = 30000 },
            new MacroStep { Kind = MacroStepKind.KeyUp, Key = Key.A });
        Press(service, 0x75);
        WaitUntil(() => sender.Transitions.Any(x => x.Key == Key.A && x.IsDown));
        var executor = Executor(service);
        var down = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(executor.Enqueue(new InputCommand(Key.B, true, HoldOwner: InputHoldOwner.Combined, Completion: down)));
        Assert.True(await down.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        var up = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(executor.Enqueue(new InputCommand(Key.B, false, HoldOwner: InputHoldOwner.Combined, Completion: up)));
        Assert.True(await up.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.DoesNotContain(sender.Transitions, x => x.Key == Key.A && !x.IsDown);
        Press(service, 0x7B);
        WaitUntil(() => sender.Transitions.Any(x => x.Key == Key.A && !x.IsDown));
    }

    [Fact]
    public void Playback_BusyControlChord_DefersNewOutputAndDoesNotRestart()
    {
        var sender = new RecordingInputSender();
        using var service = Create(sender, out var profile,
            [new MacroStep { Kind = MacroStepKind.KeyDown, Key = Key.A },
            new MacroStep { Kind = MacroStepKind.Wait, DurationMs = 150 },
            new MacroStep { Kind = MacroStepKind.KeyUp, Key = Key.A },
            .. MacroPresses.Press(Key.B)]);
        profile.Macros.Definitions = [profile.Macros.Definitions[0] with { ShortcutModifiers = ModifierKeys.Control }];
        service.ReconcileProfileSettings(profile, ProfileChangeKind.Macros);
        Assert.False(service.DispatchDecodedKeyboardEvent(0xA2, true, false));
        Press(service, 0x75);
        Assert.False(service.DispatchDecodedKeyboardEvent(0xA2, false, true));
        WaitUntil(() => sender.Transitions.Any(x => x.Key == Key.A && x.IsDown));
        var id = service.GetMacroSession().SessionId;
        Assert.False(service.DispatchDecodedKeyboardEvent(0xA2, true, false));
        Press(service, 0x75);
        WaitUntil(() => sender.Transitions.Any(x => x.Key == Key.A && !x.IsDown));
        Assert.DoesNotContain(sender.Transitions, x => x.Key == Key.B && x.IsDown);
        Assert.Equal(id, service.GetMacroSession().SessionId);
        Assert.False(service.DispatchDecodedKeyboardEvent(0xA2, false, true));
        WaitUntil(() => sender.Transitions.Any(x => x.Key == Key.B && !x.IsDown));
        Assert.Single(sender.Transitions, x => x.Key == Key.A && x.IsDown);
    }

    [Fact]
    public void Playback_PhysicalModifierOverlap_RestoresIntendedModifierBeforeNextKey()
    {
        var sender = new RecordingInputSender();
        using var service = Create(sender, out var profile,
            [new MacroStep { Kind = MacroStepKind.KeyDown, Key = Key.LeftCtrl },
            new MacroStep { Kind = MacroStepKind.Wait, DurationMs = 150 },
            .. MacroPresses.Press(Key.S),
            new MacroStep { Kind = MacroStepKind.KeyUp, Key = Key.LeftCtrl }]);
        // Changed is raised on the worker right after each publish, so this reads every published value exactly.
        var published = new System.Collections.Concurrent.ConcurrentQueue<MacroSessionSnapshot>();
        service.MacroSessionChanged += (_, _) => published.Enqueue(service.GetMacroSession());
        Press(service, 0x75);
        WaitUntil(() => sender.Transitions.Any(x => x.Key == Key.LeftCtrl && x.IsDown));
        Assert.False(service.DispatchDecodedKeyboardEvent(0xA2, true, false));
        WaitUntil(() => service.GetMacroSession().Mode == MacroSessionMode.WaitingForPhysicalModifiers);
        Assert.DoesNotContain(sender.Transitions, x => x.Key == Key.S);
        Assert.False(service.DispatchDecodedKeyboardEvent(0xA2, false, true));
        WaitUntil(() => sender.Transitions.Any(x => x.Key == Key.S && !x.IsDown));
        var downs = sender.Transitions.Where(x => x.IsDown).Select(x => x.Key).ToArray();
        Assert.Equal(new[] { Key.LeftCtrl, Key.LeftCtrl, Key.S }, downs);
        // The pause keeps the Key down S row and resumes on it, and the session carries the running copy.
        var states = published.Select(snapshot => (snapshot.Mode, snapshot.RowCount)).ToList();
        var paused = states.IndexOf((MacroSessionMode.WaitingForPhysicalModifiers, 3));
        Assert.True(paused >= 0, string.Join(", ", states));
        Assert.Equal((MacroSessionMode.Playing, 3), states[paused + 1]);
        Assert.Equal(profile.Macros.Definitions[0].Id, published.ElementAt(paused).Definition?.Id);
    }

    [Fact]
    public void Playback_ForegroundChanges_ReleasesAndDoesNotResume()
    {
        var sender = new RecordingInputSender();
        using var service = Create(sender, out _,
            new MacroStep { Kind = MacroStepKind.KeyDown, Key = Key.A },
            new MacroStep { Kind = MacroStepKind.Wait, DurationMs = 30000 },
            new MacroStep { Kind = MacroStepKind.KeyUp, Key = Key.A });
        Press(service, 0x75);
        WaitUntil(() => sender.Transitions.Any(x => x.Key == Key.A && x.IsDown));
        service.SetForegroundIdentity((IntPtr)200, 43, "other.exe", 2);
        WaitUntil(() => sender.Transitions.Any(x => x.Key == Key.A && !x.IsDown));
        Assert.Single(sender.Transitions, x => x.Key == Key.A && x.IsDown);
    }

    [Fact]
    public void Shortcut_ToggleReassignmentAndRollback_UpdatesActivationAndConflict()
    {
        var sender = new RecordingInputSender();
        using var service = Create(sender, out var profile, MacroPresses.Press(Key.A));
        var id = profile.Macros.Definitions[0].Id;
        service.SetColorToggleKey(KeyChord.FromKey(Key.F6));
        Assert.NotNull(service.GetMacroShortcutError(profile, id));
        Assert.False(service.DispatchDecodedKeyboardEvent(0x75, true, false));
        Assert.False(service.DispatchDecodedKeyboardEvent(0x75, false, true));
        Assert.Empty(sender.Transitions);
        service.SetColorToggleKey(KeyChord.None);
        Assert.Null(service.GetMacroShortcutError(profile, id));
        Press(service, 0x75);
        WaitUntil(() => sender.Transitions.Any(x => x.Key == Key.A && !x.IsDown));
    }

    [Fact]
    public void Shortcut_CtrlAltShiftWin_FiresOnlyWithAllFourModifiers()
    {
        var sender = new RecordingInputSender();
        using var service = Create(sender, out var profile, MacroPresses.Press(Key.A));
        const ModifierKeys all = ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift | ModifierKeys.Windows;
        profile.Macros.Definitions = [profile.Macros.Definitions[0] with { ShortcutModifiers = all }];
        service.ReconcileProfileSettings(profile, ProfileChangeKind.Macros);
        int[] modifiers = [0xA2, 0xA4, 0xA0, 0x5B];

        // Three of four modifiers: no match, F6 passes through.
        foreach (var vk in modifiers[..3]) service.DispatchDecodedKeyboardEvent(vk, true, false);
        Assert.False(service.DispatchDecodedKeyboardEvent(0x75, true, false));
        Assert.False(service.DispatchDecodedKeyboardEvent(0x75, false, true));
        foreach (var vk in modifiers[..3]) service.DispatchDecodedKeyboardEvent(vk, false, true);
        Assert.Empty(sender.Transitions);

        foreach (var vk in modifiers) service.DispatchDecodedKeyboardEvent(vk, true, false);
        Press(service, 0x75);
        foreach (var vk in modifiers) service.DispatchDecodedKeyboardEvent(vk, false, true);
        WaitUntil(() => sender.Transitions.Any(x => x.Key == Key.A && !x.IsDown));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Shortcut_SidedCtrl_FiresOnlyWithThatSide(bool rightCtrl)
    {
        var sender = new RecordingInputSender();
        using var service = Create(sender, out var profile, MacroPresses.Press(Key.A));
        profile.Macros.Definitions = [profile.Macros.Definitions[0] with
        {
            ShortcutModifiers = ModifierKeys.Control,
            ShortcutRightModifiers = rightCtrl ? ModifierKeys.Control : ModifierKeys.None
        }];
        service.ReconcileProfileSettings(profile, ProfileChangeKind.Macros);
        var (held, other) = rightCtrl ? (0xA3, 0xA2) : (0xA2, 0xA3);

        // The other Ctrl: no match, F6 passes through.
        service.DispatchDecodedKeyboardEvent(other, true, false);
        Assert.False(service.DispatchDecodedKeyboardEvent(0x75, true, false));
        Assert.False(service.DispatchDecodedKeyboardEvent(0x75, false, true));
        service.DispatchDecodedKeyboardEvent(other, false, true);
        Assert.Empty(sender.Transitions);

        service.DispatchDecodedKeyboardEvent(held, true, false);
        Press(service, 0x75);
        service.DispatchDecodedKeyboardEvent(held, false, true);
        WaitUntil(() => sender.Transitions.Any(x => x.Key == Key.A && !x.IsDown));
    }

    [Theory]
    [InlineData(ModifierKeys.None, false)]
    [InlineData(ModifierKeys.Control, true)]
    public void GetShortcutError_SameKeyAndModifiers_ConflictsOnlyOnTheSameSides(ModifierKeys otherRight, bool conflicts)
    {
        var profile = new Profile { Name = "Game", Executable = "game.exe" };
        profile.Macros.IsEnabled = true;
        var macro = new MacroDefinition
        {
            IsEnabled = true, ShortcutKey = Key.F6, ShortcutModifiers = ModifierKeys.Control, ShortcutRightModifiers = ModifierKeys.Control
        };
        var other = macro with { Id = Guid.NewGuid(), ShortcutRightModifiers = otherRight };
        profile.Macros.Definitions = [macro, other];

        var error = MacroStateMachine.GetShortcutError(profile, macro.Id, null, 0, 0, 0);

        Assert.Equal(conflicts ? "Another enabled macro uses this shortcut." : null, error);
    }

    [Theory]
    [InlineData(ModifierKeys.None, ModifierKeys.Control, true)]
    [InlineData(ModifierKeys.Control, ModifierKeys.Control, true)]
    [InlineData(ModifierKeys.Control, ModifierKeys.Control | ModifierKeys.Shift, true)]
    [InlineData(ModifierKeys.Control | ModifierKeys.Shift, ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Windows, true)]
    [InlineData(ModifierKeys.Control | ModifierKeys.Shift, ModifierKeys.Control, false)]
    [InlineData(ModifierKeys.Control | ModifierKeys.Alt, ModifierKeys.Control | ModifierKeys.Shift, false)]
    [InlineData(ModifierKeys.Control, ModifierKeys.None, false)]
    public void GetShortcutError_AutoRunCombinedTrigger_ConflictsOnlyWhenMacroHoldsEveryAutoRunModifier(
        ModifierKeys autoRunModifiers, ModifierKeys macroModifiers, bool conflicts)
    {
        var profile = new Profile { Name = "Game", Executable = "game.exe" };
        profile.AutoRun.IsEnabled = true;
        profile.AutoRun.TriggerKey = Key.F6;
        profile.AutoRun.TriggerModifier = autoRunModifiers;
        profile.Macros.IsEnabled = true;
        var macro = new MacroDefinition { IsEnabled = true, ShortcutKey = Key.F6, ShortcutModifiers = macroModifiers };
        profile.Macros.Definitions = [macro];

        var error = MacroStateMachine.GetShortcutError(profile, macro.Id, null, 0, 0, 0);

        Assert.Equal(conflicts ? "Auto-Run uses this shortcut." : null, error);
    }

    [Theory]
    [InlineData(ModifierKeys.None, ModifierKeys.None, true)]
    [InlineData(ModifierKeys.Control, ModifierKeys.Control, true)]
    [InlineData(ModifierKeys.Control, ModifierKeys.None, false)]
    [InlineData(ModifierKeys.None, ModifierKeys.Control, false)]
    public void GetShortcutError_AutoRunSidedTrigger_ConflictsOnlyOnTheSameSide(
        ModifierKeys autoRunRight, ModifierKeys macroRight, bool conflicts)
    {
        var profile = new Profile { Name = "Game", Executable = "game.exe" };
        profile.AutoRun.IsEnabled = true;
        profile.AutoRun.TriggerKey = Key.F6;
        profile.AutoRun.TriggerModifier = ModifierKeys.Control;
        profile.AutoRun.TriggerRightModifiers = autoRunRight;
        profile.Macros.IsEnabled = true;
        var macro = new MacroDefinition
        {
            IsEnabled = true, ShortcutKey = Key.F6, ShortcutModifiers = ModifierKeys.Control, ShortcutRightModifiers = macroRight
        };
        profile.Macros.Definitions = [macro];

        var error = MacroStateMachine.GetShortcutError(profile, macro.Id, null, 0, 0, 0);

        Assert.Equal(conflicts ? "Auto-Run uses this shortcut." : null, error);
    }

    [Theory]
    [InlineData(ModifierKeys.None, ModifierKeys.None, ModifierKeys.Control, ModifierKeys.None, true)]
    [InlineData(ModifierKeys.Control, ModifierKeys.None, ModifierKeys.Control | ModifierKeys.Shift, ModifierKeys.None, true)]
    [InlineData(ModifierKeys.Control, ModifierKeys.Control, ModifierKeys.Control, ModifierKeys.Control, true)]
    [InlineData(ModifierKeys.Control, ModifierKeys.None, ModifierKeys.None, ModifierKeys.None, false)]
    [InlineData(ModifierKeys.Control | ModifierKeys.Shift, ModifierKeys.None, ModifierKeys.Control, ModifierKeys.None, false)]
    [InlineData(ModifierKeys.Control, ModifierKeys.Control, ModifierKeys.Control, ModifierKeys.None, false)]
    public void GetShortcutError_AppToggleChord_ConflictsOnlyWhenTheToggleFiresOnTheShortcut(
        ModifierKeys toggleModifiers, ModifierKeys toggleRight, ModifierKeys macroModifiers, ModifierKeys macroRight, bool conflicts)
    {
        var profile = new Profile { Name = "Game", Executable = "game.exe" };
        profile.Macros.IsEnabled = true;
        var macro = new MacroDefinition
        {
            IsEnabled = true, ShortcutKey = Key.F6, ShortcutModifiers = macroModifiers, ShortcutRightModifiers = macroRight
        };
        profile.Macros.Definitions = [macro];
        var toggle = sWinShortcuts.Utilities.KeyInteropUtilities.ToAppToggleCode(KeyChord.FromKey(Key.F6, toggleModifiers, toggleRight));
        var expected = conflicts ? "This key is assigned to an app-level toggle." : null;

        Assert.Equal(expected, MacroStateMachine.GetShortcutError(profile, macro.Id, null, toggle, 0, 0));
        Assert.Equal(expected, MacroStateMachine.GetShortcutError(profile, macro.Id, null, 0, toggle, 0));
        Assert.Equal(expected, MacroStateMachine.GetShortcutError(profile, macro.Id, null, 0, 0, toggle));
    }

    internal static InputHookService Create(RecordingInputSender sender, out Profile profile, params MacroStep[] steps)
    {
        var service = InputHookServiceTestExtensions.CreateWithFakeForeground(new NullLoggerService(), sender);
        service.StartInputExecutorForTesting();
        service.AdvancedModeEnabled = true;
        profile = new Profile { Name = "Game", Executable = "game.exe" };
        profile.Macros.IsEnabled = true;
        profile.Macros.Definitions = [new MacroDefinition { IsEnabled = true, ShortcutKey = Key.F6, Steps = steps }];
        service.ConfigureActiveProfileForTesting(profile, 1, false);
        service.ReconcileProfileSettings(profile, ProfileChangeKind.Macros);
        return service;
    }

    internal static void Press(InputHookService service, int vk)
    {
        Assert.True(service.DispatchDecodedKeyboardEvent(vk, true, false));
        Assert.True(service.DispatchDecodedKeyboardEvent(vk, false, true));
    }

    internal static void WaitUntil(Func<bool> condition)
    {
        Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(3)), "Macro did not reach the expected state.");
    }

    private static InputExecutor Executor(InputHookService service) => (InputExecutor)typeof(InputHookService)
        .GetField("_inputExecutor", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(service)!;
}
