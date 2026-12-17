# Phase 1 Review — Persistence, Scan Orchestrator, SDK
Implemented: SQLite store (assets/jobs/coverage/events/profiles/decisions,
WAL, parameterized SQL, transactional window checkpoints), sampled-hash
fingerprint, resumable/cancellable orchestrator with per-modality failure
isolation, SDK facade. Tests 37 -> 45, build 0 warnings.
Critical/High found in review and fixed:
- Event IDs were globally primary-keyed: the same deterministic event ID in
  two jobs/assets collided and cross-contaminated review state. Now
  PRIMARY KEY(job_id,id); decisions scoped by (job_id,event_id). Test.
- Single SqliteConnection used concurrently (player reads vs scanner writes)
  is not thread-safe. All store operations serialized. Concurrency test.
- Empty analyzer set reported Complete with zero coverage (false-clean).
  Rejected, as are duplicate modalities and zero duration. Test.
- UpsertAsset could return an ID that did not match the stored row on
  fingerprint conflict, breaking later FK references. Returns canonical ID.
- SDK resume did not verify the job belonged to the same asset/profile/
  quality. Now validated against the stored job.
- Fingerprint length prefix used platform-endian BitConverter (fingerprints
  would differ across architectures). Little-endian fixed.
Deferred: EF Core vs raw SQLite ADR (raw chosen provisionally, documented);
fingerprint sampled-region blind spot (documented, full hash available);
TOCTOU if a file is replaced between probe and fingerprint.
