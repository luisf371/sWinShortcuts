using System.Diagnostics;
using System.Windows.Input;
using System.Windows.Threading;
using sWinShortcuts.Models;
using sWinShortcuts.Services;
using sWinShortcuts.ViewModels;
using Tests.Fakes;
using Xunit;

namespace Tests;

public sealed class MacroStatusTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(200)]
    [InlineData(1000)]
    public Task Playback_ProgressBurst_BoundsFullValidationAndKeepsLatestStatus(int rows) => MacroRecordingLifetimeTests.RunOnStaAsync(async () =>
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        using var input = MacroPlaybackTests.Create(new RecordingInputSender(), out var profile,
            Enumerable.Repeat(new MacroStep { Kind = MacroStepKind.Wait }, rows).ToArray());
        var store = new InMemoryProfileStore();
        store.Profiles.Add(profile);
        using var vm = new MainViewModel(new ProfileManager(store), new FakeDialogService(), new FakeDisplayService(),
            new RecordingColorControlService(), inputHookService: input, dispatcher: dispatcher);
        await vm.InitializeAsync();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var editor = vm.Profiles.Single(p => ReferenceEquals(p.Model, profile)).Macros;
        var validations = 0;
        editor.Definitions[0].PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MacroViewModel.Error)) validations++; };
        var inputQueued = 0;
        double inputDelay = -1;
        input.MacroSessionChanged += (_, _) =>
        {
            if (input.GetMacroSession().Mode != MacroSessionMode.Playing || Interlocked.Exchange(ref inputQueued, 1) != 0) return;
            var inputStarted = Stopwatch.GetTimestamp();
            dispatcher.BeginInvoke(DispatcherPriority.Input,
                new Action(() => inputDelay = Stopwatch.GetElapsedTime(inputStarted).TotalMilliseconds));
        };
        var started = Stopwatch.GetTimestamp();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        MacroPlaybackTests.Press(input, 0x75);
        while (input.GetMacroSession().Mode != MacroSessionMode.Idle || input.GetMacroSession().SessionId == 0)
            await Task.Delay(1);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var allocation = GC.GetAllocatedBytesForCurrentThread() - allocated;
        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        output.WriteLine($"{rows} rows: {validations} validations, {allocation:N0} UI-thread bytes, {elapsed:N0} ms to idle, {inputDelay:N0} ms input-priority delay.");
        Assert.InRange(validations, 1, 10);
        Assert.True(inputDelay >= 0);
        Assert.Equal("Idle", editor.SessionStatus);
        Assert.False(editor.IsPlaying);
    });

    [Fact]
    public Task SessionNotifications_Burst_RequeriesLatestStateAndShortcutConflict() => MacroRecordingLifetimeTests.RunOnStaAsync(async () =>
    {
        var profile = new Profile { Name = "Game", Executable = "game.exe" };
        profile.Macros.Definitions = [new MacroDefinition { IsEnabled = true, ShortcutKey = Key.F6,
            Steps = [.. MacroPresses.Press(Key.A)] }];
        var store = new InMemoryProfileStore();
        store.Profiles.Add(profile);
        var input = new FakeInputHookService();
        using var vm = new MainViewModel(new ProfileManager(store), new FakeDialogService(), new FakeDisplayService(),
            new RecordingColorControlService(), inputHookService: input, dispatcher: Dispatcher.CurrentDispatcher);
        await vm.InitializeAsync();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var editor = vm.Profiles.Single(p => ReferenceEquals(p.Model, profile)).Macros;
        var validations = 0;
        input.MacroShortcutError = (_, _) => { validations++; return "The shortcut was reassigned."; };
        for (var row = 1; row <= 500; row++)
        {
            input.MacroSession = new(1, profile, profile.Macros.Definitions[0].Id, MacroSessionMode.Playing, TimeSpan.Zero, row);
            input.RaiseMacroSessionChanged();
        }
        input.MacroSession = input.MacroSession with { Mode = MacroSessionMode.Idle };
        input.RaiseMacroSessionChanged();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal(1, validations);
        Assert.Equal("The shortcut was reassigned.", editor.Definitions[0].ValidationMessage);
        Assert.Equal("Idle", editor.SessionStatus);
    });

    [Theory]
    [InlineData(MacroSessionMode.Playing)]
    [InlineData(MacroSessionMode.Recording)]
    public Task SessionProgress_TimerReadsLatestRowsWithoutRevalidation(MacroSessionMode mode) => MacroRecordingLifetimeTests.RunOnStaAsync(async () =>
    {
        var profile = new Profile { Name = "Game", Executable = "game.exe" };
        profile.Macros.Definitions = [new MacroDefinition { Steps = [.. Enumerable.Repeat(new MacroStep { Kind = MacroStepKind.Wait }, 30)] }];
        var store = new InMemoryProfileStore();
        store.Profiles.Add(profile);
        var input = new FakeInputHookService();
        using var vm = new MainViewModel(new ProfileManager(store), new FakeDialogService(), new FakeDisplayService(),
            new RecordingColorControlService(), inputHookService: input, dispatcher: Dispatcher.CurrentDispatcher);
        await vm.InitializeAsync();
        var editor = vm.Profiles.Single(p => ReferenceEquals(p.Model, profile)).Macros;
        input.MacroSession = new(1, profile, profile.Macros.Definitions[0].Id, mode, TimeSpan.Zero, 1);
        input.RaiseMacroSessionChanged();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var validations = 0;
        input.MacroShortcutError = (_, _) => { validations++; return null; };
        // Progress changes no longer raise an event per row; the existing timer polls it.
        input.MacroSession = input.MacroSession with
        {
            RowCount = 27, Elapsed = TimeSpan.FromSeconds(2),
            WaitEndsAt = mode == MacroSessionMode.Playing ? TimeSpan.FromSeconds(3.5) : null
        };
        // Recording counts captured steps; playback names the step it is on out of the macro's total.
        var progress = mode == MacroSessionMode.Recording ? "00:02 · 27 steps" : "1.5 s left · step 27 of 30";
        var started = Stopwatch.GetTimestamp();
        while (!editor.SessionStatus.Contains(progress) && Stopwatch.GetElapsedTime(started).TotalSeconds < 3)
            await Task.Delay(10);
        Assert.Contains(progress, editor.SessionStatus);
        Assert.Equal(0, validations);
        input.MacroSession = input.MacroSession with { Mode = MacroSessionMode.Idle };
        input.RaiseMacroSessionChanged();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal("Idle", editor.SessionStatus);
    });

    [Fact]
    public Task Playback_CompletionsBeforeUiRefresh_KeepEachMacrosOwnTime() => MacroRecordingLifetimeTests.RunOnStaAsync(async () =>
    {
        var profile = new Profile { Name = "Game", Executable = "game.exe" };
        var first = new MacroDefinition { Label = "First" };
        var second = new MacroDefinition { Label = "Second" };
        profile.Macros.Definitions = [first, second];
        var store = new InMemoryProfileStore();
        store.Profiles.Add(profile);
        var input = new FakeInputHookService();
        using var vm = new MainViewModel(new ProfileManager(store), new FakeDialogService(), new FakeDisplayService(),
            new RecordingColorControlService(), inputHookService: input, dispatcher: Dispatcher.CurrentDispatcher);
        await vm.InitializeAsync();

        input.MacroSession = new MacroSessionSnapshot(1, profile, first.Id, MacroSessionMode.Idle, TimeSpan.FromMilliseconds(820), 0,
            Definition: first) { PlaybackCompleted = true };
        input.RaiseMacroSessionChanged();
        input.MacroSession = new MacroSessionSnapshot(2, profile, second.Id, MacroSessionMode.Idle, TimeSpan.FromSeconds(3), 0,
            Definition: second) { PlaybackCompleted = true };
        input.RaiseMacroSessionChanged();
        input.MacroSession = new(3, profile, first.Id, MacroSessionMode.Idle, TimeSpan.FromSeconds(10), 0);
        input.RaiseMacroSessionChanged();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        var editor = vm.Profiles.Single(p => ReferenceEquals(p.Model, profile)).Macros;
        Assert.Equal("Last run 0.820 s", editor.Definitions[0].LastRunText);
        Assert.Equal("Last run 3.000 s", editor.Definitions[1].LastRunText);
    });

    [Fact]
    public Task RecordingWaitingForOwner_NamesTheProfileInsteadOfTimingTheWait() => MacroRecordingLifetimeTests.RunOnStaAsync(async () =>
    {
        var profile = new Profile { Name = "Game", Executable = "game.exe" };
        profile.Macros.Definitions = [new MacroDefinition()];
        var store = new InMemoryProfileStore();
        store.Profiles.Add(profile);
        var input = new FakeInputHookService();
        using var vm = new MainViewModel(new ProfileManager(store), new FakeDialogService(), new FakeDisplayService(),
            new RecordingColorControlService(), inputHookService: input, dispatcher: Dispatcher.CurrentDispatcher);
        await vm.InitializeAsync();
        var editor = vm.Profiles.Single(p => ReferenceEquals(p.Model, profile)).Macros;

        input.MacroSession = new(1, profile, profile.Macros.Definitions[0].Id, MacroSessionMode.WaitingForRecordingTarget, TimeSpan.FromSeconds(9), 0);
        input.RaiseMacroSessionChanged();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        Assert.Equal("Switch to Game to start recording", editor.SessionStatus);
        Assert.False(editor.IsPlaying);
        input.MacroSession = input.MacroSession with { Mode = MacroSessionMode.Recording, Elapsed = TimeSpan.FromSeconds(1), RowCount = 3 };
        input.RaiseMacroSessionChanged();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal("Recording · 00:01 · 3 steps", editor.SessionStatus);
    });

    [Theory]
    [InlineData(MacroRecordingEndReason.Stopped, "Recording saved · 1 step added.")]
    [InlineData(MacroRecordingEndReason.RowLimit, "Recording saved · 1 step added · stopped at the 1000-step limit.")]
    [InlineData(MacroRecordingEndReason.DurationLimit, "Recording saved · 1 step added · stopped at the 10-minute limit.")]
    public void ShowRecordingResult_EndReason_ReadsAsPlainWords(MacroRecordingEndReason reason, string expected)
    {
        var profile = new Profile { Name = "Game", Executable = "game.exe" };
        using var editor = new MacrosViewModel(profile, () => { });

        editor.ShowRecordingResult(new MacroRecordingResult(1, profile, Guid.NewGuid(), [new MacroStep()], reason, false));

        Assert.Equal(expected, editor.SessionStatus);
    }
}
