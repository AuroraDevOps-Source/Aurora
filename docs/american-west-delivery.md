# American West delivery imports

ShipScribe shows a separate Delivery manifest control at /data-entry for the configured tenant's Aurora Admin and PowerUser roles. It uses the existing Data Entry access check. The ordinary document converter and Nova destination are independent. Keep UseForDataEntry and Synchronization:LocalWorkspace unchanged. This feature does not depend on Aurora sync enrollment, a Hub subscription or a Nova database migration.

## Configuration

Both sides default to off. Use environment-specific server settings. Never put the credential in browser settings, a workbook or source control. Use a dedicated high-entropy random bearer credential for this one installation and operation.

| Setting | Aurora API | FreightOps API |
| --- | --- | --- |
| WestDelivery__Enabled | true to show and allow the control | true to register the dedicated routes |
| WestDelivery__TenantId | American West tenant GUID | Same GUID |
| WestDelivery__ApiUrl | HTTPS API origin without a path, not the dashboard | unused |
| WestDelivery__Token | Secret, at least 32 characters | unused |
| WestDelivery__TokenSha256 | unused | 64 hex characters representing SHA-256 of the exact UTF-8 token |
| WestDelivery__Terminals__0 | unused | Authorized native origin code, case-sensitive. Add further indexed entries as needed. |

Use an isolated environment first. Verify API routing and tenant and terminal restrictions. Enable the FreightOps endpoint before exposing the Aurora control. For a pause, disable the Aurora setting first. Restart the corresponding service when changing startup settings. Do not use a delivered production file to test creation.

## Behavior

1. Choose the manifest date and the original CSV with STOP, OrigTrm and Pro. Duplicate Pro columns must agree. The trailing TOTAL row is recognized. A one-sheet XLSX with Stop, OrgTrm and text Pro is also supported. The limit is 5 MB and 200 shipments at one origin.
2. Preview sends only the identifiers, stops, origin, source line numbers and request context to FreightOps. FreightOps loads existing shipments and prepares native Delivery assignments without saving. Review the origin, date, shipment and stop counts. Resolve row errors before proceeding. Whole-file rejection is the release policy for now. Correct every reported row and preview the full file again. The importer never creates a missing PRO.
3. Create resubmits the same file with the preview value. FreightOps validates the shipment stream versions, user, tenant, date and membership again. One Marten save commits the manifest and all PRO assignments. Each PRO retains its own address. Only the stop display address uses the first PRO by ordinal identifier. Duplicate visits to the same address are supported.
4. After an uncertain response, preview the same file and date again. The manifest ID is AW- plus the first 24 hex characters of a digest of tenant, origin and sorted stop and PRO membership. The full digest is the manifest Xref. A matching existing delivery returns its number. A changed date or conflicting manifest needs review. There is no automatic deletion or reassignment.

The Aurora upload paths are POST /api/v1/order-imports/west-delivery/preview and /commit with a date query parameter and multipart file. Commit requires the preview field. The server-side paths are POST /api/shipscribe/v1/west-delivery/preview and /commit. A missing or invalid machine credential cannot use them. The normal FreightOps order login and saved Nova credentials are not sent.

## Local integration checks

Build FreightOpsSyncChecks (.NET 8) and tests/WestDeliveryChecks (.NET 10). Use an isolated loopback PostgreSQL instance with an empty west_test database for tester on port 55873 and a second empty database whose name begins with freightops_sync_check_. Set FREIGHTOPS_SYNC_TEST_CONNECTION to the second loopback database, WEST_TEST_HOST to the absolute path of FreightOpsSyncChecks.dll and optionally WEST_TEST_CSV to the private ticket CSV. Keep both databases disposable and private. Run tests/WestDeliveryChecks. The host generates a temporary credential and starts both HTTP endpoints on loopback. It seeds test PROs only, uses synthetic addresses and exercises rollback with a temporary constraint in the test database. Never point this harness at a shared server.

Run OrderDocumentImportChecks with a separate empty local aurora_import_check_* database in ORDER_IMPORT_TEST_CONNECTION, and FreightOpsSyncChecks against a fresh disposable database for regression coverage.
