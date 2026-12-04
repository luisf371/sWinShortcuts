using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using sWinShortcuts.Models;
using sWinShortcuts.Utilities;
using MouseButton = sWinShortcuts.Models.MouseButton;

namespace sWinShortcuts.Services.Input;

internal sealed class MacroPhysicalState : IMacroInputContext
{
    private const int DOWN = 1, SUPPRESSED = 2, TAKEOVER = 4, ACTIVATION = 8, RECORDING_PASSTHROUGH = 16, PLAY_THROUGH = 32;
    private const int FORWARDED_DOWN = 64, FORWARDED_EXTENDED_DOWN = 128;
    private const int FORWARDED_DOWN_MASK = FORWARDED_DOWN | FORWARDED_EXTENDED_DOWN;
    // Sided VKs only: the hook never reports the generic 0x10-0x12.
    private static readonly int[] ModifierVirtualKeys = [0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C];
    // Alt and Win stay excluded: keys sent under a held Alt or Win become Windows shortcuts (Alt+Tab, Win+D).
    private static readonly int[] PlayThroughVirtualKeys = [0xA0, 0xA1, 0xA2, 0xA3];
    private readonly int[] _keys = new int[256];
    private readonly int[] _buttons = new int[6];
    private readonly int[] _keyRevisions = new int[256];
    private int _takeovers;
    private int _playThroughSession;

    internal bool HasTakeovers => Volatile.Read(ref _takeovers) != 0;
    // Gates new macro output. Shift/Ctrl held through a Start-on-press activation keep reaching the target with
    // the macro's keys until released; a fresh modifier press still pauses output.
    public bool PhysicalModifiersDown
    {
        get
        {
            if (Volatile.Read(ref _playThroughSession) == 0) return Modifiers != ModifierKeys.None;
            foreach (var vk in ModifierVirtualKeys)
                if ((KeyState(vk) & (DOWN | ACTIVATION | PLAY_THROUGH)) == DOWN) return true;
            return false;
        }
    }
    // A consumed activation is held physically but never reaches the target application.
    public bool IsPhysicalKeyDown(int vk) => (uint)vk < 256 && (KeyState(vk) & (DOWN | ACTIVATION)) == DOWN;
    internal bool IsRawKeyDown(int vk) => (uint)vk < 256 && (KeyState(vk) & DOWN) != 0;
    internal int KeyState(int vk) => Volatile.Read(ref _keys[vk]);
    internal bool HasForwardedKeyDown(int vk, bool extended) =>
        (uint)vk < 256 && (KeyState(vk) & ForwardedDownBit(extended)) != 0;

    internal void MarkForwardedKeyDown(int vk, bool extended)
    {
        if ((uint)vk < 256) Interlocked.Or(ref _keys[vk], ForwardedDownBit(extended));
    }

    internal void ClearForwardedKeyDown(int vk, bool extended)
    {
        if ((uint)vk < 256) Interlocked.And(ref _keys[vk], ~ForwardedDownBit(extended));
    }

    internal void ClearForwardedKeyState()
    {
        for (var vk = 0; vk < _keys.Length; vk++)
            Interlocked.And(ref _keys[vk], ~FORWARDED_DOWN_MASK);
    }

    private static int ForwardedDownBit(bool extended) => extended ? FORWARDED_EXTENDED_DOWN : FORWARDED_DOWN;

    public bool IsPhysicalMouseButtonDown(MouseButton button) => (ButtonState(button) & (DOWN | ACTIVATION)) == DOWN;
    internal bool IsRawMouseButtonDown(MouseButton button) => (ButtonState(button) & DOWN) != 0;
    internal int ButtonState(MouseButton button) => Volatile.Read(ref _buttons[(int)button]);
    internal bool HasMouseActivations
    {
        get
        {
            for (var i = 1; i < _buttons.Length; i++)
                if (WasActivation(Volatile.Read(ref _buttons[i]))) return true;
            return false;
        }
    }
    public bool HasPhysicalKeyTakeover(int vk) => (uint)vk < 256 && (Volatile.Read(ref _keys[vk]) & (DOWN | TAKEOVER)) == (DOWN | TAKEOVER);
    public bool HasPhysicalMouseTakeover(MouseButton button) => (Volatile.Read(ref _buttons[(int)button]) & (DOWN | TAKEOVER)) == (DOWN | TAKEOVER);
    internal bool AnyMouseButtonDown => IsPhysicalMouseButtonDown(MouseButton.Left) || IsPhysicalMouseButtonDown(MouseButton.Right) ||
        IsPhysicalMouseButtonDown(MouseButton.Middle) || IsPhysicalMouseButtonDown(MouseButton.XButton1) || IsPhysicalMouseButtonDown(MouseButton.XButton2);
    internal int KeyRevision(int vk) => Volatile.Read(ref _keyRevisions[vk]);
    internal static bool WasDown(int state) => (state & DOWN) != 0;
    internal static bool WasSuppressed(int state) => (state & SUPPRESSED) != 0;
    internal static bool WasTakeover(int state) => (state & TAKEOVER) != 0;
    internal static bool WasActivation(int state) => (state & ACTIVATION) != 0;
    internal static bool WasRecordingPassThrough(int state) => (state & RECORDING_PASSTHROUGH) != 0;

    internal ModifierKeys Modifiers =>
        ((IsPhysicalKeyDown(0xA2) || IsPhysicalKeyDown(0xA3)) ? ModifierKeys.Control : 0) |
        ((IsPhysicalKeyDown(0xA4) || IsPhysicalKeyDown(0xA5)) ? ModifierKeys.Alt : 0) |
        ((IsPhysicalKeyDown(0xA0) || IsPhysicalKeyDown(0xA1)) ? ModifierKeys.Shift : 0) |
        ((IsPhysicalKeyDown(0x5B) || IsPhysicalKeyDown(0x5C)) ? ModifierKeys.Windows : 0);

    // Each modifier in `modifiers` is held on its saved side: the right key when its flag is in `right`, else the
    // left key. The hook reports sided VKs only.
    internal bool SidesHeld(ModifierKeys modifiers, ModifierKeys right) =>
        SideHeld(modifiers, right, ModifierKeys.Control, 0xA2, 0xA3) &&
        SideHeld(modifiers, right, ModifierKeys.Alt, 0xA4, 0xA5) &&
        SideHeld(modifiers, right, ModifierKeys.Shift, 0xA0, 0xA1) &&
        SideHeld(modifiers, right, ModifierKeys.Windows, 0x5B, 0x5C);

    private bool SideHeld(ModifierKeys modifiers, ModifierKeys right, ModifierKeys flag, int leftVk, int rightVk) =>
        (modifiers & flag) == 0 || IsPhysicalKeyDown((right & flag) != 0 ? rightVk : leftVk);

    internal static ModifierKeys ModifierForKey(int vk) => vk switch
    {
        0x11 or 0xA2 or 0xA3 => ModifierKeys.Control,
        0x12 or 0xA4 or 0xA5 => ModifierKeys.Alt,
        0x10 or 0xA0 or 0xA1 => ModifierKeys.Shift,
        0x5B or 0x5C => ModifierKeys.Windows,
        _ => ModifierKeys.None
    };

    internal int ObserveKey(int vk, bool down, bool activation = false)
    {
        var previous = Volatile.Read(ref _keys[vk]);
        // The keyboard callback already cleared the matching forwarded bit. The other key may still be held.
        Volatile.Write(ref _keys[vk], down ? previous | DOWN | (activation ? ACTIVATION : 0) : previous & FORWARDED_DOWN_MASK);
        if (!down && WasTakeover(previous)) Interlocked.Decrement(ref _takeovers);
        if (down && !WasDown(previous)) Interlocked.Increment(ref _keyRevisions[vk]);
        return previous;
    }

