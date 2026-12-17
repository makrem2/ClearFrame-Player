# Software Architecture Document (SAD)

**System:** ClearFrame (working name)  
**Architecture style:** Local desktop modular monolith with reusable engine libraries and a CLI.  
**Status:** Approved direction; media backend and model providers require proof-of-concept validation.

## 1. Architectural drivers

1. All media analysis runs locally.
2. Windows-first delivery, with Linux/macOS portability later.
3. One filtering engine shared by desktop app, SDK, and CLI.
4. Playback must not cross the Safe Playback Frontier by default.
5. User corrections and profile choices are local.
6. Native dependencies and AI models must be distributable under compatible terms.
7. CPU inference is mandatory; GPU is optional.
8. No original media modification.

## 2. High-level architecture

```mermaid
flowchart TD
    UI[ClearFrame Desktop - Avalonia] --> APP[Application Layer]
    CLI[ClearFrame CLI] --> APP
    SDK[ClearFrame .NET SDK] --> APP
    APP --> CORE[Domain / Filtering Core]
    APP --> SCAN[Scan Orchestrator]
    APP --> PLAY[Playback Coordinator]
    APP --> STORE[Persistence Adapters]
    SCAN --> MEDIA[Media Inspection / Extraction]
    SCAN --> ANALYSIS[Multimodal Analysis Pipeline]
    ANALYSIS --> VIDEO[Video Analysis]
    ANALYSIS --> AUDIO[Audio / ASR Analysis]
    ANALYSIS --> SUBS[Subtitle Analysis]
    VIDEO --> INFER[Inference Provider Abstraction]
    AUDIO --> INFER
    SUBS --> INFER
    INFER --> ONNX[ONNX Runtime / CPU or optional GPU EP]
    ANALYSIS --> FUSION[Evidence Fusion + Event Builder]
    FUSION --> TIMELINE[Versioned Timeline]
    TIMELINE --> STORE
    PLAY --> BACKEND[Playback Backend Adapter]
    PLAY --> POLICY[Filtering Policy + Safe Frontier]
    STORE --> DB[(SQLite)]
    POLICY --> BACKEND
```

## 3. Deployment topology

A single Windows desktop process hosts the UI, application orchestration, filtering engine, playback coordination, and persistence. Native media libraries and ONNX Runtime execute in-process or through well-defined native bindings. CLI is a separate executable using the same application/engine libraries.

No server is required. Optional update/model downloads are network operations for static packages only; no video/audio/subtitle payload is sent. Opt-in diagnostics are a separate, disabled-by-default capability and must not be coupled to scan execution.

## 4. Solution/project boundaries

```text
src/
  ClearFrame.Desktop/          # Avalonia UI, views, view-models, localization
  ClearFrame.Application/      # use cases, scan orchestration, playback coordination
  ClearFrame.Domain/           # entities, value objects, categories, policies
  ClearFrame.Filtering/        # event fusion, thresholds, frontier, action planning
  ClearFrame.Media.Abstractions/ # media engine contracts, stream metadata
  ClearFrame.Media.Backends/   # selected native playback/media adapters
  ClearFrame.Analysis/         # frame/audio/subtitle pipeline orchestration
  ClearFrame.Inference/        # model loading, ONNX sessions, provider selection
  ClearFrame.Infrastructure/   # SQLite, files, logging, package verification
  ClearFrame.Sdk/              # supported public .NET SDK surface
  ClearFrame.Cli/              # CLI host

models/
  manifest.schema.json
  README.md                    # no model weights until licensing and evaluation pass

docs/
tests/
  ClearFrame.UnitTests/
  ClearFrame.IntegrationTests/
  ClearFrame.MediaTests/
  ClearFrame.AiEvaluation/
  ClearFrame.PackageTests/
```

Names are proposed; the repository may consolidate projects if a prototype shows excessive project overhead. Do not merge UI-specific dependencies into Domain or Filtering.

## 5. Core components and responsibilities

### 5.1 Desktop UI (Avalonia)

Owns navigation, media library screens, playback controls, profile setup, scan progress, event review, localization, and accessibility. It must not contain category classification logic or model-specific code.

### 5.2 Application layer

Coordinates use cases:

- `OpenMedia`
- `AddLibraryFolder`
- `StartScan`
- `ResumeScan`
- `CancelScan`
- `ReviewEvent`
- `ExportTimeline`
- `StartPlayback`
- `OverrideSafeFrontierOnce`

### 5.3 Domain and Filtering Core

Defines categories, filter profiles, event lifecycle, confidence bands, review statuses, safe frontier, user decisions, and planned playback actions. No direct Avalonia, SQLite, FFmpeg, or ONNX dependency.

### 5.4 Scan Orchestrator

