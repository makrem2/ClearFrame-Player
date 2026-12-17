# ClearFrame Windows validation — run from repo root: powershell -ExecutionPolicy Bypass -File scripts\windows-validate.ps1
$ErrorActionPreference = "Continue"
$report = "windows-validation-report.txt"
"ClearFrame Windows validation $(Get-Date -Format o)" | Out-File $report
"OS: $([System.Environment]::OSVersion.VersionString)" | Out-File $report -Append
dotnet --version | Out-File $report -Append
dotnet build ClearFrame.slnx --nologo *>&1 | Tee-Object -Append $report
dotnet run --project tests/ClearFrame.UnitTests --no-build *>&1 | Tee-Object -Append $report
dotnet run --project src/ClearFrame.Cli --no-build -- probe tests/fixtures/synthetic-12s.mp4 *>&1 | Tee-Object -Append $report
"Manual engine protocol: see docs/WINDOWS_VALIDATION.md" | Out-File $report -Append
Write-Host "Wrote $report — complete the manual protocol in docs/WINDOWS_VALIDATION.md"
