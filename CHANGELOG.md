# Changelog

All notable changes, new features, improvements, and bug fixes for **sWinShortcuts** are documented here. Changes are grouped chronologically by version and release date in plain English.

---

## [1.0.0] - 2026-12-04

### Added
- **Hotkey combinations**: the hotkeys in **Settings**, under **Hotkeys**, accept a combination such as **LCtrl+F8** as well as a single key.
  - Click **Assign**, hold Ctrl, Alt, Shift or Win, press the key, then let go. The side you press is kept, so **LCtrl+F8** and **RCtrl+F8** are different hotkeys.
  - A combination still fires while you hold extra modifiers, such as Shift to sprint.
  - Hotkeys can share a key. With **F8** and **LCtrl+F8** assigned, pressing **LCtrl+F8** fires only the hotkey with more modifiers.
  - A macro on the same key keeps working unless it uses all of the hotkey's modifiers, such as **F8** or **LShift+F8** when the hotkey is **LCtrl+F8**.
  - The modifiers are saved as `[App] ColorToggleModifiers`, `RapidFireToggleModifiers` and `CrosshairOffsetToggleModifiers`, with right-hand sides in the matching `RightModifiers` keys such as `ColorToggleRightModifiers`. Older builds ignore them and use the key alone.

### Changed & Improved
- **Version numbering and update checks**: releases now use version numbers such as `v1.0.0` instead of `Build N` in **Settings**, the update banner, and Windows file properties.
  - If you are on Build 164 or earlier, the built-in update check will not detect `v1.0.0`. Download `v1.0.0` once from the Releases page to resume automatic update checks.

### Fixed
- **Auto-Run**: pressing the Auto-Run shortcut while you hold W to take control now keeps Auto-Run on, and it resumes when you let go of W.
- **Macro playback badge**: fixed cursor stutter and delayed key presses when **Show steps being played** is on.
- **Caps Lock and key assignment**: a remapped key still releases while you use **Assign**, and globally disabled Caps Lock stays blocked during profile switches.
  - **2x Normal** waits briefly for you to release its output key before sending the second tap.
- **Key bindings**: hand-edited profiles now ignore comma-separated key and mouse button names.
- **Debug log**: pending entries save faster when you exit after a burst of activity, and shutdown avoids duplicate entries.
- **Start with Windows**: turning on **Start as administrator** works again, failed startup changes restore the previous configuration, and when startup status is unavailable, the warning says why and you can still save other preferences.
  - Change startup tasks that require a password in Windows Task Scheduler.
- **Input releases**: when Windows refuses a key release, the app retries while idle and keeps a physical press of the same key held.

---

## November 29, 2026 (Build 163)

### Added
- **Wait for color**: macros can wait for a screen pixel to match or differ from a chosen color and stop if it takes too long.
  - Use **Pick in 3 s** to capture the position and color together, then edit either value.
  - **Wait for color to differ** continues when the pixel falls outside the tolerance.
  - **Tolerance** ranges from 0 to 255 per color channel and starts at 0 for an exact match. **Max wait** starts at 3,000 ms.
  - Update other installations before opening profiles or share codes that contain this step.
- **Macro timing**: Wait, press holds, and Wait for color show a running countdown in the editor and playback badge.
  - The footer shows macro status and step information on the left and **Last run** on the right.

### Changed & Improved
- **Macro header**: **On** sits to the left of the macro list, and the list aligns with the shortcut field.
- **Anti-AFK**: Anti-AFK now counts only key presses made while the game is focused, so typing in other apps no longer holds back the WASD taps.
  - While you use other apps, the taps go straight to the game window. Games that ignore input sent to an unfocused window are not affected.
  - While the game is focused, the taps are sent as normal input, as **Foreground** mode did.
  - Alt, the Windows key, and keys pressed while holding Alt, such as Alt+Tab, do not count, so switching away keeps the idle time you already built up in the game.
  - A game you just started waits a full interval, so Anti-AFK no longer taps on its loading screen after the PC sat idle.

### Removed
- **Anti-AFK Mode**: the **Mode** setting and its **Foreground**, **Background**, and **Forced** options are gone. Every profile uses the behavior above.
  - Saved profiles load as before. Their old Mode value is ignored.

---

## November 26 – 27, 2026 (Build 162)

### Added
- **Show Steps Being Played**: a new **Playback** menu option shows the step a macro is playing in a small badge beside the cursor, such as `3/12 · Move 100, 200`.
  - It is off by default and set per macro. Profiles save it as `ShowPlayingSteps`.
  - A key press or mouse click shows its hold, such as `Hold A (50 ms)`, because the down and up take under a millisecond.
  - While playback waits for you to release modifier keys or mouse buttons, the badge says so.
  - The badge shows over windowed and borderless games, not exclusive fullscreen ones. Clicks pass through it.
  - Exported macro codes leave this option out, so an imported macro starts with it off.

### Changed & Improved
- **Recorded Mouse Clicks**: a click you record now appears as a **Move** followed by one **Mouse click** step, the same as an added click. Before, it appeared as a **Move**, then separate Mouse down, Wait, **Move** and Mouse up rows.
  - The cursor can move up to 4 px between the press and the release and still record as a click. A drag keeps a **Move** to where you released it.
  - Recordings made before this change keep their extra **Move** row. Delete that row and the click shows as one step.

---

## November 25, 2026 (Build 160 – Build 161)

### Added
- **Saved Positions in Macros**: a new Save position step remembers where the cursor is, and a Move step set to Saved returns to it later in the macro.
  - There are eight numbered slots. A Move to a saved position must come after a Save with the same number.
  - It moves like a Move to position and stops with an error if that spot is no longer on a screen. It has the same **If a mouse button is held** choice.
  - Profiles save these steps as `Kind=SavePosition` or `Kind=MoveToSaved` with `Slot`. Older versions can't read them and stop saving that profile.
- **Measure Offset**: in a Move step's Offset mode, **Measure** gives you 3 seconds to point at the start, then shows the distance until you click the end point.
  - Esc, a right click or 30 seconds cancels. With **Raw**, the distance is approximate.
- **Macro Import and Export**: the **⋯** menu can copy a macro to the clipboard as a code and import one complete code at a time.
  - Copy the whole code from `SWSM:` through `:74656B6B79:`. Incomplete or invalid codes show an error.
  - The code leaves out the shortcut and the On state. An imported macro starts off and without a shortcut.
  - It keeps its name, or gets the next free number if another macro already uses it, such as Ammo 1.
  - A code made on a different screen layout keeps its positions and shows a warning.
  - Any position outside your screens shows a warning, even when the layouts match.

### Changed & Improved
- **One Move Action**: **Move to**, **Move cursor by** and **Move mouse by** are now one **Move** action with **Position** and **Offset** modes, and Offset has **Pixels** and **Raw**.
  - Each mode keeps its own numbers when you switch, and changing a step to a position starts at the macro's last position, like a new step.
  - Rows show `+40, -5 px` or `+40, -5 raw`. Saved macros are unchanged and still load in older versions.
- **Esc in Macro Steps**: a **Key press**, **Key down** or **Key up** step can now be set to Esc. Press Esc in the step's **Key** box to assign it, and use **Cancel** or click outside the box to cancel. Every other key box still uses Esc only to cancel.
- **Countdown Next to the Cursor**: **Pick in 3 s** shows a countdown beside the cursor, and its button becomes **Cancel** while it runs. The Windows cursor itself never changes.
- **Wait Times Bar**: its **Cancel** button is now **Close**. Times you already applied stay; it only closes the bar.
- **Simpler Key Press and Mouse Click Steps**: **Add step** now has one **Key press** and one **Mouse click**. Each adds a key or button down, a 50 ms hold and an up, shown as one step whose key and hold time you can change without opening it.
  - Open any press with its arrow, or with the Right key, to see its three steps. **Expand all** and **Collapse all** replace **Presses** and **All steps**. Putting another step between the three shows them as separate steps, and restoring the order groups them again.
  - To add a single **Key down**, **Key up**, **Mouse down** or **Mouse up**, add a step such as Wait and change its **Action**.
  - **Mouse click** now clicks where the cursor is. Add a **Move** before it to click a specific spot.
  - Key press and Mouse click steps from older versions convert when the profile loads or a code is imported. Automatic holds become 50 ms, and each mouse click becomes a Move to its position followed by the click.
  - Old steps that can't convert no longer play. This happens when converting would take a macro over 1,000 steps, or when a key press targets a key the macro already holds. The step shows "replace this old Key press step" (or Mouse click), and the macro won't play until you replace it.

