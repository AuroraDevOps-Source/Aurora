# Aurora — notes for Claude

Multi-tenant .NET 10 platform: OpenIddict identity provider + product launcher (`src/Aurora.Api`),
Blazor WASM client (`src/Aurora.Client`), PostgreSQL 16 with row-level security. Most business
data lives in **Nova**, the customer's Firebird TMS, reached through `src/Aurora.Integrations.Nova`.
`README.md` covers setup, configuration keys and deployment; `docs/` holds dated design and
verification notes per feature (read the relevant one before changing behavior it describes).

The two areas that matter most are **Document Convert** (order document import) and the
**Optimization** process (PTV route planning → Nova manifests).

## Commands

```bash
dotnet build Aurora.slnx                                   # only 6 of the check projects are in the slnx
dotnet run --project src/Aurora.Migrations                 # apply numbered SQL migrations (DbUp, as aurora_owner)
dotnet run --project src/Aurora.Api --launch-profile https     # https://localhost:7077
dotnet run --project src/Aurora.Client --launch-profile https  # https://localhost:7259
dotnet run --project tests/<Name>Checks                    # e.g. RoutingChecks, OrderDocumentImportChecks
```

`tests/` are console "check" programs, not xUnit: each prints `PASS …` and throws on the first failure.
Pure checks always run; database checks only run when their env var is set (`FIREBIRD_CHECK_CONFIG`,
`SYNC_TEST_CONNECTION`, …) and use rollback-only write paths. `tests/PlannerPreview` is a synthetic
Blazor harness for the planner (`.claude/launch.json` → `planner-preview`, port 5186).

## Two workspace modes

`Synchronization:LocalWorkspace` (one global setting, `Program.cs`) decides the source of truth:
- **Direct (false, Lykes today):** Nova is authoritative. UI reads/writes Firebird via
  `/api/v1/aurora/firebird/*` → `FirebirdRoutingSource` (a partial class split across
  `FirebirdRoutingSource.*.cs`). `NativeWorkspaceFilter` blocks `/api/v1/tms/*` writes.
- **Local (true):** Postgres is authoritative (`TmsStore`, `OrderWorkspace`); changes reach Nova and
  FreightOps through `aurora_sync_outbox` and `IntegrationSyncWorker` / `TenantSyncExecutor`.

`IPlanningDataSource` is the seam (`FirebirdRoutingSource` vs `LocalPlanningDataSource`). The tenant's
Nova connection is decrypted per request by `UserAccessMiddleware` (in `Features/Auth/NovaUserConnections.cs`)
into `HttpContext.Items`, then exposed as a scoped `IOptions<FirebirdRoutingOptions>`.

## Document Convert

- Entry: `Pages/Navigation/DataEntry.razor` → `Pages/Orders/OrderDocumentImportDialog.razor`.
  PDFs go through the in-memory job queue `PdfConversionJobs` (polled; rows stream into review
  early); other types post to `/api/v1/tms/orders/convert-document`.
- `OrderDocumentConversion.Process` routes: Crown / Lykes-daily XLSX → direct readers;
  Waylanders Atlas PDFs → `AtlasDeliveryTickets` (only while saved instructions hash-match);
  everything else → **Integration Hub** `POST /api/document-convert/service`, which does the AI.
  Aurora never calls a model directly; it builds the prompt (`DocumentExtractionPrompt`) and post-processes.
- `PdfPacketExtraction`: Hub page-classification in 5-page windows → group into shipments →
  extract each shipment as its own PDF excerpt (2 in parallel), adding matching `DocumentFormRule`s.
- Post-processing: `OrderDocumentImport.Parse`, `OrderDocumentDraft` (Tag→PRO split, totals/cube),
  `DocumentMappings` (Bill To precedence, BOL/BillTo `MappingQuestions`), `DocumentMappingStore`
  (saved per-sender answers).
- Create: duplicate check (`OrderImportChecks` — Aurora + direct Nova `OPS_HEADER`), then one order per
  request to `/api/v1/aurora/firebird/orders/import` (native) or `/api/v1/tms/orders/import` (local).
  FreightOps Data Entry tenants bypass all of this via `FreightOpsDocumentGateway`.
- Hard rules baked into the prompt and code: never fabricate or substitute identifiers (BOL, PRO,
  HAWB…), never invent freight rows/totals, local wall-clock dates converted with the tenant's Nova
  timezone. Keep these when editing extraction behavior.

