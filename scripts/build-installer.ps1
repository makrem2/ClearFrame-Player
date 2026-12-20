# Builds ClearFrame-Setup.exe: self-contained publish + libmpv + FFmpeg +
# models, compiled with Inno Setup (free). Run from repo root on Windows.
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
$out = "artifacts\clearframe-win-x64"
# Preflight: fail fast with the exact fix instead of after a long publish.
# A fresh clone has none of these (binaries and weights are not in git).
$mpv = Get-ChildItem -Recurse -Filter libmpv-2.dll src\ClearFrame.Desktop\bin -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $mpv) { throw "libmpv-2.dll not found - run scripts\get-libmpv.ps1 first" }
foreach ($model in "models\local\notsosafety-nano.onnx","models\local\siglip2-vision-q4.onnx") {
    if (-not (Test-Path $model)) {
        throw "$model not found - run scripts\get-model.ps1 and scripts\get-kissing-model.ps1 first"
    }
}
foreach ($tool in "ffmpeg.exe","ffprobe.exe") {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) {
        throw "$tool not on PATH - winget install Gyan.FFmpeg"
    }
}
dotnet publish src/ClearFrame.Desktop -c Release -r win-x64 --self-contained true -o $out
# Licence texts ship inside the installed app, not only in the repo
Copy-Item LICENSE $out
Copy-Item THIRD_PARTY_NOTICES.md $out
Copy-Item SOURCE_OFFER.md $out
Copy-Item $mpv.FullName $out
# FFmpeg/ffprobe beside the exe so end users need no install
foreach ($tool in "ffmpeg.exe","ffprobe.exe") {
    Copy-Item (Get-Command $tool).Source $out
}
# Models + prompts
New-Item -ItemType Directory -Force "$out\models" | Out-Null
Copy-Item models\local\notsosafety-nano.onnx "$out\models\"
Copy-Item models\local\siglip2-vision-q4.onnx "$out\models\"
Copy-Item models\kissing-prompts.json "$out\models\"
# Compile setup if Inno Setup is installed
$iscc = @("$env:ProgramFiles(x86)\Inno Setup 6\ISCC.exe","$env:ProgramFiles\Inno Setup 6\ISCC.exe","$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if ($iscc) {
    & $iscc installer\clearframe.iss
    Write-Host "Setup ready: artifacts\ClearFrame-Setup-0.1.0.exe"
} else {
    Compress-Archive -Force "$out\*" artifacts\ClearFrame-portable-0.1.0.zip
    Write-Host "Inno Setup not found (winget install JRSoftware.InnoSetup). Portable zip ready: artifacts\ClearFrame-portable-0.1.0.zip"
}