    internal int ObserveButton(MouseButton button, bool down, bool activation = false)
    {
        var index = (int)button;
        var previous = Volatile.Read(ref _buttons[index]);
        Volatile.Write(ref _buttons[index], down ? previous | DOWN | (activation ? ACTIVATION : 0) : 0);
        if (!down && WasTakeover(previous)) Interlocked.Decrement(ref _takeovers);
        return previous;
    }

    internal void CompleteKey(int vk, bool down, bool suppressed, bool recordingPaused)
    {
        if (down && suppressed) Interlocked.Or(ref _keys[vk], SUPPRESSED);
        else if (down && recordingPaused && !WasSuppressed(KeyState(vk)))
            Interlocked.Or(ref _keys[vk], RECORDING_PASSTHROUGH);
    }

    internal void CompleteButton(MouseButton button, bool down, bool suppressed)
    {
        if (down && suppressed) Interlocked.Or(ref _buttons[(int)button], SUPPRESSED);
    }

    // Hook thread, at a Start-on-press activation. A key's play-through mark ends at its UP. The session
    // flag ends with playback, so a later on-release session ignores marks left on keys still held.
    internal void BeginModifierPlayThrough()
    {
        foreach (var vk in PlayThroughVirtualKeys)
            if (IsPhysicalKeyDown(vk)) Interlocked.Or(ref _keys[vk], PLAY_THROUGH);
        Volatile.Write(ref _playThroughSession, 1);
    }

    internal void EndModifierPlayThrough() => Volatile.Write(ref _playThroughSession, 0);

    internal void TakeKey(int vk)
    {
        if (!WasTakeover(Interlocked.Or(ref _keys[vk], TAKEOVER))) Interlocked.Increment(ref _takeovers);
    }
    internal void TakeButton(MouseButton button)
    {
        if (!WasTakeover(Interlocked.Or(ref _buttons[(int)button], TAKEOVER))) Interlocked.Increment(ref _takeovers);
    }

    internal void Seed(Func<int, bool> unknownState, bool buttonsSwapped = false)
    {
        for (var vk = 0; vk < _keys.Length; vk++)
        {
            var previous = KeyState(vk);
            var down = vk is not (0x10 or 0x11 or 0x12) && unknownState(vk);
            Volatile.Write(ref _keys[vk], down
                ? DOWN | (previous & (ACTIVATION | RECORDING_PASSTHROUGH | TAKEOVER | FORWARDED_DOWN_MASK)) : 0);
            if (!down && WasTakeover(previous)) Interlocked.Decrement(ref _takeovers);
        }
        // GetAsyncKeyState reports physical buttons; low-level mouse messages are logical.
        for (var i = 1; i < _buttons.Length; i++)
        {
            var previous = Volatile.Read(ref _buttons[i]);
            var down = unknownState(MouseVirtualKey(i, buttonsSwapped));
            Volatile.Write(ref _buttons[i], down ? DOWN | (previous & (TAKEOVER | ACTIVATION)) : 0);
            if (!down && WasTakeover(previous)) Interlocked.Decrement(ref _takeovers);
        }
    }

    private static int MouseVirtualKey(int button, bool buttonsSwapped) => button switch
    {
        1 => buttonsSwapped ? 2 : 1,
        2 => buttonsSwapped ? 1 : 2,
        _ => button + 1
    };

    internal void ReconcileActivationPairs(Func<int, bool> unknownState, bool buttonsSwapped = false)
    {
        // Safe during cleanup: consumed pairs never reached the target application.
        for (var vk = 0; vk < _keys.Length; vk++)
        {
            if (WasActivation(KeyState(vk)) && !unknownState(vk))
            {
                Interlocked.And(ref _keys[vk], ~FORWARDED_DOWN_MASK);
                ObserveKey(vk, false);
            }
        }
        for (var i = 1; i < _buttons.Length; i++)
            if (WasActivation(Volatile.Read(ref _buttons[i])) && !unknownState(MouseVirtualKey(i, buttonsSwapped)))
                ObserveButton((MouseButton)i, false);
    }

    internal (bool[] Keys, bool[] Buttons) CaptureHeld()
    {
        var keys = new bool[256];
        var buttons = new bool[6];
        // Activation pairs filter their own UP before capture; they must not seed recorder preholds.
        for (var i = 0; i < keys.Length; i++) keys[i] = IsPhysicalKeyDown(i);
        for (var i = 1; i < buttons.Length; i++) buttons[i] = IsPhysicalMouseButtonDown((MouseButton)i);
        return (keys, buttons);
    }
}

/// <summary>One worker owns playback, waits and retirement. Hooks only publish fixed-state requests.</summary>
internal sealed class MacroStateMachine : IInputCommandGuard, IDisposable
{
    internal const int EMERGENCY_STOP_VK = 0x7B;
    private const int COLOR_POLL_INTERVAL_MS = 50;
    private sealed record Entry(Profile Owner, MacroDefinition Definition, int VirtualKey);
    private sealed record Status(MacroSessionSnapshot Value);
    private sealed record RecordingRequest(Profile Owner, Guid MacroId, int AvailableRows, TaskCompletionSource<MacroRecordingResult> Completion);

    private readonly InputRuntimeState _runtime;
    private readonly InputExecutor _executor;
    private readonly MacroPhysicalState _physical;
    private readonly AutoRunStateMachine _autoRun;
    private readonly ILoggerService _logger;
    private readonly Action _prepareRecording;
    private readonly Func<Action, Task> _onHookThread;
    private readonly Func<(int X, int Y)> _cursor;
    private readonly (int X, int Y)[] _savedPositions = new (int, int)[MacroValidation.MaxPositionSlots];
    private readonly Func<Rectangle[]> _monitors;
    private readonly Func<int, int, int?> _readScreenPixel;
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _worker;
    private readonly Key[] _intendedModifiers = new Key[256];
    private readonly int[] _modifierRevisions = new int[256];
    private Entry[] _lookup = [];
    private Entry? _pending;
    private RecordingRequest? _recordRequest;
    private MacroRecorder? _recorder;
    private Status _status = new(new MacroSessionSnapshot(0, null, Guid.Empty, MacroSessionMode.Idle, TimeSpan.Zero, 0));
    private ForegroundIdentitySnapshot? _foreground;
    private long _sessionId;
    private long _startedAt;
    private int _busy;
    private int _requestReady;
    private int _cancelled;
    private int _mouseFrozen;
    private int _recordStopRequested;
    private int _disposed;
    private int _closing;
    private Rectangle[]? _movementMonitors;
    private string? _failure;

    internal MacroStateMachine(InputRuntimeState runtime, InputExecutor executor, MacroPhysicalState physical,
        AutoRunStateMachine autoRun, ILoggerService logger, Action prepareRecording, Func<Action, Task> onHookThread,
        Func<(int X, int Y)>? cursor = null, Func<Rectangle[]>? monitors = null,
        Func<int, int, int?>? readScreenPixel = null)
    {
        _runtime = runtime;
        _executor = executor;
        _physical = physical;
        _autoRun = autoRun;
        _logger = logger;
        _prepareRecording = prepareRecording;
        _onHookThread = onHookThread;
        _cursor = cursor ?? ReadCursor;
        _monitors = monitors ?? WindowsInputSender.GetPhysicalMonitorBounds;
        _readScreenPixel = readScreenPixel ?? DisplayService.ReadScreenPixel;
        _worker = new Thread(Work) { IsBackground = true, Name = "Macro playback" };
        _worker.Start();
    }

