using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows.Forms;

internal sealed class ShakePanel : Form
{
    private const int HotkeyIdA = 1;
    private const int HotkeyIdB = 2;
    private readonly ShakeEffect effect = new ShakeEffect();
    private readonly ComboBox modifierBox = Choice("组合键", 26, 275, 160, 1);
    private readonly ComboBox keyBox = Choice("主键", 194, 275, 64, 2);
    private readonly Label status;
    private int activeId;
    private ShakeHotkey active;
    private bool updateBusy;

    internal ShakePanel()
    {
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Desktop Shake · 桌面震一下";
        ClientSize = new Size(456, 429);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        Font = SystemFonts.MessageBoxFont;

        bool highContrast = SystemInformation.HighContrast;
        BackColor = highContrast ? SystemColors.Window : Color.FromArgb(245, 248, 253);
        ForeColor = highContrast ? SystemColors.WindowText : Color.FromArgb(23, 36, 61);
        Color muted = highContrast ? ForeColor : Color.FromArgb(74, 88, 112);

        var header = new Panel
        {
            Bounds = new Rectangle(0, 0, 456, 109),
            BackColor = highContrast ? SystemColors.Window : Color.FromArgb(20, 34, 60),
            ForeColor = highContrast ? ForeColor : Color.White
        };
        header.Controls.Add(LabelAt("D E S K T O P   S H A K E", 26, 16, 404, 19, 9f));
        header.Controls.Add(LabelAt("桌面震一下", 26, 38, 404, 52, 23f, FontStyle.Bold));

        var poke = ButtonAt("戳一戳", 26, 126, 404, 60, 0);
        poke.Font = new Font(Font.FontFamily, 15f, FontStyle.Bold);
        if (!highContrast)
        {
            poke.FlatStyle = FlatStyle.Flat;
            poke.FlatAppearance.BorderSize = 0;
            poke.BackColor = Color.FromArgb(38, 82, 189);
            poke.ForeColor = Color.White;
        }
        poke.Click += delegate { Play(); };
        var description = LabelAt("所有屏幕轻晃约半秒，按 Esc 可提前停止。", 26, 194, 404, 24, 9f);
        description.ForeColor = muted;

        var shortcutTitle = LabelAt("全局快捷键", 26, 230, 404, 24, 11f, FontStyle.Bold);
        var shortcutHint = LabelAt("仅在面板打开或最小化时有效。", 26, 252, 404, 20, 9f);
        shortcutHint.ForeColor = muted;
        modifierBox.Items.AddRange(ShakeHotkey.ModifierLabels);
        keyBox.FormattingEnabled = true;
        keyBox.Format += delegate(object sender, ListControlConvertEventArgs args)
        {
            args.Value = ShakeHotkey.DisplayKey((Keys)args.ListItem);
        };
        for (Keys key = Keys.A; key <= Keys.Z; key++)
            keyBox.Items.Add(key);
        for (Keys key = Keys.D0; key <= Keys.D9; key++)
            keyBox.Items.Add(key);
        for (Keys key = Keys.F1; key <= Keys.F11; key++)
            keyBox.Items.Add(key);
        SelectHotkey(new ShakeHotkey(ShakeHotkey.ModifierOptions[0], Keys.P));

        var save = ButtonAt("保存", 268, 273, 78, 28, 3);
        var disable = ButtonAt("停用", 352, 273, 78, 28, 4);
        save.Click += delegate { ChangeHotkey(new ShakeHotkey(
            ShakeHotkey.ModifierOptions[modifierBox.SelectedIndex], (Keys)keyBox.SelectedItem)); };
        disable.Click += delegate { ChangeHotkey(default(ShakeHotkey)); };
        status = LabelAt("", 26, 314, 404, 54, 9f);
        status.ForeColor = muted;
        status.AccessibleRole = AccessibleRole.StatusBar;

        var version = LabelAt("当前版本 " + OnlineUpdate.CurrentVersion, 26, 381, 270, 28, 9f);
        version.ForeColor = muted;
        var update = ButtonAt("检查更新", 323, 377, 107, 30, 5);
        update.Click += delegate { CheckForUpdates(update); };

        Controls.AddRange(new Control[] { header, poke, description, shortcutTitle, shortcutHint,
            modifierBox, keyBox, save, disable, status, version, update });
        ActiveControl = poke;
    }