## Optimization

The PTV OptiFlow request JSON is the working format end to end, with an Aurora-only `reporting`
sidecar (stripped by `ManifestReportExtractor.RemoveReportingSidecar` before sending to PTV).
1. **Refresh** — `FirebirdRoutingSource.Synchronize` reads ready Nova orders and writes one PTV
   request per terminal to `aurora_order_source`. Order IDs are `FB-<PB_ID>` / `FB-P-<PB_ID>`.
2. **Draft** — `OrderWorkspace.CreatePlans/CreateDraftCore` (`src/Aurora.Modules.Routing`): select orders,
   classify batches (`PlanningBatches`), include open manifests, build fleet (`FleetPlanning` real units
   or `TypeFleetPlanning` type slots), `PlannerEdits.FleetDay`, `MultiDayPlanning`, `ExcludeBookedTrucks`,
   `OptimizationLabor`; lock orders in `aurora_planning_draft` (`PlanningLock`, 12 h).
3. **Run** — `PlanningSessions` (encrypted files on disk) → `PlanningRequest.Prepare`
   (`PlanOrderDecisions` pins, `RoutingInput.Prepare` appointment time slots, `CustomerPlanningRequest`
   location grouping, optional `QuickUpdate` seed) → `PtvClient`. Polls, stores candidates, never resubmits.
   Client: `Pages/Optimization/Routing.razor` + `Routing.Planning.cs`.
4. **Finish** — `OrderWorkspace.Finish` → `FirebirdRoutingSource.Export`: all routes in one Firebird
   transaction as unassigned manifests; every stop locked and rechecked; `PB_EXTERNAL_REF` + receipt
   fingerprint make a retried Finish idempotent.

Result parsing for display lives in `Optimization/RunSummary.cs`, `RouteDetail.cs`, `ManifestReport.cs`.

## Conventions

- **Errors:** throw `FormatException` for user-facing validation; endpoint `Guard` helpers map it to
  400 `ApiErrorDto`. Messages are full sentences that tell the user what to do next.
- **Data access:** Dapper with inline SQL against `NpgsqlConnectionFactory` (sets `app.tenant_id` /
  `app.user_id` for RLS); EF Core is used for Identity/OpenIddict. Firebird via `FbConnection` + Dapper.
- **Migrations:** add the next numbered file in `src/Aurora.Migrations/Scripts/` (embedded automatically).
  New tenant tables: `ENABLE` + `FORCE ROW LEVEL SECURITY`, a policy on `current_setting('app.tenant_id')`
  plus `user_tenant` membership, and `GRANT … TO aurora_app`. Cross-tenant reads go through
  `SECURITY DEFINER` functions (e.g. `aurora_tenant_nova_connection()`).
- **Business writes are never retried automatically.** Uncertain outcomes are recovered with stable
  references/fingerprints and the user is told to check before retrying. Preserve this.
- **Times:** routing JSON requires ISO timestamps with explicit offsets (`RoutingInput.Time` rejects
  others); Nova values are local wall-clock in the tenant's `TimeZoneId`.
- Match the surrounding style: code is dense (compact one-liners, file-scoped namespaces, records,
  `JsonNode` manipulation). Contracts shared by client and server live in `src/Aurora.Contracts`.
- Secrets (PTV, Hub credentials, Nova/FreightOps passwords) are server-side config or
  DataProtection-encrypted tenant settings — never in client config or the repo.

## Gotchas

- `RequestMerger`, `FleetSettings` and the synchronous `POST /api/v1/routing/optimizations` appear
  unused (legacy PTV-tester port); the live path is `/api/v1/routing/sessions`. Grep before editing.
- The planner client hard-codes a 10 s PTV budget and auto-accepts the least-miles candidate unless
  `?debugOptimization=true` (`Routing.Planning.cs`).
- `PdfConversionJobs` is in memory (lost on API restart); `PlanningSessions` assumes a single API host.
- XLSX imports use the global `FirebirdRouting:TimeZoneId`, while Hub extraction uses the tenant's
  Nova timezone (`OrderDocumentConversion.cs`).
- `artifacts/` is gitignored operational scratch: release bundles plus probe/repair tools that can
  decrypt live Nova credentials. Don't build on it or run its tools without the user asking.
- `DEPLOYMENT-2026-09-13.md` is a large running deployment log, not a spec.
