using System.Windows.Input;

namespace sWinShortcuts.Services;

/// <summary>
/// Native synthetic-input boundary. Key work uses one FIFO executor; Rapid Fire may call
/// SendLeftClick concurrently from its one-shot timer callback.
/// Optional admission callbacks run after native preparation, immediately before new input.
/// Already-owed key/button UPs bypass admission and may carry the macro release tag.
/// </summary>
public interface IInputSender
{
    bool SendKey(Key key, bool isKeyDown, bool macroRelease = false, Func<bool>? canSend = null);

    bool RetryKeyUp(Key key) => SendKey(key, isKeyDown: false);

    bool SendMouseButton(Models.MouseButton button, bool isDown, bool macroRelease = false, Func<bool>? canSend = null);

    bool MoveMouseTo(int physicalX, int physicalY, Func<bool>? canSend = null);

    // Relative device-like motion. Windows applies pointer speed/acceleration to the cursor;
    // raw-input readers (game cameras) see the delta as sent.
    bool MoveMouseBy(int dx, int dy, Func<bool>? canSend = null);

    bool SendMouseWheel(int delta, bool horizontal, Func<bool>? canSend = null);

    bool SendVirtualKeyTap(int virtualKey);

    LeftClickResult SendLeftClick(int holdMilliseconds);

    bool SendDummyKey();
}

/// <summary>
/// Which half of a synthetic left click failed. Only <see cref="UpFailed"/> can leave the logical
/// button held, because its DOWN was delivered.
/// </summary>
public enum LeftClickResult
{
    Sent,
    DownFailed,
    UpFailed
}
