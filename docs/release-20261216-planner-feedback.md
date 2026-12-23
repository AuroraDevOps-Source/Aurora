# Aurora planner feedback release · December 16, 2026

Published `20261216-planner-feedback-1` to [Aurora](https://user.aurorasoftware.com/). The previous API and web release was `20261215-user-editor-1`. An isolated build used its archived source plus the 15 planner files. All 509 source files were compared with the current application tree, excluding runtime data, per-user settings and build output.

The release restores the Nova customer editor, separates held and unconfirmed freight from the default planning view, clarifies Must ship and native status filtering, and adds truck and driver suggestions with explicit assignment saving. Route review shows load and shift usage. Turn-by-turn can show affected legs and restriction details when supplied. No optimization objective, individual-order dispatch policy, live test orders or database schema changed.

## Verification

- The API and WebAssembly client published successfully. Eight release suites passed, covering 28 road-routing, 21 planner interaction, 25 dispatch, 9 route timeline, 31 driver, 297 routing and 76 planning-session checks plus the order-selection suite. The earlier implementation checks also covered disposable Firebird and PostgreSQL fixtures.
- The publish logs report NuGet dependency advisories on Identity, cryptography and validation packages. Dependency versions were not changed.
- The deployment verified live and ready endpoints, the release marker, 13 file hashes, unchanged runtime settings, mounts and host mappings, and unchanged database and FreightOps container identities. No migration or reset was performed. Post-deployment checks confirmed zero restarts and independently verified all six public hashes and both health endpoints.
- Authenticated live customer, routing and assignment workflows have not been exercised. No paid optimization was run. The cause of the original road warning and the split between the two pictured routes remain unconfirmed.

## Release evidence

Build logs, source comparisons and public verification results are under `artifacts/release-20261216-planner-feedback-1/`. Rollback images and configuration were preserved using the release procedure. Server backup directory is `/opt/aurora-auth/backups/20261216-planner-feedback-1`.

- Archive SHA-256 `1ca5c8d0509da10922030e308b38075eb16da9c828c2ab149378c7c55c6b5cbb`
- API image `sha256:0682969c470d27e89b8e2abd9d2381760c0104f63842aa6f98ec7a36b4df8fbe`
- Web image `sha256:6c169d5a11887b259b30aebd30b6fb9e803aee7b6ea6799520c4b6d6dbf13cb3`
