[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9_.-]+$')]
    [string]$Repository,
    [switch]$InitializeSigningKey
)

$ErrorActionPreference = 'Stop'
$build = Join-Path $PSScriptRoot 'build'
$exe = Join-Path $build 'DesktopShake.exe'
$installer = Join-Path $build 'DesktopShake.Update.exe'
$version = (Get-Item -LiteralPath $exe).VersionInfo.FileVersion
if ($version -notmatch '^\d+\.\d+\.\d+\.\d+$') {
    throw 'Build DesktopShake.exe with a four-part file version before packaging.'
}
if (-not (Test-Path -LiteralPath $installer -PathType Leaf)) {
    throw "The update installer was not found: $installer"
}

$key = New-Object Security.Cryptography.CspParameters 24
$key.KeyContainerName = 'DesktopShake.Release.' + $Repository.ToLowerInvariant().Replace('/', '.')
$key.KeyNumber = [int][Security.Cryptography.KeyNumber]::Signature
$key.Flags = if ($InitializeSigningKey) {
    [Security.Cryptography.CspProviderFlags]::UseNonExportableKey
} else {
    [Security.Cryptography.CspProviderFlags]::UseExistingKey
}
$rsa = New-Object Security.Cryptography.RSACryptoServiceProvider 3072, $key
try {
    $rsa.PersistKeyInCsp = $true
    $baseUrl = "https://github.com/$Repository/releases"
    $hash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
    $body = @('DesktopShake/v1', $version, "$baseUrl/download/v$version/DesktopShake.exe", $hash) -join "`n"
    $signature = $rsa.SignData([Text.Encoding]::UTF8.GetBytes($body), 'SHA256')
    $publicKey = $rsa.ExportParameters($false)

    $output = Join-Path $build "release\$version"
    New-Item -ItemType Directory -Force -Path $output | Out-Null
    $config = Join-Path $output 'DesktopShake.update.config'
    $manifest = Join-Path $output 'release.txt'
    $archive = Join-Path $output "DesktopShake-$version-windows.zip"
    [IO.File]::WriteAllLines($config, [string[]]@(
        "$baseUrl/latest/download/release.txt"
        [Convert]::ToBase64String($publicKey.Modulus)
        [Convert]::ToBase64String($publicKey.Exponent)
    ))
    [IO.File]::WriteAllText($manifest, $body + "`n" + [Convert]::ToBase64String($signature) + "`n")
    Compress-Archive -LiteralPath $exe, $installer, $config -DestinationPath $archive -Force

    Write-Output "Tag: v$version"
    Write-Output "Upload to GitHub Releases: $exe, $manifest, $archive"
    Write-Output "Local client config: $config"
} finally {
    $rsa.Dispose()
}
