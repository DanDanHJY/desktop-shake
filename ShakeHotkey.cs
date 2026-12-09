using System;
using System.Globalization;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

internal struct ShakeHotkey
{
    private const string SettingsPath = HeeloPreferences.RegistryPath;
    private const string SettingName = "Hotkey";
    private const uint Alt = 1;
    private const uint Control = 2;
    private const uint Shift = 4;

    internal static readonly uint[] ModifierOptions = { Control | Alt, Control | Shift,
        Alt | Shift, Control | Alt | Shift };
    internal static readonly string[] ModifierLabels = { "Ctrl + Alt", "Ctrl + Shift",
        "Alt + Shift", "Ctrl + Alt + Shift" };

    internal readonly uint Modifiers;
    internal readonly Keys Key;

    internal ShakeHotkey(uint modifiers, Keys key)
    {
        Modifiers = modifiers;
        Key = key;
    }

    internal bool Enabled { get { return Key != Keys.None; } }

    internal bool Matches(IntPtr message)
    {
        int value = message.ToInt32();
        return (value & 0x000f) == Modifiers && (value >> 16) == (int)Key;
    }

    internal static ShakeHotkey Load()
    {
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(SettingsPath))
        {
            if (key == null)
                return default(ShakeHotkey);

            object value = key.GetValue(SettingName, "", RegistryValueOptions.DoNotExpandEnvironmentNames);
            var raw = value as string;
            if (raw != null && raw.Length == 0)
                return default(ShakeHotkey);

            string[] parts = raw == null ? new string[0] : raw.Split(':');
            uint modifiers;
            int code;
            if (parts.Length != 2 || !uint.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out modifiers) ||
                Array.IndexOf(ModifierOptions, modifiers) < 0 ||
                !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out code) ||
                !IsSupported((Keys)code))
                throw new FormatException("已保存的组合无效，请重新选择。");

            return new ShakeHotkey(modifiers, (Keys)code);
        }
    }

    internal void Save()
    {
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(SettingsPath))
        {
            if (key == null)
                throw new IOException("无法打开当前用户的设置位置。");
            string value = Enabled ? string.Format(CultureInfo.InvariantCulture, "{0}:{1}", Modifiers, (int)Key) : "";
            key.SetValue(SettingName, value, RegistryValueKind.String);
        }
    }

    public override string ToString()
    {
        return Enabled ? ModifierLabels[Array.IndexOf(ModifierOptions, Modifiers)] + " + " + DisplayKey(Key) : "";
    }

    internal static string DisplayKey(Keys key)
    {
        return key >= Keys.D0 && key <= Keys.D9
            ? (key - Keys.D0).ToString(CultureInfo.InvariantCulture) : key.ToString();
    }

    private static bool IsSupported(Keys key)
    {
        return (key >= Keys.A && key <= Keys.Z) || (key >= Keys.D0 && key <= Keys.D9) ||
            (key >= Keys.F1 && key <= Keys.F11);
    }
}
