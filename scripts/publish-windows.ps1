# Windows release publish (run on Windows; not executed in the Linux build VM).
# Produces a self-contained win-x64 Desktop build. Native libmpv/LibVLC/FFmpeg
# binaries must be added from audited builds with per-file license inventory
# before any public release (see THIRD_PARTY_NOTICES.md).
$ErrorActionPreference = "Stop"
dotnet publish src/ClearFrame.Desktop -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=false -o artifacts/clearframe-win-x64
dotnet list ClearFrame.slnx package --include-transitive --format json > artifacts/sbom-packages.json
Write-Host "Published to artifacts/clearframe-win-x64 (native binaries + signing still required)"
