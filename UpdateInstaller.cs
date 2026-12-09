using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle(OnlineUpdate.ProductName + " Updater")]

internal static class UpdateInstaller
{
    [STAThread]
    private static void Main(string[] args)
    {
        try
        {
            Guid id;
            int parentId;
            long parentStart;
            if (args.Length != 3 || !Guid.TryParseExact(args[0], "N", out id) ||
                !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out parentId) ||
                !long.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out parentStart))
                throw new FormatException("请从 " + OnlineUpdate.ProductName + " 的「检查更新」按钮启动安装。");
            Apply(AppDomain.CurrentDomain.BaseDirectory, id, parentId, parentStart);
        }
        catch (IOException error) { ShowError(error); }
        catch (FormatException error) { ShowError(error); }
        catch (CryptographicException error) { ShowError(error); }
        catch (UnauthorizedAccessException error) { ShowError(error); }
        catch (SecurityException error) { ShowError(error); }
        catch (InvalidOperationException error) { ShowError(error); }
        catch (Win32Exception error) { ShowError(error); }
        catch (TimeoutException error) { ShowError(error); }
    }

    private static void Apply(string directory, Guid id, int parentId, long parentStart)
    {
        bool restartSucceeded = false;
        bool installed = false;
        try
        {
            WaitForExit(parentId, parentStart);
            using (var mutex = new Mutex(false, OnlineUpdate.AppMutex))
            {
                bool acquired;
                try { acquired = mutex.WaitOne(20000); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired)
                    throw new TimeoutException("桌面震动工具尚未退出，请关闭后重试。");
                try
                {
                    new OnlineUpdate(directory).Install(id);
                    installed = true;
                }
                finally
                {
                    mutex.ReleaseMutex();
                }
            }

            using (Process app = Process.Start(new ProcessStartInfo(Path.Combine(directory, OnlineUpdate.AppName))
            {
                UseShellExecute = false,
                WorkingDirectory = directory
            }))
            {
                if (app == null)
                    throw new InvalidOperationException("无法重新打开桌面震动工具。");
                restartSucceeded = true;
            }
        }
        finally
        {
            if (installed && !restartSucceeded)
                OnlineUpdate.Restore(directory, id);
            OnlineUpdate.Cleanup(directory, id, restartSucceeded);
        }
    }

    private static void WaitForExit(int parentId, long parentStart)
    {
        Process parent;
        try { parent = Process.GetProcessById(parentId); }
        catch (ArgumentException) { return; }

        using (parent)
        {
            long start;
            try { start = parent.StartTime.ToUniversalTime().Ticks; }
            catch (InvalidOperationException) { return; }
            if (start == parentStart && !parent.WaitForExit(20000))
                throw new TimeoutException("桌面震动工具尚未退出，请关闭后重试。");
        }
    }

    private static void ShowError(Exception error)
    {
        Environment.ExitCode = 1;
        MessageBox.Show("无法完成更新。请从桌面快捷方式重新打开，或在更新目录中检查备份。\n\n" +
            error.Message, OnlineUpdate.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
