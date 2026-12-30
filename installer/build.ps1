# Publishes the launcher and compiles the installer into ..\publish. Installs nothing.
# -TestEdition usbip-1 makes a test build with the parts still being tried; an ordinary build has none of them.
param([ValidatePattern('^[a-z0-9]+(-[a-z0-9]+)*$')][string]$TestEdition)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe", "$env:ProgramFiles\Inno Setup 7\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 7 is not installed: winget install --id JRSoftware.InnoSetup.7 --exact' }
$test = @()
if ($TestEdition) {
    $test = @("-p:TestEdition=$TestEdition")
    if (Get-ChildItem "$root\publish" -Filter "*-Test-$TestEdition-*.exe" -ErrorAction SilentlyContinue) {
        throw "There is already a test build '$TestEdition' in publish. Use another number."
    }
}
& "$env:ProgramFiles\dotnet\dotnet.exe" publish "$root\App" -c Release -r win-x64 --self-contained `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "$root\publish" -v q @test
if ($LASTEXITCODE -ne 0) { throw 'publish failed' }
& "$root\tools\make-notices.ps1"
& $iscc "$PSScriptRoot\RemoteLauncher.iss"
if ($LASTEXITCODE -ne 0) { throw 'ISCC failed' }
