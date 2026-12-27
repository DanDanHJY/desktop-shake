[CmdletBinding()]
param([switch]$InstallShortcut)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw 'The Windows .NET Framework C# compiler was not found.'
}

$outputDirectory = Join-Path $root 'build'
$exe = Join-Path $outputDirectory 'DesktopShake.exe'
$installer = Join-Path $outputDirectory 'DesktopShake.Update.exe'
New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null
& $compiler /nologo /target:winexe /optimize+ /warnaserror+ /codepage:65001 `
    /reference:System.Drawing.dll /reference:System.Windows.Forms.dll `
    "/win32manifest:$(Join-Path $root 'DesktopShake.manifest')" "/out:$exe" `
    "/win32icon:$(Join-Path $root 'assets\Heelo.ico')" `
    "/resource:$(Join-Path $root 'assets\desktop-pet.png'),Heelo.DesktopPet.png" `
    (Join-Path $root 'DesktopPet.cs') `
    (Join-Path $root 'DesktopShake.cs') (Join-Path $root 'ScreenFrame.cs') `
    (Join-Path $root 'ShakePanel.cs') (Join-Path $root 'ShakeHotkey.cs') (Join-Path $root 'OnlineUpdate.cs') `
    (Join-Path $root 'SettingsPanel.cs') (Join-Path $root 'HeeloPreferences.cs') (Join-Path $root 'PokeClient.cs')
if ($LASTEXITCODE -ne 0) {
    throw "Heelo build failed (exit code $LASTEXITCODE)."
}
& $compiler /nologo /target:winexe /optimize+ /warnaserror+ /codepage:65001 `
    /reference:System.Windows.Forms.dll "/out:$installer" `
    (Join-Path $root 'UpdateInstaller.cs') (Join-Path $root 'OnlineUpdate.cs')
if ($LASTEXITCODE -ne 0) {
    throw "Heelo updater build failed (exit code $LASTEXITCODE)."
}
Write-Output "Built: $exe"
Write-Output "Built: $installer"

if ($InstallShortcut) {
    $desktop = [Environment]::GetFolderPath([Environment+SpecialFolder]::DesktopDirectory)
    if (-not $desktop -or -not (Test-Path -LiteralPath $desktop -PathType Container)) {
        throw 'The current user desktop directory is unavailable.'
    }

    $linkPath = Join-Path $desktop 'Heelo.lnk'
    $shell = New-Object -ComObject WScript.Shell
    if (Test-Path -LiteralPath $linkPath) {
        if (-not (Test-Path -LiteralPath $linkPath -PathType Leaf)) {
            throw "A directory already exists at the shortcut path; it was not changed: $linkPath"
        }
        $existing = $shell.CreateShortcut($linkPath)
        if ($existing.TargetPath -ne $exe -or $existing.Arguments) {
            throw "An unrelated shortcut already exists and was not changed: $linkPath"
        }
        Write-Output "Shortcut already installed: $linkPath"
        return
    }

    $legacyPath = Join-Path $desktop 'Desktop Shake.lnk'
    if (Test-Path -LiteralPath $legacyPath -PathType Leaf) {
        $legacy = $shell.CreateShortcut($legacyPath)
        if ($legacy.TargetPath -eq $exe -and -not $legacy.Arguments) {
            [IO.File]::Move($legacyPath, $linkPath)
            $renamed = $shell.CreateShortcut($linkPath)
            $renamed.Description = 'Open the Heelo control panel.'
            $renamed.Save()
            Write-Output "Renamed shortcut: $linkPath"
            return
        }
    }

    $shortcut = $shell.CreateShortcut($linkPath)
    $shortcut.TargetPath = $exe
    $shortcut.WorkingDirectory = $outputDirectory
    $shortcut.Description = 'Open the Heelo control panel.'
    $shortcut.Save()
    Write-Output "Installed: $linkPath"
}