    internal event EventHandler? Changed;
    internal bool IsBusy => Volatile.Read(ref _busy) != 0;
    internal bool CancelsOnMouseMovement => Volatile.Read(ref _requestReady) != 0 && Current() &&
        !IsRecording && _pending?.Definition.CancelOnMouseMovement == true;
    // Current() is the failsafe: any cancel lifts the freeze at the next mouse event, even with the worker stuck in a native call.
    internal bool FreezesMouseMovement => Volatile.Read(ref _mouseFrozen) != 0 && Current();
    internal bool IsRecording => Volatile.Read(ref _recordRequest) is not null;

    internal MacroSessionSnapshot GetSession()
    {
        var value = Volatile.Read(ref _status).Value;
        return IsBusy && value.Mode is not (MacroSessionMode.Idle or MacroSessionMode.Faulted)
            ? value with { Elapsed = Stopwatch.GetElapsedTime(Volatile.Read(ref _startedAt)) }
            : value;
    }

    // The toggle codes come from KeyInteropUtilities.ToAppToggleCode.
    internal void Rebuild(Profile? profile, Profile? windows, int colorCode, int crosshairCode, int rapidFireCode)
    {
        var entries = new List<Entry>();
        if (profile is { IsEnabled: true, IsWindowsProfile: false } && profile.Macros.IsEnabled && !profile.IsPersistenceSuspended &&
            MacroValidation.GetFormatError(profile.Macros) is null)
        {
            foreach (var definition in profile.Macros.Definitions)
            {
                if (definition.IsEnabled && MacroValidation.GetPlaybackError(definition) is null &&
                    GetShortcutError(profile, definition.Id, windows, colorCode, crosshairCode, rapidFireCode) is null)
                    entries.Add(new Entry(profile, definition with { Steps = (MacroStep[])definition.Steps.Clone() },
                        KeyInteropUtilities.ToVirtualKey(definition.ShortcutKey)));
            }
        }
        Volatile.Write(ref _lookup, entries.ToArray());
        RaiseChanged();
    }

    internal void Invalidate(Profile owner)
    {
        if (ReferenceEquals(owner, _runtime.ActiveProfile)) Volatile.Write(ref _lookup, []);
        Cancel("Macro settings changed.", owner, playbackOnly: true);
    }

    internal static string? GetShortcutError(Profile profile, Guid id, Profile? windows, int colorCode, int crosshairCode, int rapidFireCode)
    {
        var definition = Array.Find(profile.Macros.Definitions, m => m.Id == id);
        if (definition is null || definition.ShortcutTrigger.Kind == InputTriggerKind.None) return null;
        var mods = definition.ShortcutModifiers;
        // LCtrl+S and RCtrl+S are different shortcuts.
        if (profile.Macros.Definitions.Any(m => m.Id != id && m.IsEnabled && m.ShortcutTrigger == definition.ShortcutTrigger && m.ShortcutModifiers == mods &&
            ((m.ShortcutRightModifiers ^ definition.ShortcutRightModifiers) & mods) == 0))
            return "Another enabled macro uses this shortcut.";
        if (definition.ShortcutMouseButton is { } button)
        {
            if ((mods & ModifierKeys.Alt) != 0 && profile.AltMouse.IsEnabled &&
                profile.AltMouse.Bindings.TryGetValue(button, out var mouseBinding) && mouseBinding.SuppressOriginalWhileAltIsHeld)
                return "An Alt + Shortcut binding uses this shortcut.";
            if (button == MouseButton.Right && profile.RightClickHoldBreath.IsEnabled)
                return "Hold-Breath uses the right mouse button.";
            if (button == MouseButton.Left && profile.RapidFire.IsEnabled)
                return "Rapid Fire uses the left mouse button.";
            if (profile.RightClickHoldBreath.IsEnabled && profile.RightClickHoldBreath.SuppressEarlyCancelInput &&
                profile.RightClickHoldBreath.PanicTrigger == definition.ShortcutTrigger)
                return "Hold-Breath Early Cancel uses this mouse button.";
            return null;
        }
        var vk = KeyInteropUtilities.ToVirtualKey(definition.ShortcutKey);
        if (vk == EMERGENCY_STOP_VK) return "F12 is reserved for emergency cancellation.";
        var right = definition.ShortcutRightModifiers;
        if (FiresAppToggle(colorCode, vk, mods, right) || FiresAppToggle(crosshairCode, vk, mods, right) ||
            FiresAppToggle(rapidFireCode, vk, mods, right))
            return "This key is assigned to an app-level toggle.";
        if ((mods & ModifierKeys.Windows) != 0 && windows is { IsEnabled: true } && windows.WindowsLauncher.IsEnabled &&
            windows.WindowsLauncher.Launchers.TryGetValue(definition.ShortcutKey, out var launcher) && !string.IsNullOrWhiteSpace(launcher.Path))
            return "Windows Launcher uses this shortcut.";
        if ((mods & ModifierKeys.Alt) != 0 && profile.AltKeyboard.IsEnabled &&
            profile.AltKeyboard.Bindings.TryGetValue(definition.ShortcutKey, out var binding) && (binding.TapKey.HasValue || binding.HoldKey.HasValue))
            return "An Alt + Shortcut binding uses this shortcut.";
        if (profile.CombinedMappings.IsEnabled && profile.CombinedMappings.Mappings.Any(m =>
            m.Source.Kind == InputTriggerKind.KeyboardKey && m.Source.Key == definition.ShortcutKey))
            return "Key Mapping uses this key.";
        if (definition.ShortcutKey == Key.CapsLock &&
            RemapStateMachine.GetEffectiveCapsLockSettings(profile, windows) is { } caps &&
            (caps.Mode != CapsLockMode.Normal || caps.IsRemapEnabled))
            return "Caps Lock behavior uses this key.";
        // Auto-Run fires when its modifiers are held on their saved sides, extras allowed, so the macro conflicts only
        // when it holds every one of them on the same side.
        if (profile.AutoRun.IsEnabled && profile.AutoRun.TriggerKey == definition.ShortcutKey &&
            (mods & profile.AutoRun.TriggerModifier) == profile.AutoRun.TriggerModifier &&
            ((definition.ShortcutRightModifiers ^ profile.AutoRun.TriggerRightModifiers) & profile.AutoRun.TriggerModifier) == 0)
            return "Auto-Run uses this shortcut.";
        if (profile.RightClickHoldBreath.IsEnabled && profile.RightClickHoldBreath.SuppressEarlyCancelInput &&
            profile.RightClickHoldBreath.PanicTrigger == InputTrigger.FromKey(definition.ShortcutKey))
            return "Hold-Breath Early Cancel uses this key.";
        return null;
    }

    // An app toggle fires when its modifiers are held on their saved sides, extras allowed, so a macro shortcut
    // conflicts only when it holds every one of them on the same side.
    private static bool FiresAppToggle(int code, int vk, ModifierKeys mods, ModifierKeys right)
    {
        var toggleMods = KeyInteropUtilities.AppToggleModifiers(code);
        return KeyInteropUtilities.AppToggleVirtualKey(code) == vk && (mods & toggleMods) == toggleMods &&
               ((right ^ KeyInteropUtilities.AppToggleRightModifiers(code)) & toggleMods) == 0;
    }

