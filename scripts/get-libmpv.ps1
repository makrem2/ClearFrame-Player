# Downloads libmpv-2.dll (mpv-dev x86_64) from shinchiro/mpv-winbuild-cmake
# releases and places it beside the Desktop executable output.
$ErrorActionPreference = 'Stop'
$release = Invoke-RestMethod 'https://api.github.com/repos/shinchiro/mpv-winbuild-cmake/releases/latest'
$asset = $release.assets | Where-Object { $_.name -match '^mpv-dev-x86_64-\d+-git-[0-9a-f]+\.7z$' } | Select-Object -First 1
if (-not $asset) { throw 'mpv-dev x86_64 asset not found in latest release.' }
$archive = Join-Path $env:TEMP $asset.name
Invoke-WebRequest $asset.browser_download_url -OutFile $archive
$sevenZip = (Get-Command 7z -ErrorAction SilentlyContinue).Source
if (-not $sevenZip) {
  foreach ($candidate in @("$env:ProgramFiles\7-Zip\7z.exe", "${env:ProgramFiles(x86)}\7-Zip\7z.exe")) {
    if (Test-Path $candidate) { $sevenZip = $candidate; break }
  }
}
if (-not $sevenZip) { throw '7-Zip not found. Install it: winget install 7zip.7zip, reopen PowerShell, rerun.' }
$outDir = Join-Path $PSScriptRoot '..\src\ClearFrame.Desktop\bin\Debug\net10.0'
New-Item -ItemType Directory -Force $outDir | Out-Null
& $sevenZip e $archive "-o$outDir" libmpv-2.dll -y | Out-Null
if (-not (Test-Path (Join-Path $outDir 'libmpv-2.dll'))) { throw 'libmpv-2.dll was not extracted.' }
Write-Host "libmpv-2.dll installed to $outDir"
