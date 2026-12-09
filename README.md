# Heelo · 桌面震一下

1. 双击桌面上的 **Heelo** 快捷方式打开控制面板，点 **戳一戳**。所有显示器会同步轻晃约半秒，按 **Esc** 可提前停止。
2. 在 **全局快捷键** 中选好组合键和主键，再点 **保存**。即使正在使用别的软件，或面板已最小化，也可以用这个组合触发。若组合已被占用，请换一个；原有快捷键仍然有效。
3. 快捷键默认关闭。点 **停用** 可清除已保存的组合。关闭面板会结束程序并释放快捷键；下次打开会恢复已保存的设置。工具不随系统启动。

效果使用触发时的屏幕画面，不会移动真实窗口、桌面图标或鼠标，也不会保存或上传截图。重复触发不会叠加动画。动画期间覆盖层会拦住鼠标点击，但不会抢走键盘焦点，因此当前应用也可能收到 **Esc**。Windows 安全桌面和受保护的视频内容不保证出现在画面中。

## 构建和安装

在 Windows 10 或 11 的 PowerShell 中运行：

```powershell
.\build.ps1 -InstallShortcut
```

使用 Windows 自带的 .NET Framework 编译器，无需管理员权限或额外软件包。省略 `-InstallShortcut` 可只在 `build` 目录生成主程序和更新组件。双击 `DesktopShake.exe` 可打开 Heelo。使用 `-InstallShortcut` 时，如果旧的 **Desktop Shake** 快捷方式指向此安装，会将其改名为 **Heelo**；不会覆盖其他同名条目。若移动了工具目录，先删除旧快捷方式，再运行上面的命令。

## 在线更新

面板底部的 **检查更新** 不会在后台自动运行。发现新版本后会先询问，确认后才下载、核验并重启；原有快捷键设置不变。没有配置发布源时，按钮会显示提示并且不会联网。

分发时将 `DesktopShake.exe` 和 `DesktopShake.Update.exe` 放在同一个用户可写的目录。更新只替换主程序；更新组件和配置可随初始安装包分发，如需更新这两者则重新分发安装包。

从 GitHub Releases 下载时，请选择 `Heelo-版本号-windows.zip`（旧版本使用 `DesktopShake-版本号-windows.zip`），完整解压后运行 `DesktopShake.exe`。内部文件保留旧名称，以便原有安装继续自更新。单独的 EXE 是给更新器下载的，不是完整安装包。

### 发布到 GitHub Releases

1. 提高 `OnlineUpdate.CurrentVersion` 后运行 `.\build.ps1`。
2. 运行 `.\package-release.ps1 -Repository owner/desktop-shake`。仅首次发布时加 `-InitializeSigningKey`：签名私钥保存在当前 Windows 用户的密钥容器里，不进入安装包或 Git 仓库。后续版本必须使用同一把钥匙；更换 Windows 用户或丢失私钥时，须通过可信渠道重新分发带新公钥的安装包。
3. 使用脚本输出的 `v版本号` 创建公开 Release，把 `DesktopShake.exe`、`release.txt` 和 Windows ZIP 一起上传，再发布为最新版本。不向仓库提交 `build` 目录。

### 配置发布源

1. 发布者保存一把至少 2048 位的 RSA 签名私钥，不要随程序发布。将以下三行写入程序旁边的 `DesktopShake.update.config`：发布清单的 HTTPS 地址、RSA 公钥模数的 Base64、公钥指数的 Base64。GitHub Releases 可使用 `https://github.com/OWNER/REPO/releases/latest/download/release.txt` 作为清单地址。配置只能从可信渠道交付，不要用在线下载的配置替换本地公钥。
2. 发布新版本时先提高 `OnlineUpdate.CurrentVersion` 并重新构建。把产物 `DesktopShake.exe` 发布到 HTTPS 地址，然后用下面的 PowerShell 示例生成 `release.txt`。`$rsa` 是已安全载入私钥的 `RSACryptoServiceProvider`；配置的两行公钥数据可用 `$rsa.ExportParameters($false)` 的 `Modulus` 和 `Exponent` 分别做 `[Convert]::ToBase64String(...)` 得到。

   ```powershell
   $exe = '.\build\DesktopShake.exe'
   $url = 'https://github.com/OWNER/REPO/releases/download/TAG/DesktopShake.exe'
   $version = (Get-Item -LiteralPath $exe).VersionInfo.FileVersion
   $hash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
   $body = @('DesktopShake/v1', $version, $url, $hash) -join "`n"
   $signature = $rsa.SignData([Text.Encoding]::UTF8.GetBytes($body), 'SHA256')
   $text = $body + "`n" + [Convert]::ToBase64String($signature) + "`n"
   [IO.File]::WriteAllText((Join-Path $PWD.Path 'release.txt'), $text, (New-Object Text.UTF8Encoding($false)))
   ```

3. 发布 `release.txt` 到配置中的清单地址，确认两个地址都能直接下载文件。客户端只安装比本机更新、签名和文件哈希均通过验证的版本。

卸载时可以先在面板中点 **停用** 清除已保存的组合，再关闭面板，删除 **Heelo** 快捷方式和两个可执行文件；如已配置更新源，一并删除 `DesktopShake.update.config`。