    // null continues ordinary feature dispatch; true suppresses a pair; false gives a physical takeover priority.
    internal bool? HandleKey(int vk, bool down, int previous, bool allowActivation = true)
    {
        if (MacroPhysicalState.WasActivation(previous))
        {
            _physical.ObserveKey(vk, down, activation: true);
            _wake.Set();
            return true;
        }
        if (vk == EMERGENCY_STOP_VK && IsBusy && down && !MacroPhysicalState.WasDown(previous))
        {
            _physical.ObserveKey(vk, down, activation: true);
            Cancel("Stopped with F12.");
            return true;
        }
        if (TryActivate(vk, null, down, previous, allowActivation)) return true;
        _physical.ObserveKey(vk, down);
        if (_physical.HasPhysicalKeyTakeover(vk) || MacroPhysicalState.WasTakeover(previous)) return false;
        if (down && !MacroPhysicalState.WasSuppressed(previous) && _executor.IsMacroKeyOwned(vk))
        {
            _physical.TakeKey(vk);
            if (_logger.IsEnabled)
                _logger.Log($"[Macros] Physical key takeover session={_sessionId} {MacroTag} vk=0x{vk:X2} key={KeyInterop.KeyFromVirtualKey(vk)} " +
                    $"modifier={MacroPhysicalState.ModifierForKey(vk) != ModifierKeys.None}");
            if (MacroPhysicalState.ModifierForKey(vk) == ModifierKeys.None) Cancel("Physical input took over a macro key.");
            _wake.Set();
            return false;
        }
        if (IsBusy && (MacroPhysicalState.ModifierForKey(vk) != ModifierKeys.None || !down)) _wake.Set();
        return null;
    }

    private bool TryActivate(int vk, MouseButton? button, bool down, int previous, bool allowActivation)
    {
        if (allowActivation && Volatile.Read(ref _closing) == 0 && !IsRecording && down && !MacroPhysicalState.WasDown(previous) &&
            _runtime.AdvancedModeEnabled && _runtime.ProfileInputGenerationIsCurrent())
        {
            var mods = _physical.Modifiers & ~MacroPhysicalState.ModifierForKey(vk);
            var lookup = Volatile.Read(ref _lookup);
            foreach (var entry in lookup)
            {
                if (entry.Definition.ShortcutMouseButton != button || (button is null && entry.VirtualKey != vk) ||
                    entry.Definition.ShortcutModifiers != mods || !_physical.SidesHeld(mods, entry.Definition.ShortcutRightModifiers) ||
                    !ReferenceEquals(entry.Owner, _runtime.ActiveProfile)) continue;
                if (button is { } mouse) _physical.ObserveButton(mouse, down, activation: true);
                else _physical.ObserveKey(vk, down, activation: true);
                if (Interlocked.CompareExchange(ref _busy, 1, 0) == 0)
                {
                    Volatile.Write(ref _cancelled, 0);
                    _failure = null;
                    _foreground = _runtime.ForegroundIdentity;
                    _pending = entry;
                    if (entry.Definition.StartOnPress) _physical.BeginModifierPlayThrough();
                    Interlocked.Increment(ref _sessionId);
                    Volatile.Write(ref _startedAt, Stopwatch.GetTimestamp());
                    if (!ReferenceEquals(lookup, Volatile.Read(ref _lookup))) Volatile.Write(ref _cancelled, 1);
                    Volatile.Write(ref _requestReady, 1);
                    _wake.Set();
                }
                else if (_pending is { } pending && pending.Definition.ToggleMode &&
                    pending.Definition.Id == entry.Definition.Id && ReferenceEquals(pending.Owner, entry.Owner))
                {
                    Cancel("Stopped with the macro shortcut.", entry.Owner, playbackOnly: true);
                }
                return true;
            }
        }
        return false;
    }

    internal bool? HandleButton(MouseButton button, bool down, int previous, bool allowActivation = true)
    {
        if (MacroPhysicalState.WasActivation(previous))
        {
            _physical.ObserveButton(button, down, activation: true);
            _wake.Set();
            return true;
        }
        if (TryActivate(0, button, down, previous, allowActivation)) return true;
        // Classify first: a consumed DOWN must never look like physical takeover to the executor.
        _physical.ObserveButton(button, down);
        if (_physical.HasPhysicalMouseTakeover(button) || MacroPhysicalState.WasTakeover(previous)) return false;
        if (down && !MacroPhysicalState.WasSuppressed(previous) && _executor.IsMacroMouseOwned(button))
        {
            _physical.TakeButton(button);
            if (_logger.IsEnabled) _logger.Log($"[Macros] Physical mouse takeover session={_sessionId} {MacroTag} button={button}");
            Cancel("Physical input took over a macro mouse button.");
            return false;
        }
        return null;
    }

    // Hook thread. A take starts at the first input once its owner is the settled active profile, so the click
    // or Alt+Tab that brought the window forward is never recorded; earlier edges only seed preheld state.
    internal void Capture(in RecordedMacroEvent input)
    {
        var recorder = Volatile.Read(ref _recorder);
        if (recorder is null) return;
        if (!recorder.HasStarted)
        {
            if (!RecordingOwnerIsActive())
            {
                recorder.ObserveBeforeStart(input);
                return;
            }
            recorder.Start(input.Timestamp);
            _wake.Set();
        }
        recorder.Capture(input);
    }

    private bool RecordingOwnerIsActive() => Volatile.Read(ref _recordRequest) is { } request &&
        ReferenceEquals(_runtime.ActiveProfile, request.Owner) && _runtime.ProfileInputGenerationIsCurrent();

    internal void StopRecording()
    {
        Volatile.Write(ref _recordStopRequested, 1);
        Volatile.Read(ref _recorder)?.RequestStop(MacroRecordingEndReason.Stopped);
        _wake.Set();
    }
    internal void StopFromControl(Key? key)
    {
        Volatile.Read(ref _recorder)?.StopFromControl(key.HasValue ? Interop.NativeMethods.WM_KEYDOWN : Interop.NativeMethods.WM_LBUTTONDOWN,
            key.HasValue ? KeyInteropUtilities.ToVirtualKey(key.Value) : 0);
        _wake.Set();
    }

    internal void StopBeforeExecutorClose()
    {
        Volatile.Write(ref _closing, 1);
        Cancel("Input service stopped.");
        if (IsBusy) _executor.Enqueue(new InputCommand(Key.None, false, Kind: InputCommandKind.MacroCleanup, Token: _sessionId));
    }

    internal async Task<bool> RetireAsync()
    {
        Volatile.Write(ref _closing, 1);
        Cancel("Input service is closing.");
        var started = Stopwatch.GetTimestamp();
        while (IsBusy)
        {
            if (Stopwatch.GetElapsedTime(started).TotalSeconds >= 2)
            {
                Volatile.Write(ref _closing, 0);
                return false;
            }
            await Task.Delay(10).ConfigureAwait(false);
        }
        return true;
    }

    internal void ResumeAdmission() => Volatile.Write(ref _closing, 0);

