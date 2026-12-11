using System.Text.Json;
using Microsoft.Win32;

namespace QuickFileSearch;

internal readonly record struct Hotkey(uint Modifiers, Keys Key)
{
    internal static Hotkey Default => new(WindowsShell.Alt, Keys.Space);
    internal static Keys[] AvailableKeys { get; } =
    [
        Keys.Space, .. Enumerable.Range((int)Keys.A, 26).Select(code => (Keys)code),
        .. Enumerable.Range((int)Keys.D0, 10).Select(code => (Keys)code),
        .. Enumerable.Range((int)Keys.F1, 11).Select(code => (Keys)code),
        Keys.Insert, Keys.Home, Keys.End, Keys.PageUp, Keys.PageDown, Keys.Up, Keys.Down, Keys.Left, Keys.Right
    ];

    internal bool IsValid => Modifiers is > 0 and <= 15 && AvailableKeys.Contains(Key);

    internal static string KeyName(Keys key) => key is >= Keys.D0 and <= Keys.D9
        ? ((int)key - (int)Keys.D0).ToString()
        : key.ToString();

    public override string ToString()
    {
        var parts = new List<string>();
        if ((Modifiers & WindowsShell.Control) != 0) parts.Add("Ctrl");
        if ((Modifiers & WindowsShell.Alt) != 0) parts.Add("Alt");
        if ((Modifiers & WindowsShell.Shift) != 0) parts.Add("Shift");
        if ((Modifiers & WindowsShell.Win) != 0) parts.Add("Win");
        parts.Add(KeyName(Key));
        return string.Join('+', parts);
    }
}

internal static class SearchSettings
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "QuickFileSearch";
    internal const string StartupArgument = "--startup";
    internal static string DataFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuickFileSearch");
    private static string SettingsFile => Path.Combine(DataFolder, "settings.json");

    internal static Hotkey LoadHotkey()
    {
        try
        {
            var hotkey = JsonSerializer.Deserialize<Hotkey>(File.ReadAllText(SettingsFile));
            if (hotkey.IsValid)
                return hotkey;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return Hotkey.Default;
    }

    internal static bool IsStartupEnabled()
    {
        using var run = Registry.CurrentUser.OpenSubKey(RunKey);
        return run?.GetValue(RunName) is string;
    }

    internal static void Save(Hotkey hotkey, bool startup)
    {
        var command = $"\"{Application.ExecutablePath}\" {StartupArgument}";
        if (startup && command.Length > 260)
            throw new InvalidOperationException("Путь слишком длинный для автозапуска Windows. Переместите папку приложения ближе к корню диска.");

        Directory.CreateDirectory(DataFolder);
        var temporary = SettingsFile + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(hotkey));
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        var previousCommand = run.GetValue(RunName) as string;
        SetStartup(run, startup ? command : null);
        try
        {
            File.Move(temporary, SettingsFile, overwrite: true);
        }
        catch
        {
            SetStartup(run, previousCommand);
            throw;
        }
    }

    private static void SetStartup(RegistryKey run, string? command)
    {
        if (command is null)
            run.DeleteValue(RunName, throwOnMissingValue: false);
        else
            run.SetValue(RunName, command, RegistryValueKind.String);
    }
}
