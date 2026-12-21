-- Run as the database owner/superuser after applying migration 0076.
-- Every read is checked as aurora_app; all fixture writes are rolled back.
\set ON_ERROR_STOP on
BEGIN;
CREATE TEMP TABLE navigation_companies(id uuid, label text, navigation jsonb, member boolean);
INSERT INTO navigation_companies VALUES
 (gen_random_uuid(),'mixed','{"Optimization":false,"DataEntry":true,"FreightOps":true,"Hub":false,"Nova":true}',true),
 (gen_random_uuid(),'hidden','{"Optimization":false,"DataEntry":false,"FreightOps":false,"Hub":false,"Nova":false}',true),
 (gen_random_uuid(),'visible','{"Optimization":true,"DataEntry":true,"FreightOps":true,"Hub":true,"Nova":true}',true),
 (gen_random_uuid(),'defaults',null,true),
 (gen_random_uuid(),'unjoined','{"FreightOps":false,"Hub":false,"Nova":false}',false);
CREATE TEMP TABLE navigation_users(id uuid, label text, staff boolean, administrator boolean);
INSERT INTO navigation_users VALUES
 (gen_random_uuid(),'ordinary member',false,false),
 (gen_random_uuid(),'administrator',false,true),
 (gen_random_uuid(),'staff member',true,false),
 (gen_random_uuid(),'staff administrator',true,true);

INSERT INTO tenant(id,name,slug)
SELECT id,'Navigation check '||label,'navigation-check-'||id FROM navigation_companies;
INSERT INTO "AspNetUsers"("Id","UserName","NormalizedUserName","EmailConfirmed",
 "PhoneNumberConfirmed","TwoFactorEnabled","LockoutEnabled","AccessFailedCount","Aurora_User")
SELECT id,'navigation-check-'||id,upper('navigation-check-'||id),false,false,false,false,0,staff
FROM navigation_users;
INSERT INTO user_tenant(tenant_id,user_id)
SELECT c.id,u.id FROM navigation_companies c CROSS JOIN navigation_users u WHERE c.member;
INSERT INTO "AspNetUserRoles"("TenantId","UserId","RoleId")
SELECT c.id,u.id,r."Id" FROM navigation_companies c CROSS JOIN navigation_users u CROSS JOIN "AspNetRoles" r
WHERE c.member AND u.administrator AND r."Name"='aurora:Admin';
INSERT INTO tenant_settings(tenant_id,navigation,nova)
SELECT id,navigation,'{"ProtectedPassword":"fixture-secret"}'::jsonb
FROM navigation_companies WHERE navigation IS NOT NULL;
GRANT SELECT ON navigation_companies,navigation_users TO aurora_app;

SET LOCAL ROLE aurora_app;
DO $$
DECLARE company record; actor record; actual jsonb; expected jsonb; checks integer := 0;
BEGIN
 FOR actor IN SELECT * FROM navigation_users LOOP
  PERFORM set_config('app.user_id',actor.id::text,true);
  FOR company IN SELECT * FROM navigation_companies LOOP
   PERFORM set_config('app.tenant_id',company.id::text,true);
   actual := public.aurora_tenant_navigation()::jsonb;
   expected := CASE WHEN company.member THEN COALESCE(company.navigation,'{}'::jsonb) END;
   IF actual IS DISTINCT FROM expected THEN
    RAISE EXCEPTION 'Wrong menu for % in %: expected %, got %',actor.label,company.label,expected,actual;
   END IF;
   checks := checks + 1;
  END LOOP;
  PERFORM set_config('app.tenant_id','',true);
  IF public.aurora_tenant_navigation() IS NOT NULL THEN
   RAISE EXCEPTION 'Missing company context exposed navigation';
  END IF;
  checks := checks + 1;
 END LOOP;
 PERFORM set_config('app.tenant_id',(SELECT id::text FROM navigation_companies WHERE label='mixed'),true);
 PERFORM set_config('app.user_id','',true);
 IF public.aurora_tenant_navigation() IS NOT NULL THEN
  RAISE EXCEPTION 'Missing user context exposed navigation';
 END IF;
 checks := checks + 1;
 RAISE NOTICE '% navigation checks passed: company settings, all account types, defaults and membership isolation',checks;
END $$;
ROLLBACK;