**After upgrading, check macros that show "replace this old Key press step" or "replace this old Mouse click step".** To replace one:
1. Select the step and note its key or button, its hold, and for a mouse click its position.
2. Delete the step.
3. Use **Add step** to add a **Key press** or **Mouse click**, and set its key or button and hold.
4. For a mouse click, add a **Move** set to the old position before it.

### Fixed
- **Exit With an Invalid Macro Field**: Exit now warns when a macro has a field that isn't valid, because its newer changes would be lost.
  - Choose **No** to go to the macro and fix the field, or **Yes** to exit without those changes.
- **Profiles That Can't Be Read**: the startup warning now lists profile files that couldn't be loaded, such as files another program has open, instead of hiding them.
- **Pick Status After Changing a Step**: changing a step to another action while **Pick in 3 s** counts down no longer leaves "Point to the screen position…" showing.

---

## November 24, 2026 (Build 159)

### Changed & Improved
- **Keybind Assignment**:
  - Every key picker is now a read-only box with an **Assign** button, replacing the key dropdowns and the macro shortcut's Ctrl/Alt/Shift/Win checkboxes. The box is dimmed while idle, since you can't type in it. Fields where "None" is allowed also have a **✕** button that clears them.
  - Click **Assign** and the box lights up and shows **Capturing keys…**. Capture starts at the first key you press and ends once every key pressed during it is released. While you hold keys, the box shows what releasing them now would assign, for example **LCtrl** and then **LCtrl+E**. A key already held when you clicked **Assign** is ignored until you release it, even while Windows repeats it; its release still reaches Windows, so it can't stay stuck down. Press it again to include it.
  - Modifiers always come first, in the order Ctrl, Alt, Shift, Win, whatever order you pressed them in, and they keep the side you pressed: **LCtrl**, **RShift** and so on, alone or in a combination. Pressing E then Left Ctrl, or Left Ctrl then E, both give **LCtrl+E**. Pressing only modifiers assigns the last one pressed (for example **LShift** for Sprint), and any others become its prefixes.
  - The macro shortcut and the Auto-Run trigger take any mix of Ctrl, Alt, Shift and Win plus one key. The Auto-Run **Trigger modifier** and **Trigger key** rows are now one **Trigger** row, and a trigger such as **LCtrl+LAlt+R** starts only when those exact keys are held. A shortcut fires only on the side it shows: **RCtrl+S** and **LCtrl+S** are different shortcuts.
  - A macro shortcut conflicts with the Auto-Run trigger when it uses the same key and holds every Auto-Run modifier on the same side: LCtrl+LShift+R conflicts with Auto-Run LCtrl+R, but RCtrl+R and LCtrl+R don't conflict with Auto-Run LCtrl+LShift+R.
  - Alt + Shortcut triggers, macro shortcuts and the Hold-breath **Early Cancel** trigger also capture a mouse button pressed over the box. Key Mapping sources and Alt + Shortcut triggers capture a wheel notch scrolled over it.
  - Any key Windows reports can be assigned wherever the field accepts it, including F13–F24, Print Screen, Scroll Lock, Pause, Num Lock, the extra key beside Left Shift on ISO keyboards, numpad operators and the Menu key.
  - A capture that doesn't fit the field keeps the old value and shows why for a moment. Examples: "Press only one key", a modifier combination on a single-key field, Alt on an Alt + Shortcut trigger, a modifier as an app toggle key, or a source another row already uses.
  - Clicking **Cancel** or anywhere outside the box, pressing **Esc**, switching windows, changing profile or macro, or 10 seconds without a key press (30 seconds overall) ends the capture and keeps the old value. **Esc** only cancels and can't be assigned, even while other keys are held.
  - While a capture runs, keystrokes go only to the box: profile remaps, Alt gestures, the app toggle keys, the Start menu, Win+E/R/D and Alt+Tab don't fire. Ctrl+Alt+Del and Win+L still work and cancel the capture. If input hooks aren't running (or a macro is busy), the box captures through the window instead, and Windows shortcuts such as Win+E may still react.
  - Key names read more naturally: **Print Screen**, **Scroll Lock**, **Num Lock**, **Page Up/Down**, **Caps Lock**, **Backspace**, **LCtrl/RCtrl**, **LAlt/RAlt**, **LShift/RShift**, **LWin/RWin** and **Num +** style numpad operators. Saved key names are unchanged.
  - Profiles save a combined Auto-Run trigger as `[AutoRun] TriggerModifier=Alt+Control`. Single modifier names, None and numeric values still load as before, and single names save as before. An older build reads a combined value as its default, **Control**. Right-hand modifiers are saved separately (`[AutoRun] TriggerRightModifiers`, and `ShortcutRightModifiers` for macros), so older builds still read the modifier itself.

**After upgrading, reconfirm your keybinds in Settings and in each profile.** Shortcuts saved by older versions didn't record a side and now count as left-hand keys: the default Auto-Run **Ctrl+R** becomes **LCtrl+R**, and Right Ctrl no longer starts it. If you used a right-hand modifier, click **Assign** and enter the shortcut again.

### Fixed
- **Alt + Shortcut Keys Outside the Old List**: an Alt + Shortcut trigger on a key that the old dropdown didn't list, such as F13 loaded from a profile file, now fires. Alt + Shortcut now recognizes every key the trigger field accepts.

---

## November 23, 2026 (Build 155)

### Changed & Improved
- **Macro Page Layout**:
  - The macro settings take two rows instead of three, so the step list shows about two more rows.
  - Row one is the macro: the macro list, its own **On** switch (was **Enabled**), a short status, **New…**, and a **⋯** menu with **Rename…**, **Duplicate**, **Clear all steps…** and **Delete macro…**. Those four were separate buttons, and **Clear…** sat beside the step count.
  - The status says **Ready**, **Off**, **Macros are off**, or a short reason, with the full sentence on hover. When one step is the problem, it becomes a **Fix step N** link that jumps to the step, which shows the full message.
  - Row two is when it runs: the Ctrl/Alt/Shift/Win modifiers as one segmented group, the key or mouse button, and a **Playback** button whose label shows what is set, such as **Once** or **Loop · on press · stops on move**. Its menu replaces the **Toggle loop**, **Start on press** and **Cancel on mouse movement** check boxes with **Play once per press** / **Loop until pressed again**, **Start when released** / **Start when pressed**, and **Stop when the mouse moves**. Settings and saved macros are unchanged.
  - **Collapse presses** is now a **Presses | All steps** switch above the list. In the step panel, **If a mouse button is held** and the wheel's **Vertical | Horizontal** choice use the same segmented style.
  - The closed macro list no longer repeats the state word that the status beside it shows.
  - Messages are shorter: "Assign a shortcut to play it." and "Add a step to play it."
- **Wait Times Bar**:
  - **Wait times…** now turns the step toolbar into a one-row bar, the way **Record** turns it into the red recording banner, instead of opening a three-line panel above the step list. The bar is the toolbar's height, so the list doesn't move or lose rows.
  - The scope choice uses the app's segmented picker (as on the Display tab) instead of key-shaped buttons, and each scope shows how many rows it changes, such as **Press holds 5**, **Between steps 3** and **All 8**. A scope with nothing to change can't be picked.
  - While the bar is open, the step list highlights every time the edit would change, and the highlight follows the scope you pick.
  - The duration field shows **ms** inside it, with **Apply** and **Cancel** right beside it; **Cancel** or Escape closes the bar.
  - The status confirms `Set to 40 ms` with a check after **Apply**. Invalid input turns the field red and says **Digits only** or **Max 3600000 ms**.
  - The toolbar button's clock icon now uses the bar's accent color, as Record's red dot matches its banner.
