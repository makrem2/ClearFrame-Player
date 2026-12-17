# ClearFrame — install and run (Windows, PowerShell)
1. Install .NET 10 SDK: winget install Microsoft.DotNet.SDK.10
2. Install FFmpeg:      winget install Gyan.FFmpeg
   Close and reopen PowerShell, then verify: dotnet --version ; ffmpeg -version
3. Unzip clearframe-phases-0-5.zip. Open PowerShell inside the extracted
   `clearframe` folder (the one containing ClearFrame.slnx).
4. Build:   dotnet build ClearFrame.slnx
   Expect: Build succeeded, 0 Warning(s), 0 Error(s).
5. Test:    dotnet run --project tests/ClearFrame.UnitTests
   Expect: succeeded: 80, failed: 0.
6. Run CLI checks:
   dotnet run --project src/ClearFrame.Cli -- probe tests/fixtures/synthetic-12s.mp4
   Expect: duration 12.000s, h264 320x180, audio eng + fra.
   dotnet run --project src/ClearFrame.Cli -- validate-timeline tests/fixtures/sample-timeline.json
   dotnet run --project src/ClearFrame.Cli -- subtitles tests/fixtures/sample.srt
   dotnet run --project src/ClearFrame.Cli -- bench
7. Probe your own file:
   dotnet run --project src/ClearFrame.Cli -- probe "C:\path\to\movie.mkv"
8. Desktop app: dotnet run --project src/ClearFrame.Desktop
   The window opens and says no analysis model is installed — correct for
   now. Video playback needs native libmpv (libmpv-2.dll beside the exe);
   without it, opening a file shows a clear error instead of crashing.
9. Windows validation pack:
   powershell -ExecutionPolicy Bypass -File scripts\windows-validate.ps1