Runs resumable stages: metadata probe, stream discovery, scene/shot segmentation, sampling, video inference, audio extraction/ASR, subtitle parsing/classification, evidence fusion, event merging, timeline persistence, coverage update.

Each stage stores a checkpoint and progress. A crash or cancellation must not corrupt completed results.

### 5.5 Media abstraction

Proposed interfaces:

```csharp
public interface IMediaInspector
{
    Task<MediaMetadata> ProbeAsync(MediaAsset asset, CancellationToken ct);
}

public interface IFrameExtractor
{
    IAsyncEnumerable<VideoFrameSample> ExtractAsync(
        MediaAsset asset, AnalysisWindow window, SamplingPlan plan,
        CancellationToken ct);
}

public interface IAudioExtractor
{
    Task<AudioArtifact> ExtractAsync(
        MediaAsset asset, AnalysisWindow window, CancellationToken ct);
}

public interface ISubtitleReader
{
    Task<IReadOnlyList<SubtitleCue>> ReadTextTracksAsync(
        MediaAsset asset, CancellationToken ct);
}
```

The final implementation may combine or split these interfaces after engine benchmarking.

### 5.6 Inference abstraction

```csharp
public interface IInferenceProvider
{
    string ProviderId { get; }
    Task<ModelSession> LoadAsync(ModelPackage package, CancellationToken ct);
    Task<InferenceResult> RunAsync(
        ModelSession session, InferenceInput input, CancellationToken ct);
}
```

The provider resolver prefers an installed and tested acceleration provider, then falls back to CPU. Provider selection and device details are visible in diagnostics. A fallback must not silently change model semantics or quality thresholds.