- **Readable Key Names**:
  - Key pickers, macro step rows and shortcut text use keycap names: **Enter** instead of Return, **Backspace** instead of Back, **Caps Lock** instead of Capital, **Page Down** and **Page Up** instead of Next and PageUp, **Print Screen** instead of Snapshot, **Scroll Lock**, **Menu**, and **Left Shift**, **Right Ctrl** and **Left Win** instead of LeftShift, RightCtrl and LWin.
  - Number pad keys read **Num 7**, **Num \***, **Num +** and so on, instead of NumPad7, Multiply and Add.
  - Display only: saved profiles and settings are unchanged.
- **Macro Editor Clarity**:
  - When a macro can't play because of one step, that step's row shows a warning mark with the full message on hover, and the step editor shows the message under the step's fields. **Show step N** now lands on the explanation; the one-line status beside it is too short for most messages.
  - Those messages use the step names from **Add step**: "a Key up must follow a matching Key down" and "add a matching Key up before the macro ends", instead of UP and DOWN.
  - Mouse side buttons read **Button 4** and **Button 5** in step rows and the step's **Button** list, matching **Mouse Button 4** and **5** in the shortcut picker, instead of XButton1 and XButton2.
  - Playback progress reads `Playing · 00:03 · step 12 of 40`. It used to say "12 rows", which was the current step, not a count. Recording counts steps, and a finished take reports `Recording saved · 12 steps added`, noting when it stopped at the 1000-step or 10-minute limit instead of showing internal names such as RowLimit.
  - Changing a step's **Action** to **Wait** gives it the same 100 ms pause as a new Wait step when it had no duration. An auto-hold Key press used to become a 0 ms Wait that did nothing.
  - The step **Action** list follows the **Add step** menu order, with **Wait** last.
- **Macro Diagnostics & Logging**:
  - Debug log entries for macros now identify the macro and profile by name across session starts, step playback, cancellations, and failures.
  - When playback is interrupted or refused, the log records the exact reason—such as physical key takeovers, window focus changes, monitor layout changes, or held keys and modifiers—along with the current step number.

---

## November 22, 2026 (Build 152)

