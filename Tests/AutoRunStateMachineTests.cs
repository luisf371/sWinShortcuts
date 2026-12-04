using System.Windows.Input;
using sWinShortcuts.Interop;
using sWinShortcuts.Models;
using sWinShortcuts.Services;
using sWinShortcuts.Services.Input;
using Tests.Fakes;
using Xunit;

namespace Tests;

public sealed class AutoRunStateMachineTests
{
    [Theory]
    [InlineData(AutoRunSendMode.Foreground, 200, 7)]
    [InlineData(AutoRunSendMode.Foreground, 100, 9)]
    [InlineData(AutoRunSendMode.Background, 200, 7)]
    [InlineData(AutoRunSendMode.Background, 100, 9)]
    public void Activation_LiveForegroundDoesNotMatchSnapshot_FailsClosed(
        AutoRunSendMode sendMode,
        int liveWindow,
        int liveProcessId)
    {
        var (machine, queue, transport, profile) = CreateMachine(sendMode);
        transport.ForegroundWindow = (IntPtr)liveWindow;
        transport.ProcessIds[transport.ForegroundWindow] = (uint)liveProcessId;

        try
        {
            Assert.False(Activate(machine, profile));
            Assert.False(machine.IsActive);
            Assert.Empty(queue.Commands);
            Assert.Empty(transport.Posts);
        }
        finally
        {
            machine.Release(includeBackground: true);
            machine.JoinBackgroundInputThread();
        }
    }

    [Fact]
    public void BackgroundPhysicalWHandoff_FocusMovesAway_CancelAndSprintPassThrough()
    {
        var (machine, _, transport, profile) = CreateMachine(AutoRunSendMode.Background);
        profile.AutoRun.SprintEnabled = true;
        profile.AutoRun.SprintMode = SprintActivation.Hold;
        profile.AutoRun.SprintKey = Key.LeftShift;

        var w = KeyInterop.VirtualKeyFromKey(Key.W);
        machine.ObservePhysicalEvent(w, isKeyDown: true, isKeyUp: false);

        try
        {
            Assert.True(Activate(machine, profile));
            Assert.True(SpinWait.SpinUntil(
                () => transport.ForegroundCallCount >= 2,
                TimeSpan.FromSeconds(2)));

            transport.ForegroundWindow = (IntPtr)200;
            transport.ProcessIds[transport.ForegroundWindow] = 9;

            var sprint = KeyInterop.VirtualKeyFromKey(Key.LeftShift);
            var sprintPhysical = machine.ObservePhysicalEvent(sprint, isKeyDown: true, isKeyUp: false);
            Assert.False(machine.Handle(sprint, isKeyDown: true, isKeyUp: false, sprintPhysical));

            var s = KeyInterop.VirtualKeyFromKey(Key.S);
            var cancelPhysical = machine.ObservePhysicalEvent(s, isKeyDown: true, isKeyUp: false);
            Assert.False(machine.Handle(s, isKeyDown: true, isKeyUp: false, cancelPhysical));
            Assert.True(machine.IsActive);
        }
        finally
        {
            machine.Release(includeBackground: true);
            machine.JoinBackgroundInputThread();
        }
    }

