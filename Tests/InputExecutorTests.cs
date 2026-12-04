using System.Text.RegularExpressions;
using System.Windows.Input;
using sWinShortcuts.Models;
using sWinShortcuts.Services;
using sWinShortcuts.Services.Input;
using sWinShortcuts.Utilities;
using Tests.Fakes;
using Xunit;

namespace Tests;

public sealed class InputExecutorTests
{
    [Fact]
    public async Task EnqueuePair_DrainsPairsInFifoOrder()
    {
        var runtime = RunningRuntime();
        var sender = new RecordingInputSender();
        using var executor = new InputExecutor(runtime, sender, new NullLoggerService());
        executor.Start();

        Assert.True(executor.EnqueuePair(
            new InputCommand(Key.A, IsDown: true),
            new InputCommand(Key.A, IsDown: false)));
        Assert.True(executor.EnqueuePair(
            new InputCommand(Key.B, IsDown: true),
            new InputCommand(Key.B, IsDown: false)));
        Assert.True(await EnqueueFence(executor));

        Assert.Equal(
            new[] { (Key.A, true), (Key.A, false), (Key.B, true), (Key.B, false) },
            sender.Transitions.Select(item => (item.Key, item.IsDown)).ToArray());
        runtime.SetRunning(false);
        Assert.True(executor.StopAndDrain());
    }

    [Fact]
    public async Task EnqueuePair_ConcurrentProducersKeepPairsAdjacent()
    {
        var runtime = RunningRuntime();
        var sender = new RecordingInputSender();
        using var executor = new InputExecutor(runtime, sender, new NullLoggerService());
        executor.Start();

        var enqueued = await Task.WhenAll(new[] { Key.A, Key.B, Key.C, Key.D }.Select(key =>
            Task.Run(() => executor.EnqueuePair(
                new InputCommand(key, IsDown: true),
                new InputCommand(key, IsDown: false)))));
        Assert.All(enqueued, value => Assert.True(value));
        Assert.True(await EnqueueFence(executor));

        var transitions = sender.Transitions.ToArray();
        Assert.Equal(8, transitions.Length);
        for (var i = 0; i < transitions.Length; i += 2)
        {
            Assert.True(transitions[i].IsDown);
            Assert.False(transitions[i + 1].IsDown);
            Assert.Equal(transitions[i].Key, transitions[i + 1].Key);
        }

        runtime.SetRunning(false);
        Assert.True(executor.StopAndDrain());
    }

    [Fact]
    public async Task GuardedDown_StaleCommandSkipsDownButUnconditionalUpDrains()
    {
        var runtime = RunningRuntime();
        var sender = new RecordingInputSender(blockDummy: true);
        using var executor = new InputExecutor(runtime, sender, new NullLoggerService());
        executor.Start();
        var blocker = EnqueueFence(executor);

        try
        {
            Assert.True(sender.DummyEntered.Wait(TimeSpan.FromSeconds(2)));
            var guard = new MutableGuard(true);
            Assert.True(executor.Enqueue(new InputCommand(Key.A, IsDown: true, Guard: guard)));
            Assert.True(executor.Enqueue(new InputCommand(Key.A, IsDown: false, Guard: guard)));

            guard.Allows = false;
            sender.ReleaseDummy.Set();
            Assert.True(await blocker);
            Assert.True(await EnqueueFence(executor));

            Assert.Equal(new[] { (Key.A, false) },
                sender.Transitions.Select(item => (item.Key, item.IsDown)).ToArray());
        }
        finally
        {
            sender.ReleaseDummy.Set();
            runtime.SetRunning(false);
            executor.StopAndDrain();
        }
    }

