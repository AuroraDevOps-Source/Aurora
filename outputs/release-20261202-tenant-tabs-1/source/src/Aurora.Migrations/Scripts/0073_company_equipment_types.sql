-- Company additions and edits overlay the shared reference types without changing other companies.
CREATE TABLE aurora_equipment_type_override (
    tenant_id uuid NOT NULL REFERENCES tenant(id) ON DELETE CASCADE,
    code text NOT NULL,
    data jsonb NOT NULL CHECK (jsonb_typeof(data)='object' AND data->>'Code'=code),
    revision bigint NOT NULL DEFAULT 1,
    updated_utc timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, code)
);
ALTER TABLE aurora_equipment_type_override ENABLE ROW LEVEL SECURITY;
ALTER TABLE aurora_equipment_type_override FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON aurora_equipment_type_override
    USING (tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid);
GRANT SELECT, INSERT, UPDATE, DELETE ON aurora_equipment_type_override TO aurora_app;
