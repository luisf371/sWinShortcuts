using System;
using System.IO;
using System.Windows.Input;
using sWinShortcuts.Models;

namespace sWinShortcuts.Utilities;

public static class AppSettings
{
    private static readonly object StorageGate = new();
    private static Task _pendingStorage = Task.CompletedTask;
    public const string ColorToggleKeyName = "ColorToggleKey";
    public const string RapidFireToggleKeyName = "RapidFireToggleKey";
    public const string CrosshairOffsetToggleKeyName = "CrosshairOffsetToggleKey";
    public const string CheckForUpdatesKeyName = "CheckForUpdates";

    public static string GetRootDirectory()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "sWinShortcuts");
    }

    public static string GetSettingsPath()
        => Path.Combine(GetRootDirectory(), "sWinShortcuts.ini");

    public static Task<IniDocument> LoadAsync(string settingsPath)
        => RunStorageAsync(() => IniDocument.Load(settingsPath));

    public static Task UpdateAsync(string settingsPath, Action<IniDocument> update)
        => RunStorageAsync(() =>
        {
            var document = IniDocument.Load(settingsPath);
            update(document);
            document.Save(settingsPath);
            return true;
        });

    public static Task FlushAsync()
    {
        lock (StorageGate)
        {
            return _pendingStorage;
        }
    }

    private static Task<T> RunStorageAsync<T>(Func<T> operation)
    {
        // One app-settings file: preserve enqueue order across complete read/modify/write operations.
        lock (StorageGate)
        {
            var previous = _pendingStorage;
            var pending = Task.Run(async () =>
            {
                try { await previous.ConfigureAwait(false); }
                catch { /* Each caller receives its own failure; later operations can retry. */ }
                return operation();
            });
            _pendingStorage = pending;
            return pending;
        }
    }

    public static KeyChord LoadColorToggleKey(string settingsPath)
        => GetToggleKey(IniDocument.Load(settingsPath), ColorToggleKeyName);

    public static void SetColorToggleKey(IniDocument document, KeyChord chord)
    {
        SetToggleKey(document, ColorToggleKeyName, chord);
    }

    public static KeyChord LoadRapidFireToggleKey(string settingsPath)
    {
        return GetToggleKey(IniDocument.Load(settingsPath), RapidFireToggleKeyName);
    }

    public static KeyChord LoadCrosshairOffsetToggleKey(string settingsPath)
        => GetToggleKey(IniDocument.Load(settingsPath), CrosshairOffsetToggleKeyName);

    public static void SetCrosshairOffsetToggleKey(IniDocument document, KeyChord chord)
        => SetToggleKey(document, CrosshairOffsetToggleKeyName, chord);

    /// <summary>[App] CheckForUpdates — default OFF: only the literal "true" enables the GitHub update check.</summary>
    public static bool LoadCheckForUpdatesEnabled(string settingsPath)
        => IniDocument.Load(settingsPath).GetValue("App", CheckForUpdatesKeyName) == "true";

    public static void SetRapidFireToggleKey(IniDocument document, KeyChord chord)
    {
        SetToggleKey(document, RapidFireToggleKeyName, chord);
    }

    /// <summary>
    /// Reads an app toggle such as [App] ColorToggleKey. Its prefixes live in ColorToggleModifiers and
    /// ColorToggleRightModifiers, so an older build still reads the key alone.
    /// </summary>
    public static KeyChord GetToggleKey(IniDocument document, string keyName)
    {
        var key = KeyInteropUtilities.NormalizeAppToggleKey(document.GetKey("App", keyName));
        if (key is null)
        {
            return KeyChord.None;
        }

        var (modifiersName, rightModifiersName) = ModifierNames(keyName);
        var modifiers = document.GetModifierKeys("App", modifiersName, ModifierKeys.None);
        return KeyChord.FromKey(key.Value, modifiers, document.GetModifierKeys("App", rightModifiersName, ModifierKeys.None));
    }

    private static void SetToggleKey(IniDocument document, string keyName, KeyChord chord)
    {
        ArgumentNullException.ThrowIfNull(document);
        chord = KeyInteropUtilities.NormalizeAppToggle(chord);

        // Persist explicit unassigned values instead of removing the current settings.
        document.SetValue("App", keyName, chord.IsEmpty ? "None" : KeySerializer.Serialize(chord.Input.Key));
        var (modifiersName, rightModifiersName) = ModifierNames(keyName);
        document.SetModifierKeys("App", modifiersName, chord.Modifiers);
        document.SetModifierKeys("App", rightModifiersName, chord.RightModifiers);
    }

    // ColorToggleKey keeps its prefixes in ColorToggleModifiers and ColorToggleRightModifiers.
    private static (string Modifiers, string RightModifiers) ModifierNames(string keyName)
    {
        var name = keyName[..^"Key".Length];
        return (name + "Modifiers", name + "RightModifiers");
    }
}
