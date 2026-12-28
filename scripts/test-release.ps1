# Manual verification of a published tag on a fresh GitHub-hosted Windows runner.
$ErrorActionPreference = 'Stop'
[xml]$props = Get-Content (Join-Path $PSScriptRoot '..\Directory.Build.props') -Raw
$version = $props.Project.PropertyGroup.Version.Trim()
$tag = "v$version"
if ($env:LENS_RUNNER -ne 'github-hosted' -or $env:GITHUB_REF -ne "refs/tags/$tag" -or
    $env:CHECKSUMS_SHA256 -notmatch '^[0-9a-f]{64}$') { throw 'Missing release verification inputs' }
$root = Join-Path $env:LOCALAPPDATA 'Programs\LensWidgets'
$hostKey = 'HKCU:\Software\Google\Chrome\NativeMessagingHosts\io.github.lens.widgets'
$edgeHostKey = 'HKCU:\Software\Microsoft\Edge\NativeMessagingHosts\io.github.lens.widgets'
$uninstall = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\LensWidgets'
foreach ($path in @($root, $hostKey, $edgeHostKey, $uninstall, "$env:LOCALAPPDATA\LensWidgets")) {
    if (Test-Path -LiteralPath $path) { throw "Expected a clean installation target at $path" }
}
$dir = (New-Item -ItemType Directory -Path (Join-Path $env:RUNNER_TEMP ([guid]::NewGuid().ToString('N')))).FullName
$base = "https://github.com/jihoon22-lee/lens/releases/download/$tag"
$setup = "lens-$tag-win-x64-setup.exe"
$zip = "lens-$tag-chrome.zip"
function Get-VerifiedAsset([string]$name, [string]$expected) {
    $path = Join-Path $dir $name
    curl.exe -fsSL --retry 3 --output $path "$base/$name"
    if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath $path).Hash -ne $expected) { throw "Bad download $name" }
    Write-Output "Verified $name"
}
Get-VerifiedAsset 'SHA256SUMS' $env:CHECKSUMS_SHA256
$lines = @(Get-Content (Join-Path $dir 'SHA256SUMS'))
if ($lines.Count -ne 2) { throw 'Expected installer and extension' }
foreach ($name in @($setup, $zip)) {
    $entry = @($lines | Where-Object { $_.EndsWith("  $name") })
    if ($entry.Count -ne 1 -or $entry[0] -notmatch '^([a-f0-9]{64})  ') { throw "Missing digest for $name" }
    Get-VerifiedAsset $name ($entry[0].Substring(0, 64))
}
function Invoke-Installer([string]$path) {
    $process = Start-Process -FilePath $path -ArgumentList '/S' -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "Installer returned $($process.ExitCode)" }
}
Invoke-Installer (Join-Path $dir $setup)
$app = Join-Path $root 'app'
$build = Get-Content "$app\BUILD.json" -Raw | ConvertFrom-Json
if ($build.source -ne (git rev-parse HEAD) -or $build.platform -ne 'win-x64') { throw 'Source mismatch' }
if ((Get-Item $hostKey).GetValue('') -ne "$app\host.json" -or
    (Get-Item $edgeHostKey).GetValue('') -ne "$app\host.json" -or
    (Get-Item $uninstall).GetValue('DisplayVersion') -ne $tag) { throw 'Registration mismatch' }
foreach ($file in $build.files.PSObject.Properties) {
    if ((Get-FileHash -LiteralPath (Join-Path $app $file.Name)).Hash -ne $file.Value) { throw "Installed file mismatch $($file.Name)" }
}
Expand-Archive (Join-Path $dir $zip) -DestinationPath "$dir\extension"
$manifest = Get-Content "$dir\extension\manifest.json" -Raw | ConvertFrom-Json
if ($manifest.version -ne $version -or $manifest.version_name -ne $version) { throw 'Extension version mismatch' }
foreach ($file in Get-ChildItem "$app\extension" -File) {
    if ((Get-FileHash $file.FullName).Hash -ne (Get-FileHash "$dir\extension\$($file.Name)").Hash) { throw 'Extension mismatch' }
}
Write-Output "Verified $($build.files.PSObject.Properties.Name.Count) installed files for $($build.source)"
Invoke-Installer "$root\uninstall.exe"
foreach ($path in @("$root\app", "$root\uninstall.exe", $hostKey, $edgeHostKey, $uninstall)) {
    if (Test-Path -LiteralPath $path) { throw "Unexpected residue at $path" }
}
Write-Output 'PASS public release install, extension and uninstall'