    [Fact]
    public void BackgroundReturnToTarget_WDownsStayFreshBeforeRepeating()
    {
        var (machine, _, transport, profile) = CreateMachine(AutoRunSendMode.Background);
        var w = KeyInterop.VirtualKeyFromKey(Key.W);
        var recording = 0;
        var wDownRepeats = new System.Collections.Concurrent.ConcurrentQueue<bool>();
        transport.OnPost = (_, message, vk, lParam) =>
        {
            if (Volatile.Read(ref recording) != 0 && message == NativeMethods.WM_KEYDOWN && vk == w)
                wDownRepeats.Enqueue(((long)lParam & (1L << 30)) != 0);
        };

        try
        {
            Assert.True(Activate(machine, profile));
            Assert.True(SpinWait.SpinUntil(() => transport.ForegroundCallCount >= 2, TimeSpan.FromSeconds(2)));

            transport.ForegroundWindow = (IntPtr)200;
            transport.ProcessIds[transport.ForegroundWindow] = 9;
            var awayPosts = transport.Posts.Count;
            Assert.True(SpinWait.SpinUntil(() => transport.Posts.Count >= awayPosts + 2, TimeSpan.FromSeconds(2)));

            Volatile.Write(ref recording, 1);
            transport.ForegroundWindow = (IntPtr)100;

            // Away repeats may precede the return; the first fresh DOWN marks the re-engage.
            static List<bool> AfterReturn(IEnumerable<bool> downs) => downs.SkipWhile(repeat => repeat).ToList();
            Assert.True(SpinWait.SpinUntil(
                () => AfterReturn(wDownRepeats).Contains(true),
                TimeSpan.FromSeconds(3)));

            var afterReturn = AfterReturn(wDownRepeats);
            Assert.True(afterReturn.IndexOf(true) >= 3, $"fresh W-downs after return: {afterReturn.IndexOf(true)}");
        }
        finally
        {
            machine.Release(includeBackground: true);
            machine.JoinBackgroundInputThread();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BackgroundCancel_AfterSwallowedHandoffWUp_InjectsWUpToResyncWindows(bool physicalHandoff)
    {
        var (machine, queue, transport, profile) = CreateMachine(AutoRunSendMode.Background);
        var w = KeyInterop.VirtualKeyFromKey(Key.W);
        var s = KeyInterop.VirtualKeyFromKey(Key.S);
        if (physicalHandoff) machine.ObservePhysicalEvent(w, isKeyDown: true, isKeyUp: false);

        try
        {
            Assert.True(Activate(machine, profile));
            if (physicalHandoff)
            {
                var up = machine.ObservePhysicalEvent(w, isKeyDown: false, isKeyUp: true);
                Assert.True(machine.Handle(w, isKeyDown: false, isKeyUp: true, up));
            }
            Assert.True(transport.PostEntered.Wait(TimeSpan.FromSeconds(2)));

            var cancel = machine.ObservePhysicalEvent(s, isKeyDown: true, isKeyUp: false);
            Assert.False(machine.Handle(s, isKeyDown: true, isKeyUp: false, cancel));
            Assert.False(machine.IsActive);

            // Background posts never touch Windows' key state; only the swallowed UP needs an injected one.
            if (physicalHandoff)
            {
                var command = Assert.Single(queue.Commands);
                Assert.Equal((Key.W, false), (command.Key, command.IsDown));
            }
            else Assert.Empty(queue.Commands);
        }
        finally
        {
            machine.Release(includeBackground: true);
            machine.JoinBackgroundInputThread();
        }
    }

    [Fact]
    public void ForegroundActivation_PriorBackgroundWorkerStillAlive_FailsClosed()
    {
        var (machine, queue, _, profile) = CreateMachine(AutoRunSendMode.Foreground);
        using var releaseWorker = new ManualResetEventSlim(false);
        var priorWorker = new Thread(releaseWorker.Wait) { IsBackground = true };
        priorWorker.Start();
        machine.SetBackgroundThreadForTesting(priorWorker);

        try
        {
            Assert.False(Activate(machine, profile));
            Assert.False(machine.IsActive);
            Assert.Empty(queue.Commands);
        }
        finally
        {
            releaseWorker.Set();
            Assert.True(priorWorker.Join(TimeSpan.FromSeconds(2)));
            machine.SetBackgroundThreadForTesting(null);
            machine.Release(includeBackground: true);
        }
    }

    [Fact]
    public void AntiAfkTap_PriorBackgroundWorkerStillAlive_FailsClosed()
    {
        var (machine, _, _, _) = CreateMachine(AutoRunSendMode.Foreground);
        using var releaseWorker = new ManualResetEventSlim(false);
        var priorWorker = new Thread(releaseWorker.Wait) { IsBackground = true };
        priorWorker.Start();
        machine.SetBackgroundThreadForTesting(priorWorker);

        try
        {
            Assert.False(machine.TryBeginAntiAfkTap());
        }
        finally
        {
            releaseWorker.Set();
            Assert.True(priorWorker.Join(TimeSpan.FromSeconds(2)));
            machine.SetBackgroundThreadForTesting(null);
        }
    }

    [Fact]
    public void BackgroundActivation_PostsOnlyFromOwnedWorker()
    {
        var callerThread = Environment.CurrentManagedThreadId;
        var (machine, _, transport, profile) = CreateMachine(AutoRunSendMode.Background);

        try
        {
            Assert.True(Activate(machine, profile));
            Assert.True(transport.PostEntered.Wait(TimeSpan.FromSeconds(2)));
            Assert.All(transport.Posts, post => Assert.NotEqual(callerThread, post.ThreadId));
        }
        finally
        {
            machine.Release(includeBackground: true);
            machine.JoinBackgroundInputThread();
        }
    }

    [Fact]
    public void BackgroundActivation_FailedInitialW_StopsRun()
    {
        var logger = new NullLoggerService { IsEnabled = true };
        var (machine, _, transport, profile) = CreateMachine(AutoRunSendMode.Background, logger);
        transport.FailNextPost();

        Assert.True(Activate(machine, profile));
        Assert.True(transport.PostEntered.Wait(TimeSpan.FromSeconds(2)));
        Assert.True(SpinWait.SpinUntil(() => !machine.IsActive, TimeSpan.FromSeconds(2)));
        machine.JoinBackgroundInputThread();

        var post = Assert.Single(transport.Posts);
        Assert.Equal((uint)NativeMethods.WM_KEYDOWN, post.Message);
        Assert.Equal(0x57, post.VirtualKey);
        Assert.Single(logger.Messages, m => m == "AutoRun release requested (background movement injection failed)");
    }

    [Fact]
    public void ForegroundActivationAndRelease_AreReportedWithMode()
    {
        var logger = new NullLoggerService { IsEnabled = true };
        var (machine, _, _, profile) = CreateMachine(AutoRunSendMode.Foreground, logger);

        // No-op release while inactive: the early-return gate keeps it silent.
        machine.Release(includeBackground: true);
        Assert.Empty(logger.Messages);

        Assert.True(Activate(machine, profile));
        Assert.Equal("AutoRun activated (foreground) for profile: Game", Assert.Single(logger.Messages));

        machine.Release(includeBackground: true);
        Assert.Equal("AutoRun release requested (foreground)", logger.Messages[^1]);
    }

    [Fact]
    public void BackgroundActivationAndRelease_AreReportedWithMode()
    {
        var logger = new NullLoggerService { IsEnabled = true };
        var (machine, _, transport, profile) = CreateMachine(AutoRunSendMode.Background, logger);

        Assert.True(Activate(machine, profile));
        Assert.True(transport.PostEntered.Wait(TimeSpan.FromSeconds(2)));

        machine.Release(includeBackground: true);
        machine.JoinBackgroundInputThread();

        Assert.Equal("AutoRun activated (background) for profile: Game", logger.Messages[0]);
        Assert.Equal("AutoRun release requested (background)", logger.Messages[^1]);
    }

    [Fact]
    public void BackgroundTargetInvalidation_RequestsReleaseOnceWithReason()
    {
        var logger = new NullLoggerService { IsEnabled = true };
        var (machine, _, transport, profile) = CreateMachine(AutoRunSendMode.Background, logger);

        Assert.True(Activate(machine, profile));
        // Readiness signal: ResolveBackgroundTarget consumed the first foreground read and the
        // loop's ForegroundIsTargetProcess the second, so initial resolution completed and the
        // loop is running.
        Assert.True(SpinWait.SpinUntil(() => transport.ForegroundCallCount >= 2, TimeSpan.FromSeconds(2)));
        // The first post means movement started, so only target validation can notice the change below.
        Assert.True(transport.PostEntered.Wait(TimeSpan.FromSeconds(2)));

        // Invalidate the RETAINED target's PID entry, not the foreground: BackgroundTargetValid
        // revalidates the retained HWND->PID and never consults the foreground, and background
        // Auto-Run intentionally survives pure focus moves — moving the foreground would leave
        // this branch unexercised.
        transport.ProcessIds[(IntPtr)100] = 9;

        Assert.True(SpinWait.SpinUntil(() => !machine.IsActive, TimeSpan.FromSeconds(2)));
        machine.JoinBackgroundInputThread();

        // Exactly one: the release is requested once here and every subsequent ReleaseLocked call
        // is silenced by its !_active early-return gate.
        Assert.Single(logger.Messages, m => m == "AutoRun release requested (background target validation failed)");
    }

    [Fact]
    public void BackgroundRelease_FinalWUpRunsOnOwnedWorker()
    {
        var callerThread = Environment.CurrentManagedThreadId;
        var (machine, _, transport, profile) = CreateMachine(AutoRunSendMode.Background);

        Assert.True(Activate(machine, profile));
        Assert.True(transport.PostEntered.Wait(TimeSpan.FromSeconds(2)));

        machine.Release(includeBackground: true);
        machine.JoinBackgroundInputThread();

        Assert.Contains(transport.Posts, post =>
            post.Message == NativeMethods.WM_KEYDOWN && post.VirtualKey == 0x57);
        Assert.Contains(transport.Posts, post =>
            post.Message == NativeMethods.WM_KEYUP && post.VirtualKey == 0x57);
        Assert.All(transport.Posts, post => Assert.NotEqual(callerThread, post.ThreadId));
    }

    [Fact]
    public void ForegroundGuard_LiveWindowChanges_RejectsQueuedDown()
    {
        var (machine, queue, transport, profile) = CreateMachine(AutoRunSendMode.Foreground);

        Assert.True(Activate(machine, profile));
        Assert.True(queue.Commands.TryDequeue(out var command));
        Assert.True(machine.CanExecute(command));

        transport.ForegroundWindow = (IntPtr)200;
        transport.ProcessIds[(IntPtr)200] = 9;

        Assert.False(machine.CanExecute(command));
        machine.Release(includeBackground: true);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ForegroundGuard_CancelledDuringWorkerPidLookup_RejectsPendingDownAndDrainsReleases(
        bool sprintDown, bool foregroundChanged)
    {
        var transport = FakeAutoRunTransport.MatchingForeground();
        var runtime = new InputRuntimeState(transport);
        var profile = new Profile { Name = "Game", Executable = "game.exe" };
        profile.AutoRun.IsEnabled = true;
        profile.AutoRun.TriggerModifier = ModifierKeys.None;
        profile.AutoRun.SprintEnabled = sprintDown;
        profile.AutoRun.SprintMode = SprintActivation.Hold;
        profile.AutoRun.SprintKey = Key.LeftShift;
        runtime.SetRunning(true);
        runtime.SetAdvancedMode(true);
        runtime.SetActiveProfile(profile, 1);
        runtime.SetForegroundIdentity((IntPtr)100, 42, profile.NormalizedExecutable, 1);
        var sender = new RecordingInputSender();
        var logger = new NullLoggerService();
        using var random = new ThreadLocal<Random>(() => new Random(1));
        using var executor = new InputExecutor(runtime, sender, logger, keyState: _ => false);
        var machine = new AutoRunStateMachine(runtime, executor, random, logger, transport);
        // Activation reads the PID first, followed by movement and (if enabled) sprint on the worker.
        transport.BlockProcessReadNumber = sprintDown ? 3 : 2;
        executor.Start();
        try
        {
            Assert.True(Activate(machine, profile));
            Assert.True(transport.ProcessReadEntered.Wait(TimeSpan.FromSeconds(2)));
            if (foregroundChanged)
            {
                runtime.SetForegroundIdentity((IntPtr)200, 43, "other.exe", 2);
                transport.ForegroundWindow = (IntPtr)200;
                transport.ProcessIds[(IntPtr)200] = 43;
            }
            machine.Release(includeBackground: true);
            transport.ReleaseProcessRead.Set();
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Assert.True(executor.Enqueue(new InputCommand(Key.None, false,
                Kind: InputCommandKind.DummyKey, Completion: completion)));
            Assert.True(await completion.Task.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.Equal(sprintDown ? new[] { Key.W } : [],
                sender.Transitions.Where(item => item.IsDown).Select(item => item.Key));
            Assert.Contains(sender.Transitions, item => item.Key == Key.W && !item.IsDown);
        }
        finally
        {
            transport.ReleaseProcessRead.Set();
            machine.Release(includeBackground: true);
            executor.StopAndDrain();
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void BackgroundSprintPress_StopAfterDown_ReleasesOnlySuccessfulOriginalTarget(
        bool failDown, bool reuseWindow)
    {
        var delays = new OnDelayRandom();
        var (machine, _, transport, profile) = CreateMachine(AutoRunSendMode.Background, random: delays);
        profile.AutoRun.SprintEnabled = true;
        profile.AutoRun.SprintMode = SprintActivation.Press;
        profile.AutoRun.SprintKey = Key.LeftShift;
        delays.OnDelay = call =>
        {
            if (call == 1 && failDown) transport.FailNextPost();
            if (call == 2)
            {
                if (reuseWindow) transport.ProcessIds[(IntPtr)100] = 9;
                machine.Release(includeBackground: true);
            }
        };

        try
        {
            Assert.True(Activate(machine, profile));
            var sprintVk = KeyInterop.VirtualKeyFromKey(Key.LeftShift);
            Assert.True(SpinWait.SpinUntil(
                () => transport.Posts.Any(p => p.VirtualKey == sprintVk && p.Message == NativeMethods.WM_KEYDOWN),
                TimeSpan.FromSeconds(2)));
            if (failDown) machine.Release(includeBackground: true);
            Assert.True(SpinWait.SpinUntil(() => !machine.IsActive, TimeSpan.FromSeconds(2)));
            machine.JoinBackgroundInputThread();
            Assert.Equal(!failDown && !reuseWindow,
                transport.Posts.Any(p => p.VirtualKey == sprintVk && p.Message == NativeMethods.WM_KEYUP));
        }
        finally
        {
            machine.Release(includeBackground: true);
            machine.JoinBackgroundInputThread();
        }
    }

    private sealed class OnDelayRandom : Random
    {
        private int _calls;
        internal Action<int>? OnDelay { get; set; }

        public override int Next(int minValue, int maxValue)
        {
            OnDelay?.Invoke(++_calls);
            return minValue;
        }
    }

    [Fact]
    public async Task BackgroundNativeLookupBlocked_PhysicalWUpStopsWithoutWaiting()
    {
        var (machine, _, transport, profile) = CreateMachine(AutoRunSendMode.Background);
        using var hookEntered = new ManualResetEventSlim(false);
        Task? hookUp = null;
        var downsAtBlock = 0;
        try
        {
            Assert.True(Activate(machine, profile));
            Assert.True(transport.PostEntered.Wait(TimeSpan.FromSeconds(2)));
            var w = KeyInterop.VirtualKeyFromKey(Key.W);
            var physical = machine.ObservePhysicalEvent(w, true, false);
            Assert.False(machine.Handle(w, true, false, physical));

            transport.BlockForegroundReads = true;
            Assert.True(transport.ForegroundEntered.Wait(TimeSpan.FromSeconds(2)));
            downsAtBlock = transport.Posts.Count(p => p.Message == NativeMethods.WM_KEYDOWN);
            hookUp = Task.Run(() =>
            {
                hookEntered.Set();
                machine.ObservePhysicalEvent(w, false, true);
            });
            Assert.True(hookEntered.Wait(TimeSpan.FromSeconds(2)));
            await hookUp.WaitAsync(TimeSpan.FromMilliseconds(500));
            Assert.False(machine.IsActive);
            Assert.False(machine.TryBeginAntiAfkTap());
        }
        finally
        {
            transport.ReleaseForeground.Set();
            if (hookUp is not null) await hookUp.WaitAsync(TimeSpan.FromSeconds(2));
            machine.Release(includeBackground: true);
            machine.JoinBackgroundInputThread();
        }

        Assert.Equal(downsAtBlock,
            transport.Posts.Count(p => p.Message == NativeMethods.WM_KEYDOWN));
        Assert.Contains(transport.Posts,
            p => p.VirtualKey == 0x57 && p.Message == NativeMethods.WM_KEYUP);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    public async Task BackgroundNativePostBlocked_StopRemainsResponsiveAndRetainsReleaseOwnership(
        bool blockAttachment, bool failDown, bool reuseWindow)
    {
        var (machine, _, transport, profile) = CreateMachine(AutoRunSendMode.Background);
        using var entered = new ManualResetEventSlim(false);
        using var releaseNative = new ManualResetEventSlim(false);
        Task? stop = null;
        var blockOnce = 0;
        void BlockNative()
        {
            if (Interlocked.Exchange(ref blockOnce, 1) != 0) return;
            entered.Set();
            releaseNative.Wait(TimeSpan.FromSeconds(2));
        }
        if (blockAttachment) transport.OnAttach = attach => { if (attach) BlockNative(); };
        else transport.OnPost = (_, message, _, _) => { if (message == NativeMethods.WM_KEYDOWN) BlockNative(); };
        try
        {
            Assert.True(Activate(machine, profile));
            Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
            if (failDown) transport.FailNextPost();
            if (reuseWindow) transport.ProcessIds[(IntPtr)100] = 9;
            stop = Task.Run(() => machine.Release(includeBackground: true));
            await stop.WaitAsync(TimeSpan.FromMilliseconds(500));
            Assert.False(machine.IsActive);
            Assert.False(machine.TryBeginAntiAfkTap());
            machine.ClearTriggerLatches();
            Assert.False(Activate(machine, profile));
        }
        finally
        {
            releaseNative.Set();
            if (stop is not null) await stop.WaitAsync(TimeSpan.FromSeconds(2));
            machine.Release(includeBackground: true);
            machine.JoinBackgroundInputThread();
        }
        Assert.Equal(blockAttachment ? 0 : 1,
            transport.Posts.Count(p => p.Message == NativeMethods.WM_KEYDOWN));
        Assert.Equal(!blockAttachment && !failDown && !reuseWindow ? 1 : 0,
            transport.Posts.Count(p => p.Message == NativeMethods.WM_KEYUP));
        Assert.True(machine.TryBeginAntiAfkTap());
        machine.EndAntiAfkTap();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task BackgroundSprintDownBlocked_TogglesChangeDesiredHoldWithoutWaiting(int toggles)
    {
        var (machine, _, transport, profile) = CreateMachine(AutoRunSendMode.Background);
        profile.AutoRun.SprintEnabled = true;
        profile.AutoRun.SprintMode = SprintActivation.Hold;
        profile.AutoRun.SprintKey = Key.LeftShift;
        using var sprintEntered = new ManualResetEventSlim(false);
        using var releaseSprint = new ManualResetEventSlim(false);
        using var nextRepeat = new ManualResetEventSlim(false);
        var blockOnce = 0;
        var sprintVk = KeyInterop.VirtualKeyFromKey(Key.LeftShift);
        transport.OnPost = (_, message, vk, _) =>
        {
            if (message == NativeMethods.WM_KEYDOWN && vk == sprintVk
                && Interlocked.Exchange(ref blockOnce, 1) == 0)
            {
                sprintEntered.Set();
                releaseSprint.Wait(TimeSpan.FromSeconds(2));
            }
            else if (vk == 0x57 && Volatile.Read(ref blockOnce) != 0) nextRepeat.Set();
        };
        Task? toggle = null;
        try
        {
            Assert.True(Activate(machine, profile));
            Assert.True(sprintEntered.Wait(TimeSpan.FromSeconds(2)));
            toggle = Task.Run(() =>
            {
                for (var i = 0; i < toggles; i++)
                {
                    var down = machine.ObservePhysicalEvent(sprintVk, true, false);
                    Assert.True(machine.Handle(sprintVk, true, false, down));
                    var up = machine.ObservePhysicalEvent(sprintVk, false, true);
                    Assert.True(machine.Handle(sprintVk, false, true, up));
                }
            });
            await toggle.WaitAsync(TimeSpan.FromMilliseconds(500));
            releaseSprint.Set();
            Assert.True(nextRepeat.Wait(TimeSpan.FromSeconds(2)));
            Assert.Equal(toggles == 1,
                transport.Posts.Any(p => p.VirtualKey == sprintVk && p.Message == NativeMethods.WM_KEYUP));
        }
        finally
        {
            releaseSprint.Set();
            if (toggle is not null) await toggle.WaitAsync(TimeSpan.FromSeconds(2));
            machine.Release(includeBackground: true);
            machine.JoinBackgroundInputThread();
        }
    }

    [Theory]
    [InlineData(AutoRunSendMode.Background)]
    [InlineData(AutoRunSendMode.Foreground)]
    public async Task ActivationNativeLookupBlocked_ReleaseInvalidatesReservationWithoutWaiting(AutoRunSendMode mode)
    {
        var (machine, queue, transport, profile) = CreateMachine(mode);
        transport.BlockForegroundReads = true;
        var activation = Task.Run(() => Activate(machine, profile));
        Task? stop = null;
        try
        {
            Assert.True(transport.ForegroundEntered.Wait(TimeSpan.FromSeconds(2)));
            stop = Task.Run(() => machine.Release(includeBackground: true));
            await stop.WaitAsync(TimeSpan.FromMilliseconds(500));
        }
        finally
        {
            transport.ReleaseForeground.Set();
            if (stop is not null) await stop.WaitAsync(TimeSpan.FromSeconds(2));
        }
        Assert.False(await activation.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.False(machine.IsActive);
        Assert.Empty(queue.Commands);
        Assert.Empty(transport.Posts);
        machine.JoinBackgroundInputThread();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task BackgroundInitialTargetLookupBlocked_CanceledHandoffReleasesOriginalTarget(bool reuseWindow, bool childTarget)
    {
        var (machine, _, transport, profile) = CreateMachine(AutoRunSendMode.Background);
        machine.ObservePhysicalEvent(0x57, isKeyDown: true, isKeyUp: false);
        var target = childTarget ? (IntPtr)101 : (IntPtr)100;
        if (childTarget)
        {
            transport.ChildWindow = target;
            transport.ProcessIds[target] = 7;
        }
        transport.BlockProcessReadNumber = childTarget ? 3 : 2;
        Task? stop = null;
        try
        {
            Assert.True(Activate(machine, profile));
            Assert.True(transport.ProcessReadEntered.Wait(TimeSpan.FromSeconds(2)));
            var physical = machine.ObservePhysicalEvent(0x57, isKeyDown: false, isKeyUp: true);
            Assert.True(physical.SuppressPhysicalWHandoffUp);
            Assert.True(machine.Handle(0x57, isKeyDown: false, isKeyUp: true, physical));
            stop = Task.Run(() => machine.Release(includeBackground: true));
            await stop.WaitAsync(TimeSpan.FromMilliseconds(500));
            if (reuseWindow)
            {
                transport.ProcessIds[(IntPtr)100] = 9;
                transport.ProcessIds[target] = 9;
            }
            Assert.False(machine.TryBeginAntiAfkTap());
            machine.ClearTriggerLatches();
            Assert.False(Activate(machine, profile));
        }
        finally
        {
            transport.ReleaseProcessRead.Set();
            if (stop is not null) await stop.WaitAsync(TimeSpan.FromSeconds(2));
            machine.Release(includeBackground: true);
            machine.JoinBackgroundInputThread();
        }
        Assert.DoesNotContain(transport.Posts, p => p.Message == NativeMethods.WM_KEYDOWN);
        if (reuseWindow) Assert.Empty(transport.Posts);
        else
        {
            var release = Assert.Single(transport.Posts);
            Assert.Equal((target, (uint)NativeMethods.WM_KEYUP, 0x57),
                (release.Window, release.Message, release.VirtualKey));
        }
    }

    [Theory]
    [InlineData(SprintActivation.Press)]
    [InlineData(SprintActivation.Hold)]
    public void BackgroundSprintUsesMovementKey_PreservesMovementRepeats(SprintActivation activation)
    {
        var (machine, _, transport, profile) = CreateMachine(AutoRunSendMode.Background);
        profile.AutoRun.SprintEnabled = true;
        profile.AutoRun.SprintKey = Key.W;
        profile.AutoRun.SprintMode = activation;
        using var repeated = new ManualResetEventSlim(false);
        bool sawSprintUp = false;
        transport.OnPost = (_, message, vk, lParam) =>
        {
            if (vk != 0x57) return;
            if (message == NativeMethods.WM_KEYUP) sawSprintUp = true;
            if (message == NativeMethods.WM_KEYDOWN && (lParam.ToInt64() & (1L << 30)) != 0
                && (activation == SprintActivation.Hold || sawSprintUp)) repeated.Set();
        };
        try
        {
            Assert.True(Activate(machine, profile));
            Assert.True(repeated.Wait(TimeSpan.FromSeconds(2)));
            Assert.True(machine.IsActive);
        }
        finally
        {
            machine.Release(includeBackground: true);
            machine.JoinBackgroundInputThread();
        }
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    public async Task ForegroundSprintUsesMovementKey_PreservesHoldUnlessCancelled(
        bool physicalHandoff, int cancellation)
    {
        var profile = new Profile
        {
            Name = "Game",
            Executable = "game.exe",
            AutoRun =
            {
                IsEnabled = true, TriggerKey = Key.R, TriggerModifier = ModifierKeys.None,
                SendMode = AutoRunSendMode.Foreground, SprintEnabled = true,
                SprintMode = SprintActivation.Press, SprintKey = Key.W
            }
        };
        var runtime = new InputRuntimeState();
        runtime.SetAdvancedMode(true);
        runtime.SetActiveProfile(profile, 1);
        runtime.SetForegroundIdentity((IntPtr)100, 7, profile.NormalizedExecutable, 1);
        runtime.SetRunning(true);
        var transport = new FakeAutoRunTransport();
        transport.ProcessIds[(IntPtr)100] = 7;
        using var sender = new PausedSprintUpSender();
        using var executor = new InputExecutor(runtime, sender, new NullLoggerService());
        using var random = new ThreadLocal<Random>(() => new Random(1));
        var machine = new AutoRunStateMachine(runtime, executor, random, new NullLoggerService(), transport);
        executor.Start();

        try
        {
            if (physicalHandoff)
                machine.ObservePhysicalEvent(0x57, isKeyDown: true, isKeyUp: false);
            Assert.True(Activate(machine, profile));
            if (physicalHandoff)
            {
                Assert.Empty(sender.Recording.Transitions);
                var physical = machine.ObservePhysicalEvent(0x57, isKeyDown: false, isKeyUp: true);
                Assert.True(machine.Handle(0x57, isKeyDown: false, isKeyUp: true, physical));
            }
            Assert.True(sender.SprintUpEntered.Wait(TimeSpan.FromSeconds(2)));
            Assert.True(machine.IsActive);
            if (cancellation == 1) machine.Release(includeBackground: true);
            if (cancellation == 2)
            {
                transport.ForegroundWindow = (IntPtr)200;
                transport.ProcessIds[(IntPtr)200] = 9;
            }
            sender.ReleaseSprintUp.Set();
            await Fence();

            var transitions = sender.Recording.Transitions.Select(item => (item.Key, item.IsDown)).ToArray();
            Assert.Equal((Key.W, cancellation == 0), transitions[^1]);
            Assert.Equal(cancellation == 0 ? 3 : 2, transitions.Count(item => item.IsDown));

            machine.Release(includeBackground: true);
            await Fence();
            Assert.False(sender.Recording.Transitions.Last().IsDown);
        }
        finally
        {
            sender.ReleaseSprintUp.Set();
            machine.Release(includeBackground: true);
            runtime.SetRunning(false);
            executor.StopAndDrain();
        }

        async Task Fence()
        {
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Assert.True(executor.Enqueue(new InputCommand(
                Key.None, IsDown: false, Kind: InputCommandKind.DummyKey, Completion: completion)));
            Assert.True(await completion.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        }
    }

    [Fact]
    public async Task ForegroundHeldSprintUsesMovementKey_ReleasesOnceAfterBothHoldsEnd()
    {
        var profile = new Profile { Name = "Game", Executable = "game.exe" };
        profile.AutoRun.IsEnabled = true;
        profile.AutoRun.TriggerKey = Key.R;
        profile.AutoRun.TriggerModifier = ModifierKeys.None;
        profile.AutoRun.SendMode = AutoRunSendMode.Foreground;
        profile.AutoRun.SprintEnabled = true;
        profile.AutoRun.SprintMode = SprintActivation.Hold;
        profile.AutoRun.SprintKey = Key.W;
        var transport = FakeAutoRunTransport.MatchingForeground();
        var runtime = new InputRuntimeState(transport);
        runtime.SetAdvancedMode(true);
        runtime.SetActiveProfile(profile, 1);
        runtime.SetForegroundIdentity((IntPtr)100, 42, profile.NormalizedExecutable, 1);
        runtime.SetRunning(true);
        var sender = new RecordingInputSender();
        using var executor = new InputExecutor(runtime, sender, new NullLoggerService());
        using var random = new ThreadLocal<Random>(() => new Random(1));
        var machine = new AutoRunStateMachine(runtime, executor, random, new NullLoggerService(), transport);
        executor.Start();
        Assert.True(Activate(machine, profile));
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(executor.Enqueue(new InputCommand(Key.None, false,
            Kind: InputCommandKind.DummyKey, Completion: completion)));
        Assert.True(await completion.Task.WaitAsync(TimeSpan.FromSeconds(3)));
        machine.Release(includeBackground: true);
        Assert.True(executor.StopAndDrain());
        Assert.Equal(new[] { (Key.W, true), (Key.W, false) },
            sender.Transitions.Select(item => (item.Key, item.IsDown)));
    }

    private sealed class PausedSprintUpSender : IInputSender, IDisposable
    {
        internal RecordingInputSender Recording { get; } = new();
        internal ManualResetEventSlim SprintUpEntered { get; } = new(false);
        internal ManualResetEventSlim ReleaseSprintUp { get; } = new(false);

        public bool SendKey(Key key, bool isKeyDown, bool macroRelease = false, Func<bool>? canSend = null)
        {
            var sent = Recording.SendKey(key, isKeyDown, macroRelease, canSend);
            if (key == Key.W && !isKeyDown)
            {
                SprintUpEntered.Set();
                ReleaseSprintUp.Wait(TimeSpan.FromSeconds(2));
            }
            return sent;
        }

        public bool SendVirtualKeyTap(int virtualKey) => Recording.SendVirtualKeyTap(virtualKey);
        public bool SendMouseButton(sWinShortcuts.Models.MouseButton button, bool isDown, bool macroRelease = false, Func<bool>? canSend = null) =>
            Recording.SendMouseButton(button, isDown, macroRelease, canSend);
        public bool MoveMouseTo(int physicalX, int physicalY, Func<bool>? canSend = null) => Recording.MoveMouseTo(physicalX, physicalY, canSend);
        public bool MoveMouseBy(int dx, int dy, Func<bool>? canSend = null) => Recording.MoveMouseBy(dx, dy, canSend);
        public bool SendMouseWheel(int delta, bool horizontal, Func<bool>? canSend = null) => Recording.SendMouseWheel(delta, horizontal, canSend);
        public LeftClickResult SendLeftClick(int holdMilliseconds) => Recording.SendLeftClick(holdMilliseconds);
        public bool SendDummyKey() => Recording.SendDummyKey();

        public void Dispose()
        {
            SprintUpEntered.Dispose();
            ReleaseSprintUp.Dispose();
        }
    }

    [Theory]
    [InlineData(AutoRunSendMode.Foreground)]
    [InlineData(AutoRunSendMode.Background)]
    public void Trigger_WhileFreshPhysicalWHeld_KeepsAutoRunThroughWUp(AutoRunSendMode mode)
    {
        var (machine, _, _, profile) = CreateMachine(mode);
        var w = KeyInterop.VirtualKeyFromKey(Key.W);
        var r = KeyInterop.VirtualKeyFromKey(Key.R);

        try
        {
            Assert.True(Activate(machine, profile));
            machine.Handle(r, isKeyDown: false, isKeyUp: true, machine.ObservePhysicalEvent(r, isKeyDown: false, isKeyUp: true));

            // A fresh W takes control; the trigger while W is still down re-arms instead of stopping.
            machine.Handle(w, isKeyDown: true, isKeyUp: false, machine.ObservePhysicalEvent(w, isKeyDown: true, isKeyUp: false));
            Assert.True(Activate(machine, profile));
            Assert.True(machine.IsActive);

            // The W UP is swallowed as a handoff and Auto-Run keeps running.
            Assert.True(machine.Handle(w, isKeyDown: false, isKeyUp: true, machine.ObservePhysicalEvent(w, isKeyDown: false, isKeyUp: true)));
            Assert.True(machine.IsActive);
        }
        finally
        {
            machine.Release(includeBackground: true);
            machine.JoinBackgroundInputThread();
        }
    }

    [Fact]
    public void Activation_CtrlAltTrigger_StartsOnlyWhileBothModifiersAreDown()
    {
        var (machine, _, transport, profile) = CreateMachine(AutoRunSendMode.Foreground);
        profile.AutoRun.TriggerModifier = ModifierKeys.Control | ModifierKeys.Alt;
        var r = KeyInterop.VirtualKeyFromKey(Key.R);

        try
        {
            transport.KeyStates[0xA2] = unchecked((short)0x8000);
            Assert.False(Activate(machine, profile));
            Assert.False(machine.IsActive);
            machine.Handle(r, isKeyDown: false, isKeyUp: true, machine.ObservePhysicalEvent(r, isKeyDown: false, isKeyUp: true));

            transport.KeyStates[0xA2] = 0;
            transport.KeyStates[0xA4] = unchecked((short)0x8000);
            Assert.False(Activate(machine, profile));
            Assert.False(machine.IsActive);
            machine.Handle(r, isKeyDown: false, isKeyUp: true, machine.ObservePhysicalEvent(r, isKeyDown: false, isKeyUp: true));

            transport.KeyStates[0xA2] = unchecked((short)0x8000);
            Assert.True(Activate(machine, profile));
            Assert.True(machine.IsActive);
        }
        finally
        {
            machine.Release(includeBackground: true);
            machine.JoinBackgroundInputThread();
        }
    }

    [Fact]
    public void Activation_RightCtrlTrigger_StartsAndStopsOnlyWithRightCtrl()
    {
        var (machine, _, transport, profile) = CreateMachine(AutoRunSendMode.Foreground);
        profile.AutoRun.TriggerModifier = ModifierKeys.Control;
        profile.AutoRun.TriggerRightModifiers = ModifierKeys.Control;
        var r = KeyInterop.VirtualKeyFromKey(Key.R);

        try
        {
            // RCtrl+R: the left Ctrl doesn't satisfy it.
            transport.KeyStates[0xA2] = unchecked((short)0x8000);
            Assert.False(Activate(machine, profile));
            Assert.False(machine.IsActive);
            machine.Handle(r, isKeyDown: false, isKeyUp: true, machine.ObservePhysicalEvent(r, isKeyDown: false, isKeyUp: true));

            transport.KeyStates[0xA2] = 0;
            transport.KeyStates[0xA3] = unchecked((short)0x8000);
            Assert.True(Activate(machine, profile));
            Assert.True(machine.IsActive);
            machine.Handle(r, isKeyDown: false, isKeyUp: true, machine.ObservePhysicalEvent(r, isKeyDown: false, isKeyUp: true));

            // The running trigger keeps its side: RCtrl+R again stops it.
            Assert.True(Activate(machine, profile));
            Assert.False(machine.IsActive);
        }
        finally
        {
            machine.Release(includeBackground: true);
            machine.JoinBackgroundInputThread();
        }
    }

    [Theory]
    [InlineData(ModifierKeys.None, ModifierKeys.None, new int[0], true)]
    [InlineData(ModifierKeys.Control | ModifierKeys.Shift, ModifierKeys.None, new[] { 0xA2 }, false)]
    [InlineData(ModifierKeys.Control | ModifierKeys.Shift, ModifierKeys.None, new[] { 0xA2, 0xA0 }, true)]
    [InlineData(ModifierKeys.Control, ModifierKeys.None, new[] { 0xA2, 0xA0 }, true)]
    [InlineData(ModifierKeys.Windows | ModifierKeys.Alt, ModifierKeys.Windows, new[] { 0xA4, 0x5C }, true)]
    [InlineData(ModifierKeys.Windows | ModifierKeys.Alt, ModifierKeys.None, new[] { 0xA4, 0x5C }, false)]
    [InlineData(ModifierKeys.Control, ModifierKeys.None, new[] { 0xA3 }, false)]
    [InlineData(ModifierKeys.Control, ModifierKeys.Control, new[] { 0xA3 }, true)]
    [InlineData(ModifierKeys.Control, ModifierKeys.Control, new[] { 0xA2 }, false)]
    [InlineData(ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift | ModifierKeys.Windows, ModifierKeys.None, new[] { 0xA2, 0xA4, 0xA0 }, false)]
    [InlineData(ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift | ModifierKeys.Windows, ModifierKeys.None, new[] { 0xA2, 0xA4, 0xA0, 0x5B }, true)]
    [InlineData((ModifierKeys)0x10, ModifierKeys.None, new[] { 0xA2, 0xA4, 0xA0, 0x5B }, false)]
    public void IsTriggerModifierDown_CombinedMask_RequiresEveryFlagOnItsSide(ModifierKeys mask, ModifierKeys right, int[] downKeys,
        bool expected)
    {
        var (machine, _, transport, _) = CreateMachine(AutoRunSendMode.Foreground);
        foreach (var vk in downKeys)
        {
            transport.KeyStates[vk] = unchecked((short)0x8000);
        }

        try
        {
            Assert.Equal(expected, machine.IsTriggerModifierDown(mask, right));
        }
        finally
        {
            machine.Release(includeBackground: true);
            machine.JoinBackgroundInputThread();
        }
    }

    private static bool Activate(AutoRunStateMachine machine, Profile profile)
    {
        var vk = KeyInterop.VirtualKeyFromKey(profile.AutoRun.TriggerKey);
        var physical = machine.ObservePhysicalEvent(vk, isKeyDown: true, isKeyUp: false);
        return machine.Handle(vk, isKeyDown: true, isKeyUp: false, physical);
    }

    private static (AutoRunStateMachine Machine, RecordingInputQueue Queue,
        FakeAutoRunTransport Transport, Profile Profile) CreateMachine(
        AutoRunSendMode sendMode,
        NullLoggerService? logger = null, Random? random = null)
    {
        var profile = new Profile
        {
            Name = "Game",
            Executable = "game.exe",
            AutoRun =
            {
                IsEnabled = true,
                TriggerKey = Key.R,
                TriggerModifier = ModifierKeys.None,
                SendMode = sendMode
            }
        };
        var runtime = new InputRuntimeState();
        runtime.SetAdvancedMode(true);
        runtime.SetActiveProfile(profile, 1);
        runtime.SetForegroundIdentity((IntPtr)100, 7, profile.NormalizedExecutable, 1);
        runtime.SetRunning(true);

        var queue = new RecordingInputQueue();
        var transport = new FakeAutoRunTransport();
        transport.ProcessIds[(IntPtr)100] = 7;
        var machine = new AutoRunStateMachine(
            runtime,
            queue,
            new ThreadLocal<Random>(() => random ?? new Random(1)),
            logger ?? new NullLoggerService(),
            transport);
        return (machine, queue, transport, profile);
    }
}
