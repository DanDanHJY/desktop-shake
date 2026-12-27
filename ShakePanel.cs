using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using System.Windows.Forms;

internal sealed class ShakePanel : Form
{
    private const int HotkeyIdA = 1;
    private const int HotkeyIdB = 2;
    private readonly ShakeEffect effect = new ShakeEffect();
    private readonly PokeClient relay = new PokeClient();
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip trayMenu;
    private readonly ToolStripMenuItem quietMenu;
    private readonly ToolStripMenuItem petMenu;
    private DesktopPet pet;
    private readonly EventWaitHandle showRequest;
    private readonly System.Windows.Forms.Timer showTimer = new System.Windows.Forms.Timer { Interval = 200 };
    private int activeId;
    private ShakeHotkey active;
    private ShakeHotkey selected;
    private string hotkeyStatus;
    private string relayStatus = "尚未连接";
    private bool? receiveChoice;
    private bool hintSeen;
    private bool exiting;
    private bool updateBusy;

    internal event Action SettingsChanged;
    internal ShakeHotkey SelectedHotkey { get { return selected; } }
    internal string HotkeyStatus { get { return hotkeyStatus; } }
    internal string RelayStatus { get { return relayStatus; } }
    internal bool IsQuiet { get { return receiveChoice != true; } }

    internal ShakePanel(EventWaitHandle showRequest)
    {
        this.showRequest = showRequest;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = OnlineUpdate.ProductName;
        ClientSize = new Size(360, 170);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        Font = SystemFonts.MessageBoxFont;

        bool highContrast = SystemInformation.HighContrast;
        BackColor = highContrast ? SystemColors.Window : Color.FromArgb(245, 248, 253);
        var poke = ButtonAt("戳一戳", 24, 24, 312, 74, 0);
        poke.Font = new Font(Font.FontFamily, 15f, FontStyle.Bold);
        if (!highContrast)
        {
            poke.FlatStyle = FlatStyle.Flat;
            poke.FlatAppearance.BorderSize = 0;
            poke.BackColor = Color.FromArgb(194, 24, 91);
            poke.ForeColor = Color.White;
        }
        poke.Click += delegate { SendPoke(); };
        var update = ButtonAt("检查更新", 24, 112, 150, 34, 1);
        update.Click += delegate { CheckForUpdates(update); };
        var settings = ButtonAt("设置", 186, 112, 150, 34, 2);
        settings.Click += delegate { OpenSettings(); };
        Controls.AddRange(new Control[] { poke, update, settings });
        ActiveControl = poke;

        trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("戳一戳", null, delegate { SendPoke(); });
        quietMenu = new ToolStripMenuItem("免打扰");
        quietMenu.Click += delegate { ChangeQuiet(!IsQuiet); };
        trayMenu.Items.Add(quietMenu);
        petMenu = new ToolStripMenuItem("桌面宠物");
        petMenu.Click += delegate
        {
            bool visible = !petMenu.Checked;
            SetPetVisible(visible);
            WithSettingsErrors(delegate { HeeloPreferences.SaveDesktopPetVisibility(visible); });
        };
        trayMenu.Items.Add(petMenu);
        trayMenu.Items.Add("打开面板", null, delegate { OpenPanel(); });
        trayMenu.Items.Add("打开设置", null, delegate { OpenSettings(); });
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add("退出", null, delegate { Quit(); });
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        tray = new NotifyIcon { Text = OnlineUpdate.ProductName, Icon = Icon,
            ContextMenuStrip = trayMenu };
        tray.MouseDoubleClick += delegate(object sender, MouseEventArgs args)
        {
            if (args.Button == MouseButtons.Left)
                OpenPanel();
        };
        showTimer.Tick += delegate
        {
            if (showRequest.WaitOne(0))
                OpenPanel();
        };
        relay.Poked += Play;
        relay.Paused += delegate { Notify("全员广播已临时暂停。"); };
        relay.StateChanged += SetRelayStatus;
    }

