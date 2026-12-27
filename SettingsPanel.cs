using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed class SettingsPanel : Form
{
    private readonly ShakePanel owner;
    private readonly ComboBox modifierBox = Choice("组合键", 24, 53, 160, 0);
    private readonly ComboBox keyBox = Choice("主键", 192, 53, 64, 1);
    private readonly CheckBox quiet;
    private readonly CheckBox startup;
    private readonly Label hotkeyStatus;
    private readonly Label relayStatus;
    private bool syncing;

    internal SettingsPanel(ShakePanel owner)
    {
        this.owner = owner;
        Text = "Heelo 设置";
        Icon = owner.Icon;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(454, 288);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        Font = SystemFonts.MessageBoxFont;

        modifierBox.Items.AddRange(ShakeHotkey.ModifierLabels);
        keyBox.FormattingEnabled = true;
        keyBox.Format += delegate(object sender, ListControlConvertEventArgs args)
        {
            args.Value = ShakeHotkey.DisplayKey((Keys)args.ListItem);
        };
        for (Keys key = Keys.A; key <= Keys.Z; key++) keyBox.Items.Add(key);
        for (Keys key = Keys.D0; key <= Keys.D9; key++) keyBox.Items.Add(key);
        for (Keys key = Keys.F1; key <= Keys.F11; key++) keyBox.Items.Add(key);
        modifierBox.SelectedIndex = Array.IndexOf(ShakeHotkey.ModifierOptions, owner.SelectedHotkey.Modifiers);
        keyBox.SelectedItem = owner.SelectedHotkey.Key;
        var save = ShakePanel.ButtonAt("保存", 268, 51, 78, 28, 2);
        var disable = ShakePanel.ButtonAt("停用", 352, 51, 78, 28, 3);
        save.Click += delegate
        {
            owner.ChangeHotkey(new ShakeHotkey(ShakeHotkey.ModifierOptions[modifierBox.SelectedIndex],
                (Keys)keyBox.SelectedItem));
        };
        disable.Click += delegate { owner.ChangeHotkey(default(ShakeHotkey)); };

        hotkeyStatus = LabelAt("", 24, 86, 424, 45);
        quiet = new CheckBox { Text = "免打扰（不接收，但仍可发送）", Bounds = new Rectangle(24, 140, 406, 26),
            TabIndex = 4 };
        quiet.CheckedChanged += delegate
        {
            if (!syncing)
            {
                owner.ChangeQuiet(quiet.Checked);
                RefreshStatus();
            }
        };
        startup = new CheckBox { Text = "开机启动并收起到系统托盘", Bounds = new Rectangle(24, 173, 406, 26),
            TabIndex = 5, Checked = owner.StartsWithWindows() };
        startup.CheckedChanged += delegate
        {
            if (!syncing && !owner.SetStartup(startup.Checked))
            {
                syncing = true;
                startup.Checked = !startup.Checked;
                syncing = false;
            }
        };
        relayStatus = LabelAt("", 24, 214, 406, 34);
        var version = LabelAt("当前版本 " + OnlineUpdate.CurrentVersion, 24, 256, 406, 24);
        Controls.AddRange(new Control[] { LabelAt("全局快捷键", 24, 22, 406, 26), modifierBox, keyBox,
            save, disable, hotkeyStatus, quiet, startup, relayStatus, version });
        RefreshStatus();
        owner.SettingsChanged += RefreshStatus;
    }

    private void RefreshStatus()
    {
        hotkeyStatus.Text = owner.HotkeyStatus;
        relayStatus.Text = "联机：" + owner.RelayStatus;
        syncing = true;
        quiet.Checked = owner.IsQuiet;
        syncing = false;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            owner.SettingsChanged -= RefreshStatus;
        base.Dispose(disposing);
    }

    private static Label LabelAt(string text, int x, int y, int width, int height)
    {
        return new Label { Text = text, Bounds = new Rectangle(x, y, width, height), AutoEllipsis = true };
    }

    private static ComboBox Choice(string name, int x, int y, int width, int index)
    {
        return new ComboBox { AccessibleName = name, Location = new Point(x, y), Width = width,
            DropDownStyle = ComboBoxStyle.DropDownList, TabIndex = index };
    }
}
