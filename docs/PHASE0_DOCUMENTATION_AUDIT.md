# Phase 0 — Documentation Audit (2026-12-16)

## What was actually received

Only **3 of the documents named in the Phase 0 instruction were provided**:
`PROJECT_CONTEXT.md`, `PRD.md`, `SAD.md` (copied verbatim to `docs/source/`).
Not received: AI Model Strategy, Filtering Policy, Roadmap, Playback Engine
Evaluation, Timeline JSON Schema, Privacy Policy, Open Source Governance,
Testing Strategy, ADRs. Everything below that depends on those is marked
**missing**, not assumed. In particular the category definitions are only as
precise as PROJECT_CONTEXT §8 — there is no labeling policy yet, which blocks
any model dataset work.

Hierarchy applied: approved decisions (P-01…P-26) → PROJECT_CONTEXT → SAD → PRD.

## Contradictions / ambiguities (recommendation given; founder decides)

| ID | Issue | Sources | Recommendation |
|---|---|---|---|
| C-01 | Frontier override scope: "once for the current playback session" vs Phase 0 instruction "for one occurrence … must not silently disable protection for the rest of the movie" | PROJECT_CONTEXT §9/P-21 vs instruction §7 | **One occurrence** (implemented): crossing the granted frontier once; a later stall needs a new warning+override. Safer and matches the later, more specific instruction. |
| C-02 | "Defer" an uncertain event: what may playback do next? Undefined. If Defer lets playback pass, it is a silent Allow. | PRD FR-011, SAD §7.4 | Implemented as still-blocking (Hold). Define Defer = "decide later, playback stays held / event is skipped this session" in Filtering Policy. |
| C-03 | Five-minute pre-analysis vs resume/seek mid-film, films < 5 min, and seeking beyond coverage | P-22, SAD §7 | Frontier is contiguous **from the current start point** (implemented + tested). Seeking beyond the frontier = same pause+override flow. State this in PRD. |
| C-04 | Fast mode coverage: does a Fast scan satisfy the frontier, or only Balanced/High? If Fast counts, "safe" means different things per mode. | P-22, PRD FR-009 | Frontier requires Complete coverage at ≥ profile quality; Provisional is reported separately and never safe (implemented). Fast must still be *complete-for-Fast*, with its lower recall disclosed in UI. |
| C-05 | Category name: "Sex" (docs) vs "Sexual content" (instruction) | P-03 vs instruction §4 | Keep enum `Sex`; UI label can be "Sexual content". Timeline schema must freeze one spelling before v1. |
| C-06 | EF Core mandated in instruction, absent from SAD (SQLite tables only) | instruction §3 vs SAD §9 | Do not adopt EF Core by default: schema is small, queries are interval lookups; raw SQLite (Microsoft.Data.Sqlite) + hand-written migrations is less magic and AOT/trim-friendlier. Decide in an ADR before persistence work; either is defensible, but it is a real choice, not a given. |
| C-07 | GPL-3.0-or-later for the **SDK**: a GPL SDK legally encumbers every integrator, which works against P-01/P-24 (reusable engine for other developers) | P-14, P-24 | Founder decision needed: app GPL-3.0-or-later, but consider LGPL-3.0-or-later or MIT for `ClearFrame.Sdk`/Domain/Filtering libraries. Changing later is hard once external contributions land under DCO. |
| C-08 | "Lightweight installer downloads model package" vs "no cloud" messaging and offline package | P-09, PRD FR-016 | Keep both, but UI copy must distinguish *static package download* from *media analysis* (which never leaves the device), with checksums + explicit consent. |
| C-09 | Windows 10 22H2 "best-effort" after its Oct 2025 end of support; Avalonia lists it Tier 2 | P-18, SAD §7 | Keep best-effort, no security promise, and re-check Avalonia tiers each release (docs already require this). |
| C-10 | Blur/Black are product modes (P-05) but neither backend is proven to support blur without losing hardware decode | SAD §5.7 | Capability flags in `IPlaybackEngine`; never advertise a mode a backend cannot do. Blur is a Phase-0 spike question, not an assumption. |
| C-11 | ASR for Arabic/French/English on CPU with commercially-redistributable weights is a release gate, but no model/dataset doc was provided; if Arabic ASR fails the gate, is Sexual Dialogue subtitle-only for Arabic? | P-11, PRD FR-006 | Define per-language modality fallback in the profile policy now: degraded coverage must be shown (implemented in frontier), never silently "clear". |
| C-12 | Code signing: Windows SmartScreen reputation normally needs a paid certificate; no budget/governance doc provided | PRD §8.10 | Investigate free OSS signing (e.g. SignPath Foundation) in governance doc; unsigned + checksums is the fallback, stated honestly. |

## Missing requirements that block later phases

1. **Filtering Policy / labeling definitions** per category (incl. negative
   examples: cheek kisses, beachwear, medical, dance — PRD FR-005) and
   per-category thresholds. Blocks dataset + evaluation.
2. **Timeline JSON Schema** — a v1 draft is provided here
   (`docs/timeline.schema.json`) for review; it is a proposal, not approved.
3. **Asset fingerprint algorithm** (SAD §10 leaves it to an ADR + perf test).
4. **Model strategy**: candidate architectures, dataset provenance/licensing,
   evaluation protocol, CPU size/latency budget per quality mode.
5. **Roadmap/phasing** beyond "Phase 0" and MVP scope.
6. **Privacy policy / governance / testing strategy** documents.
7. Reference hardware for performance targets (PRD §6 defers exact numbers).
8. Update mechanism, signing, GitHub org slug, trademark clearance (P-… open).

## What Phase 0 implemented from the docs (verified, see README)

Domain core (timestamps in integer µs, categories, profiles), Safe Playback
Frontier + one-occurrence override, skip planning with interval merging,
review-hold, subtitle parsers (SRT/VTT/ASS/SSA), timeline validator,
playback-coordinator against a fake engine, CLI probe via ffprobe, and two
compile-verified Avalonia spikes (LibVLCSharp on Avalonia 11.3, libmpv
P/Invoke on Avalonia 12.2). No AI model, no persistence, no desktop product
UI yet — by design for Phase 0.
