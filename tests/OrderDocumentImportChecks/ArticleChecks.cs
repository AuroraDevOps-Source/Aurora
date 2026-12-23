using Aurora.Contracts;

static class ArticleChecks
{
    public static void Run(Action<bool,string> check)
    {
        var rules=new[]{new DocumentFormRule{Issuer="Article",UseArticleTerminalAccounts=true}};
        var draft=new OrderDocumentDraft{MappingSender="ARTICLE.",MappingForm="Delivery Ticket",BillOfLading="SAMPLE-42",
            MappingQuestions=[new(){Field="BillTo"},new(){Field="BOL"}],Order=new(){Customer="Sample consignee"}};
        ArticleDocumentAccounts.Configure(draft,rules);
        check(draft.UseArticleTerminalAccounts && draft.BillToAccountId=="ARTICLE" && draft.Order.Shipper=="Article" && draft.ShipperAccountId=="" && draft.Order.TerminalCode is null,"Article leaves origin optional and sets Bill To without guessing a branch");
        check(draft.MappingQuestions is [{Field:"BOL"}],"Article resolves only the Bill To question");
        var accounts=new[]{new NovaImportAddress{Code="ARTICLE",Name="Article Furniture",Address="Billing street",City="Vancouver"},
            new NovaImportAddress{Code="ARTICLEJAX",Name="Article - Jacksonville",Address="JAX street",City="Jacksonville"},
            new NovaImportAddress{Code="ARTICLETLH",Name="Article - Tallahassee",Address="TLH street",City="Tallahassee"}};
        NovaImportAddress.Apply(draft,accounts);
        check(draft.ShipperAccountId=="" && draft.Order.OriginAddress=="" && draft.Order.BillToCity=="Vancouver","Unselected Article origin does not borrow a payer address");
        foreach(var (terminal,code,city) in new[]{("JAX","ARTICLEJAX","Jacksonville"),("TLH","ARTICLETLH","Tallahassee"),(" jax ","ARTICLEJAX","Jacksonville")})
        {
            draft.EditedAddressParts.Add("pickup");draft.Order.OriginAddress="previous reviewed branch";
            ArticleDocumentAccounts.Apply(draft,terminal);
            NovaImportAddress.Apply(draft,accounts);
            check(draft.ShipperAccountId==code && draft.Order.OriginCity==city && draft.Order.OriginAddress!="previous reviewed branch" && draft.BillToAccountId=="ARTICLE" && draft.Order.BillToCity=="Vancouver","Article terminal change replaces the shipper address and retains Bill To: "+terminal);
        }
        ArticleDocumentAccounts.Apply(draft,null);NovaImportAddress.Apply(draft,accounts);
        check(draft.ShipperAccountId=="" && draft.Order.Shipper=="Article" && draft.Order.OriginAddress=="" && draft.BillToAccountId=="ARTICLE","Clearing origin removes stale branch data and keeps Article billing");
        ArticleDocumentAccounts.Apply(draft,"OTHER");
        check(draft.ShipperAccountId=="" && draft.Order.Customer=="Sample consignee","Unmapped origins never guess a branch or alter the consignee");
        ArticleDocumentAccounts.Apply(draft,"MCO");
        check(draft.ShipperAccountId=="" && draft.BillToAccountId=="ARTICLE","MCO has no approved Article branch mapping and does not change the payer");
        var otherTenant=new OrderDocumentDraft{MappingSender="Article",UseArticleTerminalAccounts=true,Order=new(){Shipper="Untouched"}};
        ArticleDocumentAccounts.Configure(otherTenant,[]);
        check(!otherTenant.UseArticleTerminalAccounts && otherTenant.BillToAccountId=="" && otherTenant.Order.Shipper=="Untouched","A client flag cannot enable Article accounts without tenant configuration");
        var otherForm=new OrderDocumentDraft{MappingSender="Other issuer"};ArticleDocumentAccounts.Configure(otherForm,rules);
        check(!otherForm.UseArticleTerminalAccounts && otherForm.BillToAccountId=="","Other issuers are unaffected");
        var logo=new OrderDocumentDraft{LogoCompany=new("Article",1)};ArticleDocumentAccounts.Configure(logo,rules);ArticleDocumentAccounts.Configure(logo,rules);
        check(logo.UseArticleTerminalAccounts && logo.MappingSender=="Article","Article logo recognition survives repeated server validation");
    }
}