ONNX Runtime supports an execution-provider architecture for CPU and multiple accelerator backends. Actual provider availability depends on package, OS, driver, and hardware; the project will capability-detect rather than assume. See [ONNX Runtime Execution Providers](https://onnxruntime.ai/docs/execution-providers/).

### 5.7 Playback abstraction

```csharp
public interface IPlaybackEngine
{
    PlaybackCapabilities Capabilities { get; }
    Task OpenAsync(MediaAsset asset, CancellationToken ct);
    Task PlayAsync(CancellationToken ct);
    Task PauseAsync(CancellationToken ct);
    Task SeekAsync(MediaTimestamp position, CancellationToken ct);
    Task SetVolumeAsync(float volume, CancellationToken ct);
    Task SetAudioTrackAsync(string? trackId, CancellationToken ct);
    Task SetSubtitleTrackAsync(string? trackId, CancellationToken ct);
    Task SetVideoVisibilityAsync(bool visible, CancellationToken ct);
    Task SetMutedAsync(bool muted, CancellationToken ct);
}
```

The contract is illustrative; exact signatures depend on the selected backend. Blur is not promised by this interface alone: it may require a video-frame/render pipeline or a native filter that meets cross-platform and license constraints.

## 6. Multimodal analysis pipeline

### Video

- Probe video streams and timing metadata.
- Detect shot/scene boundaries as sampling hints, not as semantic classifications.
- Sample frames adaptively; inspect short temporal windows around candidate detections.
- Run models for Nudity, Sex, Kissing, and Suggestive.
- Merge repeated frame-level evidence into event intervals.

### Audio

- Extract audio locally.
- Run offline ASR for supported languages.
- Analyze transcript segments for Sexual Dialogue.
- Retain transcript text in memory only by default; persist minimal evidence metadata.
- Avoid scene-level skip from a single word or isolated phrase.

### Subtitles

- Enumerate embedded and external text-based tracks.
- Parse supported text formats and timestamps.
- Use language-aware text classification for Sexual Dialogue.
- Reconcile subtitle and ASR timestamps without double-counting duplicate evidence.
- Bitmap/image-based subtitle OCR is later scope.

### Evidence fusion

The fusion layer combines modality evidence and event timing. It distinguishes:

- Confirmed: meets a category-specific, validation-backed policy threshold.
- ReviewRequired: uncertain or conflicting evidence.
- Rejected: reviewed as not belonging to the category.
- UserAllowed / UserSkipped: explicit local user decision.

No single generic confidence threshold should be reused for every category and modality.

## 7. Safe Playback Frontier

The frontier is the end of the contiguous interval from the current start point for which all required modalities have completed the configured scan coverage policy.

Rules:

1. Unscanned or partially scanned time is not considered clean.
2. Preliminary/fast coverage is distinct from fully completed coverage for the selected quality mode.
3. The frontier may advance only after all required modality work for that interval is complete or explicitly unavailable under a disclosed profile policy.
4. A ReviewRequired event inside a covered interval blocks default playback at its start until the user chooses Skip, Allow, or Defer (proposed safe default; validate in usability tests).
5. When the playhead reaches the frontier, pause and show analysis progress.
6. One-time manual override may cross the current frontier after a warning. It must not mark the interval analyzed or clean.
7. If a modality fails (e.g. ASR model cannot load), do not silently treat that modality as clear. Show degraded coverage and apply the profile's declared fallback policy.

The initial five-minute window is processed to the minimum coverage required by the selected Fast/Balanced/High Accuracy mode. The frontier uses the declared coverage status, not merely “frames extracted.”

## 8. Domain model (initial)

- `MediaAsset`: stable logical media reference, local path, size, timestamps, stream metadata, fingerprint.
- `ScanJob`: state, selected profile/quality mode, checkpoints, model manifest versions.
- `AnalysisCoverageSegment`: start/end, modality coverage, quality mode, state.
- `DetectedEvent`: category, time interval, confidence vector, evidence modalities, model provenance, review status.
- `FilterProfile`: categories, per-category behavior, thresholds, padding, unresolved-event policy.
- `UserEventDecision`: allow/skip/reject/defer and local audit timestamp.
- `TimelineDocument`: versioned exchange document.
- `PlaybackSession`: current position, active profile, frontier override state, last skip.

## 9. Persistence design (SQLite)

Proposed tables:

| Table | Purpose |
|---|---|
| `MediaAssets` | File identity, path, metadata, fingerprint |
| `ScanJobs` | State, progress, quality mode, errors/checkpoints |
| `CoverageSegments` | Time ranges and modality coverage status |
| `DetectedEvents` | Category, interval, scores, evidence labels, review state |
| `EventDecisions` | User allow/skip/reject/defer decisions |
| `FilterProfiles` | Family/custom profiles and category settings |
| `MediaProfileOverrides` | Optional per-title overrides |
| `PlaybackHistory` | Last playhead and track preferences |
| `ModelInstallations` | Model ID/version/hash/license references |
| `SchemaMigrations` | Database schema version |

Do not persist frame images, raw audio, or transcript text by default. If temporary frame/audio cache is needed for analysis, keep it in a managed temporary directory, apply retention/cleanup policies, and never expose it as a permanent media library.

## 10. Asset identity and cache invalidation

A path alone is not a reliable identity because a file can be renamed or replaced. A full hash can be expensive for large files. The implementation must compare a documented fingerprint strategy (metadata + sampled hashes, with optional full SHA-256) and invalidate scan results whenever the asset identity cannot be trusted. The exact algorithm is an implementation ADR to be written after performance tests.

## 11. Time model

- Internal timeline units: integer microseconds from normalized media presentation start.
- Do not use floating-point seconds as the sole persisted event boundary.
- Preserve stream time base / timestamp metadata when available.
- Handle variable-frame-rate media using presentation timestamps, not an assumed constant FPS.
- Convert to backend seek units only at the playback adapter boundary.

## 12. Distribution

- Lightweight Windows installer: application and required runtime/native components, with model package downloaded separately by user choice.
- Full offline package: application, approved native dependencies, CPU model set, manifests, license notices, checksums.
- Optional GPU packages may be separate because native provider dependencies vary.
- Runtime must not require Python.
- Package signatures and update mechanism remain implementation decisions; checksums are mandatory for model packages.

## 13. Cross-platform strategy

Keep Domain, Filtering, Timeline, and most Analysis orchestration free of Windows APIs. Place native media and inference backends behind interfaces. Windows is the first supported platform; Linux/macOS are enabled only after native packaging, codec behavior, GPU-provider matrix, and playback overlay/blur behavior are tested on those systems.

## 14. Observability

Local structured logs with redacted paths. Scan diagnostics record stage, duration, model/provider version, and error code without content. Telemetry is opt-in only and may not include media-derived content.

## 15. Key architectural risks

- Native video surface integration with Avalonia and overlay/blur requirements.
- VFR and keyframe seek behavior for accurate event boundaries.
- Audio ASR quality and model license for Arabic, English, and French.
- Model packaging size and CPU speed.
- Inference provider compatibility and fallback behavior.
- FFmpeg/LibVLC distribution compliance under exact build flags and native package.
- Media formats and subtitle support vary by backend/build.

## 16. References

- [Avalonia supported platforms](https://docs.avaloniaui.net/docs/supported-platforms)
- [LibVLCSharp repository and platform integrations](https://github.com/videolan/libvlcsharp)
- [mpv render API](https://github.com/mpv-player/mpv/blob/master/include/mpv/render.h)
- [ONNX Runtime execution providers](https://onnxruntime.ai/docs/execution-providers/)
- [FFmpeg legal considerations](https://ffmpeg.org/legal.html)
- [.NET releases and support](https://learn.microsoft.com/dotnet/core/releases-and-support)
