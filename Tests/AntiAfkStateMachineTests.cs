using System.Diagnostics;
using System.Windows.Input;
using sWinShortcuts.Interop;
using sWinShortcuts.Models;
using sWinShortcuts.Services;
using sWinShortcuts.Services.Input;
using Tests.Fakes;
using Xunit;

namespace Tests;

public sealed class AntiAfkStateMachineTests
{
    [Fact]
    public void Tick_PostDenied_LogsAccessDeniedAndStopsRipple()
    {
        long timestamp = 0;
        uint tick = 0;
        var logger = new NullLoggerService { IsEnabled = true };
        var (machine, _, transport, _, profile, runtime) = CreateMachine(
            () => timestamp,
            () => tick,
            logger);
        using (machine)
        {
            machine.CaptureForegroundTarget(profile);
            DeactivateAndUnfocus(runtime, transport);
            transport.FailNextPost(error: 5);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;

            machine.Tick();

            Assert.Single(transport.Posts);
            Assert.Contains(
                "Anti-AFK background target captured: hwnd=0x64 pid=7",
                logger.Messages);
            Assert.Contains(
                "Anti-AFK background post failed: Win32 error 5 (access denied; run sWinShortcuts at the target's integrity level)",
                logger.Messages);

            transport.ProcessIds[(IntPtr)100] = 9;
            machine.Tick();

            Assert.Contains(
                "Anti-AFK background target invalid: hwnd=0x64 expected-pid=7",
                logger.Messages);
        }
    }

