# Looks for this PC's own private values in the tracked files and in every commit.
# The values are read while it runs and are never written here or printed.
# Exit code 0: nothing found.  Run it before committing or pushing.
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot)

$values = [ordered]@{}
function Add-Value($kind, $value) {
    $v = "$value".Trim().TrimEnd('.')
    # Very short or generic values would match ordinary words.
    if ($v.Length -lt 6 -or $v -match '^(Default string|To be filled|None|unknown|localhost|System Serial)') { return }
    $values[$v] = $kind
}

$tailscale = "$env:ProgramFiles\Tailscale\tailscale.exe"
if (Test-Path $tailscale) {
    # The output is UTF-8. Read any other way, a device name in Korean breaks the JSON, and the error
    # would print the whole status, so neither the text nor the parser's message is ever shown.
    [Console]::OutputEncoding = [Text.Encoding]::UTF8
    try { $status = & $tailscale status --json | Out-String | ConvertFrom-Json }
    catch { 'could not read the Tailscale status; nothing was checked'; exit 2 }
    $nodes = @($status.Self) + @($status.Peer.PSObject.Properties.Value)
    foreach ($n in $nodes) {
        foreach ($ip in $n.TailscaleIPs) { Add-Value 'Tailscale address' $ip }
        Add-Value 'device name' $n.HostName
        Add-Value 'MagicDNS name' $n.DNSName
        if ($n.DNSName) { Add-Value 'device name' ($n.DNSName -split '\.')[0] }
    }
    Add-Value 'tailnet name' $status.MagicDNSSuffix
}
Add-Value 'device name' $env:COMPUTERNAME
Add-Value 'user folder' $env:USERPROFILE
Add-Value 'user folder' ($env:USERPROFILE -replace '\\', '/')
Add-Value 'email' (git config --global user.email)
Add-Value 'hardware serial' (Get-CimInstance Win32_BIOS).SerialNumber
Add-Value 'hardware serial' (Get-CimInstance Win32_BaseBoard).SerialNumber
Add-Value 'hardware id' (Get-CimInstance Win32_ComputerSystemProduct).UUID
Get-CimInstance Win32_DiskDrive | ForEach-Object { Add-Value 'hardware serial' $_.SerialNumber }
Get-CimInstance Win32_NetworkAdapterConfiguration | ForEach-Object { Add-Value 'network card address' $_.MACAddress }

$patterns = [ordered]@{
    'private key or certificate' = 'BEGIN [A-Z ]*(PRIVATE KEY|CERTIFICATE)'
    'token'                      = '(tskey-|ghp_|gho_|github_pat_|sk-ant-)[A-Za-z0-9_-]{8,}'
    'personal mail address'      = '[A-Za-z0-9._%+-]+@(gmail|naver|daum|kakao|outlook|hotmail)\.com'
    'saved secret'               = '"(salt|password)"\s*:\s*"[^"]{8,}"'
}

# Every commit with its authors, message and changes, then the files as they are now.
$history = git log --all -p --no-color --pretty=format:'commit %H %ae %ce%n%B' | Out-String
$files = (git ls-files | ForEach-Object { Get-Content -LiteralPath $_ -Raw -Encoding UTF8 }) -join "`n"
$where = @{ 'history' = $history; 'tracked files' = $files }

$found = 0
foreach ($place in $where.Keys) {
    foreach ($v in $values.Keys) {
        if ($where[$place].IndexOf($v, [StringComparison]::OrdinalIgnoreCase) -ge 0) { "FOUND in ${place}: $($values[$v])"; $found++ }
    }
    foreach ($p in $patterns.Keys) {
        if ($where[$place] -match $patterns[$p]) { "FOUND in ${place}: $p"; $found++ }
    }
}
"checked $($values.Count) values of this PC and $($patterns.Count) patterns; $found found"
exit [int]($found -gt 0)
