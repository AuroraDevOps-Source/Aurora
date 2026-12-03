\set ON_ERROR_STOP on
BEGIN;
CREATE TEMP TABLE entry_companies AS SELECT gen_random_uuid() id,label FROM (VALUES('freightops'),('nova'),('disabled'),('unjoined')) v(label);
CREATE TEMP TABLE entry_actor AS SELECT gen_random_uuid() id;
INSERT INTO tenant(id,name,slug) SELECT id,'Entry check '||label,'entry-check-'||id FROM entry_companies;
INSERT INTO "AspNetUsers"("Id","UserName","NormalizedUserName","EmailConfirmed","PhoneNumberConfirmed","TwoFactorEnabled","LockoutEnabled","AccessFailedCount","Aurora_User")
 SELECT id,'entry-check-'||id,upper('entry-check-'||id),false,false,false,false,0,false FROM entry_actor;
INSERT INTO user_tenant(tenant_id,user_id) SELECT c.id,u.id FROM entry_companies c CROSS JOIN entry_actor u WHERE c.label<>'unjoined';
INSERT INTO tenant_settings(tenant_id,navigation,nova,freightops) SELECT id,
 jsonb_build_object('DataEntry',label<>'disabled'),CASE WHEN label='nova' THEN '{"Host":"test.invalid"}'::jsonb ELSE null END,
 '{"ApiUrl":"https://covan.example.invalid/","UserName":"test","ProtectedPassword":"encrypted"}'::jsonb FROM entry_companies;
GRANT SELECT ON entry_companies,entry_actor TO aurora_app;
SET LOCAL ROLE aurora_app;
DO $$ DECLARE c record; actual jsonb; checks integer:=0; BEGIN
 PERFORM set_config('app.user_id',(SELECT id::text FROM entry_actor),true);
 FOR c IN SELECT * FROM entry_companies LOOP
  PERFORM set_config('app.tenant_id',c.id::text,true);
  actual:=aurora_tenant_data_entry_configuration()::jsonb;
  IF c.label='unjoined' THEN
   IF actual IS NOT NULL THEN RAISE EXCEPTION 'Unjoined tenant exposed configuration'; END IF;
   checks:=checks+1;CONTINUE;
  END IF;
  IF (actual->>'Enabled')::boolean IS DISTINCT FROM (c.label<>'disabled') THEN RAISE EXCEPTION 'Incorrect menu switch'; END IF;
  IF (actual->>'HasNova')::boolean IS DISTINCT FROM (c.label='nova') THEN RAISE EXCEPTION 'Incorrect Nova detection'; END IF;
  IF actual->'FreightOps'->>'ApiUrl'<>'https://covan.example.invalid/' THEN RAISE EXCEPTION 'Wrong tenant connection'; END IF;
  checks:=checks+3;
 END LOOP;
 PERFORM set_config('app.user_id','',true);
 IF aurora_tenant_data_entry_configuration() IS NOT NULL THEN RAISE EXCEPTION 'Missing identity exposed configuration'; END IF;
 checks:=checks+1;
 RAISE NOTICE '% Data Entry configuration checks passed',checks;
END $$;
ROLLBACK;
