-- Aurora owns the shared identity; company membership and application access are independent.
ALTER TABLE public."AspNetUsers" ADD COLUMN "IsActive" boolean NOT NULL DEFAULT true;
ALTER TABLE public."AspNetUsers" ADD COLUMN "IsAuroraAdmin" boolean NOT NULL DEFAULT false;
ALTER TABLE public.user_tenant ADD COLUMN is_active boolean NOT NULL DEFAULT true;
ALTER TABLE public.user_tenant ADD COLUMN access_level text NOT NULL DEFAULT 'TenantUser'
 CHECK (access_level IN ('TenantAdmin','TenantPowerUser','TenantUser'));
ALTER TABLE public.user_tenant ADD COLUMN revision uuid NOT NULL DEFAULT gen_random_uuid();
ALTER TABLE public.tenant ADD COLUMN directory_revision integer NOT NULL DEFAULT 0;

UPDATE public.user_tenant m SET access_level=CASE
 WHEN EXISTS(SELECT FROM public."AspNetUserRoles" ur JOIN public."AspNetRoles" r ON r."Id"=ur."RoleId"
  WHERE ur."TenantId"=m.tenant_id AND ur."UserId"=m.user_id AND r."Name"='aurora:Admin') THEN 'TenantAdmin'
 WHEN EXISTS(SELECT FROM public."AspNetUserRoles" ur JOIN public."AspNetRoles" r ON r."Id"=ur."RoleId"
  WHERE ur."TenantId"=m.tenant_id AND ur."UserId"=m.user_id AND r."Name"='aurora:PowerUser') THEN 'TenantPowerUser'
 ELSE 'TenantUser' END;
-- Only existing staff administrators become platform administrators. Customer admins never do.
UPDATE public."AspNetUsers" u SET "IsAuroraAdmin"=true WHERE u."Aurora_User" AND EXISTS
 (SELECT FROM public.user_tenant m WHERE m.user_id=u."Id" AND m.is_default AND m.access_level='TenantAdmin');

CREATE FUNCTION public.aurora_is_platform_admin() RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,public AS $$
 SELECT EXISTS(SELECT FROM public."AspNetUsers" WHERE "Id"=nullif(current_setting('app.user_id',true),'')::uuid
   AND "IsActive" AND "IsAuroraAdmin")
$$;
CREATE FUNCTION public.aurora_can_manage_users() RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,public AS $$
 SELECT public.aurora_is_platform_admin() OR EXISTS
 (SELECT FROM public.user_tenant m JOIN public."AspNetUsers" u ON u."Id"=m.user_id
  JOIN public.tenant t ON t.id=m.tenant_id
  WHERE m.tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid
    AND m.user_id=nullif(current_setting('app.user_id',true),'')::uuid
    AND m.is_active AND u."IsActive" AND t.is_active AND m.access_level='TenantAdmin')
$$;
REVOKE ALL ON FUNCTION public.aurora_is_platform_admin(),public.aurora_can_manage_users() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION public.aurora_is_platform_admin(),public.aurora_can_manage_users() TO aurora_app;
CREATE POLICY platform_tenants ON public.tenant TO aurora_app
 USING(public.aurora_is_platform_admin()) WITH CHECK(public.aurora_is_platform_admin());
CREATE POLICY platform_products ON public.tenant_product TO aurora_app
 USING(public.aurora_is_platform_admin()) WITH CHECK(public.aurora_is_platform_admin());
DROP POLICY user_tenant_administration ON public.user_tenant;
DROP POLICY power_user_create_membership ON public.user_tenant;
CREATE POLICY user_tenant_administration ON public.user_tenant TO aurora_app
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid AND public.aurora_can_manage_users())
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid AND public.aurora_can_manage_users());
CREATE OR REPLACE FUNCTION public.aurora_managed_user_ids() RETURNS SETOF uuid
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,public AS $$
 SELECT user_id FROM public.user_tenant WHERE tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid
 AND public.aurora_can_manage_users()
$$;

INSERT INTO public."AspNetRoles"("Id","Name","NormalizedName","ConcurrencyStamp")
SELECT gen_random_uuid(),name,upper(name),gen_random_uuid()::text FROM
 (VALUES('aurora:Admin'),('aurora:PowerUser'),('aurora:User'),('fo:Admin'),('fo:Manager'),('fo:Dock'),('hub:Admin'),('hub:User')) names(name)
WHERE NOT EXISTS(SELECT FROM public."AspNetRoles" r WHERE r."Name"=names.name);

CREATE TABLE public.user_product(
 tenant_id uuid NOT NULL, user_id uuid NOT NULL, product_code text NOT NULL REFERENCES public.product(code),
 is_allowed boolean NOT NULL DEFAULT false, is_enabled boolean NOT NULL DEFAULT true,
 PRIMARY KEY(tenant_id,user_id,product_code),
 FOREIGN KEY(tenant_id,user_id) REFERENCES public.user_tenant(tenant_id,user_id) ON DELETE CASCADE);
INSERT INTO public.user_product(tenant_id,user_id,product_code,is_allowed)
SELECT DISTINCT ur."TenantId",ur."UserId",p.code,true FROM public."AspNetUserRoles" ur
JOIN public.user_tenant m ON m.tenant_id=ur."TenantId" AND m.user_id=ur."UserId"
JOIN public.product p ON EXISTS(SELECT FROM public."AspNetRoles" r WHERE r."Id"=ur."RoleId" AND r."Name" LIKE p.role_prefix||':%');
ALTER TABLE public.user_product ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.user_product FORCE ROW LEVEL SECURITY;
CREATE POLICY user_product_tenant ON public.user_product TO aurora_app
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid
  AND (user_id=nullif(current_setting('app.user_id',true),'')::uuid OR public.aurora_can_manage_users()))
 WITH CHECK(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid
  AND (user_id=nullif(current_setting('app.user_id',true),'')::uuid OR public.aurora_can_manage_users()));
