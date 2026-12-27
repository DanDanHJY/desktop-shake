using System;
using System.IO;
using Microsoft.Win32;

internal static class HeeloPreferences
{
    internal const string RegistryPath = @"Software\DesktopShake";
    private const string StartupPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ReceiveName = "ReceivePokes";
    private const string TrayHintName = "TrayHintSeen";
    private const string RelayConfig = "Heelo.relay.config";
    private const string DefaultRelayAddress = "wss://heelo-cross-network-test.onrender.com/poke";

    internal static bool? ReadReceiveChoice()
    {
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryPath))
        {
            object value = key == null ? null : key.GetValue(ReceiveName);
            if (value == null)
                return null;
            if (!(value is int) || ((int)value != 0 && (int)value != 1))
                throw new FormatException("接收设置无效，请在设置中重新选择。");
            return (int)value == 1;
        }
    }

    internal static void SaveReceiveChoice(bool receive)
    {
        SaveFlag(ReceiveName, receive);
    }

    internal static bool ShowDesktopPet()
    {
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryPath))
            return key == null || !Equals(key.GetValue("ShowDesktopPet"), 0);
    }

    internal static void SaveDesktopPetVisibility(bool visible)
    {
        SaveFlag("ShowDesktopPet", visible);
    }

    internal static bool HasSeenTrayHint()
    {
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryPath))
            return key != null && Equals(key.GetValue(TrayHintName), 1);
    }

    internal static void MarkTrayHintSeen()
    {
        SaveFlag(TrayHintName, true);
    }

    private static void SaveFlag(string name, bool value)
    {
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryPath))
            key.SetValue(name, value ? 1 : 0, RegistryValueKind.DWord);
    }

    internal static bool StartsWithWindows(string executable)
    {
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(StartupPath))
            return key != null && Equals(key.GetValue(OnlineUpdate.ProductName), StartupCommand(executable));
    }

    internal static void SetStartup(string executable, bool enabled)
    {
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(StartupPath))
        {
            object existing = key.GetValue(OnlineUpdate.ProductName);
            if (existing != null && !Equals(existing, StartupCommand(executable)))
                throw new IOException("此账户已有指向其他 Heelo 安装的开机启动项。");
            if (enabled)
                key.SetValue(OnlineUpdate.ProductName, StartupCommand(executable), RegistryValueKind.String);
            else
                key.DeleteValue(OnlineUpdate.ProductName, false);
        }
    }

    private static string StartupCommand(string executable)
    {
        return "\"" + executable + "\" --background";
    }

    internal static Uri ReadRelayAddress(string directory)
    {
        string address;
        try
        {
            address = File.ReadAllText(Path.Combine(directory, RelayConfig)).Trim();
        }
        catch (FileNotFoundException)
        {
            address = DefaultRelayAddress;
        }
        Uri uri;
        if (!Uri.TryCreate(address, UriKind.Absolute, out uri) ||
            (uri.Scheme != "wss" && !(uri.Scheme == "ws" && uri.IsLoopback)) ||
            uri.Host.Length == 0 || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            throw new FormatException("联机地址必须用 wss://，本机调试可以用 ws://。");
        return uri;
    }
}
