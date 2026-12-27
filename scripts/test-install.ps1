# Use only the separate --qa installer produced by scripts/package.py.
param([Parameter(Mandatory=$true)][string]$Setup,[string]$VerifyChrome)
$ErrorActionPreference = 'Stop'
$Setup = (Resolve-Path -LiteralPath $Setup).Path
if ((Split-Path (Split-Path $Setup) -Leaf) -ne 'qa-installer') { throw 'Expected qa-installer directory' }
$Root = Join-Path $env:LOCALAPPDATA 'Programs\LensWidgets-QA'
$Data = Join-Path $env:LOCALAPPDATA 'LensWidgets-QA'
$HostKey = 'HKCU:\Software\Google\Chrome\NativeMessagingHosts\io.github.lens.widgets_qa'
$InstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\LensWidgets-QA'
$StartLink = Join-Path ([Environment]::GetFolderPath('Programs')) 'Lens-QA.lnk'
foreach ($p in @($Root, $HostKey, $InstallKey, $StartLink, $Data)) {
    if (Test-Path -LiteralPath $p) { throw "Expected a clean QA target at $p" }
}
function Invoke-LensSetup([string]$Path) {
    $proc = Start-Process -FilePath $Path -ArgumentList '/S' -PassThru
    if (!$proc.WaitForExit(90000)) { throw 'Installer timed out' }
    if ($proc.ExitCode -ne 0) { throw "Exit $($proc.ExitCode)" }
}
function Assert-LensPayload {
    if ((Get-Item -LiteralPath $HostKey).GetValue('') -ne "$Root\app\host.json") { throw 'Registry path' }
    if (!(Test-Path -LiteralPath $StartLink)) { throw 'Shortcut missing' }
    $Native = Get-Content "$Root\app\host.json" -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($Native.name -ne 'io.github.lens.widgets_qa') { throw 'Incorrect QA host' }
    $Build = Get-Content "$Root\app\BUILD.json" -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($prop in $Build.files.PSObject.Properties) {
        if ((Get-FileHash -LiteralPath (Join-Path "$Root\app" $prop.Name)).Hash -ne $prop.Value) { throw "Hash mismatch $($prop.Name)" }
    }
    Write-Output "Verified $($Build.files.PSObject.Properties.Name.Count) files for $($Build.source)"
}
Invoke-LensSetup $Setup
Assert-LensPayload
if ($VerifyChrome) {
    $env:LENS_QA_VERIFY = (Resolve-Path -LiteralPath $VerifyChrome).Path
    try {
        npm.cmd test --prefix web -- tests/extension.spec.ts
        if ($LASTEXITCODE -ne 0) { throw 'Windows Chrome import failed' }
    } finally { Remove-Item Env:LENS_QA_VERIFY }
    if (!(Test-Path -LiteralPath "$Data\board.sqlite")) { throw 'Chrome widget was not saved' }
}
$marker = Join-Path $Root 'keep-user-file.txt'
Set-Content -LiteralPath $marker -Value 'not part of the package' -Encoding UTF8
Invoke-LensSetup $Setup
Assert-LensPayload
Invoke-LensSetup "$Root\uninstall.exe"
for ($i=0;$i -lt 120 -and (Test-Path -LiteralPath "$Root\uninstall.exe");$i++) { Start-Sleep -Milliseconds 250 }
foreach ($p in @("$Root\app","$Root\old","$Root\uninstall.exe",$HostKey,$InstallKey,$StartLink)) {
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