    [Fact]
    public void Tick_AtExactInterval_EnqueuesWasdSequence()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, queue, _, _, profile, _) = CreateMachine(() => timestamp, () => tick);
        using (machine)
        {
            machine.CaptureForegroundTarget(profile);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;

            machine.Tick();

            var command = Assert.Single(queue.Commands);
            Assert.Equal(InputCommandKind.Sequence, command.Kind);
            Assert.Equal(new[] { Key.W, Key.A, Key.S, Key.D }, command.Sequence!.Select(step => step.Key));
        }
    }

    [Fact]
    public void Tick_TickCountWrap_UsesUnsignedElapsedTime()
    {
        long timestamp = 0;
        uint tick = uint.MaxValue - 30_000;
        var (machine, queue, _, _, profile, _) = CreateMachine(() => timestamp, () => tick);
        using (machine)
        {
            machine.CaptureForegroundTarget(profile);
            timestamp = Stopwatch.Frequency * 60;
            tick = unchecked(tick + 60_000);

            machine.Tick();

            Assert.Single(queue.Commands);
        }
    }

    [Fact]
    public async Task Tick_WhileTickInFlight_DoesNotReenter()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, queue, transport, _, profile, _) = CreateMachine(() => timestamp, () => tick);
        using (machine)
        {
            machine.CaptureForegroundTarget(profile);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;
            transport.BlockForegroundReads = true;
            var first = Task.Run(machine.Tick);
            try
            {
                Assert.True(transport.ForegroundEntered.Wait(TimeSpan.FromSeconds(2)));

                machine.Tick();

                Assert.Equal(1, transport.ForegroundCallCount);
            }
            finally
            {
                transport.ReleaseForeground.Set();
                await first.WaitAsync(TimeSpan.FromSeconds(2));
            }

            Assert.Single(queue.Commands);
        }
    }

    [Fact]
    public async Task Tick_AutoRunActivatesBeforeFinalArbitration_DoesNotEnqueueSequence()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, queue, transport, autoRun, profile, _) = CreateMachine(() => timestamp, () => tick);
        using (machine)
        {
            machine.CaptureForegroundTarget(profile);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;
            profile.AutoRun.IsEnabled = true;
            profile.AutoRun.TriggerKey = Key.R;
            profile.AutoRun.TriggerModifier = ModifierKeys.None;
            transport.BlockForegroundReads = true;
            var antiAfkTick = Task.Run(machine.Tick);
            try
            {
                Assert.True(transport.ForegroundEntered.Wait(TimeSpan.FromSeconds(2)));
                Assert.True(ActivateAutoRun(autoRun, profile));
            }
            finally
            {
                transport.ReleaseForeground.Set();
                await antiAfkTick.WaitAsync(TimeSpan.FromSeconds(2));
            }

            Assert.DoesNotContain(queue.Commands, command => command.Kind == InputCommandKind.Sequence);
            autoRun.Release(includeBackground: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SequenceGuard_ContextChangesAfterFirstDown_ReleasesCurrentStepAndAbortsRest(bool releaseTarget)
    {
        long timestamp = 0;
        uint tick = 0;
        var profile = CreateProfile();
        var transport = CreateTransport();
        var runtime = new InputRuntimeState(transport);
        ConfigureRuntime(runtime, profile);
        var sender = new RecordingInputSender(blockFirstDown: true);
        var random = new ThreadLocal<Random>(() => new Random(1));
        var logger = new NullLoggerService();
        using var executor = new InputExecutor(runtime, sender, logger);
        var autoRun = new AutoRunStateMachine(runtime, executor, random, logger, transport);
        using var machine = new AntiAfkStateMachine(
            runtime,
            autoRun,
            random,
            logger,
            transport,
            () => timestamp,
            () => tick);
        machine.CaptureForegroundTarget(profile);
        executor.Start();

        try
        {
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;
            machine.Tick();
            Assert.True(sender.DownEntered.Wait(TimeSpan.FromSeconds(2)));

            if (releaseTarget) machine.ReleaseForegroundTarget();
            else runtime.SetForegroundIdentity((IntPtr)200, 9, profile.NormalizedExecutable, 2);
            sender.ReleaseDown.Set();
            Assert.True(SpinWait.SpinUntil(() => sender.Transitions.Count == 2, TimeSpan.FromSeconds(2)));

            runtime.SetRunning(false);
            Assert.True(executor.StopAndDrain());
            Assert.Equal(
                new[] { (Key.W, true), (Key.W, false) },
                sender.Transitions.Select(item => (item.Key, item.IsDown)).ToArray());
        }
        finally
        {
            sender.ReleaseDown.Set();
            runtime.SetRunning(false);
            executor.StopAndDrain();
        }
    }

    // ==================== Background posting ====================

    [Fact]
    public void Tick_ProfileDeactivated_PostsWasdDirectlyToGameWindow()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, queue, transport, _, profile, runtime) = CreateMachine(() => timestamp, () => tick);
        using (machine)
        {
            machine.CaptureForegroundTarget(profile);
            DeactivateAndUnfocus(runtime, transport);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;

            machine.Tick();

            // W/A/S/D DOWN+UP pairs posted to the captured game window — never SendInput.
            AssertWasdRipple(transport.Posts.ToArray(), expectedWindow: (IntPtr)100);
            Assert.Empty(queue.Commands);
        }
    }

    [Fact]
    public void Tick_BackgroundTarget_SameProcessChildExists_PostsToChildWindow()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, _, transport, _, profile, runtime) = CreateMachine(() => timestamp, () => tick);
        using (machine)
        {
            transport.ChildWindow = (IntPtr)101;
            transport.ProcessIds[transport.ChildWindow] = 7;
            machine.CaptureForegroundTarget(profile);
            DeactivateAndUnfocus(runtime, transport);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;

            machine.Tick();

            AssertWasdRipple(transport.Posts.ToArray(), expectedWindow: transport.ChildWindow);
        }
    }

    [Fact]
    public void Tick_KeyInFocusedGame_DoesNotTap()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, queue, transport, _, profile, _) = CreateMachine(() => timestamp, () => tick);
        using (machine)
        {
            machine.CaptureForegroundTarget(profile);
            machine.NotePhysicalKeyboardActivity(Stopwatch.Frequency * 50, 0x57, 0);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;

            machine.Tick();

            Assert.Empty(transport.Posts);
            Assert.Empty(queue.Commands);
        }
    }

    [Fact]
    public void Tick_TypingInOtherApps_DoesNotDelayRipple()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, queue, transport, _, profile, runtime) = CreateMachine(() => timestamp, () => tick);
        using (machine)
        {
            machine.CaptureForegroundTarget(profile);
            timestamp = Stopwatch.Frequency * 45;
            tick = 45_000;
            SwitchToBrowser(runtime, transport);
            machine.NotePhysicalKeyboardActivity(Stopwatch.Frequency * 59, 0x41, 0);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;

            machine.Tick();

            AssertWasdRipple(transport.Posts.ToArray(), expectedWindow: (IntPtr)100);
            Assert.Empty(queue.Commands);
        }
    }

    [Fact]
    public void Tick_AltTabAway_KeepsGameIdleTime()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, queue, transport, _, profile, runtime) = CreateMachine(() => timestamp, () => tick);
        using (machine)
        {
            machine.CaptureForegroundTarget(profile);
            timestamp = Stopwatch.Frequency * 40;
            tick = 40_000;
            machine.NotePhysicalKeyboardActivity(timestamp, 0xA4, 0);
            machine.NotePhysicalKeyboardActivity(timestamp, 0x10, (uint)NativeMethods.KbdLlFlags.LLKHF_ALTDOWN);
            machine.NotePhysicalKeyboardActivity(timestamp, 0x09, (uint)NativeMethods.KbdLlFlags.LLKHF_ALTDOWN);
            machine.NotePhysicalKeyboardActivity(timestamp, 0x09, (uint)NativeMethods.KbdLlFlags.LLKHF_UP);
            machine.NotePhysicalKeyboardActivity(timestamp, 0x5B, 0);
            SwitchToBrowser(runtime, transport);

            timestamp = Stopwatch.Frequency * 59;
            tick = 59_000;
            machine.Tick();
            Assert.Empty(transport.Posts);
            Assert.Empty(queue.Commands);

            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;
            machine.Tick();
            AssertWasdRipple(transport.Posts.ToArray(), expectedWindow: (IntPtr)100);
        }
    }

    [Fact]
    public void Tick_NewGameSession_StartsFreshIdle_SameSessionKeepsIt()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, queue, transport, _, profileA, runtime) = CreateMachine(() => timestamp, () => tick);
        var profileB = CreateOtherProfile();
        using (machine)
        {
            timestamp = Stopwatch.Frequency * 120;
            tick = 120_000;
            machine.CaptureForegroundTarget(profileA);
            machine.Tick();
            Assert.Empty(queue.Commands);

            timestamp = Stopwatch.Frequency * 160;
            tick = 160_000;
            SwitchToBrowser(runtime, transport);

            // Same process, so the idle time carries on.
            timestamp = Stopwatch.Frequency * 170;
            tick = 170_000;
            transport.ForegroundWindow = (IntPtr)100;
            runtime.SetForegroundIdentity((IntPtr)100, 7, profileA.NormalizedExecutable, 3);
            runtime.SetActiveProfile(profileA, 3);
            machine.CaptureForegroundTarget(profileA);

            timestamp = Stopwatch.Frequency * 180;
            tick = 180_000;
            machine.Tick();
            Assert.Single(queue.Commands);

            // A new process starts a fresh idle timer.
            timestamp = Stopwatch.Frequency * 250;
            tick = 250_000;
            transport.ProcessIds[(IntPtr)200] = 9;
            transport.ForegroundWindow = (IntPtr)200;
            runtime.SetForegroundIdentity((IntPtr)200, 9, profileB.NormalizedExecutable, 4);
            runtime.SetActiveProfile(profileB, 4);
            machine.CaptureForegroundTarget(profileB);
            machine.Tick();
            Assert.Single(queue.Commands);

            timestamp = Stopwatch.Frequency * 310;
            tick = 310_000;
            machine.Tick();
            Assert.Equal(2, queue.Commands.Count);
            Assert.Empty(transport.Posts);
        }
    }

    [Fact]
    public void Tick_ReleaseOwnedByRemovedProfile_StopsBackgroundPosting()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, _, transport, _, profile, runtime) = CreateMachine(() => timestamp, () => tick);
        using (machine)
        {
            machine.CaptureForegroundTarget(profile);
            DeactivateAndUnfocus(runtime, transport);
            // What the hard-deactivation branch now does for a removed active profile.
            machine.ReleaseOwnedBy(profile);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;

            machine.Tick();
            machine.Tick();

            Assert.Empty(transport.Posts);
        }
    }

    [Fact]
    public void Tick_BackgroundTargetPidMismatch_ClearsTarget_UntilRecaptured()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, _, transport, _, profile, runtime) = CreateMachine(() => timestamp, () => tick);
        using (machine)
        {
            machine.CaptureForegroundTarget(profile);
            DeactivateAndUnfocus(runtime, transport);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;

            // HWND reused by another process: PID revalidation fails before the first DOWN.
            transport.ProcessIds[(IntPtr)100] = 9;
            machine.Tick();
            Assert.Empty(transport.Posts);

            // The target was cleared: reactivating the profile alone does not bring posting back.
            runtime.SetActiveProfileReference(profile);
            machine.Tick();
            Assert.Empty(transport.Posts);

            // A fresh activation capture restores it.
            transport.ProcessIds[(IntPtr)100] = 7;
            machine.CaptureForegroundTarget(profile);
            runtime.SetActiveProfileReference(null);
            machine.Tick();
            Assert.Empty(transport.Posts);

            timestamp = Stopwatch.Frequency * 120;
            tick = 120_000;
            machine.Tick();
            AssertWasdRipple(transport.Posts.ToArray(), expectedWindow: (IntPtr)100);
        }
    }

    [Fact]
    public void Tick_AutoRunActive_BackgroundTarget_DoesNotPost()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, _, transport, autoRun, profile, runtime) = CreateMachine(() => timestamp, () => tick);
        using (machine)
        {
            machine.CaptureForegroundTarget(profile);
            DeactivateAndUnfocus(runtime, transport);
            autoRun.ConfigureForegroundForTesting(profile, sprintInjected: false, sprintKey: Key.None);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;

            machine.Tick();

            Assert.Empty(transport.Posts);
        }
    }

    [Fact]
    public async Task Tick_BackgroundTargetReusedMidSequence_DoesNotReleaseIntoAnotherProcess()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, _, transport, _, profile, runtime) = CreateMachine(() => timestamp, () => tick);
        using (machine)
        {
            machine.CaptureForegroundTarget(profile);
            DeactivateAndUnfocus(runtime, transport);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;

            var posts = await RunRippleUntilFirstDownThen(
                machine,
                transport,
                () => transport.ProcessIds[(IntPtr)100] = 9);

            Assert.Single(posts);
            Assert.Equal((IntPtr)100, posts[0].Window);
            Assert.Equal((uint)NativeMethods.WM_KEYDOWN, posts[0].Message);
            Assert.Equal(KeyInterop.VirtualKeyFromKey(Key.W), posts[0].VirtualKey);
            // The original process no longer owns this HWND, so neither UP nor later DOWNs
            // may be delivered to its replacement. Feature cancellation alone still pairs UP.
        }
    }

    [Fact]
    public async Task Tick_DisabledMidRipple_PairsStartedKeyAbortsRestAndReleasesTapLatch()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, queue, transport, autoRun, profile, runtime) = CreateMachine(() => timestamp, () => tick);
        using (machine)
        {
            machine.CaptureForegroundTarget(profile);
            DeactivateAndUnfocus(runtime, transport);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;

            var posts = await RunRippleUntilFirstDownThen(
                machine,
                transport,
                () => profile.AntiAfk.IsEnabled = false);

            Assert.Equal(2, posts.Length);
            Assert.Equal((uint)NativeMethods.WM_KEYDOWN, posts[0].Message);
            Assert.Equal((uint)NativeMethods.WM_KEYUP, posts[1].Message);

            // The tap latch was released on every path: Auto-Run can activate afterwards.
            runtime.SetActiveProfileReference(profile);
            transport.ForegroundWindow = (IntPtr)100;
            profile.AutoRun.IsEnabled = true;
            profile.AutoRun.TriggerKey = Key.R;
            profile.AutoRun.TriggerModifier = ModifierKeys.None;
            Assert.True(ActivateAutoRun(autoRun, profile));
            autoRun.Release(includeBackground: true);
            Assert.DoesNotContain(queue.Commands, c => c.Kind == InputCommandKind.Sequence);
        }
    }

    [Fact]
    public async Task Tick_OwnerSupersededMidRipple_PairsStartedKeyAndAbortsRest()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, _, transport, _, profile, runtime) = CreateMachine(() => timestamp, () => tick);
        var other = CreateOtherProfile();
        using (machine)
        {
            machine.CaptureForegroundTarget(profile);
            DeactivateAndUnfocus(runtime, transport);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;

            // Another game profile becomes active mid-ripple: the per-step ownership veto fires
            // even though the retained target itself was never replaced.
            var posts = await RunRippleUntilFirstDownThen(
                machine,
                transport,
                () => runtime.SetActiveProfileReference(other));

            Assert.Equal(2, posts.Length);
            Assert.Equal((uint)NativeMethods.WM_KEYDOWN, posts[0].Message);
            Assert.Equal((uint)NativeMethods.WM_KEYUP, posts[1].Message);
        }
    }

    [Fact]
    public async Task Tick_GameRefocusedMidRipple_PairsStartedKeyAndAbortsRest()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, _, transport, _, profile, runtime) = CreateMachine(() => timestamp, () => tick);
        using (machine)
        {
            machine.CaptureForegroundTarget(profile);
            DeactivateAndUnfocus(runtime, transport);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;

            var posts = await RunRippleUntilFirstDownThen(
                machine,
                transport,
                () =>
                {
                    runtime.SetActiveProfileReference(profile);
                    transport.ForegroundWindow = (IntPtr)100;
                });

            Assert.Equal(2, posts.Length);
            Assert.Equal((uint)NativeMethods.WM_KEYDOWN, posts[0].Message);
            Assert.Equal((uint)NativeMethods.WM_KEYUP, posts[1].Message);
        }
    }

    [Fact]
    public async Task Tick_DisabledDuringFinalTargetValidation_DoesNotPost()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, _, transport, _, profile, runtime) = CreateMachine(
            () => timestamp,
            () => tick);
        using (machine)
        {
            machine.CaptureForegroundTarget(profile);
            DeactivateAndUnfocus(runtime, transport);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;
            // First read is the pre-arbitration target check; block the second, post-arbitration
            // validation so the live-state check must still run afterward.
            transport.BlockProcessReadNumber = 2;

            var ripple = Task.Run(machine.Tick);
            try
            {
                Assert.True(transport.ProcessReadEntered.Wait(TimeSpan.FromSeconds(2)));
                profile.AntiAfk.IsEnabled = false;
            }
            finally
            {
                transport.ReleaseProcessRead.Set();
            }

            await ripple.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(transport.Posts);
        }
    }

    [Theory]
    [InlineData("disabled", false)]
    [InlineData("stopped", false)]
    [InlineData("disposed", false)]
    [InlineData("owner", false)]
    [InlineData("pid", false)]
    [InlineData("advanced", false)]
    [InlineData("superseded", false)]
    [InlineData("recaptured", false)]
    [InlineData("disabled", true)]
    [InlineData("pid", true)]
    public async Task Tick_InvalidatedDuringNativePreparation_DoesNotPostOrReportDeliveryFailure(
        string invalidation, bool blockAttachment)
    {
        long timestamp = 0;
        uint tick = 0;
        var logger = new NullLoggerService { IsEnabled = true };
        var (machine, _, transport, autoRun, profile, runtime) =
            CreateMachine(() => timestamp, () => tick, logger);
        using (machine)
        using (var attached = new ManualResetEventSlim(false))
        using (var releaseAttach = new ManualResetEventSlim(false))
        {
            machine.CaptureForegroundTarget(profile);
            DeactivateAndUnfocus(runtime, transport);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;
            if (blockAttachment)
            {
                transport.OnAttach = attach =>
                {
                    if (!attach) return;
                    attached.Set();
                    releaseAttach.Wait(TimeSpan.FromSeconds(2));
                };
            }
            else transport.BlockProcessReadNumber = 3;
            var pendingTick = Task.Run(machine.Tick);
            try
            {
                Assert.True((blockAttachment ? attached : transport.ProcessReadEntered).Wait(TimeSpan.FromSeconds(2)));
                InvalidatePostingContext(invalidation, machine, runtime, profile, transport);
            }
            finally
            {
                transport.ReleaseProcessRead.Set();
                releaseAttach.Set();
            }
            await pendingTick.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(transport.Posts);
            Assert.DoesNotContain(logger.Messages, m => m.Contains("post failed"));
            Assert.True(autoRun.TryBeginAntiAfkTap());
            autoRun.EndAntiAfkTap();
        }
    }

    [Fact]
    public void Tick_TargetReusedDuringReleaseAttachment_DoesNotReleaseIntoReplacement()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, _, transport, _, profile, runtime) =
            CreateMachine(() => timestamp, () => tick);
        using (machine)
        {
            machine.CaptureForegroundTarget(profile);
            DeactivateAndUnfocus(runtime, transport);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;
            var attachments = 0;
            transport.OnAttach = attach =>
            {
                if (attach && ++attachments == 2) transport.ProcessIds[(IntPtr)100] = 9;
            };

            machine.Tick();

            var post = Assert.Single(transport.Posts);
            Assert.Equal(((IntPtr)100, (uint)NativeMethods.WM_KEYDOWN), (post.Window, post.Message));
        }
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("stopped")]
    [InlineData("disposed")]
    [InlineData("owner")]
    public void Tick_InvalidatedInsideSuccessfulDown_StillReleasesWithoutDeliveryFailure(string invalidation)
    {
        long timestamp = 0;
        uint tick = 0;
        var logger = new NullLoggerService { IsEnabled = true };
        var (machine, _, transport, _, profile, runtime) =
            CreateMachine(() => timestamp, () => tick, logger);
        using (machine)
        {
            machine.CaptureForegroundTarget(profile);
            DeactivateAndUnfocus(runtime, transport);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;
            transport.OnPost = (_, message, _, _) =>
            {
                if (message == NativeMethods.WM_KEYDOWN)
                    InvalidatePostingContext(invalidation, machine, runtime, profile, transport);
            };

            machine.Tick();

            var posts = transport.Posts.ToArray();
            Assert.Equal(2, posts.Length);
            Assert.Equal((uint)NativeMethods.WM_KEYDOWN, posts[0].Message);
            Assert.Equal((uint)NativeMethods.WM_KEYUP, posts[1].Message);
            Assert.Equal(posts[0].VirtualKey, posts[1].VirtualKey);
            Assert.Equal(posts[0].Window, posts[1].Window);
            Assert.DoesNotContain(logger.Messages, m => m.Contains("post failed"));
        }
    }

    private static void InvalidatePostingContext(string invalidation, AntiAfkStateMachine machine,
        InputRuntimeState runtime, Profile profile, FakeAutoRunTransport transport)
    {
        switch (invalidation)
        {
            case "disabled": profile.AntiAfk.IsEnabled = false; break;
            case "stopped": machine.Stop(); break;
            case "disposed": machine.Dispose(); break;
            case "owner": machine.ReleaseOwnedBy(profile); break;
            case "pid": transport.ProcessIds[(IntPtr)100] = 9; break;
            case "advanced": runtime.SetAdvancedMode(false); break;
            case "superseded": runtime.SetActiveProfile(CreateOtherProfile(), 1); break;
            case "recaptured": machine.CaptureForegroundTarget(profile); break;
            default: throw new ArgumentOutOfRangeException(nameof(invalidation));
        }
    }

    [Fact]
    public async Task Tick_ForegroundGenerationAdvancedMidRipple_PairsStartedKeyAndAbortsRest()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, _, transport, _, profile, runtime) = CreateMachine(() => timestamp, () => tick);
        using (machine)
        {
            machine.CaptureForegroundTarget(profile);
            DeactivateAndUnfocus(runtime, transport);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;

            // The active profile stays null, so only the per-step generation guard can abort.
            var posts = await RunRippleUntilFirstDownThen(
                machine,
                transport,
                () => runtime.SetForegroundIdentity((IntPtr)999, 42, "browser.exe", 2));

            Assert.Equal(2, posts.Length);
            Assert.Equal((uint)NativeMethods.WM_KEYDOWN, posts[0].Message);
            Assert.Equal((uint)NativeMethods.WM_KEYUP, posts[1].Message);
        }
    }

    [Fact]
    public void ReleaseOwnedBy_StaleOwner_DoesNotEraseNewerCapture()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, _, transport, _, profileA, runtime) = CreateMachine(() => timestamp, () => tick);
        var profileB = CreateOtherProfile();
        using (machine)
        {
            machine.CaptureForegroundTarget(profileA);

            // B takes focus and captures: the single slot now belongs to B.
            transport.ProcessIds[(IntPtr)200] = 9;
            runtime.SetForegroundIdentity((IntPtr)200, 9, profileB.NormalizedExecutable, 2);
            runtime.SetActiveProfile(profileB, 2);
            machine.CaptureForegroundTarget(profileB);

            // A stale owner's release must not erase the newer capture (CAS semantics).
            machine.ReleaseOwnedBy(profileA);

            runtime.SetActiveProfileReference(null);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;
            machine.Tick();

            var posts = transport.Posts.ToArray();
            AssertWasdRipple(posts, expectedWindow: (IntPtr)200);
            Assert.DoesNotContain(posts, p => p.Window == (IntPtr)100);
        }
    }

    [Fact]
    public void TargetRelease_OwnerTeardownAndStop_LogActualRemovalsOnly()
    {
        long timestamp = 0;
        uint tick = 0;
        var logger = new NullLoggerService { IsEnabled = true };
        var (machine, _, _, _, profile, _) = CreateMachine(() => timestamp, () => tick, logger);
        var foreign = CreateOtherProfile();
        using (machine)
        {

            // Nothing retained: every release path is a no-op and stays silent.
            machine.ReleaseForegroundTarget();
            machine.ReleaseOwnedBy(profile);
            Assert.Empty(logger.Messages);

            machine.CaptureForegroundTarget(profile);

            // A foreign owner's release must not remove — and must not report — the retained target.
            machine.ReleaseOwnedBy(foreign);
            Assert.DoesNotContain(logger.Messages, m => m.Contains("background target released"));

            machine.ReleaseOwnedBy(profile);
            Assert.Contains(
                $"Anti-AFK: background target released (owner removed/disabled: {profile.Name})",
                logger.Messages);

            // Session teardown logs its own removal; a second call with no retained target is silent.
            machine.CaptureForegroundTarget(profile);
            machine.ReleaseForegroundTarget();
            var teardownReleases = logger.Messages.Count(
                m => m == "Anti-AFK: background target released (session teardown)");
            Assert.Equal(1, teardownReleases);
            machine.ReleaseForegroundTarget();
            Assert.Equal(
                teardownReleases,
                logger.Messages.Count(m => m == "Anti-AFK: background target released (session teardown)"));

            // Stop with a retained target logs the app-exit removal; Stop with nothing retained
            // stays silent (Dispose() delegates to Stop() and likewise finds no target).
            machine.CaptureForegroundTarget(profile);
            machine.Stop();
            var stopReleases = logger.Messages.Count(m => m == "Anti-AFK: background target released (Stop)");
            Assert.Equal(1, stopReleases);
            machine.Stop();
            Assert.Equal(
                stopReleases,
                logger.Messages.Count(m => m == "Anti-AFK: background target released (Stop)"));
        }
    }

    [Fact]
    public async Task Tick_SameValuedRecaptureBeatsInvalidation_NoReleaseOrInvalidEntry()
    {
        long timestamp = 0;
        uint tick = 0;
        var logger = new NullLoggerService { IsEnabled = true };
        var (machine, _, transport, _, profile, runtime) = CreateMachine(() => timestamp, () => tick, logger);
        using (machine)
        {
            machine.CaptureForegroundTarget(profile);
            DeactivateAndUnfocus(runtime, transport);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;

            // Park the tick inside the POST-arbitration TargetStillValid: it has already snapshotted
            // the target (the Tick_DisabledDuringFinalTargetValidation seam — read #1 is the
            // pre-arbitration check, read #2 this one) while the slot still holds that snapshot.
            transport.BlockProcessReadNumber = 2;
            var tickTask = Task.Run(machine.Tick);
            Assert.True(transport.ProcessReadEntered.Wait(TimeSpan.FromSeconds(2)));

            // The snapshotted window now fails PID revalidation, and the same game recaptures: the
            // publish installs a fresh AntiAfkTarget that is VALUE-equal to (but reference-distinct
            // from) the snapshotted one — the exact racing recapture AntiAfkTarget's record equality
            // used to misreport as a removal.
            transport.ProcessIds[(IntPtr)100] = 9;
            machine.CaptureForegroundTarget(profile);

            transport.ReleaseProcessRead.Set();
            await tickTask.WaitAsync(TimeSpan.FromSeconds(5));

            // The losing invalidation CAS logged nothing — no release, no invalid entry...
            Assert.DoesNotContain(logger.Messages, m => m.Contains("background target released"));
            Assert.DoesNotContain(logger.Messages, m => m.Contains("background target invalid"));
            // ...and the tick posted nothing (its snapshot failed revalidation after the swap).
            Assert.Empty(transport.Posts);

            // The replacement survived: restore the PID and the next tick drives a full WASD ripple
            // (the cadence gate needs no tick advance — the aborted ripple never set _lastFireTick).
            transport.ProcessIds[(IntPtr)100] = 7;
            machine.Tick();
            AssertWasdRipple(transport.Posts.ToArray(), expectedWindow: (IntPtr)100);
        }
    }

    [Fact]
    public void CaptureForegroundTarget_FailedCaptureForOwnerItself_KeepsOwnTarget()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, _, transport, _, profile, runtime) = CreateMachine(() => timestamp, () => tick);
        using (machine)
        {
            machine.CaptureForegroundTarget(profile);

            // A newer published identity naming a DIFFERENT executable at a settled generation:
            // capture fails validation, but the profile's own target must survive.
            runtime.SetForegroundIdentity((IntPtr)100, 7, "another.exe", 2);
            runtime.SetActiveProfileGeneration(2);
            machine.CaptureForegroundTarget(profile);

            DeactivateAndUnfocus(runtime, transport);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;
            machine.Tick();

            AssertWasdRipple(transport.Posts.ToArray(), expectedWindow: (IntPtr)100);
        }
    }

    [Fact]
    public void CaptureForegroundTarget_FailedCaptureForNewlyFocusedProfile_ClearsForeignTarget()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, _, transport, _, profileA, runtime) = CreateMachine(() => timestamp, () => tick);
        var profileB = CreateOtherProfile();
        using (machine)
        {
            machine.CaptureForegroundTarget(profileA);

            // B settles as active at the SAME current generation, but the published identity still
            // names A's window/game, so B's capture fails on the executable check.
            runtime.SetActiveProfile(profileB, 1);
            machine.CaptureForegroundTarget(profileB);

            // B unfocused: ActiveProfile is null so the ownership gate PASSES — only the
            // foreign-owner clear can keep A's window silent.
            runtime.SetActiveProfileReference(null);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;
            machine.Tick();

            Assert.Empty(transport.Posts);
        }
    }

    [Fact]
    public void Tick_NewProfilePublishedBeforeCapture_BackgroundTargetStaysSilent()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, _, transport, _, profileA, runtime) = CreateMachine(() => timestamp, () => tick);
        var profileB = CreateOtherProfile();
        using (machine)
        {
            machine.CaptureForegroundTarget(profileA);

            // The publish->capture window: B is settled as active at a fresh CURRENT generation
            // with NO capture call at all. Generations match so the tick demonstrably ran past its
            // early generation gate — the ownership gate is what keeps A's target silent.
            transport.ProcessIds[(IntPtr)200] = 9;
            runtime.SetForegroundIdentity((IntPtr)200, 9, profileB.NormalizedExecutable, 2);
            runtime.SetActiveProfile(profileB, 2);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;

            machine.Tick();

            Assert.Empty(transport.Posts);
        }
    }

    [Fact]
    public void Tick_NewProcessOfSameGameFocusedBeforeCapture_DoesNotTap()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, queue, transport, _, profile, runtime) = CreateMachine(() => timestamp, () => tick);
        using (machine)
        {
            machine.CaptureForegroundTarget(profile);
            transport.ProcessIds[(IntPtr)300] = 8;
            transport.ForegroundWindow = (IntPtr)300;
            runtime.SetForegroundIdentity((IntPtr)300, 8, profile.NormalizedExecutable, 2);
            runtime.SetActiveProfile(profile, 2);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;

            machine.Tick();

            Assert.Empty(transport.Posts);
            Assert.Empty(queue.Commands);
        }
    }

    [Fact]
    public void Tick_ValidCaptureForNewProfile_TargetsNewWindowOnly()
    {
        long timestamp = 0;
        uint tick = 0;
        var (machine, _, transport, _, profileA, runtime) = CreateMachine(() => timestamp, () => tick);
        var profileB = CreateOtherProfile();
        using (machine)
        {
            machine.CaptureForegroundTarget(profileA);

            transport.ProcessIds[(IntPtr)200] = 9;
            runtime.SetForegroundIdentity((IntPtr)200, 9, profileB.NormalizedExecutable, 2);
            runtime.SetActiveProfile(profileB, 2);
            machine.CaptureForegroundTarget(profileB);
            DeactivateAndUnfocus(runtime, transport);
            timestamp = Stopwatch.Frequency * 60;
            tick = 60_000;

            machine.Tick();

            var posts = transport.Posts.ToArray();
            AssertWasdRipple(posts, expectedWindow: (IntPtr)200);
            Assert.DoesNotContain(posts, p => p.Window == (IntPtr)100);
        }
    }

    [Fact]
    public void AutoRunActivate_WhileAntiAfkTapStepInFlight_FailsClosedUntilReleased()
    {
        var runtime = new InputRuntimeState();
        var profile = CreateProfile();
        profile.AutoRun.IsEnabled = true;
        profile.AutoRun.TriggerKey = Key.R;
        profile.AutoRun.TriggerModifier = ModifierKeys.None;
        var transport = CreateTransport();
        ConfigureRuntime(runtime, profile);
        var queue = new RecordingInputQueue();
        var autoRun = new AutoRunStateMachine(
            runtime,
            queue,
            new ThreadLocal<Random>(() => new Random(1)),
            new NullLoggerService(),
            transport);

        Assert.True(autoRun.TryBeginAntiAfkTap());
        Assert.False(ActivateAutoRun(autoRun, profile));

        autoRun.EndAntiAfkTap();
        autoRun.ClearTriggerLatches();
        Assert.True(ActivateAutoRun(autoRun, profile));
        autoRun.Release(includeBackground: true);
    }

    private static bool ActivateAutoRun(AutoRunStateMachine machine, Profile profile)
    {
        var vk = KeyInterop.VirtualKeyFromKey(profile.AutoRun.TriggerKey);
        var physical = machine.ObservePhysicalEvent(vk, isKeyDown: true, isKeyUp: false);
        return machine.Handle(vk, isKeyDown: true, isKeyUp: false, physical);
    }

    private static (AntiAfkStateMachine Machine, RecordingInputQueue Queue,
        FakeAutoRunTransport Transport, AutoRunStateMachine AutoRun, Profile Profile,
        InputRuntimeState Runtime) CreateMachine(
        Func<long> timestamp,
        Func<uint> tickCount,
        ILoggerService? logger = null)
    {
        var profile = CreateProfile();
        var transport = CreateTransport();
        var runtime = new InputRuntimeState(transport);
        ConfigureRuntime(runtime, profile);
        var queue = new RecordingInputQueue();
        var random = new ThreadLocal<Random>(() => new Random(1));
        logger ??= new NullLoggerService();
        var autoRun = new AutoRunStateMachine(runtime, queue, random, logger, transport);
        var machine = new AntiAfkStateMachine(
            runtime,
            autoRun,
            random,
            logger,
            transport,
            timestamp,
            tickCount);
        return (machine, queue, transport, autoRun, profile, runtime);
    }

    private static Profile CreateOtherProfile() => new()
    {
        Name = "Other",
        Executable = "other.exe",
        AntiAfk =
        {
            IsEnabled = true,
            IntervalMinutes = 1
        }
    };

    private static Profile CreateProfile() => new()
    {
        Name = "Game",
        Executable = "game.exe",
        AntiAfk =
        {
            IsEnabled = true,
            IntervalMinutes = 1
        }
    };

    private static FakeAutoRunTransport CreateTransport()
    {
        var transport = new FakeAutoRunTransport();
        transport.ProcessIds[(IntPtr)100] = 7;
        return transport;
    }

    private static void ConfigureRuntime(InputRuntimeState runtime, Profile profile)
    {
        runtime.SetAdvancedMode(true);
        runtime.SetActiveProfile(profile, 1);
        runtime.SetForegroundIdentity((IntPtr)100, 7, profile.NormalizedExecutable, 1);
        runtime.SetRunning(true);
    }

    // The normal background case: the game was focused once (activation-time capture), the user
    // alt-tabbed to another app (profile deactivated, a foreign window is foreground), so only the
    // retained target still names the game. Generations stay settled, so the tick's early
    // generation gate cannot exit first.
    private static void DeactivateAndUnfocus(InputRuntimeState runtime, FakeAutoRunTransport transport)
    {
        runtime.SetActiveProfileReference(null);
        transport.ForegroundWindow = (IntPtr)999;
    }

    // Publish the foreground as production does for an app without a profile.
    private static void SwitchToBrowser(InputRuntimeState runtime, FakeAutoRunTransport transport)
    {
        transport.ForegroundWindow = (IntPtr)999;
        runtime.SetForegroundIdentity((IntPtr)999, 42, "browser.exe", 2);
        runtime.SetActiveProfile(null, 2);
    }

    private static void AssertWasdRipple(
        (IntPtr Window, uint Message, int VirtualKey, int ThreadId)[] posts,
        IntPtr expectedWindow)
    {
        var expectedKeys = new[] { Key.W, Key.A, Key.S, Key.D };
        Assert.Equal(8, posts.Length);
        for (var i = 0; i < expectedKeys.Length; i++)
        {
            var down = posts[i * 2];
            var up = posts[i * 2 + 1];
            Assert.Equal(expectedWindow, down.Window);
            Assert.Equal(expectedWindow, up.Window);
            Assert.Equal((uint)NativeMethods.WM_KEYDOWN, down.Message);
            Assert.Equal((uint)NativeMethods.WM_KEYUP, up.Message);
            Assert.Equal(KeyInterop.VirtualKeyFromKey(expectedKeys[i]), down.VirtualKey);
            Assert.Equal(down.VirtualKey, up.VirtualKey);
        }
    }

    // Runs the ripple on a pool task, waits until its FIRST DOWN is observable, applies the
    // mid-flight mutation, then waits for the ripple to finish and returns the recorded posts.
    private static async Task<(IntPtr Window, uint Message, int VirtualKey, int ThreadId)[]>
        RunRippleUntilFirstDownThen(
            AntiAfkStateMachine machine,
            FakeAutoRunTransport transport,
            Action mutation)
    {
        var ripple = Task.Run(machine.Tick);
        Assert.True(
            SpinWait.SpinUntil(
                () => transport.Posts.Any(p => p.Message == (uint)NativeMethods.WM_KEYDOWN),
                TimeSpan.FromSeconds(2)),
            "the ripple never posted its first DOWN");
        mutation();
        await ripple.WaitAsync(TimeSpan.FromSeconds(5));
        return transport.Posts.ToArray();
    }
}
