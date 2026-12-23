# Aurora planning feedback · December 16, 2026

[Aurora](https://user.aurorasoftware.com/) is running release 20261216-planner-feedback-1. The [reply to Chris](reply-to-chris.md) is an unsent draft. No migration or test-data reset was run. See the [deployment record](../../docs/release-20261216-planner-feedback.md).

## Changes to try

| Area | Expected behavior |
|---|---|
| Customers | Double-click an existing Nova customer or focus the row and press Enter. Planning and Dock hours should both open, including saved receiving windows. The duplicate Blazor key that caused the crash has been fixed. |
| Orders | Ready to route excludes held orders and freight missing a required appointment. On hold and Awaiting appointment are separate views. A hold takes precedence. Release the hold and a missing appointment becomes visible in the appointment view. A fixed Nova appointment with only a start time is valid. Existing search, terminal and local date filters still apply. |
| Status | Select All orders to filter by Nova status, including historical values. Identically named statuses show IDs. Deadhead is hidden from new order status choices but retained when already set. No native status mappings changed. |
| Must ship (Hot) | Both order editors explain that a selected order must ship and can be delivered in sequence. Existing capacity, hours, hold and appointment checks remain active. |
| Manifest | In Nova, picking a driver or truck can fill the other field. A unique, available pairing must agree with saved truck defaults and Nova assignments. Conflicts stay manual. Valid selections default to Assigned. Save is explicit and dispatch remains separate. The Drivers grid shows Nova's assigned truck and Fleet Management lets staff choose a default driver for a truck. |
| Route review | Compare load and the percentage of the budgeted shift used. Expand a route for driving and remaining time. No optimization objective changed. |
| Turn-by-turn | Restrictions show the routing profile, map coordinates and the affected leg when waypoint events identify it. The warning includes reported vehicle limits, timing and schedule details where available. A generic prohibition remains generic. |

## What we know and what to follow up internally

- Clear On hold to release the order. Other eligibility checks still apply. The manifest lock is separate. Required appointments must be recorded before routing. The new views do not assign work to staff. I found no confirmed hold or appointment owners or source of ZIP-specific service weekdays in the reviewed material.
- Aurora already [configures pickup and delivery eligibility](../../src/Aurora.Integrations.Nova/FirebirdRoutingSource.Configuration.cs) separately using Nova statuses. Ready to route also checks holds and required appointments. Chris's feedback concerned the confusing list of choices.
- On equipment-type plans such as 16 BOX CAB, dispatchers can replace a suggestion with an available compatible unit before dispatch. A [manual truck choice persists](../../tests/PlannerInteractionChecks/Program.cs) when the driver changes. Plans locked to a specific unit require replanning. The [Tampa test fleet](../../docs/AURORA-TEST-RESET-2026-11-25.md) treats each truck as a complete rig. The [Nova dispatch workflow](../../docs/DISPATCH-2026-10-12.md) leaves tractor and trailer combinations in Nova.
- A valid pairing defaults the Nova manifest to Assigned. Save confirms it. Dispatch updates the linked local delivery stops and order headers. A linehaul dispatch does not dispatch the final delivery.
- Chris asked why the two plans differed. Compare both runs with the same PROs, date, hours, equipment, service times, dock hours and appointments. Then change only the date. Verify actual truck entrances for a representative Tampa test before drawing conclusions from road restrictions. The screenshots alone do not establish a need to change the optimization objective.

## What the screenshots show

| TPA plan | Stops | Load by truck | Time by truck | Combined truck time | Approx. miles | Estimated cost |
|---|---|---|---|---|---|---|
| Dec 15 | 36 + 2 | 71% / 5% | 11h 58m / 1h 11m | 13h 09m | 43 | $69.91 |
| Dec 16 | 31 + 7 | 61% / 15% | 10h 47m / 2h 49m | 13h 36m | 45 | $74.00 |

Both show 38 stops, two 16 BOX CAB routes and zero left off. The second plan uses 27 more truck-minutes and costs $4.09 more. Mileage sums use rounded row values. Combined truck time adds the two shifts and does not measure elapsed time until the last delivery.

Aurora reads load and duration separately from the optimizer. The Nova planner defaults to 6 a.m.–6 p.m. and the source defaults to 15 minutes of service per stop. At those defaults, 38 stops take 9h 30m of service alone. The December 15 main route would have only two minutes left. This makes time a plausible constraint. The screenshots do not confirm the settings, exact order identities or whether a single truck could have completed an alternative sequence. The automatic chooser ranks qualifying candidates by total distance without a workload balance criterion.

The [test data notes](../../docs/AURORA-TEST-RESET-2026-11-25.md) document 250 synthetic locations per terminal. The two straight rows are consistent with those data. The screenshots do not identify the individual PROs. The road warning comes from a separate turn-by-turn request using the planned vehicle profile. The wording maps to the provider's generic `PROHIBITED` event. It gives no specific height, weight or other cause.

## Verification and references

Both the solution and PlannerPreview built in Release mode. All 12 suites passed, comprising 756 numbered checks and the order-selection suite. The solution still reports NuGet advisories for System.Security.Cryptography.Pkcs and System.Security.Cryptography.Xml.

The customer test uses a Blazor renderer and simulated responses. The order queue and assignment integration checks use disposable PostgreSQL and embedded Firebird databases. Road tests use a simulated routing provider, including repeat visits and leg numbering across request boundaries. No authenticated live session, paid route calculation or test dataset reset was performed.

PTV documents the distinction between a general access restriction and a specific vehicle property in its [violation guide](https://developer.myptv.com/en/documentation/routing-api/concepts/violations). Event fields and units are defined in the [Routing API reference](https://developer.myptv.com/en/documentation/routing-api/routing-api-reference).

- [Customer editor](../../src/Aurora.Client/Pages/Shared/NovaMasters.razor) and [dock hours](../../src/Aurora.Client/Pages/Shared/DockHoursEditor.razor)
- [Nova order options](../../src/Aurora.Integrations.Nova/FirebirdRoutingSource.Records.cs), [planning eligibility](../../src/Aurora.Integrations.Nova/NativeRoutingSql.cs) and [order flags](../../docs/AURORA-WORKSPACE-2026-09-24.md)
- [Candidate selection](../../src/Aurora.Contracts/PlanningCandidateSelection.cs), [route metrics](../../src/Aurora.Modules.Routing/Optimization/RunSummary.cs) and [road warnings](../../src/Aurora.Api/Features/Routing/RoadRoutingEndpoint.cs)
- [Manifest editor](../../src/Aurora.Client/Pages/Manifests/ManifestDispatch.razor) and [assignment and dispatch writes](../../src/Aurora.Integrations.Nova/FirebirdRoutingSource.Dispatch.cs)
