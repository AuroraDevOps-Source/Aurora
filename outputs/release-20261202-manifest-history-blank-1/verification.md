

## 2026-12-02 - Blank previous manifest history status, release 20261202-manifest-history-blank-1

Removed the em-dash fallback from the Nova manifest history query's PreviousStatus field. The first history event has no prior status; the mixed-encoding source caused that placeholder to appear as garbled text in the From column. Missing previous statuses now return an empty string, while real status descriptions remain unchanged. The targeted byte replacement preserves unrelated source bytes.

Published API only from the previous live isolated source with this single query-literal change. Release build passed with existing dependency advisories; all seven API assembly hashes and readiness passed. Web, database and FreightOps containers and runtime configuration remained unchanged. No schema or business-data changes. The user is confirming the screens. Backup: /opt/aurora-auth/backups/20261202-manifest-history-blank-1. Evidence: outputs/release-20261202-manifest-history-blank-1. Archive SHA256: e54da769d4a177df5b8ec314d8ffc8c427b30af80ab13e2389d296c99bbea705.
