using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using sWinShortcuts.Factories;
using sWinShortcuts.Models;
using sWinShortcuts.Utilities;

namespace sWinShortcuts.Configuration;

public sealed class IniProfileStore : IProfileStore
{
    private readonly string _rootDirectory;
    private readonly string _profilesDirectory;
    private readonly string _windowsProfilePath;
    private readonly Services.ILoggerService? _logger;

    public IReadOnlyList<string> SkippedProfileFiles { get; private set; } = [];

    public IniProfileStore(Services.ILoggerService? logger = null)
        : this(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "sWinShortcuts"),
            logger)
    {
    }

    // F-021: storage-root seam. Tests pass a unique temp root so they never mutate the real
    // %APPDATA%\sWinShortcuts, can run in parallel, and clean up deterministically. Production still
    // resolves AppData via the public ctor above.
    internal IniProfileStore(string rootDirectory, Services.ILoggerService? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        _logger = logger;
        _rootDirectory = rootDirectory;
        _profilesDirectory = Path.Combine(_rootDirectory, ProfileConstants.ProfilesDirectoryName);
        _windowsProfilePath = Path.Combine(_rootDirectory, ProfileConstants.WindowsProfileFileName);

        // F-008: an inaccessible/redirected AppData must not abort construction (and thus the whole app).
        // Loads then fall back to in-memory defaults with persistence suspended; the app still starts with
        // input cleanup + tray. A later save re-attempts directory creation via the atomic INI writer.
        try
        {
            Directory.CreateDirectory(_rootDirectory);
            Directory.CreateDirectory(_profilesDirectory);
        }
        catch (Exception ex)
        {
            _logger?.Log($"[Profile] Failed to create storage directories under '{_rootDirectory}': {ex}");
        }
    }

    public Task<IReadOnlyList<Profile>> LoadProfilesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // F-008: the single built-in loads in isolation. A failed load degrades to in-memory defaults
        // with persistence suspended (so a later autosave can't overwrite the preserved, possibly
        // transiently-locked source); custom profiles below still load.
        var profiles = new List<Profile>
        {
            LoadBuiltInProfile("Windows", _windowsProfilePath, LoadWindowsProfile, CreateWindowsFallback, cancellationToken)
        };
        var skipped = new List<string>();
        SkippedProfileFiles = skipped;

        try
        {
            foreach (var file in Directory.EnumerateFiles(_profilesDirectory, "*.ini", SearchOption.TopDirectoryOnly))
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    var profile = LoadProfile(file);
                    profiles.Add(profile);
                }
                catch (Exception ex)
                {
                    // Don't let one malformed/partially-migrated file drop silently. Log the path + error so a
                    // parse/migration failure is diagnosable (a user reporting "my settings vanished" now has a
                    // trace). The file is left in place — never destroyed — so a transient lock is recoverable.
                    _logger?.Log($"[Profile] Failed to load '{file}': {ex}");
                    skipped.Add(file);
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // F-008: a damaged/inaccessible Profiles directory must not abort startup — the built-ins,
            // input cleanup, and tray still come up. Custom profiles are simply unavailable this run.
            _logger?.Log($"[Profile] Failed to enumerate profiles directory '{_profilesDirectory}': {ex}");
            skipped.Add(_profilesDirectory);
        }

        return Task.FromResult<IReadOnlyList<Profile>>(profiles);
    }

    // F-008: run one built-in loader in isolation. On any non-cancellation failure, fall back to factory
    // defaults, tag the source path, and suspend persistence so the unreadable source is preserved.
    private Profile LoadBuiltInProfile(
        string label,
        string path,
        Func<CancellationToken, Profile> loader,
        Func<Profile> makeFallback,
        CancellationToken cancellationToken)
    {
        const int maxAttempts = 4; // F-008 (codex #5): initial attempt + 3 transient retries.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return loader(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (attempt < maxAttempts && (ex is IOException || ex is UnauthorizedAccessException))
            {
                // F-008: a transient lock (another instance, an AV scan) is the common built-in-load
                // failure. Brief backoff then retry BEFORE degrading, so a fleeting lock doesn't force a
                // read-only degraded session. Runs on the startup thread before the hooks install.
                System.Threading.Thread.Sleep(100 * attempt);
            }
            catch (Exception ex)
            {
                _logger?.Log($"[Profile] Failed to load built-in '{label}' profile '{path}': {ex}. Using in-memory defaults; persistence suspended to preserve the on-disk file.");
                var fallback = makeFallback();
                fallback.SourcePath = path;
                fallback.IsPersistenceSuspended = true;
                return fallback;
            }
        }
    }

    private static Profile CreateWindowsFallback() => ProfileFactory.CreateWindowsProfile();

    public Task SaveProfileAsync(Profile profile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        cancellationToken.ThrowIfCancellationRequested();

        if (profile.IsPersistenceSuspended)
        {
            // F-008: this built-in loaded as defaults because its source was unreadable. Refuse to
            // overwrite the preserved source with defaults, and signal explicitly (NOT silent success) so
            // the dirty-tracking layer keeps the edit and never reports a false save — a silent success
            // would clear the dirty flag and lose the change (codex CRITICAL #1).
            throw new PersistenceSuspendedException(profile.Name);
        }

        var path = profile.IsWindowsProfile
            ? _windowsProfilePath
            : DetermineProfilePath(profile);

        var document = profile.IsWindowsProfile
            ? SerializeWindowsProfile(profile)
            : SerializeProfile(profile);

        if (!profile.IsWindowsProfile)
        {
            BackUpSplitAltProfile(path);
        }

        document.Save(path);
        profile.SourcePath = path;

        return Task.CompletedTask;
    }

    public Task DeleteProfileAsync(Profile profile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        cancellationToken.ThrowIfCancellationRequested();

        if (profile.IsWindowsProfile)
        {
            return Task.CompletedTask;
        }

        var path = profile.SourcePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            path = DetermineProfilePath(profile);
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            return Task.CompletedTask;
        }

        try
        {
            // F-015: do NOT gate on File.Exists — it returns false for access/IO errors too, which would
            // report a FALSE successful delete (manager/UI drop the profile, autosave cancels, and the
            // surviving INI resurrects next launch). File.Delete is already a no-op for an absent file;
            // a genuinely locked/denied file throws, which the manager relies on to keep the profile.
            File.Delete(path);
        }
        catch (DirectoryNotFoundException)
        {
            // Parent directory is gone — there is nothing to delete.
        }

        return Task.CompletedTask;
    }

    private Profile LoadWindowsProfile(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var path = _windowsProfilePath;

        if (!File.Exists(path))
        {
            var profile = ProfileFactory.CreateWindowsProfile();
            profile.SourcePath = path;
            SerializeWindowsProfile(profile).Save(path);
            return profile;
        }

        var document = IniDocument.Load(path);
        var profileInstance = ProfileFactory.CreateWindowsProfile();
        profileInstance.SourcePath = path;
        profileInstance.IsEnabled = document.GetBoolean("Profile", "Enabled", true);
        profileInstance.WindowsLauncher.IsEnabled = document.GetBoolean("WindowsLauncher", "Enabled", profileInstance.WindowsLauncher.IsEnabled);
        DeserializeCapsLock(document, profileInstance.CapsLock);

        foreach (var (key, binding) in profileInstance.WindowsLauncher.Launchers.ToArray())
        {
            var section = $"WindowsLauncher.{key}";
            binding.Path = document.GetString(section, "Path", binding.Path);
            binding.Arguments = document.GetString(section, "Arguments", binding.Arguments);
            binding.RunAsAdmin = document.GetBoolean(section, "RunAsAdmin", binding.RunAsAdmin);
            profileInstance.WindowsLauncher.Launchers[key] = binding;
        }

        DeserializeColorSettings(document, profileInstance.ColorSettings);
        LoadMacros(document, profileInstance);

        return profileInstance;
    }

    private Profile LoadProfile(string path)
    {
        var document = IniDocument.Load(path);

        var fileName = Path.GetFileNameWithoutExtension(path);
        var name = document.GetString("Profile", "Name", fileName);
        var executable = document.GetString("Profile", "Executable", string.Empty);

        var profile = ProfileFactory.CreateCustomProfile(name, executable);
        profile.SourcePath = path;
        profile.IsEnabled = document.GetBoolean("Profile", "Enabled", true);

        LoadAltShortcut(document, profile);
        DeserializeCombinedMappings(document, profile.CombinedMappings);
        DeserializeRightClickHoldBreath(document, profile.RightClickHoldBreath);
        DeserializeAutoRun(document, profile.AutoRun);
        DeserializeRapidFire(document, profile.RapidFire);
        DeserializeAntiAfk(document, profile.AntiAfk);
        DeserializeCapsLock(document, profile.CapsLock);
        DeserializeColorSettings(document, profile.ColorSettings);
        profile.ColorSettings.KeepColorActive = document.GetBoolean("Color", "KeepColorActive", false);
        DeserializeCrosshair(document, profile.Crosshair);
        LoadMacros(document, profile);

        return profile;
    }

    private void LoadMacros(IniDocument document, Profile profile)
    {
        try
        {
            var macros = DeserializeMacros(document);
            profile.Macros.IsEnabled = macros.IsEnabled;
            profile.Macros.Definitions = macros.Definitions;
        }
        catch (FormatException ex)
        {
            // Preserve the other parsed features and the unread macro source. An ordinary edit
            // cannot recover this profile; correct the source and reload before saving again.
            profile.Macros.IsEnabled = false;
            profile.Macros.Definitions = [];
            profile.Macros.LoadError = ex.Message;
            profile.IsPersistenceSuspended = true;
            _logger?.Log($"[Profile] Invalid macros in '{profile.SourcePath}': {ex.Message}. Persistence suspended to preserve the source.");
        }
    }

    private static MacroSettings DeserializeMacros(IniDocument document)
    {
        var indexedSections = new HashSet<string>(
            document.SectionNames.Where(IsIndexedMacroSection), StringComparer.OrdinalIgnoreCase);
        if (!document.ContainsSection("Macros"))
        {
            if (indexedSections.Count != 0)
            {
                throw new FormatException("Indexed macro sections require a [Macros] declaration.");
            }
            return new MacroSettings();
        }

        if (ReadMacroInt(document, "Macros", "Version") != 1)
        {
            throw new FormatException("The macro format version is unsupported.");
        }

        var enabled = ReadMacroBoolean(document, "Macros", "Enabled");
        var count = ReadMacroInt(document, "Macros", "Count");
        if (count is < 0 or > MacroValidation.MaxDefinitions)
        {
            throw new FormatException($"A profile must declare between 0 and {MacroValidation.MaxDefinitions} macros.");
        }

        var definitions = new MacroDefinition[count];
        for (var index = 0; index < count; index++)
        {
            definitions[index] = ReadMacroDefinition(document, FormattableString.Invariant($"Macro{index}"), indexedSections, includeIdentity: true);
        }

        if (indexedSections.Count != 0)
        {
            throw new FormatException("The macro source contains undeclared or noncontiguous indexed sections.");
        }

        var settings = new MacroSettings { IsEnabled = enabled, Definitions = definitions };
        if (MacroValidation.GetFormatError(settings) is { } error)
        {
            throw new FormatException(error);
        }

        return settings;
    }

    // Old one-step Key press and Mouse click steps become Down, Wait, Up (a click gets a Move to its position first).
    // The macro keeps its old steps, which then block playback, when the result would exceed the step limit or a Key
    // press targets a key an earlier Key down still holds: converting would make that unplayable macro playable.
    internal static MacroStep[] ExpandCompactPresses(MacroStep[] steps)
    {
        var length = steps.Length;
        foreach (var step in steps)
        {
            if (step.Kind == MacroStepKind.KeyPress) length += 2;
            else if (step.Kind == MacroStepKind.MouseClick) length += 3;
        }
        if (length == steps.Length || length > MacroValidation.MaxSteps) return steps;

        var heldKeys = new HashSet<ushort>();
        foreach (var step in steps)
        {
            var key = KeyInteropUtilities.ToVirtualKey(step.Key);
            if (step.Kind == MacroStepKind.KeyDown) heldKeys.Add(key);
            else if (step.Kind == MacroStepKind.KeyUp) heldKeys.Remove(key);
            else if (step.Kind == MacroStepKind.KeyPress && heldKeys.Contains(key)) return steps;
        }

        var result = new List<MacroStep>(length);
        foreach (var step in steps)
        {
            var hold = new MacroStep
            {
                Kind = MacroStepKind.Wait,
                DurationMs = step.DurationMs == 0 ? MacroValidation.DefaultPressHoldMs : step.DurationMs
            };
            if (step.Kind == MacroStepKind.KeyPress)
            {
                result.Add(new MacroStep { Kind = MacroStepKind.KeyDown, Key = step.Key });
                result.Add(hold);
                result.Add(new MacroStep { Kind = MacroStepKind.KeyUp, Key = step.Key });
            }
            else if (step.Kind == MacroStepKind.MouseClick)
            {
                result.Add(new MacroStep { Kind = MacroStepKind.MoveTo, X = step.X, Y = step.Y, HeldButtons = MacroHeldButtonPolicy.Stop });
                result.Add(new MacroStep { Kind = MacroStepKind.MouseDown, MouseButton = step.MouseButton });
                result.Add(hold);
                result.Add(new MacroStep { Kind = MacroStepKind.MouseUp, MouseButton = step.MouseButton });
            }
            else
            {
                result.Add(step);
            }
        }
        return result.ToArray();
    }

    // One [MacroN] section and its steps. Without identity (share codes) the definition keeps the record defaults:
    // a new Id, off, and no shortcut.
    internal static MacroDefinition ReadMacroDefinition(IniDocument document, string section, HashSet<string> indexedSections,
        bool includeIdentity)
    {
        RequireMacroSection(indexedSections, section);
        var stepCount = ReadMacroInt(document, section, "StepCount");
        if (stepCount is < 0 or > MacroValidation.MaxSteps)
        {
            throw InvalidMacroField(section, "StepCount");
        }

        var steps = new MacroStep[stepCount];
        for (var stepIndex = 0; stepIndex < stepCount; stepIndex++)
        {
            var stepSection = FormattableString.Invariant($"{section}.Step{stepIndex}");
            RequireMacroSection(indexedSections, stepSection);
            steps[stepIndex] = ReadMacroStep(document, stepSection);
        }

        var macro = new MacroDefinition
        {
            Label = ReadMacroString(document, section, "Label"),
            ToggleMode = ReadMacroBoolean(document, section, "ToggleMode", false),
            StartOnPress = ReadMacroBoolean(document, section, "StartOnPress", false),
            CancelOnMouseMovement = ReadMacroBoolean(document, section, "CancelOnMouseMovement", false),
            Steps = steps
        };
        // Before the identity early return, so share-code import converts too. An invalid definition keeps its
        // steps so the load error names the step number as written.
        if (MacroValidation.GetFormatError(macro) is null)
        {
            macro = macro with { Steps = ExpandCompactPresses(steps) };
        }

        if (!includeIdentity)
        {
            return macro;
        }

        if (!Guid.TryParse(ReadMacroString(document, section, "Id"), out var id))
        {
            throw InvalidMacroField(section, "Id");
        }

        var shortcutModifiers = (ModifierKeys)ReadMacroInt(document, section, "ShortcutModifiers");
        return macro with
        {
            Id = id,
            IsEnabled = ReadMacroBoolean(document, section, "Enabled"),
            ShowPlayingSteps = ReadMacroBoolean(document, section, "ShowPlayingSteps", false),
            ShortcutKey = ReadMacroKey(document, section, "ShortcutKey"),
            ShortcutMouseButton = document.TryGetSourceValue(section, "ShortcutMouseButton", out _)
                ? ReadMacroEnum<Models.MouseButton>(document, section, "ShortcutMouseButton") : null,
            ShortcutModifiers = shortcutModifiers,
            // Files from before sides were saved have none, so their modifiers are left. Masked so a stray bit
            // can't make two equal shortcuts differ.
            ShortcutRightModifiers = (ModifierKeys)ReadMacroInt(document, section, "ShortcutRightModifiers", 0) & shortcutModifiers
        };
    }

    internal static bool IsIndexedMacroSection(string section) =>
        section.StartsWith("Macro", StringComparison.OrdinalIgnoreCase) && section.Length > 5 &&
        (char.IsAsciiDigit(section[5]) || section[5] is '-' or '+');

    private static void RequireMacroSection(HashSet<string> indexedSections, string section)
    {
        if (!indexedSections.Remove(section))
        {
            throw new FormatException($"The declared [{section}] section is missing.");
        }
    }

    private static MacroStep ReadMacroStep(IniDocument document, string section)
    {
        var kind = ReadMacroEnum<MacroStepKind>(document, section, "Kind");
        var step = new MacroStep { Kind = kind };
        switch (kind)
        {
            case MacroStepKind.KeyPress:
            case MacroStepKind.KeyDown:
            case MacroStepKind.KeyUp:
                step = step with { Key = ReadMacroKey(document, section, "Key") };
                if (kind == MacroStepKind.KeyPress)
                {
                    step = step with { DurationMs = ReadMacroInt(document, section, "DurationMs", 0) };
                }
                break;
            case MacroStepKind.Wait:
                step = step with { DurationMs = ReadMacroInt(document, section, "DurationMs") };
                break;
            case MacroStepKind.WaitForColor:
            case MacroStepKind.WaitForColorMismatch:
                if (!MacroValidation.TryParseColor(ReadMacroString(document, section, "Color"), out var rgb))
                    throw InvalidMacroField(section, "Color");
                step = step with
                {
                    X = ReadMacroInt(document, section, "X"),
                    Y = ReadMacroInt(document, section, "Y"),
                    ColorRgb = rgb,
                    ColorTolerance = ReadMacroInt(document, section, "Tolerance"),
                    MaxWaitMs = ReadMacroInt(document, section, "MaxWaitMs")
                };
                break;
            case MacroStepKind.MouseClick:
            case MacroStepKind.MouseDown:
            case MacroStepKind.MouseUp:
                step = step with { MouseButton = ReadMacroEnum<Models.MouseButton>(document, section, "MouseButton") };
                if (kind == MacroStepKind.MouseClick)
                {
                    step = step with
                    {
                        DurationMs = ReadMacroInt(document, section, "DurationMs", 0),
                        X = ReadMacroInt(document, section, "X"),
                        Y = ReadMacroInt(document, section, "Y")
                    };
                }
                break;
            case MacroStepKind.MouseWheel:
                step = step with
                {
                    WheelDelta = ReadMacroInt(document, section, "WheelDelta"),
                    HorizontalWheel = ReadMacroBoolean(document, section, "HorizontalWheel", false)
                };
                break;
            case MacroStepKind.SavePosition:
                step = step with { Slot = ReadMacroInt(document, section, "Slot") };
                break;
            case MacroStepKind.MoveTo:
            case MacroStepKind.MoveCursorBy:
            case MacroStepKind.MoveMouseBy:
            case MacroStepKind.MoveToSaved:
                step = kind == MacroStepKind.MoveToSaved
                    ? step with { Slot = ReadMacroInt(document, section, "Slot") }
                    : step with { X = ReadMacroInt(document, section, "X"), Y = ReadMacroInt(document, section, "Y") };
                step = step with
                {
                    // Optional: steps saved before the option existed have no key and keep stopping.
                    HeldButtons = document.TryGetSourceValue(section, "HeldButtons", out _)
                        ? ReadMacroEnum<MacroHeldButtonPolicy>(document, section, "HeldButtons") : MacroHeldButtonPolicy.Stop
                };
                break;
        }

        return step;
    }

    private static string ReadMacroString(IniDocument document, string section, string key) =>
        document.TryGetSourceValue(section, key, out var value) && value is not null
            ? value : throw InvalidMacroField(section, key);

    private static int ReadMacroInt(IniDocument document, string section, string key, int? defaultValue = null)
    {
        if (defaultValue.HasValue && !document.TryGetSourceValue(section, key, out _))
        {
            return defaultValue.Value;
        }

        return document.TryGetInt32(section, key, out var value) ? value : throw InvalidMacroField(section, key);
    }

    private static bool ReadMacroBoolean(IniDocument document, string section, string key, bool? defaultValue = null)
    {
        if (defaultValue.HasValue && !document.TryGetSourceValue(section, key, out _))
        {
            return defaultValue.Value;
        }

        return document.TryGetBoolean(section, key, out var value) ? value : throw InvalidMacroField(section, key);
    }

    private static Key ReadMacroKey(IniDocument document, string section, string key) =>
        document.TryGetKey(section, key, out var value) ? value : throw InvalidMacroField(section, key);

    private static TEnum ReadMacroEnum<TEnum>(IniDocument document, string section, string key) where TEnum : struct, Enum =>
        document.TryGetEnum<TEnum>(section, key, out var value) ? value : throw InvalidMacroField(section, key);

    private static FormatException InvalidMacroField(string section, string key) =>
        new($"[{section}] {key} is missing or malformed.");

    private static void WriteMacros(IniDocument document, MacroSettings settings)
    {
        if (MacroValidation.GetFormatError(settings) is { } error)
        {
            throw new FormatException(error);
        }

        document.SetInt32("Macros", "Version", 1);
        document.SetBoolean("Macros", "Enabled", settings.IsEnabled);
        document.SetInt32("Macros", "Count", settings.Definitions.Length);
        for (var index = 0; index < settings.Definitions.Length; index++)
        {
            WriteMacroDefinition(document, FormattableString.Invariant($"Macro{index}"), settings.Definitions[index], includeIdentity: true);
        }
    }

    // Identity is the Id, the On state, the shortcut and Show steps being played; share codes leave it out.
    internal static void WriteMacroDefinition(IniDocument document, string section, MacroDefinition macro, bool includeIdentity)
    {
        if (includeIdentity) document.SetString(section, "Id", macro.Id.ToString("N"));
        document.SetString(section, "Label", macro.Label.Trim());
        if (includeIdentity) document.SetBoolean(section, "Enabled", macro.IsEnabled);
        document.SetBoolean(section, "ToggleMode", macro.ToggleMode);
        document.SetBoolean(section, "StartOnPress", macro.StartOnPress);
        document.SetBoolean(section, "CancelOnMouseMovement", macro.CancelOnMouseMovement);
        if (includeIdentity)
        {
            document.SetKey(section, "ShortcutKey", macro.ShortcutKey);
            if (macro.ShortcutMouseButton is { } button) document.SetEnum(section, "ShortcutMouseButton", button);
            document.SetInt32(section, "ShortcutModifiers", (int)macro.ShortcutModifiers);
            document.SetInt32(section, "ShortcutRightModifiers", (int)macro.ShortcutRightModifiers);
            document.SetBoolean(section, "ShowPlayingSteps", macro.ShowPlayingSteps);
        }
        document.SetInt32(section, "StepCount", macro.Steps.Length);
        for (var stepIndex = 0; stepIndex < macro.Steps.Length; stepIndex++)
        {
            var step = macro.Steps[stepIndex];
            var stepSection = FormattableString.Invariant($"{section}.Step{stepIndex}");
            document.SetEnum(stepSection, "Kind", step.Kind);
            switch (step.Kind)
            {
                case MacroStepKind.KeyPress:
                case MacroStepKind.KeyDown:
                case MacroStepKind.KeyUp:
                    document.SetKey(stepSection, "Key", step.Key);
                    if (step.Kind == MacroStepKind.KeyPress)
                    {
                        document.SetInt32(stepSection, "DurationMs", step.DurationMs);
                    }
                    break;
                case MacroStepKind.Wait:
                    document.SetInt32(stepSection, "DurationMs", step.DurationMs);
                    break;
                case MacroStepKind.WaitForColor:
                case MacroStepKind.WaitForColorMismatch:
                    document.SetInt32(stepSection, "X", step.X);
                    document.SetInt32(stepSection, "Y", step.Y);
                    document.SetString(stepSection, "Color", MacroValidation.FormatColor(step.ColorRgb));
                    document.SetInt32(stepSection, "Tolerance", step.ColorTolerance);
                    document.SetInt32(stepSection, "MaxWaitMs", step.MaxWaitMs);
                    break;
                case MacroStepKind.MouseClick:
                case MacroStepKind.MouseDown:
                case MacroStepKind.MouseUp:
                    document.SetEnum(stepSection, "MouseButton", step.MouseButton.GetValueOrDefault());
                    if (step.Kind == MacroStepKind.MouseClick)
                    {
                        document.SetInt32(stepSection, "DurationMs", step.DurationMs);
                        document.SetInt32(stepSection, "X", step.X);
                        document.SetInt32(stepSection, "Y", step.Y);
                    }
                    break;
                case MacroStepKind.MouseWheel:
                    document.SetInt32(stepSection, "WheelDelta", step.WheelDelta);
                    document.SetBoolean(stepSection, "HorizontalWheel", step.HorizontalWheel);
                    break;
                case MacroStepKind.SavePosition:
                    document.SetInt32(stepSection, "Slot", step.Slot);
                    break;
                case MacroStepKind.MoveTo:
                case MacroStepKind.MoveCursorBy:
                case MacroStepKind.MoveMouseBy:
                case MacroStepKind.MoveToSaved:
                    if (step.Kind == MacroStepKind.MoveToSaved)
                    {
                        document.SetInt32(stepSection, "Slot", step.Slot);
                    }
                    else
                    {
                        document.SetInt32(stepSection, "X", step.X);
                        document.SetInt32(stepSection, "Y", step.Y);
                    }
                    // Stop is the default, so leave it out and keep existing files unchanged.
                    if (step.HeldButtons != MacroHeldButtonPolicy.Stop) document.SetEnum(stepSection, "HeldButtons", step.HeldButtons);
                    break;
            }
        }
    }

    private static (Key? TapKey, Key? HoldKey) ParseTapHold(string value)
    {
        var parts = value.Split('|');
        return (
            parts.Length > 0 ? KeySerializer.Deserialize(parts[0]) : null,
            parts.Length > 1 ? KeySerializer.Deserialize(parts[1]) : null);
    }

    private static string FormatTapHold(Key? tapKey, Key? holdKey)
    {
        return $"{KeySerializer.Serialize(tapKey)}|{KeySerializer.Serialize(holdKey)}";
    }

    private static void DeserializeAltMouse(IniDocument document, AltMouseSettings settings)
    {
        settings.IsEnabled = document.GetBoolean("AltMouse", "Enabled", settings.IsEnabled);
        settings.WheelUpKey = document.GetKey("AltMouse", "WheelUp");
        settings.WheelDownKey = document.GetKey("AltMouse", "WheelDown");
        settings.HoldThresholdMilliseconds = Math.Max(10, document.GetInt32("AltMouse", "HoldThreshold", settings.HoldThresholdMilliseconds));

        settings.Bindings.Clear();

        foreach (var pair in document.GetSection("AltMouseBindings"))
        {
            if (Enum.TryParse<Models.MouseButton>(pair.Key, out var button))
            {
                var (tapKey, holdKey) = ParseTapHold(pair.Value);
                var binding = new MouseButtonBinding
                {
                    TapKey = tapKey,
                    HoldKey = holdKey
                };

                settings.Bindings[button] = binding;
            }
        }
    }

    private static void DeserializeAltKeyboard(IniDocument document, AltKeyboardSettings settings)
    {
        settings.IsEnabled = document.GetBoolean("AltKeyboard", "Enabled", settings.IsEnabled);
        settings.HoldThresholdMilliseconds = Math.Max(10, document.GetInt32("AltKeyboard", "HoldThreshold", settings.HoldThresholdMilliseconds));

        settings.Bindings.Clear();

        foreach (var pair in document.GetSection("AltKeyboardBindings"))
        {
            var triggerKey = KeySerializer.Deserialize(pair.Key);
            // Alt keys are the modifier itself and None is not a trigger; skip them defensively so a
            // hand-edited INI can never register a gesture that conflicts with the Alt tracking.
            if (triggerKey is null || triggerKey.Value == Key.None ||
                triggerKey.Value == Key.LeftAlt || triggerKey.Value == Key.RightAlt)
            {
                continue;
            }

            var (tapKey, holdKey) = ParseTapHold(pair.Value);
            settings.Bindings[triggerKey.Value] = new AltKeyboardBinding
            {
                TapKey = tapKey,
                HoldKey = holdKey
            };
        }
    }

    private static bool HasAltShortcutSections(IniDocument document) =>
        document.ContainsSection("AltShortcut") || document.ContainsSection("AltShortcutBindings");

    private static bool HasSplitAltSections(IniDocument document) =>
        document.ContainsSection("AltMouse") || document.ContainsSection("AltMouseBindings") ||
        document.ContainsSection("AltKeyboard") || document.ContainsSection("AltKeyboardBindings");

    // Section presence picks the format: the combined sections win over stale split ones, and a file with
    // only split sections converts in memory. Loading never writes; the next save writes the new format.
    private void LoadAltShortcut(IniDocument document, Profile profile)
    {
        if (HasAltShortcutSections(document))
        {
            try
            {
                ReadAltShortcutV1(document, profile.AltMouse, profile.AltKeyboard);
            }
            catch (FormatException ex)
            {
                // Like LoadMacros: the models keep their fresh defaults (off, no rows) and the source is preserved.
                profile.AltShortcutLoadError = ex.Message;
                profile.IsPersistenceSuspended = true;
                _logger?.Log($"[Profile] Invalid Alt + Shortcut settings in '{profile.SourcePath}': {ex.Message}. Persistence suspended to preserve the source.");
            }
            return;
        }

        if (!HasSplitAltSections(document))
        {
            return; // defaults: off, 200 ms, no rows
        }

        // Historical fallback, not the new default: the split readers kept the current value when a
        // threshold was missing or unreadable, and that value was 150 ms.
        profile.AltMouse.HoldThresholdMilliseconds = profile.AltKeyboard.HoldThresholdMilliseconds = 150;
        DeserializeAltMouse(document, profile.AltMouse);
        DeserializeAltKeyboard(document, profile.AltKeyboard);
        foreach (var note in MergeLegacyAlt(profile.AltMouse, profile.AltKeyboard))
        {
            _logger?.Log($"[Profile] Alt + Shortcut conversion of '{profile.SourcePath}': {note}");
        }
    }

    // Folds the two split toggles and thresholds into one, keeping what actually affected input. Mutates
    // the freshly loaded dictionaries in place, which is safe because they are not published yet.
    private static List<string> MergeLegacyAlt(AltMouseSettings mouse, AltKeyboardSettings keyboard)
    {
        var notes = new List<string>();
        foreach (var button in mouse.Bindings.Keys.Where(button => !Enum.IsDefined(button)).ToList())
        {
            mouse.Bindings.Remove(button); // inert: the hook only tracks the five defined buttons
            notes.Add(FormattableString.Invariant($"removed undefined mouse button {(int)button}"));
        }

        static bool Bound(Key? tap, Key? hold) => tap is not null || hold is not null;
        var mouseLive = mouse.WheelUpKey is not null || mouse.WheelDownKey is not null ||
            mouse.Bindings.Values.Any(binding => Bound(binding.TapKey, binding.HoldKey));
        var keyLive = keyboard.Bindings.Values.Any(binding => Bound(binding.TapKey, binding.HoldKey));

        var enabled = (mouseLive, keyLive) switch
        {
            (true, false) => mouse.IsEnabled,
            (false, true) => keyboard.IsEnabled,
            _ => mouse.IsEnabled || keyboard.IsEnabled
        };
        if (mouseLive && keyLive && mouse.IsEnabled != keyboard.IsEnabled)
        {
            // The switched-off family never ran; turning the shared toggle on must not start it.
            if (mouse.IsEnabled)
            {
                notes.Add(FormattableString.Invariant($"removed {keyboard.Bindings.Count} Alt + Keyboard rows that were switched off"));
                keyboard.Bindings.Clear();
            }
            else
            {
                notes.Add(FormattableString.Invariant($"removed {mouse.Bindings.Count} Alt + Mouse rows and the wheel targets that were switched off"));
                mouse.Bindings.Clear();
                mouse.WheelUpKey = mouse.WheelDownKey = null;
            }
        }

        var mouseHold = mouse.Bindings.Values.Any(binding => binding.HoldKey is not null);
        var keyHold = keyboard.Bindings.Values.Any(binding => binding.HoldKey is not null);
        var (m, k) = (mouse.HoldThresholdMilliseconds, keyboard.HoldThresholdMilliseconds);
        var threshold = m == k || mouseHold || !keyHold ? m : k;
        if (m != k && mouseHold && keyHold)
        {
            notes.Add(FormattableString.Invariant($"Alt + Keyboard hold threshold {k} ms replaced by {m} ms"));
        }

        mouse.IsEnabled = keyboard.IsEnabled = enabled;
        mouse.HoldThresholdMilliseconds = keyboard.HoldThresholdMilliseconds = threshold;
        return notes;
    }

    // Strict: everything is parsed into locals and assigned only after every row passes, so a bad file
    // leaves Alt off with no rows. Never falls back to the split sections.
    private static void ReadAltShortcutV1(IniDocument document, AltMouseSettings mouse, AltKeyboardSettings keyboard)
    {
        if (!document.ContainsSection("AltShortcut"))
        {
            throw new FormatException("[AltShortcutBindings] requires an [AltShortcut] section.");
        }

        if (!document.TryGetInt32("AltShortcut", "Version", out var version) || version != 1)
        {
            throw new FormatException("The [AltShortcut] Version is missing or unsupported.");
        }

        if (!document.TryGetBoolean("AltShortcut", "Enabled", out var enabled))
        {
            throw new FormatException("[AltShortcut] Enabled is missing or malformed.");
        }

        if (!document.TryGetInt32("AltShortcut", "HoldThreshold", out var threshold))
        {
            throw new FormatException("[AltShortcut] HoldThreshold is missing or malformed.");
        }

        var buttons = new Dictionary<Models.MouseButton, MouseButtonBinding>();
        var keys = new Dictionary<Key, AltKeyboardBinding>();
        Key? wheelUp = null, wheelDown = null;
        var sources = new HashSet<InputTrigger>();
        // Blank values never get here: IniDocument drops them, so "Key:Q=" deletes the row and "Key:Q=|" keeps a draft.
        foreach (var (name, value) in document.GetSection("AltShortcutBindings"))
        {
            // Commas are rejected first: Enum.TryParse ORs comma lists ("Mouse:Left, Right" would read as Middle).
            var source = name.Contains(',') ? InputTrigger.None : InputTriggerSerializer.Deserialize(name);
            if (source.Kind == InputTriggerKind.None || source.Key is Key.LeftAlt or Key.RightAlt)
            {
                throw new FormatException($"[AltShortcutBindings] {name} is not a supported trigger.");
            }

            var fields = value.Split('|');
            if (value.Contains(',') || fields.Length != 2 ||
                !TryReadAltTarget(fields[0], out var tap) || !TryReadAltTarget(fields[1], out var hold))
            {
                throw new FormatException($"[AltShortcutBindings] {name} must be Tap|Hold with valid keys.");
            }

            if (!sources.Add(source))
            {
                throw new FormatException($"[AltShortcutBindings] {name} repeats the trigger of another row.");
            }

            switch (source.Kind)
            {
                case InputTriggerKind.MouseButton:
                    buttons[source.MouseButton] = new MouseButtonBinding { TapKey = tap, HoldKey = hold };
                    break;
                case InputTriggerKind.KeyboardKey:
                    keys[source.Key] = new AltKeyboardBinding { TapKey = tap, HoldKey = hold };
                    break;
                default:
                    if (hold is not null)
                    {
                        throw new FormatException($"[AltShortcutBindings] {name} is a wheel trigger and supports Tap only.");
                    }

                    if (source.Wheel == MouseWheelDirection.Up) wheelUp = tap; else wheelDown = tap;
                    break;
            }
        }

        mouse.IsEnabled = keyboard.IsEnabled = enabled;
        mouse.HoldThresholdMilliseconds = keyboard.HoldThresholdMilliseconds = Math.Max(10, threshold);
        mouse.Bindings = buttons;
        mouse.WheelUpKey = wheelUp;
        mouse.WheelDownKey = wheelDown;
        keyboard.Bindings = keys;
    }

    // An empty or None field is unassigned; anything else must be a key the serializer accepts.
    private static bool TryReadAltTarget(string field, out Key? key)
    {
        key = KeySerializer.Deserialize(field);
        return key is not null || string.IsNullOrWhiteSpace(field) ||
            field.Trim().Equals("None", StringComparison.OrdinalIgnoreCase);
    }

    private static void WriteAltShortcut(IniDocument document, AltMouseSettings mouse, AltKeyboardSettings keyboard)
    {
        // The loader and editor keep both runtime objects in step; a mismatch is a programming error.
        if (mouse.IsEnabled != keyboard.IsEnabled || mouse.HoldThresholdMilliseconds != keyboard.HoldThresholdMilliseconds)
        {
            throw new InvalidOperationException("Alt + Shortcut mouse and keyboard settings disagree on the toggle or hold threshold.");
        }

        // Metadata is always written, so an empty or switched-off setup stays authoritative over split sections.
        document.SetInt32("AltShortcut", "Version", 1);
        document.SetBoolean("AltShortcut", "Enabled", mouse.IsEnabled);
        document.SetInt32("AltShortcut", "HoldThreshold", mouse.HoldThresholdMilliseconds);

        // Fixed row order (buttons, wheel up, wheel down, keys) so saving twice gives identical bytes.
        foreach (var (button, binding) in mouse.Bindings.OrderBy(pair => pair.Key))
        {
            WriteRow(InputTrigger.FromMouseButton(button), binding.TapKey, binding.HoldKey);
        }

        if (mouse.WheelUpKey is { } wheelUp) WriteRow(InputTrigger.FromWheel(MouseWheelDirection.Up), wheelUp, null);
        if (mouse.WheelDownKey is { } wheelDown) WriteRow(InputTrigger.FromWheel(MouseWheelDirection.Down), wheelDown, null);

        var keys = keyboard.Bindings;
        foreach (var key in KeyCatalog.SortKeys(keys.Keys))
        {
            WriteRow(InputTrigger.FromKey(key), keys[key].TapKey, keys[key].HoldKey);
        }

        void WriteRow(InputTrigger source, Key? tap, Key? hold)
        {
            var name = InputTriggerSerializer.Serialize(source);
            var value = FormatTapHold(tap, hold); // "|" keeps an empty draft row: SetValue drops empty values
            if (source.Kind == InputTriggerKind.None || source.Key is Key.LeftAlt or Key.RightAlt ||
                InputTriggerSerializer.Deserialize(name) != source || !RoundTrips(tap) || !RoundTrips(hold))
            {
                throw new InvalidOperationException($"The Alt + Shortcut row '{name}={value}' would not read back as saved.");
            }

            document.SetString("AltShortcutBindings", name, value);
        }

        static bool RoundTrips(Key? key) => key is null || KeySerializer.Deserialize(KeySerializer.Serialize(key)) == key;
    }

    // First save of a profile still in the split format: keep the original once, for rollback to an older
    // build. Never replaced; a failed copy fails the save. The .bak extension keeps it out of the *.ini scan.
    private static void BackUpSplitAltProfile(string path)
    {
        var backup = path + ".pre-alt-shortcut.bak";
        if (!File.Exists(path) || File.Exists(backup))
        {
            return;
        }

        var onDisk = IniDocument.Load(path);
        if (HasSplitAltSections(onDisk) && !HasAltShortcutSections(onDisk))
        {
            File.Copy(path, backup);
        }
    }

    private static void DeserializeCombinedMappings(IniDocument document, CombinedMappingsSettings settings)
    {
        settings.Mappings.Clear();

        settings.IsEnabled = document.GetBoolean("KeyMappings", "Enabled", settings.IsEnabled);
        var sources = new HashSet<InputTrigger>();

        foreach (var pair in document.GetSection("KeyMappingsOverrides"))
        {
            var source = ParseCombinedSource(pair.Key);
            if (source == InputTrigger.None) continue;

            var parts = pair.Value.Split('|');
            var target = parts.Length > 0 ? KeySerializer.Deserialize(parts[0]) : null;
            if (target is null || !sources.Add(source)) continue;

            var suppress = parts.Length > 1 && bool.TryParse(parts[1], out var sVal) ? sVal : true;
            var rightClick = parts.Length > 2 && bool.TryParse(parts[2], out var rVal) ? rVal : false;

            settings.Mappings.Add(new CombinedMappingEntry
            {
                Source = source,
                TargetKey = target.Value,
                SuppressOriginalKey = suppress,
                RightClickOnly = rightClick
            });
        }
    }

    private static InputTrigger ParseCombinedSource(string value)
    {
        if (value.Contains(':'))
        {
            var trigger = InputTriggerSerializer.Deserialize(value);
            return trigger.Kind == InputTriggerKind.MouseWheel ? trigger : InputTrigger.None;
        }

        return KeySerializer.Deserialize(value) is { } key ? InputTrigger.FromKey(key) : InputTrigger.None;
    }

    private static string? FormatCombinedSource(InputTrigger source)
    {
        return source.Kind switch
        {
            InputTriggerKind.KeyboardKey when KeyInteropUtilities.ToVirtualKey(source.Key) != 0
                => KeySerializer.Serialize(source.Key),
            InputTriggerKind.MouseWheel when Enum.IsDefined(source.Wheel)
                => InputTriggerSerializer.Serialize(source),
            _ => null
        };
    }

    private static void DeserializeRightClickHoldBreath(IniDocument document, RightClickHoldBreathSettings settings)
    {
        settings.IsEnabled = document.GetBoolean("RightClickHoldBreath", "Enabled", settings.IsEnabled);
        settings.HoldBreathKey = document.GetKey("RightClickHoldBreath", "Key") ?? settings.HoldBreathKey;
        settings.PanicTrigger = document.GetInputTrigger("RightClickHoldBreath", "Panic", settings.PanicTrigger);
        if (settings.PanicTrigger.Kind == InputTriggerKind.MouseWheel)
        {
            settings.PanicTrigger = InputTrigger.None;
        }
        settings.SuppressEarlyCancelInput = document.GetBoolean("RightClickHoldBreath", "SuppressEarlyCancel", settings.SuppressEarlyCancelInput);
        settings.Mode = document.GetEnum("RightClickHoldBreath", "Mode", settings.Mode);
        // 0 is a designed value (fully synchronous, jitter-free activation) selectable in the UI —
        // clamping to 5 here silently re-enabled the jitter path on the next launch.
        settings.DelayMilliseconds = Math.Max(0, document.GetInt32("RightClickHoldBreath", "Delay", settings.DelayMilliseconds));
    }

    private static void DeserializeAutoRun(IniDocument document, AutoRunSettings settings)
    {
        settings.IsEnabled = document.GetBoolean("AutoRun", "Enabled", settings.IsEnabled);
        // A name ("Control"), a "+"-joined combination ("Alt+Control"), or a number; anything else falls back to
        // the default. None is a supported single-key trigger.
        settings.TriggerModifier = document.GetModifierKeys("AutoRun", "TriggerModifier", settings.TriggerModifier);
        // Which of those are the right-hand key. Files from before sides were saved have none: all left.
        settings.TriggerRightModifiers =
            document.GetModifierKeys("AutoRun", "TriggerRightModifiers", ModifierKeys.None) & settings.TriggerModifier;
        settings.TriggerKey = document.GetKey("AutoRun", "TriggerKey") ?? settings.TriggerKey;
        settings.SprintEnabled = document.GetBoolean("AutoRun", "SprintEnabled", settings.SprintEnabled);
        settings.SprintKey = document.GetKey("AutoRun", "SprintKey") ?? settings.SprintKey;
        settings.SprintMode = document.GetEnum("AutoRun", "SprintMode", settings.SprintMode);
        // Missing/old INIs (no key) fall back to Foreground via the model default.
        settings.SendMode = document.GetEnum("AutoRun", "SendMode", settings.SendMode);
    }

    private static void DeserializeAntiAfk(IniDocument document, AntiAfkSettings settings)
    {
        settings.IsEnabled = document.GetBoolean("AntiAfk", "Enabled", settings.IsEnabled);
        // Clamp to the UI's 1..15 slider range on load (mirrors the Delay clamp above) so a
        // hand-edited or out-of-range INI can't drive the always-ticking timer with a bogus period.
        settings.IntervalMinutes = Math.Clamp(document.GetInt32("AntiAfk", "IntervalMinutes", settings.IntervalMinutes), 1, 15);
    }

    private static void DeserializeCapsLock(IniDocument document, CapsLockSettings settings)
    {
        settings.IsEnabled = document.GetBoolean("CapsLock", "Enabled", settings.IsEnabled);

        settings.Mode = document.GetEnum("CapsLock", "Mode", settings.Mode);
        settings.IsRemapEnabled = document.GetBoolean("CapsLock", "RemapEnabled", settings.IsRemapEnabled);
        settings.RemapTarget = document.GetKey("CapsLock", "RemapTarget");
    }

    private static void DeserializeRapidFire(IniDocument document, RapidFireSettings settings)
    {
        settings.IsEnabled = document.GetBoolean("RapidFire", "Enabled", settings.IsEnabled);
        settings.IntervalMilliseconds = Math.Clamp(
            document.GetInt32("RapidFire", "IntervalMilliseconds", settings.IntervalMilliseconds),
            RapidFireSettings.MinIntervalMilliseconds,
            RapidFireSettings.MaxIntervalMilliseconds);
        settings.JitterMilliseconds = Math.Clamp(
            document.GetInt32("RapidFire", "JitterMilliseconds", settings.JitterMilliseconds),
            0,
            RapidFireSettings.MaxJitterMilliseconds);
        settings.RequireRightButton = document.GetBoolean("RapidFire", "RequireRightButton", settings.RequireRightButton);
    }

    private static void DeserializeColorSettings(IniDocument document, ColorSettings settings)
    {
        settings.IsEnabled = document.GetBoolean("Color", "Enabled", settings.IsEnabled);
        settings.HasSecondary = document.GetBoolean("Color", "HasSecondary", settings.HasSecondary);
        settings.HasTertiary = document.GetBoolean("Color", "HasTertiary", false);
        settings.ClearProfiles();

        LoadColorDisplaySection(document, "ColorDisplays", settings, ColorVariant.Primary);
        LoadColorDisplaySection(document, "ColorDisplaysSecondary", settings, ColorVariant.Secondary);
        LoadColorDisplaySection(document, "ColorDisplaysTertiary", settings, ColorVariant.Tertiary);

        // Fill gaps in enabled presets after loading so the editor preserves the inherited calibration.
        if (settings.HasSecondary)
        {
            settings.EnsureVariantInitialized(ColorVariant.Secondary);
        }

        if (settings.HasTertiary)
        {
            settings.EnsureVariantInitialized(ColorVariant.Tertiary);
        }
    }

    private static void LoadColorDisplaySection(IniDocument document, string sectionName, ColorSettings settings, ColorVariant variant)
    {
        var section = document.GetSection(sectionName);
        foreach (var pair in section)
        {
            var parts = pair.Value.Split('|');
            if (parts.Length < 5)
            {
                continue;
            }

            var isEnabled = parts[0] == "1" || string.Equals(parts[0], "true", StringComparison.OrdinalIgnoreCase);
            var brightness = ParsePercentage(parts, 1, DisplayColorProfile.DefaultBrightness);
            var contrast = ParsePercentage(parts, 2, DisplayColorProfile.DefaultContrast);
            var gamma = double.TryParse(parts[3], NumberStyles.Any, CultureInfo.InvariantCulture, out var parsedGamma)
                ? parsedGamma
                : DisplayColorProfile.DefaultGamma;
            var vibrance = ClampDigitalVibrance(ParsePercentage(parts, 4, DisplayColorProfile.DefaultDigitalVibrance));

            var entry = new DisplayColorProfile
            {
                DisplayId = pair.Key,
                IsEnabled = isEnabled,
                Brightness = brightness,
                Contrast = contrast,
                Gamma = ClampGamma(gamma),
                DigitalVibrance = vibrance
            };

            settings.SetProfile(entry, variant);
        }
    }

    private static void DeserializeCrosshair(IniDocument document, CrosshairSettings settings)
    {
        settings.IsEnabled = document.GetBoolean("Crosshair", "Enabled", settings.IsEnabled);
        settings.HideWhileRightButtonHeld = document.GetBoolean("Crosshair", "HideWhileRightButtonHeld", settings.HideWhileRightButtonHeld);
        settings.HideDelayMilliseconds = Math.Clamp(document.GetInt32("Crosshair", "HideDelayMilliseconds", settings.HideDelayMilliseconds),
            0, CrosshairSettings.MaxHideDelayMilliseconds);
        settings.ImagePath = document.GetString("Crosshair", "ImagePath", settings.ImagePath);
        // Clamp on read: a hand-edited INI must never produce a negative/oversized overlay.
        settings.SizeAdjustment = Math.Max(CrosshairSettings.MinSizeAdjustment,
            Math.Min(CrosshairSettings.MaxSizeAdjustment,
                document.GetInt32("Crosshair", "SizeAdjustment", settings.SizeAdjustment)));
        settings.OffsetX = Math.Clamp(document.GetInt32("Crosshair", "OffsetX", settings.OffsetX),
            CrosshairSettings.MinOffset, CrosshairSettings.MaxOffset);
        settings.OffsetY = Math.Clamp(document.GetInt32("Crosshair", "OffsetY", settings.OffsetY),
            CrosshairSettings.MinOffset, CrosshairSettings.MaxOffset);
    }

    private static IniDocument SerializeProfile(Profile profile)
    {
        var document = new IniDocument();
        document.SetString("Profile", "Name", profile.Name);
        document.SetString("Profile", "Executable", profile.Executable);
        document.SetBoolean("Profile", "Enabled", profile.IsEnabled);

        WriteAltShortcut(document, profile.AltMouse, profile.AltKeyboard);

        var mappings = profile.CombinedMappings;
        document.SetBoolean("KeyMappings", "Enabled", mappings.IsEnabled);
        foreach (var entry in mappings.Mappings)
        {
            var key = FormatCombinedSource(entry.Source);
            if (key is null) continue;
            var value = $"{KeySerializer.Serialize(entry.TargetKey)}|{entry.SuppressOriginalKey}|{entry.RightClickOnly}";
            document.SetString("KeyMappingsOverrides", key, value);
        }

        var rightClickHoldBreath = profile.RightClickHoldBreath;
        document.SetBoolean("RightClickHoldBreath", "Enabled", rightClickHoldBreath.IsEnabled);
        document.SetKey("RightClickHoldBreath", "Key", rightClickHoldBreath.HoldBreathKey);
        document.SetInputTrigger("RightClickHoldBreath", "Panic",
            rightClickHoldBreath.PanicTrigger.Kind == InputTriggerKind.MouseWheel
                ? InputTrigger.None : rightClickHoldBreath.PanicTrigger);
        document.SetBoolean("RightClickHoldBreath", "SuppressEarlyCancel", rightClickHoldBreath.SuppressEarlyCancelInput);
        document.SetEnum("RightClickHoldBreath", "Mode", rightClickHoldBreath.Mode);
        document.SetInt32("RightClickHoldBreath", "Delay", rightClickHoldBreath.DelayMilliseconds);

        var autoRun = profile.AutoRun;
        document.SetBoolean("AutoRun", "Enabled", autoRun.IsEnabled);
        document.SetModifierKeys("AutoRun", "TriggerModifier", autoRun.TriggerModifier);
        document.SetModifierKeys("AutoRun", "TriggerRightModifiers", autoRun.TriggerRightModifiers);
        document.SetKey("AutoRun", "TriggerKey", autoRun.TriggerKey);
        document.SetBoolean("AutoRun", "SprintEnabled", autoRun.SprintEnabled);
        document.SetKey("AutoRun", "SprintKey", autoRun.SprintKey);
        document.SetEnum("AutoRun", "SprintMode", autoRun.SprintMode);
        document.SetEnum("AutoRun", "SendMode", autoRun.SendMode);

        var rapidFire = profile.RapidFire;
        document.SetBoolean("RapidFire", "Enabled", rapidFire.IsEnabled);
        document.SetInt32("RapidFire", "IntervalMilliseconds", rapidFire.IntervalMilliseconds);
        document.SetInt32("RapidFire", "JitterMilliseconds", rapidFire.JitterMilliseconds);
        document.SetBoolean("RapidFire", "RequireRightButton", rapidFire.RequireRightButton);

        var crosshair = profile.Crosshair;
        document.SetBoolean("Crosshair", "Enabled", crosshair.IsEnabled);
        document.SetBoolean("Crosshair", "HideWhileRightButtonHeld", crosshair.HideWhileRightButtonHeld);
        document.SetInt32("Crosshair", "HideDelayMilliseconds", crosshair.HideDelayMilliseconds);
        document.SetString("Crosshair", "ImagePath", crosshair.ImagePath);
        document.SetInt32("Crosshair", "SizeAdjustment", crosshair.SizeAdjustment);
        document.SetInt32("Crosshair", "OffsetX", crosshair.OffsetX);
        document.SetInt32("Crosshair", "OffsetY", crosshair.OffsetY);

        var antiAfk = profile.AntiAfk;
        document.SetBoolean("AntiAfk", "Enabled", antiAfk.IsEnabled);
        document.SetInt32("AntiAfk", "IntervalMinutes", antiAfk.IntervalMinutes);

        var capsLock = profile.CapsLock;
        document.SetBoolean("CapsLock", "Enabled", capsLock.IsEnabled);
        document.SetEnum("CapsLock", "Mode", capsLock.Mode);
        document.SetBoolean("CapsLock", "RemapEnabled", capsLock.IsRemapEnabled);
        document.SetKey("CapsLock", "RemapTarget", capsLock.RemapTarget);

        WriteColorSection(document, profile.ColorSettings);
        document.SetBoolean("Color", "KeepColorActive", profile.ColorSettings.KeepColorActive);

        WriteMacros(document, profile.Macros);

        return document;
    }

    // Single source of truth for the [Color]/[ColorDisplays] block so SerializeProfile and
    // SerializeWindowsProfile produce byte-identical output. Enumerates a snapshot (C3 §14.3) so a
    // concurrent UI/hot-plug mutation cannot throw "collection was modified" while autosave runs.
    private static void WriteColorSection(IniDocument document, ColorSettings color)
    {
        document.SetBoolean("Color", "Enabled", color.IsEnabled);
        document.SetBoolean("Color", "HasSecondary", color.HasSecondary);
        document.SetBoolean("Color", "HasTertiary", color.HasTertiary);

        // Save rows in their own sections even when another preset is active or the preset is disabled.
        WriteColorDisplaySection(document, "ColorDisplays", color.SnapshotProfiles(ColorVariant.Primary));
        WriteColorDisplaySection(document, "ColorDisplaysSecondary", color.SnapshotProfiles(ColorVariant.Secondary));
        WriteColorDisplaySection(document, "ColorDisplaysTertiary", color.SnapshotProfiles(ColorVariant.Tertiary));
    }

    private static void WriteColorDisplaySection(IniDocument document, string sectionName, IReadOnlyDictionary<string, DisplayColorProfile> profiles)
    {
        foreach (var pair in profiles)
        {
            // New format: IsEnabled|Brightness|Contrast|Gamma|DigitalVibrance
            var isEnabledStr = pair.Value.IsEnabled ? "1" : "0";
            var value = $"{isEnabledStr}|{ClampPercent(pair.Value.Brightness)}|{ClampPercent(pair.Value.Contrast)}|{ClampGamma(pair.Value.Gamma).ToString("0.###", CultureInfo.InvariantCulture)}|{ClampDigitalVibrance(pair.Value.DigitalVibrance)}";
            document.SetString(sectionName, pair.Key, value);
        }
    }

    private static IniDocument SerializeWindowsProfile(Profile profile)
    {
        var document = new IniDocument();
        document.SetBoolean("Profile", "Enabled", profile.IsEnabled);
        document.SetBoolean("WindowsLauncher", "Enabled", profile.WindowsLauncher.IsEnabled);

        var capsLock = profile.CapsLock;
        document.SetBoolean("CapsLock", "Enabled", capsLock.IsEnabled);
        document.SetEnum("CapsLock", "Mode", capsLock.Mode);
        document.SetBoolean("CapsLock", "RemapEnabled", capsLock.IsRemapEnabled);
        document.SetKey("CapsLock", "RemapTarget", capsLock.RemapTarget);

        foreach (var (key, binding) in profile.WindowsLauncher.Launchers)
        {
            var section = $"WindowsLauncher.{key}";
            document.SetString(section, "Path", binding.Path);
            document.SetString(section, "Arguments", binding.Arguments);
            document.SetBoolean(section, "RunAsAdmin", binding.RunAsAdmin);
        }

        // The merged built-in carries the global color fallback in Win.ini's [Color] sections.
        WriteColorSection(document, profile.ColorSettings);

        WriteMacros(document, profile.Macros);

        return document;
    }

    private static int ParsePercentage(string[] parts, int index, int defaultValue)
    {
        if (index < parts.Length &&
            int.TryParse(parts[index], NumberStyles.Any, CultureInfo.InvariantCulture, out var value))
        {
            return ClampPercent(value);
        }

        return ClampPercent(defaultValue);
    }

    private static int ClampPercent(int value) => Math.Clamp(value, 0, 100);

    private static int ClampDigitalVibrance(int value) => Math.Clamp(value, DisplayColorProfile.DefaultDigitalVibrance, 100);

    private static double ClampGamma(double value) => double.IsFinite(value) ? Math.Clamp(value, 0.5, 3.0) : DisplayColorProfile.DefaultGamma;

    private string DetermineProfilePath(Profile profile)
    {
        // An established profile keeps writing to its own file, independent of its display name.
        if (!string.IsNullOrWhiteSpace(profile.SourcePath))
        {
            return profile.SourcePath;
        }

        // First save of a genuinely new profile: never resolve onto an existing file, otherwise a
        // reused name (e.g. after a rename) would clobber another profile's .ini.
        var sanitized = SanitizeFileName(profile.Name);
        var candidate = Path.Combine(_profilesDirectory, $"{sanitized}.ini");
        for (var n = 2; File.Exists(candidate); n++)
        {
            candidate = Path.Combine(_profilesDirectory, $"{sanitized} ({n}).ini");
        }

        return candidate;
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sanitized = new string(name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        return string.IsNullOrWhiteSpace(sanitized) ? "Profile" : sanitized;
    }
}
