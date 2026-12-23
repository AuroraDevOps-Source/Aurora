# Aurora optimization fixes — December 10, 2026

Published `20261210-optimization-fixes-1` to https://user.aurorasoftware.com.

## Changes

- Dock-hour windows preserve Keep Deliveries Together for orders with different unloading times and reserve enough time for the combined visit.
- Automatically included open manifests containing a held order stay outside a new optimization, allowing unrelated freight to be planned. Their membership and equipment reservations remain intact. Explicitly selecting held freight is still rejected.
- Hold, Hot, and Appointment Required appear in a Routing options group to the right of Order & references, stacking on narrow screens.
- Removed the three explanatory paragraphs requested by Bryan.
- Removed Hot badges from order and routing rows; the existing red highlighting remains.

## Verification

643 automated checks passed: Hold 23, dock hours 64, Hot 35, appointment required 47, manifest replanning 101, routing 297, and planning sessions 76. This includes 15 new regression checks covering both fixes.

The local browser preview confirmed the side-by-side groups, removal of the paragraphs and Hot badges, red row styling, and saving the Hot checkbox. API and client Release publishing succeeded.

Live verification passed for readiness, liveness, the release marker, and 13 artifact hashes, including public client artifacts. No database migration ran. API configuration, mounts, host mappings, and the database and FreightOps containers were preserved. Full authenticated live routing acceptance testing remains outstanding.

## Release evidence

- Package and logs: `artifacts/release-20261210-optimization-fixes-1/`
- Test logs and source patch: `outputs/optimization-review-20261210/`
- Server backup: `/opt/aurora-auth/backups/20261210-optimization-fixes-1`
- Package SHA-256: `152a3f3ff460d359bcaaefd55478167bd0653482768b522a94879872403af202`

Built from the isolated `codex/optimization-routing-fixes` checkout and compared against the prior live release. Only eight intended production files changed; ongoing users/tenants work was excluded. The eight application changes and three test changes were also applied to the main workspace without overwriting that work.
