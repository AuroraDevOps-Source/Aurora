BEGIN;
-- Tenant-scoped Article billing and optional origin selection; preserve other form rules.
WITH configured AS (
 SELECT jsonb_build_object('Issuer','Article','Form','Delivery Ticket','Account','','UsePrintedPro',true,
  'UseArticleTerminalAccounts',true,'Instructions',$article$Apply only to Article Delivery Ticket forms (Article is the issuer; Waylanders Delivery is the carrier). Set MappingSender to Article, MappingForm to Delivery Ticket and Order.WorkType to Delivery.
Use the complete printed Order # as BillOfLading, preserving leading zeros. Include it in PrintedIdentifiers under Order #. This is a resolved BOL mapping when one legible order number is printed. The repeated ORDER ID/# in the freight body is the same order, not a second shipment. Leave Order.Id, TagNumber and PrintedLykesTag blank unless a separate PRO is explicitly printed; never use Order # as PRO.
The recipient block below the Article heading is the uncoded consignee. Copy its name, street, city and postal code into the consignee fields. Leave ConsigneeAccountId blank. Preserve the recipient phone and email in Order.Notes with labels. Do not infer a missing state, country or account code from the city or ZIP.
Extract every freight row, including continuation pages, with Box ID and product description together in Description, Qty as Pieces, the three printed dimensions, and the weight marked lbs as WeightLb. Preserve decimal weights. Do not assume dimension units, multiply a printed row weight by quantity, or count repeated headings as freight. Do not use sample values as defaults.
Preserve the exact Delivery Service wording in Order.Notes labeled Delivery Service (for example Ground-level Door). No service-level or job-type code has been agreed; do not invent one. Preserve Delivery Instruction separately and verbatim. A no-earlier-than instruction is a lower bound, not a confirmed appointment; retain it in notes. A browser print timestamp is not a shipment date. Do not invent the year for an incomplete delivery date.
Article is the shipper and Bill To. Set BillToAccountId to ARTICLE and Order.BillTo to Article Furniture. Leave the origin terminal blank unless printed; the operator may optionally select Jacksonville (JAX) or Tallahassee (TLH) in review. Aurora maps JAX to shipper ARTICLEJAX and TLH to shipper ARTICLETLH, always retaining ARTICLE as Bill To. If no terminal is selected, use Shipper Article without a branch account or address. Do not infer the origin from the consignee city. Carrier: Waylanders Delivery is not billing evidence. Annotation arrows, colored labels, browser controls, signature/date blanks and comments blanks are not shipment values.$article$) AS rule
), revised AS (
 SELECT t.id,coalesce(s.document_form_rules,'[]'::jsonb) AS existing,c.rule
 FROM public.tenant t LEFT JOIN public.tenant_settings s ON s.tenant_id=t.id CROSS JOIN configured c
 WHERE lower(trim(t.name)) IN ('waylanders','waylanders delivery')
)
INSERT INTO public.tenant_settings(tenant_id,document_form_rules)
SELECT id,coalesce((SELECT jsonb_agg(CASE WHEN upper(rtrim(trim(r->>'Issuer'),'.'))='ARTICLE'
 AND upper(trim(coalesce(r->>'Form',''))) IN ('','DELIVERY TICKET') AND trim(coalesce(r->>'Account',''))=''
 THEN r || rule ELSE r END ORDER BY ord)
 FROM jsonb_array_elements(existing) WITH ORDINALITY AS items(r,ord)), '[]'::jsonb)
 || CASE WHEN EXISTS(SELECT FROM jsonb_array_elements(existing) r WHERE upper(rtrim(trim(r->>'Issuer'),'.'))='ARTICLE'
 AND upper(trim(coalesce(r->>'Form',''))) IN ('','DELIVERY TICKET') AND trim(coalesce(r->>'Account',''))='')
 THEN '[]'::jsonb ELSE jsonb_build_array(rule) END FROM revised
ON CONFLICT(tenant_id) DO UPDATE SET document_form_rules=excluded.document_form_rules,revision=tenant_settings.revision+1
WHERE tenant_settings.document_form_rules IS DISTINCT FROM excluded.document_form_rules;
-- Remove the legacy ticket identifier/billing instructions that conflict with the approved form mapping.
UPDATE public.tenant_settings s SET document_extraction_instructions=replace(replace(replace(document_extraction_instructions,
 'Use the numeric Atlas Order # (strip only the leading #) as the Waylanders import identifier in both Order.Id and TagNumber.',
 'Use the complete printed Order # as BillOfLading. Leave Order.Id and TagNumber blank unless a separate PRO is printed.'),
 'Leave PrintedLykesTag, terminal, BOL, HAWB, MAWB, purchase order and account codes empty unless their own labels and values are present.',
 'Leave PrintedLykesTag, terminal, HAWB, MAWB and purchase order empty unless printed. Follow the Article form rule for the approved shipper and Bill To accounts.'),
 'Leave missing state/country and shipper/bill-to fields blank.',
 'Leave missing state/country blank. Article is the shipper and ARTICLE is always the Bill To; the optional origin selection determines the Article branch.'),revision=s.revision+1
FROM public.tenant t WHERE s.tenant_id=t.id AND lower(trim(t.name)) IN ('waylanders','waylanders delivery')
AND document_extraction_instructions LIKE '%Use the numeric Atlas Order #%';
COMMIT;
