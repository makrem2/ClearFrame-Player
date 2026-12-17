# Downloads the SigLIP2 vision tower (Apache-2.0, ~63 MB) for kissing detection.
$ErrorActionPreference = "Stop"
$dest = Join-Path $PSScriptRoot "..\models\local"
New-Item -ItemType Directory -Force $dest | Out-Null
Invoke-WebRequest "https://huggingface.co/onnx-community/siglip2-base-patch16-256-ONNX/resolve/main/onnx/vision_model_q4.onnx" -OutFile (Join-Path $dest "siglip2-vision-q4.onnx")
Write-Host "Kissing model ready: models\local\siglip2-vision-q4.onnx"
