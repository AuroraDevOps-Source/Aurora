CREATE TABLE aurora_customer_dock_hours (
 tenant_id uuid NOT NULL REFERENCES tenant(id),
 source_key text NOT NULL,
 customer_code text NOT NULL,
 settings jsonb NOT NULL,
 revision integer NOT NULL DEFAULT 1,
 PRIMARY KEY(tenant_id,source_key,customer_code)
);
ALTER TABLE aurora_customer_dock_hours ENABLE ROW LEVEL SECURITY;
ALTER TABLE aurora_customer_dock_hours FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON aurora_customer_dock_hours
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid
   AND EXISTS(SELECT 1 FROM user_tenant ut WHERE ut.tenant_id=aurora_customer_dock_hours.tenant_id AND ut.user_id=nullif(current_setting('app.user_id',true),'')::uuid))
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid
   AND EXISTS(SELECT 1 FROM user_tenant ut WHERE ut.tenant_id=aurora_customer_dock_hours.tenant_id AND ut.user_id=nullif(current_setting('app.user_id',true),'')::uuid));
GRANT SELECT,INSERT,UPDATE,DELETE ON aurora_customer_dock_hours TO aurora_app;
