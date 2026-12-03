-- The backend can use the current member's company connection. No credentials are returned to browsers.
CREATE OR REPLACE FUNCTION public.aurora_tenant_data_entry_configuration() RETURNS text
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,public AS $$
 SELECT jsonb_build_object('Enabled',COALESCE((s.navigation->>'DataEntry')::boolean,true),
   'HasNova',s.nova IS NOT NULL,'FreightOps',s.freightops)::text
 FROM public.user_tenant m
 JOIN public.tenant t ON t.id=m.tenant_id AND t.is_active
 LEFT JOIN public.tenant_settings s ON s.tenant_id=m.tenant_id
 WHERE m.tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid
 AND m.user_id=nullif(current_setting('app.user_id',true),'')::uuid
$$;
REVOKE ALL ON FUNCTION public.aurora_tenant_data_entry_configuration() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION public.aurora_tenant_data_entry_configuration() TO aurora_app;

-- Bind a conversion to its destination so a changed connection cannot redirect a reviewed batch.
ALTER TABLE public.order_import_history ADD COLUMN IF NOT EXISTS destination text NOT NULL DEFAULT 'workspace';
ALTER TABLE public.order_import_history ADD COLUMN IF NOT EXISTS connection_reference text;
