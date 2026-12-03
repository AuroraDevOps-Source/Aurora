-- Menu visibility belongs to the company. Staff and product roles must not
-- override its saved switches; product authorization remains separate.
CREATE OR REPLACE FUNCTION public.aurora_tenant_navigation() RETURNS text
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,public AS $$
 SELECT COALESCE(s.navigation, '{}'::jsonb)::text
 FROM public.user_tenant m
 LEFT JOIN public.tenant_settings s ON s.tenant_id=m.tenant_id
 WHERE m.tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid
 AND m.user_id=nullif(current_setting('app.user_id',true),'')::uuid
$$;
REVOKE ALL ON FUNCTION public.aurora_tenant_navigation() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION public.aurora_tenant_navigation() TO aurora_app;