    internal Task<MacroRecordingResult> RecordAsync(Profile owner, Guid macroId, int availableRows, CancellationToken cancellationToken)
    {
        var definition = Array.Find(owner.Macros.Definitions, macro => macro.Id == macroId);
        if (owner.IsWindowsProfile || !owner.IsEnabled || owner.IsPersistenceSuspended || definition is null ||
            availableRows <= 0 || definition.Steps.Length >= MacroValidation.MaxSteps ||
            Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _closing) != 0)
            return Task.FromResult(new MacroRecordingResult(0, owner, macroId, [], MacroRecordingEndReason.Faulted, false,
                "Select an editable application macro with available step capacity."));
        availableRows = Math.Min(availableRows, MacroValidation.MaxSteps - definition.Steps.Length);
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            return Task.FromResult(new MacroRecordingResult(0, owner, macroId, [], MacroRecordingEndReason.Faulted, false, "A macro session is already active."));
        var completion = new TaskCompletionSource<MacroRecordingResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Volatile.Write(ref _recordStopRequested, 0);
        _recordRequest = new RecordingRequest(owner, macroId, availableRows, completion);
        _pending = null;
        _failure = null;
        Volatile.Write(ref _cancelled, cancellationToken.IsCancellationRequested ? 1 : 0);
        var sessionId = Interlocked.Increment(ref _sessionId);
        Volatile.Write(ref _startedAt, Stopwatch.GetTimestamp());
        Volatile.Write(ref _requestReady, 1);
        _wake.Set();
        return AwaitRecordingAsync(completion.Task, sessionId, cancellationToken);
    }

    private async Task<MacroRecordingResult> AwaitRecordingAsync(Task<MacroRecordingResult> result, long sessionId, CancellationToken cancellationToken)
    {
        using var registration = cancellationToken.Register(() =>
        {
            if (Volatile.Read(ref _sessionId) == sessionId) Cancel("Recording was cancelled.");
        });
        return await result.ConfigureAwait(false);
    }

    // Log-only: names the macro and profile of the current session (allocates; call behind IsEnabled).
    private string MacroTag => $"macro=\"{_pending?.Definition.Label ?? (_recordRequest is null ? "?" : "<recording>")}\" " +
        $"profile=\"{(_pending?.Owner ?? _recordRequest?.Owner)?.Name ?? "?"}\"";

    // Log-only: why CanExecute would refuse right now (allocates; call behind IsEnabled).
    private string DescribeRefusal()
    {
        var entry = _pending;
        var live = _runtime.ForegroundIdentity;
        return $"current={Current()} advanced={_runtime.AdvancedModeEnabled} ownerEnabled={entry?.Owner.IsEnabled} " +
            $"macrosEnabled={entry?.Owner.Macros.IsEnabled} sameForeground={ReferenceEquals(_foreground, live)} " +
            $"liveMatches={(entry is not null && _foreground is not null && _runtime.LiveForegroundMatches(entry.Owner, _foreground.Generation))} " +
            $"startFg={_foreground?.Executable}/pid{_foreground?.ProcessId} nowFg={live?.Executable}/pid{live?.ProcessId} " +
            $"monitorsChanged={Volatile.Read(ref _movementMonitors) is { } m && !m.SequenceEqual(_monitors())} " +
            $"physicalModifiers={_physical.PhysicalModifiersDown} " +
            $"physicalHeld=[{string.Join(",", Enumerable.Range(0, 256).Where(_physical.IsPhysicalKeyDown).Select(KeyInterop.KeyFromVirtualKey))}]";
    }

    internal void Cancel(string reason, Profile? owner = null, bool playbackOnly = false)
    {
        if (!IsBusy || (playbackOnly && IsRecording) ||
            (owner is not null && !ReferenceEquals(owner, _pending?.Owner) && !ReferenceEquals(owner, _recordRequest?.Owner))) return;
        if (_logger.IsEnabled)
            _logger.Log($"[Macros] Cancel requested session={_sessionId} {MacroTag} row={GetSession().RowCount} reason={reason}");
        _failure = reason;
        Volatile.Write(ref _cancelled, 1);
        Volatile.Read(ref _recorder)?.RequestStop(MacroRecordingEndReason.Interrupted);
        _wake.Set();
    }

    public bool CanExecute(in InputCommand command)
    {
        if (!Current() || (command.Token != 0 && command.Token != Volatile.Read(ref _sessionId))) return false;
        if (_recordRequest is not null) return _runtime.IsRunning && !_runtime.IsDisposed;
        var entry = _pending;
        if (entry is null || !_runtime.AdvancedModeEnabled || !entry.Owner.IsEnabled || !entry.Owner.Macros.IsEnabled ||
            !ReferenceEquals(_foreground, _runtime.ForegroundIdentity) || _foreground is null ||
            !_runtime.LiveForegroundMatches(entry.Owner, _foreground.Generation)) return false;
        var expectedMonitors = Volatile.Read(ref _movementMonitors);
        if (expectedMonitors is not null && !expectedMonitors.SequenceEqual(_monitors())) return false;
        return Current() && (command.Token == 0 || command.Token == Volatile.Read(ref _sessionId)) &&
            ReferenceEquals(_foreground, _runtime.ForegroundIdentity);
    }

    private bool Current() => Volatile.Read(ref _cancelled) == 0 && Volatile.Read(ref _disposed) == 0 && Volatile.Read(ref _closing) == 0;

    private void Work()
    {
        while (true)
        {
            _wake.WaitOne(GetSession().Mode == MacroSessionMode.Faulted ? 50 : Timeout.Infinite);
            if (Volatile.Read(ref _disposed) != 0 && (!IsBusy || GetSession().Mode == MacroSessionMode.Faulted)) break;
            if (GetSession().Mode == MacroSessionMode.Faulted)
            {
                if (!_executor.IsMacroSessionReserved(_sessionId))
                {
                    _autoRun.EndMacroReservation();
                    _runtime.EndMacroInhibition();
                    Volatile.Write(ref _requestReady, 0);
                    Volatile.Write(ref _busy, 0);
                    Publish(MacroSessionMode.Idle);
                }
                continue;
            }
            if (!IsBusy || Volatile.Read(ref _requestReady) == 0) continue;
            ExecuteSession();
            if (Volatile.Read(ref _disposed) != 0) break;
        }
    }

    private void ExecuteSession()
    {
        var recording = _recordRequest;
        var owner = recording?.Owner ?? _pending!.Owner;
        var macroId = recording?.MacroId ?? _pending!.Definition.Id;
        var reserved = false;
        var executorReserved = false;
        var cleaned = true;
        MacroRecordingResult? recordingResult = null;
        try
        {
            Publish(recording is null ? MacroSessionMode.PreparingPlayback : MacroSessionMode.PreparingRecording);
            if (!_runtime.IsRunning || _runtime.IsDisposed || !Current()) throw new InvalidOperationException("Input service is unavailable.");
            _runtime.BeginMacroInhibition(recording is not null);
            if (recording is not null) _prepareRecording();
            var deadline = Stopwatch.GetTimestamp();
            do
            {
                reserved = _autoRun.TryReserveForMacro();
                if (reserved) break;
                if (recording is null || Stopwatch.GetElapsedTime(deadline).TotalSeconds >= 2)
                    throw new InvalidOperationException("Auto-Run is active or still releasing input.");
                Wait(10);
            } while (Current());
            while (!_runtime.AutomationOutputDrained || !_autoRun.MacroAdmissionDrained)
            {
                if (Stopwatch.GetElapsedTime(deadline).TotalSeconds >= 2) throw new InvalidOperationException("Existing automation did not finish releasing input.");
                Wait(10);
            }
            // Even a timed-out admission may still be queued; its token must retire before reuse.
            executorReserved = true;
            var preparationBudget = Math.Max(1, 2000 - (int)Stopwatch.GetElapsedTime(deadline).TotalMilliseconds);
            if (!SendRaw(new InputCommand(Key.None, false, Kind: InputCommandKind.MacroReserveModifiers,
                Guard: this, Token: _sessionId, RequireAllReleased: recording is not null), preparationBudget))
                throw new InvalidOperationException("Another input action still owns a modifier or could not finish releasing its input.");
            if (recording is not null)
            {
                var recorder = new MacroRecorder(recording.AvailableRows, Stopwatch.Frequency);
                var begin = _onHookThread(() =>
                {
                    if (!Current() || Volatile.Read(ref _recordStopRequested) != 0) return;
                    var held = _physical.CaptureHeld();
                    // An owner already in front starts now; otherwise the first input after it settles does.
                    recorder.Begin(Stopwatch.GetTimestamp(), held.Keys, held.Buttons, startNow: RecordingOwnerIsActive());
                    Volatile.Write(ref _recorder, recorder);
                    if (!Current() || Volatile.Read(ref _recordStopRequested) != 0) recorder.RequestStop(MacroRecordingEndReason.Interrupted);
                });
                if (!begin.Wait(Math.Max(1, 2000 - (int)Stopwatch.GetElapsedTime(deadline).TotalMilliseconds)))
                    throw new InvalidOperationException("The input dispatcher could not start recording.");
                begin.GetAwaiter().GetResult();
                var started = false;
                var lastCount = -1;
                if (recorder.IsCapturing && !recorder.HasStarted) Publish(MacroSessionMode.WaitingForRecordingTarget);
                while (recorder.IsCapturing)
                {
                    if (!Current()) recorder.RequestStop(MacroRecordingEndReason.Interrupted);
                    recorder.CheckDuration(Stopwatch.GetTimestamp());
                    if (!started && recorder.HasStarted)
                    {
                        started = true;
                        // Elapsed reports the take itself, not the wait for the owner's window.
                        Volatile.Write(ref _startedAt, recorder.StartTimestamp);
                        if (_logger.IsEnabled)
                            _logger.Log($"[Macros] Recording session={_sessionId} capture started with the owner in front");
                    }
                    if (started && lastCount != recorder.Count) { lastCount = recorder.Count; Publish(MacroSessionMode.Recording, lastCount); }
                    _wake.WaitOne(50);
                }
                var (steps, balanced) = recorder.BuildSteps();
                recordingResult = new MacroRecordingResult(_sessionId, owner, macroId, steps, recorder.EndReason, balanced, _failure);
                if (_logger.IsEnabled)
                    _logger.Log($"[Macros] Recording session={_sessionId} ended: reason={recorder.EndReason}, rows={steps.Length}, balancedReleases={balanced}");
            }
            else
            {
                // On press, the held shortcut is a consumed activation the executor ignores. Its held Shift/Ctrl
                // play through (see BeginModifierPlayThrough); Alt/Win and fresh modifier presses still defer output.
                if (!_pending!.Definition.StartOnPress)
                {
                    Publish(MacroSessionMode.WaitingForShortcutRelease);
                    while ((_pending.Definition.ShortcutMouseButton is { } shortcutButton
                        ? _physical.IsRawMouseButtonDown(shortcutButton) : _physical.IsRawKeyDown(_pending.VirtualKey)) ||
                        _physical.PhysicalModifiersDown) Wait(10);
                }
                Array.Clear(_intendedModifiers);
                var definition = _pending.Definition;
                var steps = definition.Steps;
                long iteration = 0;
                do
                {
                    iteration++;
                    for (var i = 0; i < steps.Length; i++)
                    {
                        if (!CanExecute(default)) throw new OperationCanceledException();
                        if (_logger.IsEnabled)
                            _logger.Log($"[Macros] Playback session={_sessionId} {MacroTag} row={i + 1}/{steps.Length} action={steps[i].Kind} iteration={iteration}");
                        try
                        {
                            Play(steps[i], i + 1);
                        }
                        catch (Exception exception) when (exception is not OperationCanceledException)
                        {
                            throw new InvalidOperationException($"Step {i + 1}/{steps.Length} ({steps[i].Kind}): {exception.Message}", exception);
                        }
                    }
                    if (!definition.ToggleMode) break;
                    // Yield between passes even when every step completes without a delay.
                    Wait(10);
                } while (true);
            }
        }
        catch (OperationCanceledException)
        {
            _failure ??= "Macro cancelled because its input context changed.";
        }
        catch (Exception exception)
        {
            _failure = exception.Message;
            if (_logger.IsEnabled)
                _logger.Log($"[Macros] Failed session={_sessionId} {MacroTag} row={GetSession().RowCount} fg={_foreground?.Executable}: {exception.Message}");
        }
        finally
        {
            Volatile.Write(ref _cancelled, 1);
            if (Interlocked.Exchange(ref _mouseFrozen, 0) != 0 && _logger.IsEnabled)
                _logger.Log($"[Macros] Playback session={_sessionId} mouse freeze lifted at session end");
            _physical.EndModifierPlayThrough();
            Volatile.Write(ref _movementMonitors, null);
            Publish(MacroSessionMode.Finishing);
            // Failed preparation has no captured rows. Report it promptly even when a prior native
            // call is stuck; the worker keeps the slot and queued cleanup until accounting finishes.
            if (recording is not null && recordingResult is null)
                recording.Completion.TrySetResult(new MacroRecordingResult(_sessionId, owner, macroId, [],
                    MacroRecordingEndReason.Faulted, false, _failure));
            if (executorReserved)
                cleaned = SendRaw(new InputCommand(Key.None, false, Kind: InputCommandKind.MacroCleanup, Token: _sessionId)) ||
                    !_executor.IsMacroSessionReserved(_sessionId);
            if (!cleaned) _failure = "A macro input could not be released. Playback is blocked until input service recovery.";
            if (cleaned)
            {
                if (reserved) _autoRun.EndMacroReservation();
                _runtime.EndMacroInhibition();
            }
            Volatile.Write(ref _recorder, null);
            _recordRequest = null;
            Publish(cleaned ? MacroSessionMode.Idle : MacroSessionMode.Faulted, playbackCompleted: recording is null);
            if (cleaned)
            {
                Volatile.Write(ref _requestReady, 0);
                Volatile.Write(ref _busy, 0);
            }
            recording?.Completion.TrySetResult(recordingResult ?? new MacroRecordingResult(_sessionId, owner, macroId, [],
                MacroRecordingEndReason.Faulted, false, _failure));
            RaiseChanged();
        }
    }

    private void Play(MacroStep step, int row)
    {
        if (step.Kind != MacroStepKind.Wait && !step.IsColorWait)
            Publish(MacroSessionMode.Playing, row);
        switch (step.Kind)
        {
            case MacroStepKind.Wait: Wait(step.DurationMs, row); break;
            case MacroStepKind.WaitForColor:
            case MacroStepKind.WaitForColorMismatch: WaitForColor(step, row); break;
            case MacroStepKind.KeyDown: SendKey(step.Key, true); break;
            case MacroStepKind.KeyUp: SendKey(step.Key, false); break;
            case MacroStepKind.MoveTo: MoveTo(step.X, step.Y, step.HeldButtons); break;
            case MacroStepKind.MoveCursorBy:
                // Wait first so the offset applies from where the cursor is after release.
                HoldForMouseButtons(step.HeldButtons);
                // An overflowing sum wraps far outside every monitor, so the path check rejects it.
                var cursor = _cursor();
                MoveTo(cursor.X + step.X, cursor.Y + step.Y, step.HeldButtons); break;
            case MacroStepKind.MoveMouseBy: MoveMouseBy(step.X, step.Y, step.HeldButtons); break;
            case MacroStepKind.SavePosition:
                var saved = _cursor();
                _savedPositions[step.Slot - 1] = saved;
                if (_logger.IsEnabled)
                {
                    _logger.Log($"[Macros] Saved position session={_sessionId} {MacroTag} slot={step.Slot} x={saved.X} y={saved.Y}");
                }
                break;
            case MacroStepKind.MoveToSaved:
                var (x, y) = _savedPositions[step.Slot - 1];
                if (_logger.IsEnabled)
                {
                    _logger.Log($"[Macros] Move to saved position session={_sessionId} {MacroTag} slot={step.Slot} x={x} y={y}");
                }
                MoveTo(x, y, step.HeldButtons);
                break;
            case MacroStepKind.MouseDown: SendButton(step.MouseButton!.Value, true); break;
            case MacroStepKind.MouseUp: SendButton(step.MouseButton!.Value, false); break;
            case MacroStepKind.MouseWheel:
                Send(new InputCommand(Key.None, false, Kind: InputCommandKind.MouseWheel, WheelDelta: step.WheelDelta, HorizontalWheel: step.HorizontalWheel)); break;
            case MacroStepKind.FreezeMouse: Volatile.Write(ref _mouseFrozen, 1); break;
            case MacroStepKind.UnfreezeMouse: Volatile.Write(ref _mouseFrozen, 0); break;
        }
    }

    private void SendKey(Key key, bool down)
    {
        var vk = KeyInteropUtilities.ToVirtualKey(key);
        var revision = _physical.KeyRevision(vk);
        if (!down) _intendedModifiers[vk] = Key.None;
        Send(new InputCommand(key, down), newOutput: down);
        if (down && MacroPhysicalState.ModifierForKey(vk) != ModifierKeys.None)
        {
            _intendedModifiers[vk] = key;
            // Delivery can pump a physical takeover before returning. Only acknowledge the
            // revision from before that attempt, so its eventual physical UP requires restoration.
            _modifierRevisions[vk] = revision;
        }
    }

    private void SendButton(MouseButton button, bool down) =>
        Send(new InputCommand(Key.None, down, Kind: InputCommandKind.MouseButtonTransition, Button: button), down);

    private void Send(InputCommand command, bool newOutput = true, bool restoreModifiers = true)
    {
        while (true)
        {
            if (newOutput)
            {
                if (_physical.PhysicalModifiersDown)
                {
                    // Keep the paused step's number, as HoldForMouseButtons does.
                    var row = GetSession().RowCount;
                    while (_physical.PhysicalModifiersDown) { Publish(MacroSessionMode.WaitingForPhysicalModifiers, row); Wait(10); }
                    Publish(MacroSessionMode.Playing, row);
                }
                // A button pressed after the step's own check makes the executor defer; wait here, then retry.
                if (command.HeldButtons == MacroHeldButtonPolicy.Wait) HoldForMouseButtons(command.HeldButtons);
                if (!CanExecute(default)) throw new OperationCanceledException();
                if (restoreModifiers)
                {
                    for (var vk = 0; vk < _intendedModifiers.Length; vk++)
                    {
                        var key = _intendedModifiers[vk];
                        if (key == Key.None) continue;
                        while (_modifierRevisions[vk] != _physical.KeyRevision(vk))
                        {
                            var revision = _physical.KeyRevision(vk);
                            Send(new InputCommand(key, true), restoreModifiers: false);
                            _modifierRevisions[vk] = revision;
                        }
                    }
                }
            }
            var acknowledgement = new InputCommandAcknowledgement();
            var sent = SendRaw(command with
            {
                HoldOwner = InputHoldOwner.Macro, Token = _sessionId, Generation = _sessionId,
                Guard = this, Acknowledgement = acknowledgement,
                ExpectedProfile = _pending?.Owner, ForegroundGeneration = _foreground?.Generation ?? 0
            });
            if (sent) return;
            if (newOutput && acknowledgement.DeferredForPhysicalModifiers && Current()) continue;
            if (_logger.IsEnabled)
                _logger.Log($"[Macros] Input refused session={_sessionId} {MacroTag} row={GetSession().RowCount} kind={command.Kind} key={command.Key} {DescribeRefusal()}");
            throw new InvalidOperationException("Macro input was refused or could not be inserted.");
        }
    }

    private bool SendRaw(InputCommand command, int preparationTimeoutMs = 0)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_executor.Enqueue(command with { Completion = completion })) return false;
        if (preparationTimeoutMs > 0)
        {
            var started = Stopwatch.GetTimestamp();
            while (!completion.Task.Wait(10))
                if (!Current() || Stopwatch.GetElapsedTime(started).TotalMilliseconds >= preparationTimeoutMs) return false;
        }
        else if (command.Kind == InputCommandKind.MacroCleanup && !completion.Task.Wait(2000))
        {
            _failure = "Input cleanup is still waiting for a native call. New macros are blocked.";
            Publish(MacroSessionMode.Faulted);
        }
        // This is the dedicated macro worker, never the hook/dispatcher or shared executor. A DOWN
        // already in native delivery must finish accounting before this worker can order cleanup.
        return completion.Task.GetAwaiter().GetResult();
    }

    private void Wait(int milliseconds, int stepRow = 0)
    {
        var start = stepRow > 0 ? StartTimedWait(stepRow, milliseconds) : Stopwatch.GetTimestamp();
        do
        {
            if (!Current()) throw new OperationCanceledException();
            var remaining = milliseconds - Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (remaining <= 0) return;
            _wake.WaitOne((int)Math.Ceiling(remaining));
        } while (true);
    }

    private void WaitForColor(MacroStep step, int row)
    {
        if (!_monitors().Any(monitor => monitor.Contains(step.X, step.Y)))
        {
            Publish(MacroSessionMode.Playing, row);
            throw new InvalidOperationException($"Pixel ({step.X}, {step.Y}) is outside your screens.");
        }

        var waitForMatch = step.Kind == MacroStepKind.WaitForColor;
        var start = StartTimedWait(row, step.MaxWaitMs);
        do
        {
            if (!CanExecute(default)) throw new OperationCanceledException();
            var pixel = _readScreenPixel(step.X, step.Y);
            if (!CanExecute(default)) throw new OperationCanceledException();
            if (pixel is not int rgb)
                throw new InvalidOperationException($"Could not read screen pixel ({step.X}, {step.Y}).");

            var remaining = step.MaxWaitMs - Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (remaining <= 0) break;
            var matches = Math.Abs((rgb >> 16) - (step.ColorRgb >> 16)) <= step.ColorTolerance &&
                Math.Abs(((rgb >> 8) & 0xFF) - ((step.ColorRgb >> 8) & 0xFF)) <= step.ColorTolerance &&
                Math.Abs((rgb & 0xFF) - (step.ColorRgb & 0xFF)) <= step.ColorTolerance;
            if (matches == waitForMatch) return;

            Wait((int)Math.Ceiling(Math.Min(remaining, COLOR_POLL_INTERVAL_MS)));
        } while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < step.MaxWaitMs);

        var condition = waitForMatch ? "match" : "differ from";
        throw new InvalidOperationException($"Timed out after {step.MaxWaitMs} ms waiting for the pixel at ({step.X}, {step.Y}) " +
            $"to {condition} {MacroValidation.FormatColor(step.ColorRgb)}.");
    }

    private long StartTimedWait(int row, int milliseconds)
    {
        var start = Stopwatch.GetTimestamp();
        var end = milliseconds > 0
            ? Stopwatch.GetElapsedTime(_startedAt, start) + TimeSpan.FromMilliseconds(milliseconds)
            : (TimeSpan?)null;
        Publish(MacroSessionMode.Playing, row, end);
        return start;
    }

    // Applies a move step's held-button option: Stop fails, Wait pauses until every physical button is up, Allow continues.
    private void HoldForMouseButtons(MacroHeldButtonPolicy policy)
    {
        if (policy == MacroHeldButtonPolicy.Allow || !_physical.AnyMouseButtonDown) return;
        if (policy == MacroHeldButtonPolicy.Stop) throw new InvalidOperationException("Release physical mouse buttons before moving the cursor.");
        var row = GetSession().RowCount;
        while (_physical.AnyMouseButtonDown) { Publish(MacroSessionMode.WaitingForMouseRelease, row); Wait(10); }
        Publish(MacroSessionMode.Playing, row);
    }

    private void MoveMouseBy(int dx, int dy, MacroHeldButtonPolicy policy)
    {
        var chunks = MacroCursorPath.RelativeChunkCount(dx, dy);
        for (long chunk = 1; chunk <= chunks; chunk++)
        {
            HoldForMouseButtons(policy);
            Wait(MacroCursorPath.UPDATE_INTERVAL_MS);
            var (x, y) = MacroCursorPath.RelativeChunk(dx, dy, chunks, chunk);
            if (x == 0 && y == 0) continue;
            Send(new InputCommand(Key.None, false, Kind: InputCommandKind.MoveMouseBy, X: x, Y: y, HeldButtons: policy));
        }
    }

    private void MoveTo(int x, int y, MacroHeldButtonPolicy policy)
    {
        HoldForMouseButtons(policy);
        var start = _cursor();
        var monitors = _monitors();
        var points = MacroCursorPath.Create(start.X, start.Y, x, y, monitors, Random.Shared.NextDouble() * 2 - 1);
        Volatile.Write(ref _movementMonitors, monitors);
        try
        {
            var previous = new Point(start.X, start.Y);
            foreach (var point in points)
            {
                if (policy == MacroHeldButtonPolicy.Wait) HoldForMouseButtons(policy);
                if (policy == MacroHeldButtonPolicy.Stop && _physical.AnyMouseButtonDown || !monitors.SequenceEqual(_monitors()))
                    throw new InvalidOperationException("Physical mouse input or display geometry changed during movement.");
                Wait((int)Math.Ceiling(Math.Max(MacroCursorPath.UPDATE_INTERVAL_MS,
                    MacroCursorPath.Distance(previous, point) / MacroCursorPath.SPEED_PIXELS_PER_MS)));
                Send(new InputCommand(Key.None, false, Kind: InputCommandKind.MoveTo, X: point.X, Y: point.Y, HeldButtons: policy));
                var settleStart = Stopwatch.GetTimestamp();
                var observed = _cursor();
                while (observed != (point.X, point.Y))
                {
                    if (Stopwatch.GetElapsedTime(settleStart).TotalMilliseconds >= 50)
                    {
                        if (_logger.IsEnabled)
                            _logger.Log($"[Macros] Cursor arrival timeout: session={_sessionId}, row={GetSession().RowCount}, " +
                                $"requested=({point.X},{point.Y}), observed=({observed.X},{observed.Y}), previous=({previous.X},{previous.Y}), " +
                                $"endpoint=({x},{y}), elapsed={Stopwatch.GetElapsedTime(settleStart).TotalMilliseconds:F1}ms, " +
                                $"monitors={string.Join("; ", monitors.Select(bounds => bounds.ToString()))}");
                        throw new InvalidOperationException("The cursor did not reach the requested position.");
                    }
                    Wait(1);
                    observed = _cursor();
                }
                previous = point;
            }
        }
        finally { Volatile.Write(ref _movementMonitors, null); }
    }

    private static (int X, int Y) ReadCursor() => WindowsInputSender.TryGetPhysicalCursorPosition(out var x, out var y)
        ? (x, y) : throw new InvalidOperationException("The physical cursor position is unavailable.");

    private void Publish(MacroSessionMode mode, int row = 0, TimeSpan? waitEndsAt = null, bool playbackCompleted = false)
    {
        var previous = Volatile.Read(ref _status).Value;
        var value = new MacroSessionSnapshot(_sessionId, _recordRequest?.Owner ?? _pending?.Owner,
            _recordRequest?.MacroId ?? _pending?.Definition.Id ?? Guid.Empty, mode,
            Stopwatch.GetElapsedTime(_startedAt), row, _failure, _recordRequest is null ? _pending?.Definition : null)
        {
            WaitEndsAt = waitEndsAt,
            PlaybackCompleted = playbackCompleted
        };
        Volatile.Write(ref _status, new Status(value));
        // Progress is polled through GetSession; notify immediately for lifecycle/error changes.
        if (previous.SessionId != value.SessionId || previous.Mode != mode || previous.FailureReason != value.FailureReason)
        {
            if (_logger.IsEnabled)
                _logger.Log($"[Macros] Session={value.SessionId} {MacroTag} state={mode} row={row} elapsed={value.Elapsed.TotalMilliseconds:F0}ms " +
                    $"toggleMode={_pending?.Definition.ToggleMode ?? false} startOnPress={_pending?.Definition.StartOnPress ?? false} cancelOnMouseMovement={_pending?.Definition.CancelOnMouseMovement ?? false} showPlayingSteps={_pending?.Definition.ShowPlayingSteps ?? false} failure={value.FailureReason ?? "none"}");
            RaiseChanged();
        }
    }

    private void RaiseChanged()
    {
        try { Changed?.Invoke(this, EventArgs.Empty); }
        catch (Exception exception) { if (_logger.IsEnabled) _logger.Log($"[Macros] Status notification failed: {exception.Message}"); }
    }

    public void Dispose()
    {
        Cancel("Input service stopped.");
        Volatile.Write(ref _disposed, 1);
        _wake.Set();
        if (Thread.CurrentThread != _worker) _worker.Join(300);
        // A blocked native call retains its worker and signal until its release accounting completes.
    }
}