### Added
- **Keep Color Active**:
  - Turn on **Keep color active** in an app profile's Display tab to keep the game's current preset when you switch to the desktop or an app without an enabled profile. It starts off.
  - The hold ends when the game exits or another enabled app profile takes focus, including a profile used only for shortcuts.
  - Turning off **Keep color active** or **Color Profiles**, disabling or removing the profile, or changing its executable also ends the hold. If you re-enable it while the game is in the background, it takes effect the next time the game gets focus.
  - Each enabled display row colors the whole monitor, including other apps on that screen.
  - The color toggle key cycles the held game's preset while the desktop has focus. **Force preview** takes priority while active.
  - If sWinShortcuts can't watch the game's process, as with some elevated or protected games, the game's colors apply only while it has focus.
  - Quitting sWinShortcuts leaves the last colors on screen. See [Troubleshooting](README.md#troubleshooting) for how to reset them on the next start.
  - App profiles save the opt-in as `[Color] KeepColorActive`. Saving the profile with an older build drops the setting.

---

## November 20, 2026 (Build 151)

### Added
- **Third Display Color Preset**:
  - Turn on **Enable a third color preset** in the Display tab for an app profile or **Window [Default]**. Tertiary starts off and inherits missing monitor settings from Primary when enabled. Turning it off keeps its slider values for next time.
  - Choose which preset the sliders edit with the **Primary**, **Secondary** and **Tertiary** buttons beside **Edit preset**. Each enabled preset is one click away. A preset that is turned off stays visible but dimmed until its checkbox is turned on.
  - When the color toggle key cycles a profile's preset, that profile's **Edit preset** selection moves to the new preset, so the sliders edit what is on screen. This includes presses during **Force preview**.
  - The existing color profile toggle key advances **Primary → Secondary → Tertiary → Primary**, skipping presets that are disabled or have no saved monitor rows.
  - App profiles and `Win.ini` save the opt-in as `[Color] HasTertiary` and the per-monitor values under `[ColorDisplaysTertiary]`. Saving either file with an older build drops both the setting and the section.
- **Macro Move Cursor By**:
  - A new **Move cursor by** macro step in **Add step** and the step's **Action** list moves the cursor by an X/Y offset in pixels from wherever it is when the step runs, instead of to a fixed screen position like **Move to**. Positive X moves right and positive Y moves down; rows show the offset as `+20, -5`.
  - It uses the same smooth movement and arrival check as **Move to**. An offset that would land outside every monitor stops the macro with an error. The **Pick in 3 s** button is not offered, because an offset is not a screen position, and adding a new **Move to** or **Mouse click** never copies an offset as its starting position.
  - Mouse down → Wait → **Move cursor by** → Mouse up shows the wait as a hold, the same as a drag made with **Move to**.
  - It moves the on-screen cursor, so it does not turn the camera in games that hide and recenter the cursor. Use **Move mouse by** for that.
  - Profiles save the step as `Kind=MoveCursorBy` with `X` and `Y`. Older builds treat a profile with this step as having a malformed macro section: they leave the file unchanged and suspend saving that profile.
- **Macro Move Mouse By**:
  - A new **Move mouse by** step sends mouse movement the way a real mouse does, so games that read the mouse directly see it and turn the camera. It takes the same X/Y offset as **Move cursor by**.
  - Movement is smooth: the offset goes out in small steps at the same speed as **Move to** (about 9,000 per second), and the steps always add up to exactly the offset.
  - The offset is mouse movement, not exact pixels. How far a game camera turns depends on the game's sensitivity, and on the desktop Windows mouse speed and **Enhance pointer precision** change the distance. There is no arrival check, because games recenter the cursor.
  - Like all of the app's input, the movement is marked by Windows as software-generated. Some games ignore software-generated mouse input.
  - Profiles save the step as `Kind=MoveMouseBy` with `X` and `Y`; older builds treat it like other unknown steps.
- **Held Mouse Button Choice for Move Steps**:
  - **Move to**, **Move cursor by**, and **Move mouse by** have a new **If a mouse button is held** choice: **Stop** (the default, and the behavior until now) stops the macro with an error at that step; **Wait** pauses at the step until every mouse button is released, then continues, including when a button is pressed partway through a move; **Move anyway** moves while the button is held, which drags on the desktop.
  - While waiting, the macro status reads "Waiting for mouse buttons to be released". F12, the toggle shortcut, and focus loss still stop a waiting macro.
  - The macro's own shortcut button never counts as held. Keyboard keys never block a move; held Ctrl, Shift, Alt, or Win still pause every step as before. **Mouse click** keeps stopping when a button is held.
  - Step rows show "waits for buttons" or "moves while held" when the choice is not **Stop**.
  - Profiles save the choice as `HeldButtons=Wait` or `HeldButtons=Allow` on the step, and leave it out for **Stop**, so existing macros and files are unchanged. Older builds ignore the key and stop.

---

## November 17, 2026 (Build 150)

### Fixed
- **Background Auto-Run Focus Re-engage and Movement Stutter**:
  - Returning focus to the target game window while Background Auto-Run is running now keeps forward movement key presses (`W`) fresh with active thread attachment for 500 ms before resuming normal repeat flags.
  - Fixes movement stuttering or dropped forward movement in games (such as Unreal Engine Enhanced Input) that flush key states when regaining focus and disregard repeat-flagged key-down events.
- **Physical Key Release Resynchronization on Auto-Run Cancel**:
  - Activating Auto-Run while physically holding the forward key (`W`) hands off movement and suppresses the physical key release so movement remains continuous without interruption.
  - Cancelling Background Auto-Run now injects a synthetic key release to Windows if the physical key release was swallowed and the key is not physically held. This ensures Windows' global key state is properly resynchronized rather than remaining stuck down, preventing subsequent physical presses of `W` from being treated as repeats or held keys.

---

## November 7, 2026 (Build 149)

### Added
- **Macro Mouse Freeze**:
  - Two new macro steps, **Freeze mouse** and **Unfreeze mouse**, are in **Add step** and in the step's **Action** list. **Freeze mouse** blocks your physical mouse movement from that step on, so **Move to** and **Mouse click** steps are not pushed off their pixels. **Unfreeze mouse** lets the mouse move again.
  - Only movement is frozen. The macro's own cursor moves still work, and your mouse buttons and wheel behave as before.
  - A freeze always ends with the run: when it completes, on **F12**, the toggle shortcut, focus loss, or a failure. A macro without an **Unfreeze mouse** step stays frozen until the run ends. In a **Toggle loop** the freeze lasts across passes until an **Unfreeze mouse** step runs or the loop stops.
  - While the mouse is frozen, **Cancel on mouse movement** does not cancel the macro. After **Unfreeze mouse** it works again.
  - Games that read raw mouse input may still see the motion, because the freeze stops the Windows cursor, not the device.
  - Older builds treat a profile with these steps as having a malformed macro section: they leave the file unchanged and suspend saving that profile.
- **Macro Start on Press**:
  - Each macro has a new **Start on press** option beside **Toggle loop**, off by default. When on, playback starts as soon as the shortcut is pressed instead of when it is released.
  - Holding the shortcut does not restart the macro, and releasing it does not stop it. With **Toggle loop**, the next press still stops the loop.
  - If the shortcut includes Shift or Ctrl, the held key stays held while the macro plays, so the application sees it with the macro's keys (a Shift+Q macro that sends Tab arrives as Shift+Tab). A step that presses the same Shift or Ctrl key you are holding is refused and stops the run.
  - Shortcuts with Alt or Win still wait for that key to be released, because keys sent while Alt or Win is held trigger Windows shortcuts such as Alt+Tab, Alt+F4 or Win+D. Modifiers pressed after the macro starts still pause it until released.
  - Existing macros keep starting on release. Profiles from older builds load unchanged; older builds ignore the new setting and start on release.

---

## November 4, 2026 (Build 146 – Build 148)

### Added
- **Crosshair Right-Button Hide Delay**:
  - Added a configurable **Hide Delay** slider (0 to 1,000 ms in 50 ms increments, default 0 ms / Off) under the Display tab when **Hide while right mouse button is held** is checked.
  - Holding the right mouse button waits for the set delay before hiding the crosshair overlay, preventing quick right-click taps or rapid aim adjustments from hiding it.
  - Releasing the right mouse button before the delay expires cancels the pending hide timer and keeps the crosshair visible. If already hidden, releasing the button restores the overlay immediately.
  - Setting the delay to 0 ms (Off) hides the crosshair immediately on right-button press, preserving previous behavior.

### Changed & Improved
- **Alt + Mouse and Alt + Keyboard Are Now One Section: Alt + Shortcut**:
  - The Keys tab has one **Alt + Shortcut** section with one on/off switch, one hold threshold, and one binding grid. Its trigger dropdown lists the mouse buttons, Wheel Up and Wheel Down first, then the keys; typing a key selects it. **Add Binding** starts with the first free trigger (Left Mouse Button first). Wheel rows still support **Tap** only.
  - New profiles and **Reset** now use a **200 ms** hold threshold (was 150 ms). Saved thresholds are kept. With both Tap and Hold set, a press of 150–199 ms on a new or reset setup now sends Tap instead of Hold. Hold sends one tap of its key; it is not held down until release.
  - Input behavior is otherwise unchanged. Turning the switch on enables key, button and wheel triggers together, and changing the switch or the threshold cancels pending presses of both kinds.
- **Profiles Convert Automatically**:
  - Settings now live in `[AltShortcut]` and `[AltShortcutBindings]`. Older files convert when loaded and are rewritten on the next save. If both old sections had bound rows and only one was on, the section that was off loses its rows, since they never ran. If both had Hold rows with different thresholds, the Alt + Mouse value is used. Mouse rows for buttons that do not exist are dropped. Each change is logged.
  - The first save keeps a one-time copy of the original as `<Name>.ini.pre-alt-shortcut.bak`. Older builds show converted Alt shortcuts as off and empty; to roll back, close the app and rename the backup over the `.ini` file.
  - A damaged `[AltShortcut]` section loads with Alt + Shortcut off and makes the profile read-only, so autosave cannot overwrite it. The profile warning names the problem, together with any macro error.
- **Physical Alt State Tracking for Alt Gestures**:
  - Alt gestures now arm only when a physical Alt key is actually pressed on the keyboard. Physical Alt states (Left Alt and Right Alt) are tracked separately from synthetic Alt holds injected by the app (such as hold-breath steady aim, macros, or key remaps), ensuring synthetic Alt events never accidentally latch or trigger Alt shortcuts.
  - At the moment an Alt gesture triggers, the latched Alt side is confirmed against Windows' live key state (`GetAsyncKeyState`). If Windows reports the key is already released (such as after an OS-dropped key-up event), the stale latch is cleared immediately so stray shortcuts do not fire.
  - Boundary re-baselines (`AdoptHeldAltFromWindows`) ignore any Alt sides currently held synthetically by the app, and Alt release events clear only the specific physical side that was released.
- **Macro Conflict Message**: a macro shortcut that an Alt binding already uses now reports "An Alt + Shortcut binding uses this shortcut."
- **Rapid Fire Clicks Are Longer and Evenly Spaced**:
  - Each Rapid Fire click now holds the button for 20–30 ms (was 10–20 ms), so a game that checks the mouse once per frame is less likely to miss one. Below a 60 ms interval the hold is capped at half the interval, so the button still comes up between clicks. Macro mouse clicks with a 0 ms hold use the same timing.
  - The second shot of a held press no longer comes about 20 ms late. A press still held 22 ms before the first deadline (the interval plus jitter) is released at that point, and the first synthetic click lands on the deadline, so the gap from your press to the next shot matches every later gap. Under a 40 ms interval the 22 ms shrinks to half the interval plus 2 ms.
  - A tap that ends more than 22 ms before the deadline still reaches the game exactly as pressed. A tap that ends after that point is shortened to it (at least 68 ms at a 90 ms interval).
  - The debug log's "press started" line now gives the release time and the first click time, both measured from the press.
- **Caps Lock 2x Tap Diagnostics & Reliability**:
  - Added pair-numbered diagnostic tracking and detailed logging for Caps Lock 2x Normal remaps (e.g. hold-to-view map) to diagnose dropped or inverted closing taps across frame rate dips and window transitions.
  - Logs now capture paired queue events, missed-release intervals, pass-through decisions, and exact active modifiers held at the moment of synthetic tap delivery.

---

## October 5, 2026 (Build 145)

### Changed & Improved
- **Macro Page Regrouped by Purpose**:
  - The macro list now sits with **New…**, **Rename…**, **Duplicate**, and **Delete…**; the macro's own **Enabled** switch leads the shortcut row, in line with **Toggle loop**, **Cancel on mouse movement**, and the status line below it. The sequence toolbar holds **Record**, **Add step**, and **Wait times…** beside the step commands, and **Clear…** sits beside the step count.
  - With the profile's Macros switch off, an empty page now says to turn it on instead of showing only a disabled **New macro…** button.
- **Recording Starts When the Game Is in Front**:
  - Choosing **Record** now waits until the profile's application is the active window before capturing, and the banner names the application while it waits. The Alt+Tab or click used to switch to the game is no longer recorded, and an input already held at that moment is skipped until released. The 10-minute limit and the elapsed timer count from the start of the take.
- **New Steps Go at the End**:
  - Opening a macro no longer inserts new steps after step 1, and finishing a recording leaves its last row selected, so **Add step** and the next **Record** continue after the take instead of landing inside it. Selecting a step still inserts after it, and the toolbar shows where new steps will go.
- **Wait Times by Scope**:
  - **Set all waits…** became **Wait times…** with three choices: **Press holds** (the Wait inside each press plus Key press and Mouse click holds), **Between steps** (pauses between actions), or **All**. It opens on press holds with a suggested 50 ms, so presses can be shortened without changing the macro's rhythm. Recorded mouse clicks count as press holds, and Wait rows that hold a press are labeled as holds in the list.
- **Safer Deletes and Re-recording**:
  - Deleting a macro that has steps now asks first, because the change is saved immediately. **Clear…** removes every step from a macro, after asking, while keeping its name, shortcut, and options.
- **Better Defaults for New Macros and Steps**:
  - New macros start enabled, since a macro cannot fire until it has a shortcut and steps; duplicates still start off. A new Wait step starts at 100 ms instead of 0, and a new Move to or Mouse click starts at the macro's nearest earlier position instead of the screen's top-left corner.
- **Macro Playback Error Details**:
  - When a step fails during macro playback, the error message now includes the step number, total step count, and action type (e.g., `Step 2/2 (KeyPress)`), ensuring the exact failing step remains identifiable in failure logs after session cleanup completes.
- **Cleaner Foreground Activation Logging**:
  - Consecutive focus changes to non-matching windows now log only the initial no-match snapshot and departures from configured profiles, eliminating redundant log spam while maintaining full background deactivation behavior.

### Fixed
- **Turning a Profile Off Grays Every Tab Again**:
  - Since the macro editor update, switching a game profile off only disabled the tab headers, which never reached the page on screen, so Keys, Advanced, Display, System, and Launcher stayed fully editable. Each page is now disabled and shaded again, as it was before. Every tab stays clickable and every page still scrolls, so a disabled profile can be reviewed; the Macros tab keeps its own gating so Stop recording stays reachable.

---

## September 25, 2026 (Build 144)

### Added
- **Rapid Fire Right-Button Gating (Aim-Down-Sights Gate)**:
  - **Right-Button Gate Setting**: Added a new per-profile option: *Only while right mouse button is held*.
  - **Aim-Down-Sights (ADS) Fire Control**: When enabled, Rapid Fire clicks initiate only if the left mouse button is pressed while holding the right mouse button (such as when aiming down sights).
  - **Instant Halting on Aim Release**: Releasing the right mouse button instantly stops the rapid-fire burst and latches cancel so button wobbles or releases never trigger unintended shots.
  - **Status Dot Gate Indicator**: When armed and ready on a profile configured with right-button gating, the green status overlay dot displays a distinct high-contrast dark center mark (`GateDot`), distinguishing ADS-gated profiles from standard full-time rapid fire at a glance.

### Changed & Improved
- **Sticky Rapid Fire Arm on Settings Edits**:
  - Editing Rapid Fire profile settings (click interval, jitter, right-button gate, or the profile enable checkbox) now retains the armed session state instead of disarming. In-flight bursts are cleanly cancelled so new timings and gates take effect on the next press, and toggling profile enable updates the status dot between Off and Ready immediately without requiring the global hotkey to be re-pressed.
- **Injected Click Delivery Hardening & Stuck-Button Recovery**:
  - `SendLeftClick` now tracks independent down and up delivery outcomes (`LeftClickResult`). If an injected button down fails, the burst terminates immediately with zero false debt.
  - If a synthetic down succeeds but its paired up fails to deliver (e.g. system hitch or UIPI boundary), the engine records an owed-release debt and cleans it up via atomic comparison as soon as the user is not holding the physical button, preventing runaway firing or stuck mouse button dragging.
  - Input delivery failures immediately transition the status overlay dot to gray (`ArmedNotReady`) so the user receives immediate visual feedback when input is blocked by an elevated or protected application.
- **Self-Healing Caps Lock State**:
  - Added timestamp-based missed-release recovery in the low-level keyboard hook. If a physical Caps Lock press arrives after a delay while still tracked as held (such as when Windows drops a key-up during UAC prompts, Alt-Tab transitions, or hook timeouts), the engine automatically settles the stale release before processing the press, preventing Caps Lock modifier and tap phase inversion.
- **Caps Lock Focus Departure Protection**:
  - Fixed an issue where switching focus mid-press (such as pressing the Windows key to open the Start menu while holding Caps Lock in DoubleNormal mode) caused teardown cleanup to prematurely fire the release tap into the newly focused window.
  - The second tap is now retained until the physical key release arrives. For remapped outputs, the release tap is strictly bound to the originating game window and dropped safely if that window is no longer focused, preventing stray keystrokes from leaking into Start menu searches or other applications.
- **Windows Key Blocked During Remapped 2x Holds**:
  - While Caps Lock is held in 2x Normal mode with **Remap Key** enabled (for example, a "hold to view map" key that toggles M), an accidental Windows key press is swallowed along with its repeats and release. The Start menu no longer steals focus mid-hold, so the closing tap reaches the game instead of leaving the map stuck open, and the closing tap can no longer combine with Win into a shortcut such as Win+M (minimize all windows).
  - A Windows key already held before Caps Lock passes through untouched, Caps Lock output (no remap) is not affected, and swallowed presses stay invisible to macros and the recorder. Missed releases fail open, so the Windows key can never be left stuck down.
- **Rapid Fire Quick Taps Register Again**:
  - A quick left-click tap with Rapid Fire armed was cut down to a 10–20 ms blip that many games missed, because the physical press was released almost immediately. The physical press is now left alone until the first-shot deadline (the configured interval), so any tap shorter than the interval reaches the game exactly as pressed.
  - A press still held at that deadline is released, and the first synthetic click follows after a fixed 20 ms gap measured from the delivered release, so the first repeat still gets a real down edge. Shot 2 now lands one gap after the interval; later shots keep the normal cadence.
- **Deferred Release Taps for Competing Key Owners**:
  - Paired release taps for toggled features (such as Caps Lock) whose target key is temporarily held down by another feature (such as sprint or macro playback) are deferred on the input executor worker for up to 1000 ms to execute as soon as the competing key is released, preventing lost taps and inverted state.
- **Synthetic Input Isolation & Ownership Security**:
  - Low-level `dwExtraInfo` ownership tags (`INPUT_IGNORE` and `INPUT_MACRO_RELEASE`) are now randomized per-process, preventing tag collisions with other instances or third-party input tools.
  - Macro release suppression now strictly verifies the Windows kernel-level injected flag (`LLKHF_INJECTED` / `LLMHF_INJECTED`) alongside the tag, ensuring physical releases are never swallowed.
- **Documentation & Accuracy Polish**:
  - Clarified that randomized timing and jitter ensure natural input registration reliability across variable game frame rates rather than anti-cheat detection protection, as Windows kernel flags all synthetic input.
  - Updated Anti-AFK Background and Forced mode tooltips to clarify experimental status across games that discard unfocused input.

---

## September 23, 2026 (Build 143)

### Fixed & Improved
- **Rapid Fire Cadence & First-Shot Reliability**:
  - **Physical Press Release Phase**: When holding the left mouse button, the initial passed-through physical press is now cleanly released after a standard click hold (10–20 ms) before synthetic cadence clicks begin. This ensures the first synthetic click creates a real down edge instead of landing on an already-held button, eliminating the first-shot hitch and missed second shot in games.
  - **Press-Relative Timing Anchor**: Anchored the first synthetic repeat deadline directly to the physical press timestamp recorded in the input hook, ensuring the second shot fires exactly on cadence regardless of thread-pool wake delays.
  - **Edge Separation & Tap Protection**: Enforced a minimum release gap so consecutive button transitions never coalesce into stuck inputs, while preserving normal single clicks when tapping and releasing before the hold duration expires.

---

## September 15, 2026 (Build 142)

### Added
- **Per-Profile Macro Engine & Automation**:
  - Added a comprehensive macro engine enabling creation, recording, editing, and playback of complex keyboard and mouse action sequences per profile.
  - **Action Types**: Supports compact Key Presses (tap), separate Key Down / Key Up events, Mouse Clicks (Left, Right, Middle, Mouse 4, Mouse 5), Mouse Wheel scrolling, smooth Mouse Cursor Movement (relative and absolute screen coordinates), and customizable Wait delays.
  - **Playback & Toggle Repeat Modes**: Execute macros once on trigger or run them as continuous repeating loops until stopped by pressing the shortcut key again or switching profiles.
  - **Flexible Activation Shortcuts & Chords**: Trigger macros via keyboard keys, mouse buttons, or mouse button chords (e.g. holding Right Mouse Button and pressing Left Mouse Button) with optional modifier keys (`Ctrl`, `Alt`, `Shift`, `Win`).
- **Interactive Macro Recorder & Visual Editor**:
  - **Live Input Recording**: Record real-time keyboard keystrokes and mouse clicks directly into step sequences with automatic modifier deduplication and clean keystroke pairing.
  - **Visual Step Editor**: Dedicated macro management interface with drag/reordering, step cloning, bulk wait/delay adjustments, compact press folding, and individual step deletions.
  - **Macro Creation & Naming Dialog**: Added a modal dialog for creating and renaming macros with duplicate name detection and inline validation.
  - **Dark Theme Polish & Accessibility**: High-contrast step icons, accessible selection states, and clear error badges for missing or invalid bindings.

### Changed & Improved
- **Input Engine Coordination & State Recovery**:
  - **Zero-Allocation Hook Integration**: Integrated macro event interception and execution directly into the low-level Windows hook pipeline with lock-free state machines.
  - **Input State Reconciliation**: Synchronized mouse button and modifier states across Windows focus transitions, desktop locking, and hook recovery watchdog events.
  - **Chord & Gesture Coexistence**: Seamless co-existence between macro mouse chords, Alt-gestures, hold-breath steady aim, and standard key remaps.
  - **Fast Cursor Movement**: Optimized smooth cursor interpolation for relative and absolute mouse travel actions without UI or game frame stutter.
- **Persistence & Test Infrastructure**:
  - **Robust INI Storage**: Structured serialization of macro definitions, step sequences, and playback settings in profile INI files with backward-compatible migrations.
  - **Comprehensive Test Suite**: Added 25+ automated test fixtures verifying coordinate scaling, playback loops, shortcut conflicts, recording pairing, and hook lifecycles.

---

## September 8 – 9, 2026 (Build 109)

### Fixed & Improved
- **Input State & Key Remapping Reliability**:
  - **Auto-Run Sprint & Movement Preservation**: Fixed an issue where releasing a sprint key could prematurely release active forward movement when sharing keys (such as holding `W` to sprint), ensuring movement keys stay held until deliberately released.
  - **Key Release Ownership Cleanup**: Auto-Run key releases now properly restore previous Caps Lock, combined-remap, and Windows Launcher ownership, ensuring held keys are never left stuck down after auto-running.
  - **Invalid & Sentinel Key Protection**: Key deserialization now strictly accepts only valid keys with recognized Windows virtual-key mappings, rejecting undefined numeric values and WPF sentinel keys so malformed bindings cannot swallow keystrokes.
  - **Anti-AFK Target Revalidation**: Revalidated the target game window handle and process ID immediately before posting movement keys, preventing unintended keystrokes from being sent to closed or swapped windows.
  - **Paired Input Release**: Background input releases remain strictly paired with their original target window across worker retirement, profile switches, and feature cancellations.
- **Display Topology & Color Controls**:
  - **Non-Blocking Display Enumeration**: Offloaded monitor topology scans and display list refreshes from the UI thread to a dedicated background worker, eliminating interface freezing when connecting, disconnecting, or waking displays.
  - **Coalesced Display Change Notifications**: Grouped rapid display change events together and discarded stale enumeration results, keeping monitor lists responsive without flickering or redundant reloads.
  - **Fail-Safe Color Restoration**: If a color profile update fails midway, partial writes invalidate the cached color plan and retain display restore obligations so monitors cleanly return to their baseline color state.
  - **Color Preset Precedence**: Guaranteed active game profile and forced-preview precedence in color settings, ensuring switching presets or disabling previews updates the physical display correctly.
  - **Driver Isolation & Bounded Cleanup**: Added strict DLL search path restrictions for NVIDIA NVAPI and AMD ADL2 libraries (System32 only), and bounded hardware cleanup to prevent hanging during application shutdown.
- **Settings & Persistence Hardening**:
  - **Ordered Configuration Queue**: Reorganized application settings reads, writes, and modifications into a single serialized worker queue to eliminate file-locking race conditions during rapid adjustments.
  - **Protected Advanced Mode Preference**: Prevented temporary settings read errors from disabling or altering the user's Advanced Mode setting; live preferences are preserved on read failures.
  - **Save-Time UI Protection**: Temporarily disabled settings editing while saving to ensure active values and live preview settings never diverge.
  - **Guaranteed Shutdown Storage Flush**: Application exit now reliably waits for queued settings and profile edits to finish writing to disk before terminating.
  - **Deferred Log Directory Creation**: Log folder creation is now deferred until log messages are actually written, keeping clean portable folders untouched when logging is disabled.
- **Profile Management & Identity Renaming**:
  - **Atomic Profile Renaming**: Validated and saved proposed profile names and executable associations together to prevent corrupted or half-applied profile identity changes.
  - **Autosave Snapshot Consistency**: Reconciled queued profile autosaves with recent renames so pending background saves cannot overwrite newly changed profile names.
- **Startup & Windows Integration**:
  - **Robust Startup State Recovery**: Windows startup registration now queries both Task Scheduler and the Run registry key before making changes, replacing tasks cleanly and compensating automatically if a transition fails.
  - **Desktop-User De-Elevation**: Improved the desktop COM shell resolution used to launch programs at normal desktop user privileges from an elevated session.
- **Crosshair & System Stability**:
  - **Asynchronous Crosshair Exit**: Hiding a crosshair overlay window that was never shown now completes asynchronously, preventing application shutdown deadlocks on exit.
  - **Dedicated Test Threads for Hardware Probes**: Isolated simulated hardware delays and color driver tests on dedicated background threads to prevent thread-pool starvation and ensure reliable CI test execution.

---

## August 31, 2026 (Build 93)

### Changed & Improved
- **Debug Logging & Performance**:
  - **Zero Memory Overhead**: Debug logging now uses zero temporary memory and creates no background lag when turned off, keeping inputs fast and responsive during gameplay.
  - **Cleaner Log Labels**: Organized log messages with clear tags (`[UI]`, `[Settings]`, `[Input]`, `[Color]`, `[Launcher]`) and removed repetitive mouse-click spam from the main window.
  - **Clear Feature Stop Reasons**: Log files now clearly state why features like Rapid Fire, Auto-Run, or Anti-AFK stopped (such as user toggle-off, hotkey reassignment, profile switching, or locking Windows).
  - **Better Error Tracking**: Recorded low-level Windows error codes directly at the input sender so failed keys or clicks are accurately tracked without slowing down successful inputs.
  - **Reliable Settings Logging**: Fixed Settings dialog logging so turning debug logs on or off is always saved properly.

---

## August 31, 2026 (Build 92)

### Added
- **Anti-AFK Background Modes**:
  - Added **Foreground**, **Background**, and **Forced** send modes for Anti-AFK, configurable via a new dropdown in each profile's Advanced settings tab.
  - **Background & Forced Modes**: Sends subtle WASD movement taps directly to the game window or child window without stealing keyboard focus or interrupting active desktop work.
  - **Child Window Targeting**: Automatically resolves game child windows within the target process so background key messages reach custom game renderers.

### Changed & Improved
- **Anti-AFK & Auto-Run Input Coordination**:
  - Synchronized Anti-AFK keystrokes with Auto-Run to prevent overlapping movement injections while running.
  - Added target window recapture and validation across profile switches and Windows lock/unlock session changes.
  - Preserved background keyboard state during thread attachment to ensure Caps Lock and modifier key states remain consistent.

---

## August 30, 2026 (Build 90)

### Added
- **Profile Deletion Confirmation**:
  - Added a confirmation dialog when deleting a profile to prevent accidental data loss.
  - Added a quick-delete shortcut: hold `Shift` while clicking **Remove** to delete immediately without a confirmation prompt.

### Changed & Improved
- **Sidebar & Profile List Polish**:
  - Disabled profiles are now visually dimmed to gray in the sidebar list for clearer status recognition.
  - Long profile names are cleanly trimmed with full name tooltips on hover.
  - Applied sleek, minimalist custom scrollbars to the sidebar profile list.

---

## August 29, 2026 (Build 84)

### Added
- **AMD Radeon Digital Vibrance Support**:
  - Added Digital Vibrance (saturation) control for AMD Radeon GPUs using the AMD Display Library (ADL2, requires AMD Radeon Software Adrenalin 25.3.1 or newer).
  - Added automatic GPU vendor and adapter detection per display using DirectX Graphics Infrastructure (DXGI).
  - The detected graphics card (NVIDIA, AMD, Intel, or virtual display) is now shown inline next to each monitor in the Display color settings tab.
  - Added multi-monitor safeguards that prevent applying saturation settings to the wrong display if monitor device names are ambiguous.

### Changed & Improved
- **Modular Display Color Control Architecture**:
  - Extracted universal Windows GDI brightness, contrast, and gamma ramp handling into a dedicated, vendor-neutral service.
  - Added a composite color controller that routes digital vibrance to NVIDIA NVAPI or AMD ADL2 based on the active screen's detected GPU while preserving standard Windows gamma ramps.
  - Added automatic recovery and cache invalidation when display arrangements, monitor resolutions, or graphics drivers change.

---

## August 29, 2026 (Build 79)

### Changed & Improved
- **Configuration & Persistence Modernization**:
  - Removed obsolete migration and fallback routines for legacy file formats (such as older `Color.ini` files, deprecated multi-section Alt+Mouse entries, and 4-field display color profiles) to keep configuration loading fast and lightweight.
  - Standardized all settings reading and writing to strictly use the modern INI structure (`[App]` application settings and unified profile sections).
  - Unified tap and hold shortcut serialization between Alt + Mouse and Alt + Keyboard features.
  - Streamlined custom profile editing permission checks in the main window.

### Fixed
- **Shortcut Removal Cleanup**:
  - Updated the "Remove All" buttons across shortcut tables (Combined Mappings, Alt + Mouse, and Alt + Keyboard) to properly conduct all cleanup steps for every deleted entry, ensuring events are unhooked, available trigger keys are refreshed, and profile changes auto-save reliably.

---

## August 26, 2026 (Build 74 – Build 77)

### Added
- **Automatic Update Checker**:
  - Added an in-app update check that queries GitHub for new releases.
  - Displays a clean notification banner at the top of the main window when a new version is available, with options to open the release page or dismiss the banner.
  - Added a "Check for Updates" toggle in the Settings dialog (can be enabled or disabled at any time).
  - Ensured release links safely open in your default browser without elevation conflicts.

### Changed & Improved
- **Input System Modularization**:
  - Reorganized the internal input engine into dedicated, focused components (Anti-AFK, Auto-Run, Gestures, Rapid Fire, Key Remapping) for enhanced long-term reliability and responsiveness.
  - Added direct file saving fallbacks when running in environments where file replacement operations are restricted.

---

## August 23, 2026 (Build 63 – Build 65)

### Added
- **Alt + Keyboard Shortcuts Mode**:
  - Added the ability to hold `Alt` and either *tap* or *hold* mapped keyboard keys to trigger different actions (similar to Alt + Mouse buttons).
  - Configurable tap/hold threshold sliders with automatic key-repeat suppression and clean cancellation.
  - Full management table under the profile's **Keys** tab.

### Fixed
- **Hold Breath Early Cancel Overhaul**:
  - Made "Early Cancel" a true master toggle: unchecking it completely disables early panic-canceling.
  - Selective input blocking: only the exact keystroke that cancels hold-breath is intercepted; repeated presses during the same aim pass directly to the game.
  - Fixed an issue where holding down a key before aiming could cause keyboard auto-repeats to trigger an accidental cancel or leave the key stuck down in-game.
  - Smoother profile switching and rebind transitions to prevent dropped or swallowed keys.

---

## August 19 – 20, 2026 (Build 53 – Build 60)

### Added
- **Crosshair Magnification & Size Control**:
  - Added a **Crosshair Size** slider allowing you to scale crosshairs from -50% to +50% of their original size with a live percentage display.
  - Added a **Reset** button next to the slider to quickly return to the default scale.
- **Build Info in Settings**:
  - The Settings window footer now displays the CI build number or local development build timestamp for easy version verification.

### Changed & Improved
- **UI Layout & Navigation**:
  - Promoted the **Windows Launcher** to a dedicated top-level tab on the built-in Windows profile.
  - Added "Reset to Default" buttons across all slider settings (Alt+Mouse, Rapid Fire, Hold Breath, and Anti-AFK).
  - Standardized the hotkey settings layout in the Settings window with full-width captions and cleaner alignment.
  - Adjusted the default Alt+Mouse hold threshold to 150 ms for optimal gaming response.

---

## August 17, 2026 (Build 43 – Build 45)

### Added
- **Tabbed Profile Editor & Window Pinning**:
  - Reorganized profile settings into clean tabs: **Keys**, **Advanced**, **Display**, and **System/Launcher**.
  - Added an **Always on Top** pin button in the title bar to keep sWinShortcuts floating over games while configuring options.
- **Sticky Rapid Fire & Status Dot Overlay**:
  - Rapid Fire arming is now a sticky session state: arm it once with your global hotkey, and it stays armed across focus switches, activating whenever its assigned game is in focus.
  - Added a lightweight on-screen **Status Dot Overlay**:
    - **Green Dot**: Ready and active in the focused game.
    - **Gray Dot**: Armed, but the active window is not the target game.
    - **Hidden**: Disarmed / turned off.
  - Pressing the Rapid Fire hotkey in a non-eligible application or desktop cleanly disarms it.
- **Color Preset Toast Notifications**:
  - Added a 2-second, click-through on-screen toast notification confirming when you switch display color presets with the global hotkey.

### Fixed
- **Crosshair Profile Snapshots**:
  - Fixed an issue where crosshair overlay settings were lost when creating profile snapshots during background saves.

---

## August 14 – 15, 2026 (Build 34 – Build 40)

### Added
- **Custom Game Crosshair Overlay**:
  - Added an on-screen crosshair overlay feature per game profile.
  - Click-through, centered on the game monitor, semi-transparent, and hidden from Alt-Tab.
  - Automatically hides while holding the Right Mouse Button so it doesn't obstruct in-game sniper scopes or iron sights.
- **Crash Reporting**:
  - Added automatic crash logging to `crash.log` in AppData to capture unexpected crashes without requiring debug logging to be active.

### Fixed
- **Application Exit & Cleanup**:
  - Fixed an issue where the crosshair overlay window could keep background processes running after closing the app from the system tray.
  - Resolved settings startup issues and cleaned up unused converters.

---

## August 10 – 12, 2026 (Build 27 – Build 32)

### Added
- **Profile-Based Rapid Fire (Auto-Clicker)**:
  - Added rapid fire left-clicking for semi-automatic weapons with configurable click intervals (25 ms – 250 ms).
  - Added subtle randomized timing jitter to vary click cadence. (Correction: an earlier version of this entry claimed it prevents anti-cheat detection; it does not — injected input is always marked by Windows.)
  - Added an app-wide toggle hotkey in Settings.
  - Added click hold duration and release retry logic to ensure every click registers reliably in-game without stuck mouse buttons.
- **Single-Key Auto-Run Triggers**:
  - Auto-Run can now be toggled using a single key press without requiring modifier keys (such as `Ctrl` or `Alt`).
  - Improved layout and alignment for Sprint and Early Cancel options.

---

## August 8 – 9, 2026 (Build 26)

### Added
- **Redesigned Caps Lock Modes**:
  - Replaced legacy modes with four clear options:
    - **Normal**: Pass through or replace Caps Lock with another key.
    - **2x Normal**: Sends paired double-tap pulses on key press and release.
    - **Disabled**: Disables Caps Lock completely to prevent accidental toggles during gaming.
    - Independent key remapping target setting.

### Changed & Improved
- **Upgrade to .NET 10 LTS**:
  - Upgraded the application and test suites to .NET 10 LTS for improved performance, security, and long-term Windows desktop runtime support.
  - Modernized unit testing framework to xUnit v3.

---

## July 22 – 26, 2026 (Build 17 – Build 22)

### Changed & Improved
- **Multi-Monitor Display Color Stability**:
  - Display color controls now resolve physical monitor hardware IDs (EDID) instead of temporary Windows display numbers, keeping color configurations intact across reboots or monitor cable swaps.
  - Added per-display fallback: unconfigured displays in a game profile automatically inherit global display color settings.
- **Startup Settings & Windows Integration**:
  - Enhanced "Start with Windows" options with administrator elevation awareness via Windows Task Scheduler.
  - Added a "Start Minimized to System Tray" setting.

### Fixed
- **Anti-AFK Logging & Test Coverage**:
  - Improved diagnostics for background window focus detection and anti-AFK activity.

---

## July 10 – 16, 2026 (Build 14)

### Added
- **Auto-Run & Anti-AFK Features**:
  - **Auto-Run**: Toggle continuous forward movement with configurable sprint key integration and smooth manual takeover (pressing/releasing forward seamlessly resumes auto-run).
  - **Anti-AFK**: Sends subtle input at configurable intervals (1–15 min) only after real keyboard inactivity, pausing automatically when you are playing.
  - **Advanced Mode Gate**: Added an Advanced Mode toggle in Settings to keep complex features hidden until needed.
- **Dual Display Color Presets (Primary & Secondary)**:
  - Added support for dual color presets per monitor with an app-level hotkey to toggle between normal and high-visibility modes on the fly.
- **Hold Breath Early Panic Trigger**:
  - Added a configurable panic button (key or mouse button) to instantly break out of hold-breath zoom mode.

### Fixed
- **Core Stability & Input Hardening**:
  - Fixed Caps Lock repeat desync and stuck keys during fast typing.
  - Dedicated background thread for window focus tracking to eliminate input lag.
  - Safe, atomic profile auto-saving to prevent data loss or file corruption.
  - Decoupled hold-breath simulation from the input hook thread to eliminate right-click micro-stutter.
  - Implemented an input hook watchdog that automatically recovers input hooks if Windows drops them.

---

## July 6 – 8, 2026

### Fixed & Hardened
- **Input Hook & Key Release Reliability**:
  - Fixed stuck modifier keys when releasing Right Mouse Button during hold-breath by synchronizing state transitions and key releases.
  - Decoupled hold-breath key injection from the low-level hook thread to prevent right-click aim stutter.
  - Added an automatic hook-loss watchdog with raw input detection to seamlessly recover hooks if Windows silently unhooks them.
  - Synchronized Alt and Right Mouse Button physical state checks after switching profiles so held keys remain responsive.
- **Profile Persistence & Auto-Save Hardening**:
  - Prevented hold-breath delay setting from resetting to a 5 ms minimum on launch when set to 0 ms.
  - Swapped profile autosave serialization to atomic snapshots to eliminate cross-thread data races between the UI, saving tasks, and input hooks.
  - Added debounced window drag/resize settings saves to avoid continuous disk writes while moving the window.
  - Ensured switching away from elevated autostart cleanly cleans up scheduled tasks before enabling standard registry autostart.

---

## April 26, 2026

### Added
- **Independent Per-Display Color Control**:
  - Full multi-monitor support allowing independent digital vibrance, brightness, contrast, and gamma settings for each connected screen.
  - Added automatic monitor hardware identification (EDID parsing) to display real monitor brand and model names (e.g. "Dell U2720Q") rather than generic display numbers.
  - Dedicated per-display color configuration UI with instant preview sliders.
- **Color Plan Deduplication & Sequential Processing**:
  - Background color updates now process sequentially through dedicated channels to eliminate screen flickering or redundant color profile applications during rapid window switching.
  - Added monitor handle caching with automatic invalidation when display settings or screen arrangements change.
- **Application Icons & Diagnostic Logging**:
  - Integrated official application icons and added application-level crash diagnostics.

### Fixed
- **Thread Safety for Key Remapping**:
  - Hardened key override mapping lists against multi-threaded race conditions during rapid key combinations and releases.

---

## December 28 – 29, 2025

### Changed & Improved
- **Zero-Allocation Hook Optimization**:
  - Refactored right-click override release and input hooks to eliminate memory allocations in hot paths, ensuring zero garbage collection pauses during gaming.
- **Monitor Caching & Friendly Names**:
  - Refactored display enumeration to cache monitors and use native Windows display device APIs for clean, human-readable display names.
- **Window Switching & Process Performance**:
  - Resolved window-switch latency, optimized running process enumeration, and stabilized key selection bindings in the profile manager.

---

## November 2025

### Added
- **Digital Vibrance & Color Control Engine**:
  - Introduced NVIDIA Digital Vibrance, Gamma, Brightness, and Contrast controls with live preview sliders.
  - Created a dedicated global color profile (`Color.ini`) for system-wide vibrance preferences.
  - Added a global debug logging toggle in the Settings dialog.
- **Combined Key Remapping & Right Mouse Overrides**:
  - Added configurable key-to-key remapping.
  - Merged standard key mapping and right-click override functionality into a unified, responsive interface.
  - Added per-key suppression checkboxes so remaps can completely replace the original key or allow both through.
  - Added startup configuration option ("Start with Windows") to Settings dialog.

### Fixed & Improved
- **Input & Window Behavior**:
  - Fixed right-click hold race conditions when combining Alt + mouse actions.
  - Added non-elevated application launching fallback (de-elevation) when running sWinShortcuts as Administrator.
  - Added smooth scrolling protection over datagrid headers and dropdown menus.

---

## October 2025 (Initial Release & Core Foundation)

### Added
- **Per-Application Profile Engine**:
  - Automatic profile activation matching the active foreground game or application executable.
  - Built-in "Windows" fallback profile for desktop productivity.
  - Plain-text INI profile persistence (`%APPDATA%\sWinShortcuts\`) for easy editing, backups, and portability.
- **Alt + Mouse Actions**:
  - Map `Alt` + mouse buttons (Left, Right, Middle, Mouse 4, Mouse 5) with distinct tap and hold thresholds.
  - Dynamic DataGrid editor with duplicate binding prevention and intuitive button pickers.
- **Right-Click Hold Breath**:
  - Automatically holds a steady-aim key (e.g. `Left Shift`) when holding Right Mouse Button after a configurable delay.
- **Windows Launcher**:
  - Assign `Win + Key` shortcuts (e.g., `Win + Numpad`) to launch games, programs, or scripts with optional administrative privileges.
- **Modern Dark UI & System Tray Integration**:
  - Dark-themed interface with custom sliders, tooltips, and running process picker.
  - Minimizes to system tray on close or minimize; double-click tray icon to restore.
  - Settings dialog for startup, logging, and application preferences.
- **High-Performance Input Hook Engine**:
  - Low-level keyboard and mouse hooks (`WH_KEYBOARD_LL`, `WH_MOUSE_LL`) with lock-free, zero-allocation hot paths.
