namespace Aurora.Contracts;

public static class ArticleDocumentAccounts
{
    static bool Article(string? value)=>value?.Trim().TrimEnd('.').ToUpperInvariant() is "ARTICLE" or "ARTICLE FURNITURE";
    public static bool IsArticle(OrderDocumentDraft draft)=>Article(draft.MappingSender) || Article(draft.LogoCompany?.Name) || Article(draft.DocumentType);

    // Only the authenticated tenant's saved form rules enable this account mapping.
    public static void Configure(OrderDocumentDraft draft,IEnumerable<DocumentFormRule> rules)
    {
        draft.UseArticleTerminalAccounts=IsArticle(draft) && rules.Any(r=>r.UseArticleTerminalAccounts && Article(r.Issuer));
        if(draft.UseArticleTerminalAccounts)draft.MappingSender="Article";
        Apply(draft,draft.Order.TerminalCode);
    }

    public static void Apply(OrderDocumentDraft draft,string? terminal)
    {
        if(!draft.UseArticleTerminalAccounts)return;
        var shipper=terminal?.Trim().ToUpperInvariant() switch
        {
            "JAX"=>"ARTICLEJAX",
            "TLH"=>"ARTICLETLH",
            _=>""
        };
        SetParty("header","ARTICLE","Article Furniture");
        SetParty("pickup",shipper,shipper switch {"ARTICLEJAX"=>"Article - Jacksonville","ARTICLETLH"=>"Article - Tallahassee",_=>"Article"});
        draft.LogoCompany=null;
        draft.BillingEvidence="Bill To from the company's Article account mapping: ARTICLE.";
        draft.MappingQuestions=draft.MappingQuestions.Where(q=>q.Field!="BillTo").ToArray();

        void SetParty(string part,string code,string name)
        {
            if(!string.Equals(draft.AccountId(part),code,StringComparison.OrdinalIgnoreCase) ||
                (part=="pickup" && code=="") ||
                string.IsNullOrWhiteSpace((string?)typeof(TmsOrder).GetProperty(NovaImportAddress.Parties.Single(p=>p.Part==part).Properties[0])!.GetValue(draft.Order)))
            {
                var fields=NovaImportAddress.Parties.Single(p=>p.Part==part).Properties;
                foreach(var field in fields)typeof(TmsOrder).GetProperty(field)!.SetValue(draft.Order,field==fields[0]?name:"");
                draft.EditedAddressParts.Remove(part);
                if(part=="header")draft.BillToContact=draft.BillToPhone=draft.BillToEmail=null;
            }
            draft.SetAccountId(part,code);
        }
    }
}