    [Fact]
    public async Task FailedDown_DoesNotStopLaterCommands()
    {
        var runtime = RunningRuntime();
        var sender = new RecordingInputSender(failFirstDown: true);
        using var executor = new InputExecutor(runtime, sender, new NullLoggerService());
        executor.Start();
        var failedDown = Completion();

        Assert.True(executor.Enqueue(new InputCommand(Key.A, IsDown: true, Completion: failedDown)));
        Assert.True(executor.Enqueue(new InputCommand(Key.B, IsDown: true)));
        Assert.True(executor.Enqueue(new InputCommand(Key.B, IsDown: false)));

        Assert.False(await failedDown.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.True(await EnqueueFence(executor));
        Assert.Equal(
            new[] { (Key.A, true), (Key.B, true), (Key.B, false) },
            sender.Transitions.Select(item => (item.Key, item.IsDown)).ToArray());

        runtime.SetRunning(false);
        Assert.True(executor.StopAndDrain());
    }

    [Fact]
    public async Task EnqueuePair_FailedGuardedDown_SkipsAcknowledgedUp()
    {
        var runtime = RunningRuntime();
        var sender = new RecordingInputSender(failFirstDown: true);
        using var executor = new InputExecutor(runtime, sender, new NullLoggerService());
        executor.Start();
        var guard = new MutableGuard(true);

        Assert.True(executor.EnqueuePair(
            new InputCommand(Key.A, IsDown: true, Guard: guard),
            new InputCommand(Key.A, IsDown: false)));
        Assert.True(await EnqueueFence(executor));

        Assert.Equal(new[] { (Key.A, true) },
            sender.Transitions.Select(item => (item.Key, item.IsDown)).ToArray());
        runtime.SetRunning(false);
        Assert.True(executor.StopAndDrain());
    }

    [Fact]
    public void PreparePairedUp_GuardedDownWithoutAcknowledgement_UsesFifoValueState()
    {
        var guard = new MutableGuard(true);
        var down = new InputCommand(Key.A, IsDown: true, Guard: guard);
        var up = new InputCommand(Key.A, IsDown: false);

        var pairedUp = InputExecutor.PreparePairedUp(in down, in up);

        Assert.Null(down.Acknowledgement);
        Assert.Null(pairedUp.Acknowledgement);
        Assert.False(pairedUp.RequireAcknowledgement);
        Assert.True(pairedUp.RequirePreviousCommandSuccess);
    }

    [Fact]
    public void PreparePairedUp_GuardedDownWithAcknowledgement_PreservesExistingObject()
    {
        var guard = new MutableGuard(true);
        var acknowledgement = new InputCommandAcknowledgement();
        var down = new InputCommand(
            Key.A,
            IsDown: true,
            Guard: guard,
            Acknowledgement: acknowledgement);
        var up = new InputCommand(Key.A, IsDown: false);

        var pairedUp = InputExecutor.PreparePairedUp(in down, in up);

        Assert.Same(acknowledgement, pairedUp.Acknowledgement);
        Assert.True(pairedUp.RequireAcknowledgement);
        Assert.False(pairedUp.RequirePreviousCommandSuccess);
    }

    [Fact]
    public void CapsDoubleNormal_CommandsUseSharedValueTokenWithoutAcknowledgementObjects()
    {
        var profile = DoubleNormalProfile();
        var runtime = RunningRuntime(profile);
        var queue = new RecordingInputQueue();
        using var random = new ThreadLocal<Random>(() => new Random(1));
        var remaps = new RemapStateMachine(runtime, queue, random, new NullLoggerService());

        Assert.True(HandleCaps(remaps, isDown: true));
        Assert.True(HandleCaps(remaps, isDown: false));

        var commands = queue.Commands.ToArray();
        Assert.Equal(2, commands.Length);
        Assert.Null(commands[0].Acknowledgement);
        Assert.Null(commands[1].Acknowledgement);
        Assert.NotEqual(0, commands[0].TapPairToken);
        Assert.Equal(commands[0].TapPairToken, commands[1].TapPairToken);
        Assert.False(commands[0].RequireTapPairToken);
        Assert.True(commands[1].RequireTapPairToken);
    }

    [Fact]
    public async Task PairedReleaseTap_PhysicalKeyTakesOverFailedRelease_WaitsForPhysicalUp()
    {
        var physicalDown = false;
        var upAttempts = 0;
        var sender = new RecordingInputSender
        {
            KeyResult = (_, down, _) =>
            {
                if (down || ++upAttempts != 1) return true;
                Volatile.Write(ref physicalDown, true);
                return false;
            }
        };
        using var executor = new InputExecutor(RunningRuntime(), sender, new NullLoggerService(),
            clock: () => 0, keyState: _ => Volatile.Read(ref physicalDown));
        executor.Start();
        var first = Completion();
        var second = Completion();
        var tap = new InputCommand(Key.A, IsDown: true, Kind: InputCommandKind.KeyTap, TapPairToken: 1);

        Assert.True(executor.Enqueue(tap with { Completion = first }));
        Assert.False(await first.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.True(executor.Enqueue(tap with { RequireTapPairToken = true, Completion = second }));
        Assert.True(await EnqueueFence(executor));

        Assert.Single(sender.Transitions, edge => edge.IsDown);
        Assert.False(second.Task.IsCompleted);
        Volatile.Write(ref physicalDown, false);
        Assert.True(await second.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(new[] { true, false }, sender.Transitions.TakeLast(2).Select(edge => edge.IsDown));
    }

    [Fact]
    public void CapsDoubleNormal_DisposePublishedWhileInitialDownBlocked_CompletesSecondTap()
    {
        var profile = DoubleNormalProfile();
        var runtime = RunningRuntime(profile);
        var sender = new RecordingInputSender(blockFirstDown: true);
        using var executor = new InputExecutor(runtime, sender, new NullLoggerService(), keyState: _ => false);
        using var random = new ThreadLocal<Random>(() => new Random(1));
        var remaps = new RemapStateMachine(runtime, executor, random, new NullLoggerService());
        executor.Start();

        try
        {
            Assert.True(HandleCaps(remaps, isDown: true));
            Assert.True(sender.DownEntered.Wait(TimeSpan.FromSeconds(2)));

            Assert.True(runtime.TryBeginDispose());
            runtime.SetRunning(false);
            remaps.ReleaseCapsStateOnly(preservePhysicalPairing: false);
            sender.ReleaseDown.Set();

            Assert.True(executor.StopAndDrain());
            Assert.Equal(
                new[] { true, false, true, false },
                sender.Transitions.Select(item => item.IsDown));
        }
        finally
        {
            sender.ReleaseDown.Set();
            executor.StopAndDrain();
        }
    }

    [Fact]
    public async Task CapsDoubleNormal_DebugLog_RecordsEachTapWithTimingAndModifiers()
    {
        var runtime = RunningRuntime(DoubleNormalProfile(Key.M));
        var logger = new NullLoggerService { IsEnabled = true };
        var keys = new bool[256];
        using var executor = new InputExecutor(runtime, new RecordingInputSender(), logger,
            keyState: vk => Volatile.Read(ref keys[vk]));
        using var random = new ThreadLocal<Random>(() => new Random(1));
        var remaps = new RemapStateMachine(runtime, executor, random, logger);
        executor.Start();

        try
        {
            Assert.True(HandleCaps(remaps, isDown: true));
            Assert.True(await EnqueueFence(executor));
            // Shift held at the release turns the closing tap into Shift+M for the game.
            Volatile.Write(ref keys[0x10], true);
            Assert.True(HandleCaps(remaps, isDown: false));
            Assert.True(await EnqueueFence(executor));

            // Hook-side and worker lines come from two threads, so only each line's presence is fixed.
            var messages = Snapshot(logger);
            Assert.Equal(4, messages.Length);
            Assert.Contains("Caps Lock 2x: Caps down → press tap M queued (pair 1)", messages);
            Assert.Single(messages, message => Regex.IsMatch(message,
                @"^Input: paired press tap M \(pair 1\) sent; held \d+ ms; modifiers held: none$"));
            Assert.Single(messages, message => Regex.IsMatch(message,
                @"^Caps Lock 2x: Caps up after \d+ ms → release tap M queued \(pair 1\)$"));
            Assert.Single(messages, message => Regex.IsMatch(message,
                @"^Input: paired release tap M \(pair 1\) sent; held \d+ ms, \d+ ms after its press tap; modifiers held: Shift$"));
        }
        finally
        {
            runtime.SetRunning(false);
            executor.StopAndDrain();
        }
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    public async Task CapsNormalRemap_DebugLog_CorrelatesHookEventsWithSendResults(
        bool useWindowsProfile, bool enableLogging, bool failFirstDown)
    {
        var profile = new Profile { Name = useWindowsProfile ? "Windows" : "Game", Executable = "game.exe" };
        profile.CapsLock.IsEnabled = true;
        profile.CapsLock.IsRemapEnabled = true;
        profile.CapsLock.RemapTarget = Key.M;
        var runtime = useWindowsProfile ? RunningRuntime() : RunningRuntime(profile);
        var logger = new NullLoggerService { IsEnabled = enableLogging };
        var sender = new RecordingInputSender(failFirstDown: failFirstDown);
        using var executor = new InputExecutor(runtime, sender, logger);
        using var random = new ThreadLocal<Random>(() => new Random(1));
        var remaps = new RemapStateMachine(runtime, executor, random, logger);
        if (useWindowsProfile) remaps.SetWindowsProfile(profile);
        executor.Start();

        Assert.True(HandleCaps(remaps, isDown: true, eventTime: 1000));
        Assert.True(HandleCaps(remaps, isDown: true, eventTime: 1200));
        Assert.True(HandleCaps(remaps, isDown: false, eventTime: 1250));
        Assert.True(await EnqueueFence(executor));

        Assert.Equal(new[] { (Key.M, true), (Key.M, true), (Key.M, false) },
            sender.Transitions.Select(item => (item.Key, item.IsDown)).ToArray());
        var messages = Snapshot(logger);
        if (!enableLogging)
        {
            Assert.Empty(messages);
            return;
        }

        var queued = messages.Where(message => message.StartsWith("[Caps Lock] Hook")).ToArray();
        Assert.Equal(3, queued.Length);
        var press = Regex.Match(queued[0], @"\bpress=\d+").Value;
        Assert.NotEmpty(press);
        Assert.All(queued, message => Assert.Contains($"{press} profile=\"{profile.Name}\" key=M", message));
        Assert.Contains("edge=DOWN source=\"Caps down\" eventMs=1000", queued[0]);
        Assert.Contains("edge=DOWN source=\"Caps repeat\" eventMs=1200", queued[1]);
        Assert.Contains("edge=UP source=\"Caps up\" eventMs=1250", queued[2]);
        Assert.All(queued, message => Assert.EndsWith("queued=True", message));
        var sends = messages.Where(message => message.StartsWith($"[Caps Lock] Worker {press} key=M ")).ToArray();
        Assert.Equal(2, sends.Count(message => message.Contains("edge=DOWN")));
        Assert.Single(sends, message => message.Contains("edge=UP"));
        Assert.All(sends, message => Assert.Matches(@"queueMs=\d+ elapsedMs=\d+ outcome=(accepted|rejected)$", message));
        Assert.Equal(failFirstDown ? 1 : 0, sends.Count(message => message.EndsWith("outcome=rejected")));
    }

    [Fact]
    public async Task CapsDoubleNormal_PressTapDroppedWhileTargetHeld_LogsDropAndSkippedRelease()
    {
        var runtime = RunningRuntime(DoubleNormalProfile(Key.M));
        var sender = new RecordingInputSender();
        var logger = new NullLoggerService { IsEnabled = true };
        using var executor = new InputExecutor(runtime, sender, logger, keyState: _ => false);
        using var random = new ThreadLocal<Random>(() => new Random(1));
        var remaps = new RemapStateMachine(runtime, executor, random, logger);
        executor.Start();

        try
        {
            // Another owner holds M, so neither tap of the pair may run.
            Assert.True(executor.Enqueue(new InputCommand(Key.M, IsDown: true)));
            Assert.True(HandleCaps(remaps, isDown: true));
            Assert.True(HandleCaps(remaps, isDown: false));
            Assert.True(executor.Enqueue(new InputCommand(Key.M, IsDown: false)));
            Assert.True(await EnqueueFence(executor));

            Assert.Equal(new[] { (Key.M, true), (Key.M, false) },
                sender.Transitions.Select(item => (item.Key, item.IsDown)).ToArray());
            var messages = Snapshot(logger);
            Assert.Contains("Input: paired press tap M (pair 1) dropped; M is held by another feature", messages);
            Assert.Contains("Input: paired release tap M (pair 1) skipped; its press tap was not sent", messages);
        }
        finally
        {
            runtime.SetRunning(false);
            executor.StopAndDrain();
        }
    }

    [Fact]
    public void CapsDoubleNormal_DebugLog_RecordsEarlyAndMissedReleases()
    {
        var runtime = RunningRuntime(DoubleNormalProfile(Key.M));
        var logger = new NullLoggerService { IsEnabled = true };
        using var random = new ThreadLocal<Random>(() => new Random(1));
        var remaps = new RemapStateMachine(runtime, new RecordingInputQueue(), random, logger);

        // A settings edit mid-press sends the release tap before the physical Caps up.
        Assert.True(HandleCaps(remaps, isDown: true));
        remaps.ReleaseCapsStateOnly(preservePhysicalPairing: true);
        Assert.True(HandleCaps(remaps, isDown: false));
        // The hook never sees this press's Caps up; the next press settles it first.
        Assert.True(HandleCaps(remaps, isDown: true, eventTime: 1000));
        Assert.True(HandleCaps(remaps, isDown: true, eventTime: 3000));

        Assert.Collection(logger.Messages,
            message => Assert.Equal("Caps Lock 2x: Caps down → press tap M queued (pair 1)", message),
            message => Assert.Matches(
                @"^Caps Lock 2x: input state released before the Caps up after \d+ ms → release tap M queued \(pair 1\)$", message),
            message => Assert.Matches(@"^Caps Lock: Caps up after \d+ ms; nothing left to send$", message),
            message => Assert.Equal("Caps Lock 2x: Caps down → press tap M queued (pair 2)", message),
            message => Assert.Equal(
                "Caps Lock: release was not observed (no Caps event for 2000 ms); treating this press as new", message),
            message => Assert.Matches(
                @"^Caps Lock 2x: missed Caps up settled after \d+ ms → release tap M queued \(pair 2\)$", message),
            message => Assert.Equal("Caps Lock 2x: Caps down → press tap M queued (pair 3)", message));
    }

    [Fact]
    public async Task KeyTap_CompletesAtomicallyBeforeFollowingTransition()
    {
        var runtime = RunningRuntime();
        var sender = new RecordingInputSender();
        using var executor = new InputExecutor(runtime, sender, new NullLoggerService());
        executor.Start();

        Assert.True(executor.Enqueue(new InputCommand(
            Key.A,
            IsDown: true,
            Kind: InputCommandKind.KeyTap)));
        Assert.True(executor.Enqueue(new InputCommand(Key.B, IsDown: true)));
        Assert.True(executor.Enqueue(new InputCommand(Key.B, IsDown: false)));
        Assert.True(await EnqueueFence(executor));

        Assert.Equal(
            new[] { (Key.A, true), (Key.A, false), (Key.B, true), (Key.B, false) },
            sender.Transitions.Select(item => (item.Key, item.IsDown)).ToArray());
        runtime.SetRunning(false);
        Assert.True(executor.StopAndDrain());
    }

    [Fact]
    public void StopAndDrain_StoppedRuntimeStillEnqueuesReleaseBeforeCompletingQueue()
    {
        var runtime = RunningRuntime();
        var sender = new RecordingInputSender();
        using var executor = new InputExecutor(runtime, sender, new NullLoggerService());
        executor.Start();
        runtime.SetRunning(false);

        Assert.True(executor.StopAndDrain(
            () =>
            {
                Assert.False(runtime.IsRunning);
                Assert.True(executor.Enqueue(new InputCommand(Key.A, IsDown: false)));
            },
            TimeSpan.FromSeconds(2)));

        Assert.Equal(new[] { (Key.A, false) },
            sender.Transitions.Select(item => (item.Key, item.IsDown)).ToArray());
        Assert.False(executor.Enqueue(new InputCommand(Key.B, IsDown: false)));
    }

    [Fact]
    public async Task TimedOutDrain_RefusesRestartUntilWorkerExitsThenAllowsRetry()
    {
        var runtime = RunningRuntime();
        var sender = new RecordingInputSender(blockDummy: true);
        using var executor = new InputExecutor(runtime, sender, new NullLoggerService());
        executor.Start();
        var blocker = EnqueueFence(executor);

        try
        {
            Assert.True(sender.DummyEntered.Wait(TimeSpan.FromSeconds(2)));
            Assert.False(executor.StopAndDrain(timeoutMilliseconds: 1));
            Assert.Throws<InvalidOperationException>(() => executor.Start());

            sender.ReleaseDummy.Set();
            Assert.True(await blocker);
            Assert.True(SpinWait.SpinUntil(() => !executor.IsWorkerAlive, TimeSpan.FromSeconds(2)));

            executor.Start();
            Assert.True(await EnqueueFence(executor));
            Assert.True(executor.StopAndDrain());
        }
        finally
        {
            sender.ReleaseDummy.Set();
            executor.StopAndDrain();
        }
    }

    [Fact]
    public void DisposePublishedAfterTapDown_StillSendsFinallyUp()
    {
        var runtime = RunningRuntime();
        var sender = new RecordingInputSender(blockFirstDown: true);
        using var executor = new InputExecutor(runtime, sender, new NullLoggerService());
        executor.Start();

        try
        {
            Assert.True(executor.Enqueue(new InputCommand(
                Key.A,
                IsDown: true,
                Kind: InputCommandKind.KeyTap)));
            Assert.True(sender.DownEntered.Wait(TimeSpan.FromSeconds(2)));

            Assert.True(runtime.TryBeginDispose());
            sender.ReleaseDown.Set();
            Assert.True(SpinWait.SpinUntil(() => sender.Transitions.Count == 2, TimeSpan.FromSeconds(2)));

            Assert.Equal(
                new[] { (Key.A, true), (Key.A, false) },
                sender.Transitions.Select(item => (item.Key, item.IsDown)).ToArray());
            Assert.True(executor.StopAndDrain());
        }
        finally
        {
            sender.ReleaseDown.Set();
            executor.StopAndDrain();
        }
    }

    [Fact]
    public void WindowsInputSender_EarlyReturnSkips_LogDefinitiveReasonsWithoutErrorCodes()
    {
        var logger = new NullLoggerService { IsEnabled = true };
        var sender = new WindowsInputSender(logger);

        // vk==0: no virtual-key mapping — the request never reaches SendInput, so the skip states
        // its reason without pretending an error code explains it.
        Assert.False(sender.SendKey(Key.None, isKeyDown: true));
        Assert.Contains("[Input] SendInput skipped: no virtual-key mapping for None", logger.Messages);

        // Range guard: same shape, with the rejected key visible in the entry.
        Assert.False(sender.SendVirtualKeyTap(0));
        Assert.False(sender.SendVirtualKeyTap(0x10000));
        Assert.Contains("[Input] SendInput skipped: virtual key 0x0 out of range", logger.Messages);
        Assert.Contains("[Input] SendInput skipped: virtual key 0x10000 out of range", logger.Messages);
    }

    private static InputRuntimeState RunningRuntime()
    {
        var runtime = new InputRuntimeState(FakeAutoRunTransport.MatchingForeground());
        runtime.SetRunning(true);
        return runtime;
    }

    private static InputRuntimeState RunningRuntime(Profile profile)
    {
        var runtime = RunningRuntime();
        runtime.SetActiveProfile(profile, 1);
        runtime.SetForegroundIdentity((IntPtr)100, 42, profile.NormalizedExecutable, 1);
        return runtime;
    }

    private static Profile DoubleNormalProfile(Key? remapTarget = null) => new()
    {
        Name = "Game",
        Executable = "game.exe",
        CapsLock =
        {
            IsEnabled = true,
            Mode = CapsLockMode.DoubleNormal,
            IsRemapEnabled = remapTarget is not null,
            RemapTarget = remapTarget
        }
    };

    private static bool HandleCaps(RemapStateMachine remaps, bool isDown, uint eventTime = 0) =>
        remaps.HandleKeyboardEvent(
            KeyInteropUtilities.ToVirtualKey(Key.CapsLock),
            isKeyDown: isDown,
            isKeyUp: !isDown,
            rightButtonPressed: false,
            eventTime);

    private static string[] Snapshot(NullLoggerService logger)
    {
        lock (logger.Messages)
        {
            return [.. logger.Messages];
        }
    }

    private static TaskCompletionSource<bool> Completion() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task<bool> EnqueueFence(InputExecutor executor)
    {
        var completion = Completion();
        Assert.True(executor.Enqueue(new InputCommand(
            Key.None,
            IsDown: false,
            Kind: InputCommandKind.DummyKey,
            Completion: completion)));
        return await completion.Task.WaitAsync(TimeSpan.FromSeconds(2));
    }

    private sealed class MutableGuard(bool allows) : IInputCommandGuard
    {
        private volatile bool _allows = allows;

        internal bool Allows
        {
            set => _allows = value;
        }

        public bool CanExecute(in InputCommand command) => _allows;
    }
}
