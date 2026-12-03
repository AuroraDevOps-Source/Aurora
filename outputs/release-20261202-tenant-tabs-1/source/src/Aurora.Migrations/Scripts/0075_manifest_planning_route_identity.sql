-- A route slot identifies a result within a plan. The vehicle column is the
-- physical assignment, which is blank for every equipment-type manifest until
-- Dispatch assigns equipment. It must not be the per-plan uniqueness key.
-- Prefer the immutable optimized route snapshot; retain the saved route ID and
-- legacy vehicle fallback for older/imported manifest records.
CREATE UNIQUE INDEX ux_aurora_manifest_draft_route
    ON aurora_manifest (
        tenant_id,
        draft_id,
        (COALESCE(NULLIF(data->>'Vehicle', ''), NULLIF(details->>'PlanningRouteId', ''), vehicle))
    )
    WHERE draft_id IS NOT NULL;

ALTER TABLE aurora_manifest
    DROP CONSTRAINT aurora_manifest_tenant_id_draft_id_vehicle_key;
