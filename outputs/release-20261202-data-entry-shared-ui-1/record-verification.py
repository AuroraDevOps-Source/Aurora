from pathlib import Path

root = Path('D:/Development/Aurora')
base = Path(__file__).resolve().parent
release = base.name.removeprefix('release-')
digest = (base / (release + '.sha256')).read_text().strip()
note = f'''

## 2026-12-02 - Restore shared Data Entry screen, release {release}

Removed the separate FreightOpsDocumentImport screen at the user's request. DataEntry now renders the existing OrderDocumentImportDialog for all destinations. Extracted its original upload/paste design and recent-import table into shared DocumentImportInput and DocumentImportHistory components, preserving the original drop area, icons, selected-file display, clear controls, character count, progress/footer, responsive styles and history columns. FreightOps is selected behind this shared screen using the existing tenant connection resolution. Its provider-specific order review and native API mapping remain in FreightOpsDocumentReview; Nova/Aurora conversion and review behavior remain in the existing dialog.

Validation: client Debug build passed with zero warnings/errors; isolated Release publish succeeded. A local Blazor preview exercised the actual shared components with simulated API responses: FreightOps paste/conversion, account results, review, simulated creation, success message, input reset and history count update passed. Nova displayed the same original layout and passed paste/clear checks. Package checks confirmed the deleted standalone component and styles are absent. No live orders were created.

Published web only under the user's standing republish instruction, based on the previous live isolated source with only these UI changes overlaid. API, database and FreightOps container identities were preserved. All four public asset hashes, build marker and readiness checks passed. Hard-refreshed the user's existing Chrome session at https://user.aurorasoftware.com/data-entry and visually verified Covan's original styled upload/paste screen, FreightOps destination, original history columns, enabled tenant tabs and absence of the load error. Left the page open with empty input. Backup: /opt/aurora-auth/backups/{release}. Evidence: outputs/release-{release}; local preview under outputs/data-entry-ui-20261202/preview. Archive SHA256: {digest}.
'''
with (root / 'DEPLOYMENT-2026-09-13.md').open('ab') as target:
    target.write(note.encode('utf-8'))
(base / 'ui-verification.log').write_text(note, encoding='utf-8')
print('Recorded deployment and live UI verification.')