GRANT SELECT,INSERT,UPDATE,DELETE ON public.user_product TO aurora_app;

CREATE TABLE public.directory_audit(
 id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, tenant_id uuid NOT NULL,
 actor_id uuid NOT NULL, subject_id uuid, action text NOT NULL, created_utc timestamptz NOT NULL DEFAULT now());
ALTER TABLE public.directory_audit ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.directory_audit FORCE ROW LEVEL SECURITY;
CREATE POLICY directory_audit_tenant ON public.directory_audit TO aurora_app
 USING(tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid AND public.aurora_can_manage_users())
 WITH CHECK(actor_id=nullif(current_setting('app.user_id',true),'')::uuid
  AND (tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid OR public.aurora_is_platform_admin()));
GRANT SELECT,INSERT ON public.directory_audit TO aurora_app;
GRANT USAGE ON SEQUENCE public.directory_audit_id_seq TO aurora_app;

CREATE FUNCTION public.aurora_can_disable_identity(target uuid,only_staff boolean) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,public AS $$
 SELECT public.aurora_is_platform_admin() AND NOT EXISTS
 (SELECT FROM public.user_tenant m WHERE m.user_id=target AND m.is_active AND m.access_level='TenantAdmin'
  AND (NOT only_staff OR m.aurora_staff_membership)
  AND NOT EXISTS(SELECT FROM public.user_tenant other JOIN public."AspNetUsers" u ON u."Id"=other.user_id
    WHERE other.tenant_id=m.tenant_id AND other.user_id<>target AND other.is_active
      AND other.access_level='TenantAdmin' AND u."IsActive" AND NOT u."InvitationPending"))
$$;
REVOKE ALL ON FUNCTION public.aurora_can_disable_identity(uuid,boolean) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION public.aurora_can_disable_identity(uuid,boolean) TO aurora_app;
CREATE FUNCTION public.aurora_revoke_platform_memberships() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
BEGIN
 UPDATE public.user_tenant SET is_active=false,revision=gen_random_uuid()
 WHERE user_id=NEW."Id" AND aurora_staff_membership;
 RETURN NEW;
END $$;
CREATE TRIGGER revoke_platform_memberships AFTER UPDATE OF "IsAuroraAdmin" ON public."AspNetUsers"
 FOR EACH ROW WHEN(OLD."IsAuroraAdmin" AND NOT NEW."IsAuroraAdmin") EXECUTE FUNCTION public.aurora_revoke_platform_memberships();
REVOKE ALL ON FUNCTION public.aurora_revoke_platform_memberships() FROM PUBLIC;

-- Membership choice is available to every shared login, including company administrators.
CREATE OR REPLACE FUNCTION public.aurora_login_tenants() RETURNS TABLE(id uuid,name text)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,public AS $$
 SELECT t.id,t.name FROM public.tenant t WHERE t.is_active AND EXISTS
 (SELECT FROM public."AspNetUsers" u WHERE u."Id"=nullif(current_setting('app.user_id',true),'')::uuid AND u."IsActive"
  AND (u."IsAuroraAdmin" OR EXISTS(SELECT FROM public.user_tenant m WHERE m.user_id=u."Id" AND m.tenant_id=t.id AND m.is_active)))
 ORDER BY t.name,t.id
$$;
CREATE OR REPLACE FUNCTION public.aurora_select_login_tenant(selected uuid) RETURNS boolean
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
DECLARE actor uuid := nullif(current_setting('app.user_id',true),'')::uuid;
BEGIN
 IF NOT EXISTS(SELECT FROM public.aurora_login_tenants() WHERE id=selected) THEN RETURN false; END IF;
 IF public.aurora_is_platform_admin() THEN
  INSERT INTO public.user_tenant(tenant_id,user_id,aurora_staff_membership,access_level)
   VALUES(selected,actor,true,'TenantAdmin') ON CONFLICT(tenant_id,user_id) DO NOTHING;
 END IF;
 RETURN EXISTS(SELECT FROM public.user_tenant WHERE tenant_id=selected AND user_id=actor AND is_active);
END $$;

CREATE OR REPLACE FUNCTION public.aurora_tenant_applications()
RETURNS TABLE(code text,name text,description text,url text)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,public AS $$
 SELECT p.code,p.name,p.description,
 CASE WHEN p.code='freightops' THEN COALESCE(NULLIF(trim(s.freightops->>'ApiUrl'),''),tp.instance_url) ELSE tp.instance_url END
 FROM public.user_tenant m JOIN public."AspNetUsers" u ON u."Id"=m.user_id
 JOIN public.tenant t ON t.id=m.tenant_id AND t.is_active
 JOIN public.user_product up ON up.tenant_id=m.tenant_id AND up.user_id=m.user_id AND up.is_allowed AND up.is_enabled
 JOIN public.tenant_product tp ON tp.tenant_id=m.tenant_id AND tp.product_code=up.product_code AND tp.is_active
 JOIN public.product p ON p.code=up.product_code
 LEFT JOIN public.tenant_settings s ON s.tenant_id=m.tenant_id
 WHERE m.tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid
 AND m.user_id=nullif(current_setting('app.user_id',true),'')::uuid AND m.is_active AND u."IsActive"
 ORDER BY p.sort_order
$$;
