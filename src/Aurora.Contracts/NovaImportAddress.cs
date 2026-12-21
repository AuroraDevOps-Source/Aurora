namespace Aurora.Contracts;

public sealed class NovaImportAddress
{
    public string Code {get;set;}="";
    public string Name {get;set;}="";
    public string Address {get;set;}="";
    public string Address2 {get;set;}="";
    public string Address3 {get;set;}="";
    public string City {get;set;}="";
    public string State {get;set;}="";
    public string Zip {get;set;}="";
    public string Country {get;set;}="";
    public double? Latitude {get;set;}
    public double? Longitude {get;set;}

    static string Clean(string? value)=>(value??"").Trim().ToUpperInvariant();
    public static NovaImportAddress? Match(IEnumerable<NovaImportAddress> accounts,string name,string city,string state,string zip)
    {
        if(string.IsNullOrWhiteSpace(name))return null;
        var matches=accounts.Where(a=>Clean(a.Name)==Clean(name)
            && (string.IsNullOrWhiteSpace(city)||Clean(a.City)==Clean(city))
            && (string.IsNullOrWhiteSpace(state)||Clean(DocumentPartyAddress.RegionCode(a.State))==Clean(DocumentPartyAddress.RegionCode(state)))
            && (string.IsNullOrWhiteSpace(zip)||Clean(a.Zip).Replace("-","")==Clean(zip).Replace("-",""))
            && !string.IsNullOrWhiteSpace(a.Address)).Take(2).ToArray();
        return matches.Length==1?matches[0]:null;
    }

    public static readonly (string Part,string Label,string[] Properties)[] Parties=[
        ("pickup","Shipper",["Shipper","OriginAddress","OriginAddress2","OriginCity","OriginState","OriginPostalCode","OriginCountry"]),
        ("delivery","Consignee",["Customer","Address","Address2","City","State","PostalCode","Country"]),
        ("header","Bill to",["BillTo","BillToAddress","BillToAddress2","BillToCity","BillToState","BillToPostalCode","BillToCountry"])];

    public const string AmbiguousBillTo = "Bill to: multiple Nova accounts match this name. Enter the bill-to account ID.";

    public static Dictionary<string,NovaImportAddress> Apply(OrderDocumentDraft draft,IEnumerable<NovaImportAddress> accounts,
        IReadOnlyDictionary<string,NovaImportAddress?>? dailyBillToMatches=null)
    {
        var result=new Dictionary<string,NovaImportAddress>();var messages=new List<string>();
        draft.BillToAccountNotFound=false;
        foreach(var (part,label,properties) in Parties)
        {
            string Get(int i)=>(string?)typeof(TmsOrder).GetProperty(properties[i])!.GetValue(draft.Order)??"";
            var code=Clean(draft.AccountId(part));
            if(part=="pickup" && draft.UseArticleTerminalAccounts && code.Length==0)continue;
            if(code.Length==0 && string.IsNullOrWhiteSpace(Get(0)))continue;
            var match=part=="header" && code.Length==0 && draft.DailyReportBillToName is not null && dailyBillToMatches is not null
                ? dailyBillToMatches.GetValueOrDefault(draft.BillToLookupName().Trim())
                : code.Length==0?Match(accounts,Get(0),Get(3),Get(4),Get(5)):accounts.FirstOrDefault(a=>Clean(a.Code)==code);
            if(match is null)
            {
                if (part=="header" && code.Length==0 && draft.DailyReportBillToName is not null &&
                    dailyBillToMatches?.ContainsKey(draft.BillToLookupName().Trim())==true)
                {
                    messages.Add(AmbiguousBillTo);
                    continue;
                }
                if(part=="header")
                {
                    draft.BillToAccountNotFound=true;
                    draft.NativeStatusId=NovaDocumentImport.MissingBillToStatus;
                    messages.Add($"Bill to: no matching Nova account; order status set to {NovaDocumentImport.MissingBillToStatus}.");
                }
                messages.Add(part=="header" && string.Equals(draft.DocumentType,"Lykes",StringComparison.OrdinalIgnoreCase) && code.Length>0
                    ? $"Bill to: printed account {code} was not found in Nova; kept the imported billing details without an account link."
                    : $"{label}: no unique Nova address match; kept the imported address.");
                continue;
            }
            if(draft.EditedAddressParts?.Contains(part)==true)
            {
                if(code.Length>0)result[part]=match;
                messages.Add($"{label}: kept the reviewed address.");
                continue;
            }
            draft.SetAccountId(part,match.Code.Trim());
            string[] values=[match.Name,match.Address,match.Address2,match.City,DocumentPartyAddress.RegionCode(match.State),match.Zip,NovaDocumentImport.CountryCode(match.Country)];
            for(var i=code.Length>0 && !string.IsNullOrWhiteSpace(Get(0))?1:0;i<properties.Length;i++)if(!(part=="header" && draft.LogoCompany is not null && !string.IsNullOrWhiteSpace(Get(i))) && (!string.IsNullOrWhiteSpace(match.Address) || !string.IsNullOrWhiteSpace(values[i])))typeof(TmsOrder).GetProperty(properties[i])!.SetValue(draft.Order,values[i]?.Trim()??"");
            result[part]=match;messages.Add($"{label}: using the address from Nova account {match.Code.Trim()}.");
        }
        draft.AddressLookupMessages=messages.ToArray();return result;
    }
}
