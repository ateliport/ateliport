# Writes publish\THIRD-PARTY-NOTICES.txt from the licence files of what the published launcher really holds.
# Versions come from the publish's own dependency list; a part whose licence file is missing stops the build.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$deps = Get-Content "$root\App\obj\Release\net10.0-windows\win-x64\RemoteLauncher.deps.json" -Raw -Encoding UTF8
$packages = "$env:USERPROFILE\.nuget\packages"

function Get-Version([string]$name) {
    $found = [regex]::Match($deps, '"(?:runtimepack\.)?' + [regex]::Escape($name) + '/([0-9][^"]*)"')
    if (-not $found.Success) { throw "$name is not in the dependency list" }
    $found.Groups[1].Value
}
function Get-Licence([string]$path) {
    if (-not (Test-Path $path)) { throw "licence file missing: $path" }
    (Get-Content $path -Raw -Encoding UTF8).TrimEnd()
}

$net = Get-Version 'Microsoft.NETCore.App.Runtime.win-x64'
$desktop = Get-Version 'Microsoft.WindowsDesktop.App.Runtime.win-x64'
$service = Get-Version 'System.ServiceProcess.ServiceController'
$netFolder = "$packages\microsoft.netcore.app.runtime.win-x64\$net"
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 7", "$env:ProgramFiles\Inno Setup 7") |
    Where-Object { Test-Path "$_\license.txt" } | Select-Object -First 1
$line = "`r`n" + ('=' * 72) + "`r`n"

$parts = @(
    ([string](Get-Content "$PSScriptRoot\notices-head.txt" -Raw -Encoding UTF8)).TrimEnd().
        Replace('{net}', $net).Replace('{desktop}', $desktop).Replace('{service}', $service)
    "Ateliport (MIT)`r`n`r`n" + (Get-Licence "$root\LICENSE")
    ".NET Runtime $net (MIT)`r`n`r`n" + (Get-Licence "$netFolder\LICENSE.TXT")
    ".NET Windows Desktop Runtime $desktop (WPF, Windows Forms) (MIT)`r`n`r`n" + (Get-Licence "$packages\microsoft.windowsdesktop.app.runtime.win-x64\$desktop\LICENSE")
    "System.ServiceProcess.ServiceController $service (MIT, the same text as the .NET Runtime above)"
    "Notices of the .NET Runtime for what it includes`r`n`r`n" + (Get-Licence "$netFolder\THIRD-PARTY-NOTICES.TXT")
    "Notices of System.ServiceProcess.ServiceController`r`n`r`n" + (Get-Licence "$packages\system.serviceprocess.servicecontroller\$service\THIRD-PARTY-NOTICES.TXT")
    "Pretendard (SIL Open Font License 1.1)`r`n`r`n" + (Get-Licence "$root\App\Fonts\Pretendard-LICENSE.txt")
    "Inno Setup (the installer and uninstaller)`r`n`r`n" + (Get-Licence "$iscc\license.txt")
)
New-Item -ItemType Directory -Force "$root\publish" | Out-Null
[IO.File]::WriteAllText("$root\publish\THIRD-PARTY-NOTICES.txt", ($parts -join $line) + "`r`n", (New-Object Text.UTF8Encoding $true))
