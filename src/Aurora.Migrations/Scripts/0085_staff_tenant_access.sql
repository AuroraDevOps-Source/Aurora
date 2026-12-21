-- Staff can choose active companies without pre-creating every staff/company pair.
-- Keep staff-derived access distinguishable from independent customer grants.
ALTER TABLE public.user_product ADD COLUMN via_aurora_staff boolean NOT NULL DEFAULT false;

CREATE OR REPLACE FUNCTION public.aurora_login_tenants() RETURNS TABLE(id uuid,name text)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,public AS $$
 SELECT t.id,t.name FROM public.tenant t WHERE t.is_active AND EXISTS
 (SELECT FROM public."AspNetUsers" u WHERE u."Id"=nullif(current_setting('app.user_id',true),'')::uuid AND u."IsActive"
  AND (u."Aurora_User" OR u."IsAuroraAdmin" OR EXISTS
    (SELECT FROM public.user_tenant m WHERE m.user_id=u."Id" AND m.tenant_id=t.id AND m.is_active)))
 ORDER BY t.name,t.id
$$;

CREATE OR REPLACE FUNCTION public.aurora_select_login_tenant(selected uuid) RETURNS boolean
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
DECLARE
 actor uuid := nullif(current_setting('app.user_id',true),'')::uuid;
 staff boolean;
 platform boolean;
 staff_level text;
BEGIN
 SELECT "Aurora_User","IsAuroraAdmin" INTO staff,platform
 FROM public."AspNetUsers" WHERE "Id"=actor AND "IsActive" AND NOT "InvitationPending" FOR UPDATE;
 IF NOT FOUND OR NOT EXISTS(SELECT FROM public.tenant WHERE id=selected AND is_active) THEN RETURN false; END IF;

 IF staff OR platform THEN
  -- Company administrators do not inherit administrative rights in other companies.
  staff_level := CASE WHEN platform THEN 'TenantAdmin'
    WHEN EXISTS(SELECT FROM public.user_tenant WHERE user_id=actor AND is_default AND is_active
                AND access_level IN ('TenantAdmin','TenantPowerUser')) THEN 'TenantPowerUser'
    ELSE 'TenantUser' END;
  INSERT INTO public.user_tenant(tenant_id,user_id,aurora_staff_membership,access_level)
   VALUES(selected,actor,true,staff_level) ON CONFLICT(tenant_id,user_id) DO NOTHING;
 END IF;
 IF NOT EXISTS(SELECT FROM public.user_tenant WHERE tenant_id=selected AND user_id=actor AND is_active)
 THEN RETURN false; END IF;

 IF staff THEN
  INSERT INTO public.user_product(tenant_id,user_id,product_code,is_allowed,via_aurora_staff)
   SELECT selected,actor,tp.product_code,true,true FROM public.tenant_product tp
   JOIN public.product p ON p.code=tp.product_code
   LEFT JOIN public.tenant_settings s ON s.tenant_id=tp.tenant_id
   WHERE tp.tenant_id=selected AND tp.is_active AND CASE tp.product_code
    WHEN 'aurora' THEN COALESCE((s.navigation->>'Optimization')::boolean,true)
                     OR COALESCE((s.navigation->>'DataEntry')::boolean,true)
    WHEN 'hub' THEN COALESCE((s.navigation->>'Hub')::boolean,true)
    WHEN 'freightops' THEN COALESCE((s.navigation->>'FreightOps')::boolean,true)
    WHEN 'nova' THEN COALESCE((s.navigation->>'Nova')::boolean,true)
    ELSE false END
   ORDER BY (tp.product_code='aurora') DESC,p.sort_order,p.code LIMIT 1
   ON CONFLICT(tenant_id,user_id,product_code) DO NOTHING;
  IF FOUND THEN
   UPDATE public.user_tenant SET revision=gen_random_uuid() WHERE tenant_id=selected AND user_id=actor;
   INSERT INTO public.directory_audit(tenant_id,actor_id,subject_id,action)
    VALUES(selected,actor,actor,'StaffApplicationGranted');
  END IF;
 END IF;
 RETURN true;
END $$;

CREATE OR REPLACE FUNCTION public.aurora_revoke_staff_memberships() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,public AS $$
BEGIN
 DELETE FROM public.user_product WHERE user_id=NEW."Id" AND via_aurora_staff;
 DELETE FROM public.user_tenant WHERE user_id=NEW."Id" AND aurora_staff_membership;
 RETURN NEW;
END $$;
