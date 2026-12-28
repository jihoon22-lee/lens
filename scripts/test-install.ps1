# Use only the separate --qa installer produced by scripts/package.py.
param([Parameter(Mandatory=$true)][string]$Setup,[string]$VerifyChrome,[string]$PreviousSetup)
$ErrorActionPreference = 'Stop'
$Setup = (Resolve-Path -LiteralPath $Setup).Path
if ((Split-Path (Split-Path $Setup) -Leaf) -ne 'qa-installer') { throw 'Expected qa-installer directory' }
if ($PreviousSetup) {
    $PreviousSetup = (Resolve-Path -LiteralPath $PreviousSetup).Path
    if ((Split-Path (Split-Path $PreviousSetup) -Leaf) -ne 'qa-installer') { throw 'Expected a previous QA build' }
}
$Root = Join-Path $env:LOCALAPPDATA 'Programs\LensWidgets-QA'
$Data = Join-Path $env:LOCALAPPDATA 'LensWidgets-QA'
$HostKey = 'HKCU:\Software\Google\Chrome\NativeMessagingHosts\io.github.lens.widgets_qa'
$EdgeHostKey = 'HKCU:\Software\Microsoft\Edge\NativeMessagingHosts\io.github.lens.widgets_qa'
$InstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\LensWidgets-QA'
$StartLink = Join-Path ([Environment]::GetFolderPath('Programs')) 'Lens-QA.lnk'
foreach ($p in @($Root, $HostKey, $EdgeHostKey, $InstallKey, $StartLink, $Data)) {
    if (Test-Path -LiteralPath $p) { throw "Expected a clean QA target at $p" }
}
function Invoke-LensSetup([string]$Path, [switch]$ExpectFailure) {
    $proc = Start-Process -FilePath $Path -ArgumentList '/S' -PassThru
    if (!$proc.WaitForExit(90000)) { throw 'Installer timed out' }
    if ($ExpectFailure) {
        if ($proc.ExitCode -eq 0) { throw 'Setup unexpectedly succeeded with an unreadable prior manifest' }
        return
    }
    if ($proc.ExitCode -ne 0) { throw "Exit $($proc.ExitCode)" }
}
function Assert-LensPayload {
    if ((Get-Item -LiteralPath $HostKey).GetValue('') -ne "$Root\app\host.json") { throw 'Registry path' }
    if ((Get-Item -LiteralPath $EdgeHostKey).GetValue('') -ne "$Root\app\host.json") { throw 'Edge registry path' }
    if (!(Test-Path -LiteralPath $StartLink)) { throw 'Shortcut missing' }
    $Native = Get-Content "$Root\app\host.json" -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($Native.name -ne 'io.github.lens.widgets_qa') { throw 'Incorrect QA host' }
    $Build = Get-Content "$Root\app\BUILD.json" -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($prop in $Build.files.PSObject.Properties) {
        if ((Get-FileHash -LiteralPath (Join-Path "$Root\app" $prop.Name)).Hash -ne $prop.Value) { throw "Hash mismatch $($prop.Name)" }
    }
    Write-Output "Verified $($Build.files.PSObject.Properties.Name.Count) files for $($Build.source)"
}
if ($PreviousSetup) {
    Invoke-LensSetup $PreviousSetup
    Assert-LensPayload
    $prior = (Get-Content "$Root\app\BUILD.json" -Raw -Encoding UTF8 | ConvertFrom-Json).source
    Set-Content "$Root\app\upgrade-user-file.txt" 'keep across upgrade' -Encoding UTF8
}
Invoke-LensSetup $Setup
Assert-LensPayload
if ($PreviousSetup) {
    $current = (Get-Content "$Root\app\BUILD.json" -Raw -Encoding UTF8 | ConvertFrom-Json).source
    if ($current -eq $prior) { throw 'Expected a different commit' }
    $old = @(Get-ChildItem $Root -Directory -Filter 'preserved-*')
    if ($old.Count -ne 1 -or (Get-Content (Join-Path $old[0].FullName 'upgrade-user-file.txt')) -ne 'keep across upgrade') { throw 'Upgrade lost user file' }
    Remove-Item -LiteralPath (Join-Path $old[0].FullName 'upgrade-user-file.txt')
    [IO.Directory]::Delete($old[0].FullName)
}
if ($VerifyChrome) {
    $env:LENS_QA_VERIFY = (Resolve-Path -LiteralPath $VerifyChrome).Path
    try {
        npm.cmd test --prefix web -- tests/extension.spec.ts
        if ($LASTEXITCODE -ne 0) { throw 'Windows Chrome import failed' }
    } finally { Remove-Item Env:LENS_QA_VERIFY }
    if (!(Test-Path -LiteralPath "$Data\board.sqlite")) { throw 'Chrome widget was not saved' }
}
# Fail before the switch. The current application, links, registration and
# user data must survive; a subsequent installation must not see stale staging.
$locked = [System.IO.File]::Open("$Root\app\BUILD.json", 'Open', 'Read', 'None')
try { Invoke-LensSetup $Setup -ExpectFailure }
finally { $locked.Dispose() }
if (Test-Path "$Root\incoming") { throw 'Failed update left staged files' }
Assert-LensPayload
Write-Output 'PASS: refused an unreadable prior manifest without replacing files'
$marker = Join-Path $Root 'keep-user-file.txt'
Set-Content -LiteralPath $marker -Value 'not part of the package' -Encoding UTF8
$inside = Join-Path $Root 'app\keep-user-file.txt'
Set-Content -LiteralPath $inside -Value 'additional file' -Encoding UTF8
Set-Content -LiteralPath "$Root\app\LICENSE" -Value 'user modification' -Encoding UTF8
Invoke-LensSetup $Setup
Assert-LensPayload
$preserved = @(Get-ChildItem $Root -Directory -Filter 'preserved-*')
if ($preserved.Count -ne 1) { throw 'Expected a single folder containing the user files' }
$extra = Join-Path $preserved[0].FullName 'keep-user-file.txt'
$modified = Join-Path $preserved[0].FullName 'LICENSE'
if ((Get-Content -LiteralPath $extra) -ne 'additional file' -or (Get-Content -LiteralPath $modified) -ne 'user modification') {
    throw 'Changed or unexpected files were lost'
}
Set-Content -LiteralPath $inside -Value 'keep on removal' -Encoding UTF8
New-ItemProperty -LiteralPath $InstallKey -Name 'TestUnrelated' -Value 'preserve' -PropertyType String | Out-Null
Invoke-LensSetup "$Root\uninstall.exe"
for ($i=0;$i -lt 120 -and (Test-Path -LiteralPath "$Root\uninstall.exe");$i++) { Start-Sleep -Milliseconds 250 }
if ((Get-Content -LiteralPath $inside) -ne 'keep on removal') { throw 'Removal lost user file' }
Remove-Item -LiteralPath $inside
[IO.Directory]::Delete("$Root\app")
Remove-Item -LiteralPath $extra,$modified
[IO.Directory]::Delete($preserved[0].FullName)
if ((Get-Item -LiteralPath $InstallKey).GetValue('TestUnrelated') -ne 'preserve') { throw 'Unrelated registration was lost' }
Remove-ItemProperty -LiteralPath $InstallKey -Name 'TestUnrelated'
$key = Get-Item -LiteralPath $InstallKey
if ($key.ValueCount -or $key.SubKeyCount) { throw 'Leftover uninstall registration' }
Remove-Item -LiteralPath $InstallKey
foreach ($p in @("$Root\app","$Root\old","$Root\uninstall.exe",$HostKey,$EdgeHostKey,$InstallKey,$StartLink)) {
    if (Test-Path -LiteralPath $p) { throw "Not removed $p" }
}
if ((Get-Content -LiteralPath $marker) -ne 'not part of the package') { throw 'Unexpected user file change' }
if ($VerifyChrome) {
    if (!(Test-Path -LiteralPath "$Data\board.sqlite")) { throw 'Saved data was removed' }
    # This path was verified absent before the isolated QA import.
    Remove-Item -LiteralPath $Data -Recurse -Force
}
Remove-Item -LiteralPath $marker
[IO.Directory]::Delete($Root)
Write-Output "PASS: clean install, reinstall, uninstall and preservation"