    protected override void OnShown(EventArgs args)
    {
        base.OnShown(args);
        WithSettingsErrors(delegate
        {
            ShakeHotkey saved = ShakeHotkey.Load();
            if (saved.Enabled)
            {
                SelectHotkey(saved);
                if (!TryRegister(HotkeyIdA, saved))
                    return;
                active = saved;
                activeId = HotkeyIdA;
            }
            ShowHotkeyStatus();
        });
    }

    private void SelectHotkey(ShakeHotkey shortcut)
    {
        modifierBox.SelectedIndex = Array.IndexOf(ShakeHotkey.ModifierOptions, shortcut.Modifiers);
        keyBox.SelectedItem = shortcut.Key;
    }

    private void ChangeHotkey(ShakeHotkey next)
    {
        if (next.Enabled && active.Modifiers == next.Modifiers && active.Key == next.Key)
        {
            ShowHotkeyStatus();
            return;
        }

        WithSettingsErrors(delegate
        {
            int nextId = next.Enabled ? (activeId == HotkeyIdA ? HotkeyIdB : HotkeyIdA) : 0;
            if (nextId != 0 && !TryRegister(nextId, next))
                return;

            bool saved = false;
            try
            {
                next.Save();
                saved = true;
            }
            finally
            {
                if (!saved)
                    ReleaseHotkey(nextId);
            }

            ReleaseHotkey(activeId);
            active = next;
            activeId = nextId;
            ShowHotkeyStatus();
        });
    }

    private bool TryRegister(int id, ShakeHotkey shortcut)
    {
        const uint NoRepeat = 0x4000;
        const int AlreadyRegistered = 1409;
        if (RegisterHotKey(Handle, id, shortcut.Modifiers | NoRepeat, (uint)shortcut.Key))
            return true;

        int error = Marshal.GetLastWin32Error();
        status.Text = shortcut + (error == AlreadyRegistered
            ? " 已被占用，请换一个组合。"
            : " 无法注册：" + new Win32Exception(error).Message) + "\n" + ActiveStatus();
        return false;
    }

    private void ReleaseHotkey(int id)
    {
        if (id != 0 && !UnregisterHotKey(Handle, id))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法释放已注册的快捷键。请重新打开工具。");
    }

    private string ActiveStatus()
    {
        return activeId == 0 ? "快捷键未启用。" : "当前快捷键：" + active;
    }

    private void ShowHotkeyStatus()
    {
        status.Text = ActiveStatus();
    }

    private void WithSettingsErrors(Action action)
    {
        try { action(); }
        catch (FormatException error) { SettingsError(error); }
        catch (IOException error) { SettingsError(error); }
        catch (UnauthorizedAccessException error) { SettingsError(error); }
        catch (SecurityException error) { SettingsError(error); }
    }

    private void SettingsError(Exception error)
    {
        status.Text = "无法读取或保存快捷键设置：" + error.Message + "\n" + ActiveStatus();
    }

    private void Play()
    {
        try { effect.Start(); }
        catch (Win32Exception error) { PlaybackError(error); }
        catch (InvalidOperationException error) { PlaybackError(error); }
    }

