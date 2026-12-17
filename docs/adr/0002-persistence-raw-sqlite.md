# ADR-0002: Raw SQLite (Microsoft.Data.Sqlite) instead of EF Core — Provisional
Status: Proposed (founder confirmation pending, audit C-06)
The schema is small (6 tables), interval queries are explicit SQL, and window
checkpoints need precise transaction control. EF Core would add migration
tooling and change-tracking the scanner does not need. Revisit if the schema
grows relationships that make hand-written SQL error-prone.
