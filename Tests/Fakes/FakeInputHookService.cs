using System.Collections.Concurrent;
using System.Windows.Input;
using sWinShortcuts.Models;
using sWinShortcuts.Services;

namespace Tests.Fakes;

public sealed class FakeInputHookService : IInputHookService
{
    public event EventHandler? MacroSessionChanged;
    public int MacroSessionSubscriberCount => MacroSessionChanged?.GetInvocationList().Length ?? 0;
    public MacroSessionSnapshot MacroSession { get; set; }
    public MacroSessionSnapshot GetMacroSession() => MacroSession;
    public Func<Profile, Guid, string?>? MacroShortcutError { get; set; }
    public string? GetMacroShortcutError(Profile owner, Guid macroId) => MacroShortcutError?.Invoke(owner, macroId);
    public Func<Profile, Guid, int, CancellationToken, Task<MacroRecordingResult>>? RecordMacroHandler { get; set; }
    public Action? MacroRecordingStopRequested { get; set; }
    public int StopMacroRecordingCount { get; private set; }
    public int MacroStopGestureCount { get; private set; }
    public ConcurrentQueue<Profile> CancelledMacroOwners { get; } = new();
    public Action<Profile>? MacroPlaybackCancellation { get; set; }
    public Func<Task<bool>>? RetireMacroSessionHandler { get; set; }
    public Task<bool> RetireMacroSessionAsync() => RetireMacroSessionHandler?.Invoke() ?? Task.FromResult(true);
    public void RaiseMacroSessionChanged() => MacroSessionChanged?.Invoke(this, EventArgs.Empty);
    public Task<MacroRecordingResult> RecordMacroAsync(Profile owner, Guid macroId, int availableRows, CancellationToken cancellationToken = default) =>
        RecordMacroHandler?.Invoke(owner, macroId, availableRows, cancellationToken) ??
        Task.FromResult(new MacroRecordingResult(1, owner, macroId, [], MacroRecordingEndReason.Stopped, false));
    public void StopMacroRecording()
    {
        StopMacroRecordingCount++;
        MacroRecordingStopRequested?.Invoke();
    }
    public void BeginMacroRecordingStopGesture(Key? key = null) => MacroStopGestureCount++;

    // Keybind capture: refused by default so capture boxes use their WPF fallback.
    public bool AllowKeyCapture { get; set; }
    public IKeyCaptureSink? KeyCaptureSink { get; private set; }
    public bool TryBeginKeyCapture(IKeyCaptureSink sink)
    {
        if (!AllowKeyCapture) return false;
        KeyCaptureSink = sink;
        return true;
    }
    public void EndKeyCapture(IKeyCaptureSink sink)
    {
        if (ReferenceEquals(KeyCaptureSink, sink)) KeyCaptureSink = null;
    }
    public void CancelMacroPlayback(Profile owner)
    {
        MacroPlaybackCancellation?.Invoke(owner);
        CancelledMacroOwners.Enqueue(owner);
    }

    private volatile Profile? _activeProfile;
    public Profile? ActiveProfile => _activeProfile;

    public event EventHandler<Profile?>? ActiveProfileChanged;

    public event EventHandler? ColorVariantToggleRequested;

    public event EventHandler<(Profile? Profile, long ForegroundGeneration)>? CrosshairOffsetToggleRequested;

    public void RaiseCrosshairOffsetToggle(Profile? profile, long foregroundGeneration = 0) =>
        CrosshairOffsetToggleRequested?.Invoke(this, (profile, foregroundGeneration));

    public event EventHandler<bool>? RightButtonStateChanged;

    public event EventHandler? RapidFireArmChanged;

    private int _rightButtonObservation;

    /// <summary>Last value passed to SetRightButtonObservation (volatile read).</summary>
    public bool RightButtonObservation => Volatile.Read(ref _rightButtonObservation) != 0;

    public void SetRightButtonObservation(bool enabled)
    {
        Volatile.Write(ref _rightButtonObservation, enabled ? 1 : 0);
    }

    /// <summary>Test helper: simulate a physical right-button state change on the (armed) hook.</summary>
    public void RaiseRightButton(bool isDown)
    {
        RightButtonStateChanged?.Invoke(this, isDown);
    }

    /// <summary>Settable status returned by GetRapidFireArmStatus().</summary>
    public RapidFireArmStatus RapidFireArmStatus { get; set; } = RapidFireArmStatus.Off;

    public RapidFireArmStatus GetRapidFireArmStatus() => RapidFireArmStatus;