    internal void Start(bool background)
    {
        if (!IsHandleCreated)
            CreateHandle();
        tray.Visible = true;
        showTimer.Start();
        selected = new ShakeHotkey(ShakeHotkey.ModifierOptions[0], Keys.P);
        ShowHotkeyStatus();
        WithSettingsErrors(delegate
        {
            ShakeHotkey saved = ShakeHotkey.Load();
            if (saved.Enabled)
            {
                selected = saved;
                if (!TryRegister(HotkeyIdA, saved))
                    return;
                active = saved;
                activeId = HotkeyIdA;
            }
            ShowHotkeyStatus();
        });
        WithSettingsErrors(delegate { receiveChoice = HeeloPreferences.ReadReceiveChoice(); });
        WithSettingsErrors(delegate { hintSeen = HeeloPreferences.HasSeenTrayHint(); });
        PublishSettings();
        if (receiveChoice == null || (!background && activeId == 0))
            OpenPanel();
        if (receiveChoice == null)
        {
            bool receive = MessageBox.Show(this,
                "任何在线的 Heelo 用户都可以戳你。是否接收？\n\n选择「否」会开启免打扰；你仍然可以戳别人。",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Information, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
            ChangeQuiet(!receive);
        }
        WithSettingsErrors(delegate
        {
            relay.Start(HeeloPreferences.ReadRelayAddress(AppDomain.CurrentDomain.BaseDirectory));
        });
        bool showPet = true;
        WithSettingsErrors(delegate { showPet = HeeloPreferences.ShowDesktopPet(); });
        SetPetVisible(showPet);
    }

    private void SetPetVisible(bool visible)
    {
        if (visible && pet == null)
        {
            pet = new DesktopPet();
            pet.Poked += SendPoke;
        }
        if (pet != null)
            pet.Visible = visible;
        petMenu.Checked = visible;
    }

    private void OpenPanel()
    {
        if (exiting)
            return;
        if (!Visible)
            Show();
        if (WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Normal;
        Activate();
    }

    private void OpenSettings()
    {
        OpenPanel();
        if (!Enabled)
            return;
        using (var settings = new SettingsPanel(this))
            settings.ShowDialog(this);
    }

    internal void ChangeQuiet(bool quiet)
    {
        WithSettingsErrors(delegate
        {
            HeeloPreferences.SaveReceiveChoice(!quiet);
            receiveChoice = !quiet;
            if (quiet)
                effect.Stop();
            PublishSettings();
        });
    }

    internal bool StartsWithWindows()
    {
        bool enabled = false;
        WithSettingsErrors(delegate { enabled = HeeloPreferences.StartsWithWindows(Application.ExecutablePath); });
        return enabled;
    }

    internal bool SetStartup(bool enabled)
    {
        bool saved = false;
        WithSettingsErrors(delegate
        {
            HeeloPreferences.SetStartup(Application.ExecutablePath, enabled);
            saved = true;
        });
        return saved;
    }

    private void SetRelayStatus(string value)
    {
        if (!exiting)
        {
            relayStatus = value;
            PublishSettings();
        }
    }

    private void PublishSettings()
    {
        quietMenu.Checked = IsQuiet;
        tray.Text = "Heelo · " + (IsQuiet ? "免打扰" : (relayStatus == "已连接" ? "已连接" : "未连接"));
        if (SettingsChanged != null)
            SettingsChanged();
    }

    private async void SendPoke()
    {
        if (!exiting && !await relay.Send() && !exiting)
            Notify("未发送：联机服务未连接或暂时繁忙。");
    }

    private void Notify(string text)
    {
        tray.ShowBalloonTip(3000, Text, text, ToolTipIcon.Info);
    }

    private void Quit()
    {
        if (updateBusy)
        {
            Notify("正在检查或下载更新，请稍后退出。");
            return;
        }
        exiting = true;
        Close();
    }

    internal void ChangeHotkey(ShakeHotkey next)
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
            if (next.Enabled)
                selected = next;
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
        hotkeyStatus = shortcut + (error == AlreadyRegistered
            ? " 已被占用，请换一个组合。"
            : " 无法注册：" + new Win32Exception(error).Message) + "\n" + ActiveStatus();
        PublishSettings();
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
        hotkeyStatus = ActiveStatus();
        PublishSettings();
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
        hotkeyStatus = "无法读取或保存设置：" + error.Message + "\n" + ActiveStatus();
        Notify("无法读取或保存设置：" + error.Message);
        PublishSettings();
    }

    private void Play()
    {
        if (IsQuiet || exiting)
            return;
        try
        {
            effect.Start();
            if (pet != null)
                pet.Bounce(ShakeEffect.DurationMs);
        }
        catch (Win32Exception error) { PlaybackError(error); }
        catch (InvalidOperationException error) { PlaybackError(error); }
    }

    private void PlaybackError(Exception error)
    {
        Notify("无法播放桌面震动：" + error.Message);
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
            }, delegate(Guid id) { Quit(); });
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
        if (exiting || args.CloseReason != CloseReason.UserClosing)
            return;
        args.Cancel = true;
        Hide();
        if (!hintSeen)
        {
            hintSeen = true;
            Notify("已收起到系统托盘，快捷键仍然有效。要关闭程序，请在托盘菜单中选择「退出」。");
            WithSettingsErrors(HeeloPreferences.MarkTrayHintSeen);
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs args)
    {
        exiting = true;
        base.OnFormClosed(args);
        Application.ExitThread();
    }

    protected override void WndProc(ref Message message)
    {
        const int WmHotkey = 0x0312;
        if (message.Msg == WmHotkey && activeId != 0 && message.WParam.ToInt32() == activeId)
        {
            if (active.Matches(message.LParam))
                SendPoke();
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
                exiting = true;
                showTimer.Dispose();
                relay.Dispose();
                effect.Dispose();
                if (pet != null)
                    pet.Dispose();
                tray.Visible = false;
                tray.Dispose();
                trayMenu.Dispose();
                var appIcon = Icon;
                Icon = null;
                appIcon.Dispose();
                if (IsHandleCreated)
                    ReleaseHotkey(activeId);
            }
        }
        finally
        {
            base.Dispose(disposing);
        }
    }

    internal static Button ButtonAt(string text, int x, int y, int width, int height, int index)
    {
        return new Button { Text = text, Bounds = new Rectangle(x, y, width, height),
            TabIndex = index, UseVisualStyleBackColor = true };
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
}
