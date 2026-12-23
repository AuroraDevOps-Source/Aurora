# Planning stop dwell in Aurora

The October 30, 2026 Aurora Standard Truck Dwell Time Allocations v1.1 is the initial planning reference. Its estimates have not been validated against local visits. Changing planned dwell does not set fees, create detention invoices or decide driver duty status.

## Using the rules

1. In customer Planning, set shipment and delivery or pickup defaults for the Bill To account or stop customer. Leave the service automatic to retain customer rates. Save and refresh Nova orders before creating a new plan.
2. For a specific order, save its freight bill type and choose a service under Service promised where the freight workflow is available. The exact menu labels and WG1 through WG8 are recognized case-insensitively. Free text outside that list stays descriptive.
3. In Optimization, open Appointments & dwell and expand Planned dwell by order. Review the PRO, work type, shipment, commodity, pieces, cubes and rule. Choose the service and add handling constraints. Apply the change and optimize again. These changes belong to the plan. A change to the transfer service affects the shared receiving terminal.
4. The appointment editor can override handling minutes. Shared setup remains separate. Reapplying the dwell estimate replaces a manual handling override.

## Classification

Aurora freight bill types are LTL, FTL, Air Freight, Intermodal, Brokerage, Small Parcel, Recovery and White Glove. LTL and FTL can also use White Glove delivery services. B2B and B2C labels do not select a time. Choose residential parcel or actual access requirements when known.

Nova OPS_HEADER.PB_TYPE separates orders, manifests, templates and quotes. OPS_STOP_REC.OPS_TYPE identifies pickup P and delivery D. Neither supplies a verified shipment class. PB_LOAD_TYPE is a one-character source code. Aurora itself writes O when creating an order. Confirm meanings with the connected Nova company before setting FirebirdRouting.LoadTypes. Each key is a native code and each value is an Aurora freight bill type. For user connections the configured TenantId and SourceKey must both match. Unmapped codes remain visible in the planner. This change does not write a new code into Nova.

For Nova snapshots, a mapped load type precedes the Bill To shipment default, followed by the stop account default. A compatible Bill To service precedes the stop account service. A saved Aurora order workflow takes priority at plan creation. Incompatible service defaults are skipped. A receiving terminal replaces final delivery service. Plan edits apply last.

Nova supplies PB_BILL_ID, PB_COMMODITY, PB_TTL_PALLETS, PBTPIECE and PB_TTL_CUBE. The planner uses exact commodity matches and accepts a manual product minimum. Pieces are never assumed to be pallets. No universal cube rate was provided. Use the customer minutes per piece and per cube settings. Estimated cubes apply only when actual cubes are missing. Configured historical handling rates use the existing delivery visit history. Accessorials are entered by the planner. Billing labels alone do not establish the work required.

## Timing choices

- Commercial dock pickup and delivery use 30 minutes for 1–2 pallets, 45 for 3–6 and 60 for 7 or more. A selected dock with unknown count uses 30. These tiers replace the alternative 20 plus 4 per pallet formula. A dock visit reserves 20 minutes once and the remainder per shipment. For example, two four-pallet orders at a compatible shared visit reserve 20 + 25 + 25 = 70 minutes.
- With automatic service, a configured customer rate takes precedence. For an explicit service the longer of the customer estimate and service standard applies before additional accessorials. Customer setup replaces the standard setup component. An unclassified Nova order with no service, rate or pallet count retains the configured fallback, initially 15 minutes. Unclassified local orders retain their saved service seconds.
- White Glove levels WG1–WG8 use 15, 30, 40, 60, 90, 120, 150 and 210 minutes. White Glove without a specified level assumes threshold delivery when no customer rate applies. A product estimate sets a minimum for the service. Haul-away is included in WG6. Use the product minimum for unusual assemblies such as canopy beds.
- Ranges use arithmetic midpoints of the printed bounds. Terminal transfer defaults to 105 minutes per receiving visit. Long network staging times are available only through an explicit selection. Confirm the truck will actually be occupied before applying them.
- The reporting section keeps the input and calculation breakdown. PTV receives task duration and location preparation duration in seconds. Grouping requires compatible locations and time restrictions. Separate visits each incur setup. The manifest service column shows task time only.

The standards and service compatibility rules are defined in [StopDwell.cs](../src/Aurora.Contracts/StopDwell.cs). Changing the standard tables requires a build. Customer rates, defaults and plan adjustments can be changed in Aurora.
