# Windows validation pack — run on real Windows hardware
Purpose: settle ADR-0001 (libmpv vs LibVLC) with measurements, not opinions.
Run scripts/windows-validate.ps1 from the repo root on Windows 11.
It builds, runs unit tests, probes the synthetic fixture, and writes
windows-validation-report.txt. Then manually, for EACH engine spike:
1. Cold start to first frame (s), seek +30s accuracy (target vs landed),
   seek into a filtered segment, audio/subtitle track switch + sync.
2. Black overlay on/off latency; blur feasibility; mute latency.
3. CPU/RAM/dropped frames: 1080p and 4K, hardware decode on/off.
4. Corrupt file, missing codec, device removal, sleep/resume behavior.
5. Clean-VM offline install from the published folder; size on disk.
Record numbers in the report file and send it back. No engine is selected
until this exists.
