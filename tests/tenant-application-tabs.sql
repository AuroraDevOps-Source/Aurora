\set ON_ERROR_STOP on
BEGIN;
CREATE TEMP TABLE tab_companies AS SELECT gen_random_uuid() id,label FROM (VALUES('enabled'),('disabled'),('data-entry-only'),('unjoined')) x(label);
CREATE TEMP TABLE tab_users AS SELECT gen_random_uuid() id,label,staff FROM (VALUES('member',false),('admin',false),('staff',true)) x(label,staff);
INSERT INTO tenant(id,name,slug) SELECT id,'Tabs check '||label,'tabs-check-'||id FROM tab_companies;
INSERT INTO "AspNetUsers"("Id","UserName","NormalizedUserName","EmailConfirmed","PhoneNumberConfirmed","TwoFactorEnabled","LockoutEnabled","AccessFailedCount","Aurora_User")
SELECT id,'tabs-check-'||id,upper('tabs-check-'||id),false,false,false,false,0,staff FROM tab_users;
INSERT INTO user_tenant(tenant_id,user_id) SELECT c.id,u.id FROM tab_companies c CROSS JOIN tab_users u WHERE c.label<>'unjoined';
INSERT INTO "AspNetUserRoles"("TenantId","UserId","RoleId") SELECT c.id,u.id,r."Id" FROM tab_companies c CROSS JOIN tab_users u CROSS JOIN "AspNetRoles" r WHERE c.label<>'unjoined' AND u.label='admin' AND r."Name" IN ('aurora:Admin','fo:Admin');
INSERT INTO tenant_settings(tenant_id,navigation,freightops) SELECT id,
 CASE label WHEN 'disabled' THEN '{"Optimization":false,"DataEntry":false,"FreightOps":false,"Hub":false,"Nova":false}'::jsonb
 WHEN 'data-entry-only' THEN '{"Optimization":false,"DataEntry":true,"FreightOps":false,"Hub":false,"Nova":false}'::jsonb
 ELSE '{"Optimization":false,"DataEntry":true,"FreightOps":true,"Hub":true,"Nova":false}'::jsonb END,
 '{"ApiUrl":"https://covan.example.invalid/","UserName":"private-user","ProtectedPassword":"private-password"}'::jsonb FROM tab_companies;
-- Enabled company has no product assignment. Disabled company has every assignment and roles.
INSERT INTO tenant_product(tenant_id,product_code,is_active,instance_url) SELECT c.id,p.code,true,'https://stale.example.invalid/' FROM tab_companies c CROSS JOIN product p WHERE c.label='disabled';
GRANT SELECT ON tab_companies,tab_users TO aurora_app;
SET LOCAL ROLE aurora_app;
DO $$ DECLARE actor record; company record; actual text[]; expected text[]; count_checks integer:=0; BEGIN
 FOR actor IN SELECT * FROM tab_users LOOP
  PERFORM set_config('app.user_id',actor.id::text,true);
  FOR company IN SELECT * FROM tab_companies LOOP
   PERFORM set_config('app.tenant_id',company.id::text,true);
   SELECT coalesce(array_agg(code ORDER BY code),'{}'::text[]) INTO actual FROM aurora_tenant_applications();
   expected:=CASE company.label WHEN 'enabled' THEN ARRAY['aurora','freightops','hub'] WHEN 'data-entry-only' THEN ARRAY['aurora'] ELSE '{}'::text[] END;
   IF actual IS DISTINCT FROM expected THEN RAISE EXCEPTION 'Wrong tabs for %/%: %',actor.label,company.label,actual; END IF;
   count_checks:=count_checks+1;
   IF company.label='enabled' THEN
    IF (SELECT url FROM aurora_tenant_applications() WHERE code='freightops')<>'https://covan.example.invalid/' THEN RAISE EXCEPTION 'Saved connection URL missing'; END IF;
    IF (SELECT json_agg(x)::text FROM aurora_tenant_applications() x) LIKE '%private-%' THEN RAISE EXCEPTION 'Credentials exposed'; END IF;
    count_checks:=count_checks+2;
   END IF;
  END LOOP;
 END LOOP;
 PERFORM set_config('app.user_id','',true);
 IF EXISTS(SELECT FROM aurora_tenant_applications()) THEN RAISE EXCEPTION 'Missing identity exposed apps'; END IF;
 count_checks:=count_checks+1;
 RAISE NOTICE '% checks passed: tenant switches, role independence, missing entitlements, connection URL, secret exclusion, membership isolation',count_checks;
END $$;
ROLLBACK;