    /// <summary>Test helper: fire RapidFireArmChanged (handlers must re-query, as in production).</summary>
    public void RaiseRapidFireArmChanged()
    {
        RapidFireArmChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Test helper: fire ActiveProfileChanged with a specific (or null) profile.</summary>
    public void RaiseActiveProfileChanged(Profile? profile)
    {
        _activeProfile = profile;
        ActiveProfileChanged?.Invoke(this, profile);
    }

    public bool HookWatchdogEnabled { get; set; } = true;

    public bool AdvancedModeEnabled { get; set; }

    private int _isStarted;
    private int _deactivateCount;
    private int _releaseForegroundAutoRunCount;
    private int _releaseForegroundStateCount;
    private readonly object _foregroundIdentityLock = new();
    private (IntPtr Hwnd, uint Pid, string? Exe, long Generation)? _lastForegroundIdentity;

    public bool IsStarted => Volatile.Read(ref _isStarted) != 0;

    public Profile? WindowsProfile { get; private set; }

    public ConcurrentQueue<Profile> ActivatedProfiles { get; } = new();

    public ConcurrentQueue<(Profile Profile, long Generation)> Activations { get; } = new();

    public int DeactivateCount => Volatile.Read(ref _deactivateCount);

    public ConcurrentQueue<long> DeactivationGenerations { get; } = new();

    public void Start()
    {
        Volatile.Write(ref _isStarted, 1);
    }

    public void Stop()
    {
        Volatile.Write(ref _isStarted, 0);
        _activeProfile = null;
    }

    public void ActivateProfile(Profile profile, long foregroundGeneration)
    {
        ActivatedProfiles.Enqueue(profile);
        Activations.Enqueue((profile, foregroundGeneration));
        _activeProfile = profile;
        ActiveProfileChanged?.Invoke(this, profile);
    }

    public void DeactivateProfile(long foregroundGeneration)
    {
        Interlocked.Increment(ref _deactivateCount);
        DeactivationGenerations.Enqueue(foregroundGeneration);
        _activeProfile = null;
        ActiveProfileChanged?.Invoke(this, null);
    }

    public ConcurrentQueue<(Profile Profile, ProfileChangeKind Kind)> ReconciledChanges { get; } = new();

    public void ReconcileProfileSettings(Profile profile, ProfileChangeKind changeKind)
    {
        ReconciledChanges.Enqueue((profile, changeKind));
    }

    public int ReleaseForegroundAutoRunCount =>
        Volatile.Read(ref _releaseForegroundAutoRunCount);

    public void ReleaseForegroundAutoRun()
    {
        Interlocked.Increment(ref _releaseForegroundAutoRunCount);
    }

    public int ReleaseForegroundStateCount =>
        Volatile.Read(ref _releaseForegroundStateCount);

    public void ReleaseForegroundState()
    {
        Interlocked.Increment(ref _releaseForegroundStateCount);
    }

    public (IntPtr Hwnd, uint Pid, string? Exe, long Generation)? LastForegroundIdentity
    {
        get
        {
            lock (_foregroundIdentityLock)
            {
                return _lastForegroundIdentity;
            }
        }
    }

    public Action<long>? ForegroundIdentitySet { get; set; }

    public void SetForegroundIdentity(
        IntPtr windowHandle,
        uint processId,
        string? normalizedExecutable,
        long foregroundGeneration)
    {
        lock (_foregroundIdentityLock)
        {
            _lastForegroundIdentity =
                (windowHandle, processId, normalizedExecutable, foregroundGeneration);
        }

        ForegroundIdentitySet?.Invoke(foregroundGeneration);
    }

    public void SetWindowsProfile(Profile profile)
    {
        WindowsProfile = profile;
    }

    public KeyChord LastColorToggleKey { get; private set; }

    public void SetColorToggleKey(KeyChord chord)
    {
        LastColorToggleKey = chord;
    }

    public KeyChord LastRapidFireToggleKey { get; private set; }

    public KeyChord LastCrosshairOffsetToggleKey { get; private set; }

    public void SetCrosshairOffsetToggleKey(KeyChord chord) => LastCrosshairOffsetToggleKey = chord;

    public void SetRapidFireToggleKey(KeyChord chord)
    {
        LastRapidFireToggleKey = chord;
    }

    /// <summary>Test helper: simulate the user pressing the assigned global color-toggle key.</summary>
    public void RaiseColorVariantToggle()
    {
        ColorVariantToggleRequested?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
    }
}
