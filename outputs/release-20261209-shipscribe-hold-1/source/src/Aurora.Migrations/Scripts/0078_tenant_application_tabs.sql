-- Company switches alone determine which application tabs members can open.
-- Return only public launcher addresses; connection credentials remain protected.
CREATE OR REPLACE FUNCTION public.aurora_tenant_applications()
RETURNS TABLE(code text,name text,description text,url text)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,public AS $$
 SELECT p.code,p.name,p.description,
   CASE WHEN p.code='freightops' THEN COALESCE(NULLIF(trim(s.freightops->>'ApiUrl'),''),tp.instance_url)
        ELSE tp.instance_url END
 FROM public.user_tenant m
 JOIN public.tenant t ON t.id=m.tenant_id AND t.is_active
 CROSS JOIN public.product p
 LEFT JOIN public.tenant_settings s ON s.tenant_id=m.tenant_id
 LEFT JOIN public.tenant_product tp ON tp.tenant_id=m.tenant_id AND tp.product_code=p.code
 WHERE m.tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid
   AND m.user_id=nullif(current_setting('app.user_id',true),'')::uuid
   AND CASE p.code
     WHEN 'aurora' THEN COALESCE((s.navigation->>'Optimization')::boolean,true) OR COALESCE((s.navigation->>'DataEntry')::boolean,true)
     WHEN 'freightops' THEN COALESCE((s.navigation->>'FreightOps')::boolean,true)
     WHEN 'hub' THEN COALESCE((s.navigation->>'Hub')::boolean,true)
     WHEN 'nova' THEN COALESCE((s.navigation->>'Nova')::boolean,true)
     ELSE false END
 ORDER BY p.sort_order
$$;
REVOKE ALL ON FUNCTION public.aurora_tenant_applications() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION public.aurora_tenant_applications() TO aurora_app;