internal static class MacroCursorPath
{
    internal const double SPEED_PIXELS_PER_MS = 9;
    internal const int UPDATE_INTERVAL_MS = 8;

    // Relative moves go out in chunks at the same speed as cursor paths. Each chunk is the difference of
    // truncated running totals, so the chunks always add up to exactly (dx, dy).
    internal static long RelativeChunkCount(int dx, int dy) =>
        Math.Max(1, (long)Math.Ceiling(Math.Sqrt((double)dx * dx + (double)dy * dy) / (SPEED_PIXELS_PER_MS * UPDATE_INTERVAL_MS)));

    internal static (int X, int Y) RelativeChunk(int dx, int dy, long count, long index) =>
        ((int)((long)dx * index / count - (long)dx * (index - 1) / count),
         (int)((long)dy * index / count - (long)dy * (index - 1) / count));

    internal static double Distance(Point from, Point to) => Math.Sqrt(Math.Pow((double)to.X - from.X, 2) + Math.Pow((double)to.Y - from.Y, 2));

    internal static Point[] Create(int fromX, int fromY, int toX, int toY, Rectangle[] monitors, double bendFactor)
    {
        var start = new Point(fromX, fromY);
        var end = new Point(toX, toY);
        if (!monitors.Any(r => r.Contains(start)) || !monitors.Any(r => r.Contains(end)))
            throw new InvalidOperationException("The cursor endpoint is outside the current monitors.");
        var length = Distance(start, end);
        if (length == 0) return [];
        if (length > Math.Sqrt(2) * 65536)
            throw new InvalidOperationException("The desktop is too large for exact absolute cursor input.");
        var bend = length < 4 ? 0 : Math.Clamp(bendFactor, -1, 1) * Math.Min(8, length * .01);
        for (var attempt = 0; attempt < 2; attempt++, bend = 0)
        {
            var count = (int)Math.Ceiling(Math.Sqrt(length * length + 16 * bend * bend) /
                (SPEED_PIXELS_PER_MS * UPDATE_INTERVAL_MS));
            var result = new Point[count];
            var valid = true;
            var previous = start;
            for (var i = 1; i <= count; i++)
            {
                var t = (double)i / count;
                var offset = 4 * bend * t * (1 - t);
                var point = i == count ? end : new Point(
                    (int)Math.Round(fromX + t * ((double)toX - fromX) - ((double)toY - fromY) / length * offset),
                    (int)Math.Round(fromY + t * ((double)toY - fromY) + ((double)toX - fromX) / length * offset));
                // Check the short segment's pixels too: endpoints alone can jump a narrow monitor gap.
                var pixels = Math.Max(1, (int)Math.Ceiling(Distance(previous, point)));
                for (var pixel = 1; pixel <= pixels; pixel++)
                {
                    var probe = new Point((int)Math.Round(previous.X + (point.X - previous.X) * (double)pixel / pixels),
                        (int)Math.Round(previous.Y + (point.Y - previous.Y) * (double)pixel / pixels));
                    if (!monitors.Any(r => r.Contains(probe))) { valid = false; break; }
                }
                if (!valid) break;
                result[i - 1] = point;
                previous = point;
            }
            if (valid) return result;
        }
        throw new InvalidOperationException("The cursor path crosses a gap between monitors.");
    }
}