    private void PlaybackError(Exception error)
    {
        MessageBox.Show(this, "无法播放桌面震动。\n\n" + error.Message, Text,
            MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    private void CheckForUpdates(Button button)
    {
        string directory = AppDomain.CurrentDomain.BaseDirectory;
        RunUpdate(button, "正在检查…", delegate
        {
            return new OnlineUpdate(directory).Check();
        }, delegate(OnlineUpdate.Release release)
        {
            if (release.Version <= new Version(OnlineUpdate.CurrentVersion))
            {
                MessageBox.Show(this, "当前已是最新版本。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (MessageBox.Show(this, "发现新版本 " + release.Version + "。是否下载并重启安装？",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            RunUpdate(button, "正在下载…", delegate
            {
                if (!String.Equals(Path.GetFileName(Application.ExecutablePath), OnlineUpdate.AppName,
                    StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("请使用原始文件名 DesktopShake.exe 运行后再更新。");

                string installer = Path.Combine(directory, OnlineUpdate.InstallerName);
                if (!File.Exists(installer))
                    throw new FileNotFoundException("缺少更新组件 " + OnlineUpdate.InstallerName + "。");
                Guid id = new OnlineUpdate(directory).Stage(release);
                bool started = false;
                try
                {
                    using (var current = Process.GetCurrentProcess())
                    using (var process = Process.Start(new ProcessStartInfo(installer,
                        String.Format(CultureInfo.InvariantCulture, "{0:N} {1} {2}", id, current.Id,
                            current.StartTime.ToUniversalTime().Ticks))
                    {
                        UseShellExecute = false,
                        WorkingDirectory = directory
                    }))
                    {
                        if (process == null)
                            throw new InvalidOperationException("无法启动更新组件。");
                        started = true;
                        return id;
                    }
                }
                finally
                {
                    if (!started)
                        OnlineUpdate.Cleanup(directory, id);
                }
            }, delegate(Guid id) { Close(); });
        });
    }

    private void RunUpdate<T>(Button button, string activity, Func<T> run, Action<T> complete)
    {
        updateBusy = true;
        button.Text = activity;
        button.Enabled = false;
        var worker = new BackgroundWorker();
        worker.DoWork += delegate(object sender, DoWorkEventArgs args) { args.Result = run(); };
        worker.RunWorkerCompleted += delegate(object sender, RunWorkerCompletedEventArgs args)
        {
            worker.Dispose();
            updateBusy = false;
            button.Text = "检查更新";
            button.Enabled = true;
            if (args.Error != null)
                MessageBox.Show(this, args.Error.Message, "检查更新", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            else
                complete((T)args.Result);
        };
        worker.RunWorkerAsync();
    }

    protected override void OnFormClosing(FormClosingEventArgs args)
    {
        base.OnFormClosing(args);
        if (updateBusy && args.CloseReason == CloseReason.UserClosing)
            args.Cancel = true;
    }

    protected override void WndProc(ref Message message)
    {
        const int WmHotkey = 0x0312;
        if (message.Msg == WmHotkey && activeId != 0 && message.WParam.ToInt32() == activeId)
        {
            if (active.Matches(message.LParam))
                Play();
            return;
        }
        base.WndProc(ref message);
    }

    protected override void Dispose(bool disposing)
    {
        try
        {
            if (disposing && !IsDisposed)
            {
                effect.Dispose();
                if (IsHandleCreated)
                    ReleaseHotkey(activeId);
            }
        }
        finally
        {
            base.Dispose(disposing);
        }
    }

    private Label LabelAt(string text, int x, int y, int width, int height, float points,
        FontStyle style = FontStyle.Regular)
    {
        return new Label { Text = text, Bounds = new Rectangle(x, y, width, height),
            Font = new Font(Font.FontFamily, points, style) };
    }

    private static Button ButtonAt(string text, int x, int y, int width, int height, int index)
    {
        return new Button { Text = text, Bounds = new Rectangle(x, y, width, height),
            TabIndex = index, UseVisualStyleBackColor = true };
    }

    private static ComboBox Choice(string name, int x, int y, int width, int index)
    {
        return new ComboBox { AccessibleName = name, Location = new Point(x, y), Width = width,
            DropDownStyle = ComboBoxStyle.DropDownList, TabIndex = index };
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
}
