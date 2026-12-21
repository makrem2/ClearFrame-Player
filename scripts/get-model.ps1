# Downloads the NotSoSafety nano ONNX model (Apache-2.0 weights) for LOCAL
# evaluation into models\local. Weights are not in git; the installer bundles them;
# dataset-licence gate for redistribution is still open (docs/AI_MODEL_RESEARCH.md).
$ErrorActionPreference = 'Stop'
$url = 'https://huggingface.co/NotSoCompany/notsosafety-vision-nano/resolve/main/onnx/notsosafety-vision-nano.fp32.onnx'
$dir = Join-Path $PSScriptRoot '..\models\local'
New-Item -ItemType Directory -Force $dir | Out-Null
$target = Join-Path $dir 'notsosafety-nano.onnx'
Invoke-WebRequest $url -OutFile $target
Write-Host "Model downloaded to $target"
