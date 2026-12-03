from pathlib import Path

root=Path('D:/Development/Aurora')
base=Path(__file__).resolve().parent
release=base.name.removeprefix('release-')
assert 'DEPLOYED '+release in (base/'deploy.log').read_text(encoding='utf-8-sig')
digest=(base/(release+'.sha256')).read_text().strip()
note=f'''

## 2026-12-02 - Manifest delivery times and search, release {release}

Fixed the missing planned arrival/departure times on Nova manifest 11982 (American West), affecting both the Stops table and map popups. All 16 stop times were already saved. Equipment-type planning intentionally leaves aurora_manifest.vehicle blank until equipment assignment; the schedule reader incorrectly used that field to verify the native export reference. It now verifies against the immutable route identity stored in the saved RouteSummaryDto, matching the export and dispatch paths. Existing tenant/source/reference, stop membership and sequence checks are retained. No schedule data was rewritten.

Moved Nova manifest search from filtering the loaded date-limited array to a parameterized server query over manifest number, terminal, truck and driver. Search checks all dates, while the status filter remains active. Blank searches preserve date-only browsing. The UI accepts Enter or Search / Refresh, labels the search as across all dates, disables date inputs while search text is present and shows the applied search. Clear filters remains available.

Validation: eight existing schedule checks passed (including timezone, overnight/pickup handling and stale membership/sequence rejection). The release's exact Nova assembly was exercised read-only against the saved American West connection: 11980 returned 26/26 scheduled stops, 11981 24/24, and 11982 16/16. For 11982 the first saved delivery is December 3 at 6:14 AM Central and last is 1:49 PM. A number search found 11982 despite an unrelated January 1, 2020 date range; date-only browsing, status filtering, case-insensitive terminal search, whitespace normalization and bound search values passed. API and client Release publishes succeeded with existing API dependency advisories. No operational records were changed by checks.

Published API/web from the previous live isolated source with only three manifest files changed. All 11 API/public artifact hashes, release marker and readiness checks passed. Runtime configuration, compose host mappings, database and FreightOps service identities were preserved; no migrations. The user explicitly requested publication and will confirm the screens, so browser acceptance is left to them. Backup: /opt/aurora-auth/backups/{release}. Evidence: outputs/release-{release} and outputs/manifest-times-search-20261202. Archive SHA256: {digest}.
'''
with (root/'DEPLOYMENT-2026-09-13.md').open('ab') as output:output.write(note.encode('utf-8'))
(base/'verification.md').write_text(note,encoding='utf-8')
print('Recorded deployment and read-only verification; user will confirm the screens.')
