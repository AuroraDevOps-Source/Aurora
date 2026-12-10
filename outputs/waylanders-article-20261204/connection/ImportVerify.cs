using System.Text.Json;
using Aurora.Api.Features.Routing;
using Aurora.Contracts;
using Aurora.Infrastructure.Data;
using Aurora.Infrastructure.Tenancy;
using Aurora.Integrations.Nova;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

static class ImportVerify
{
    public static async Task Run(ITenantContext tenant,IConfiguration config,NpgsqlConnectionFactory factory,FirebirdRoutingSource source,FirebirdRoutingOptions options)
    {
        var history=new OrderImportHistoryStore(factory,tenant,NullLogger<OrderImportHistoryStore>.Instance);
        var conversion=new OrderDocumentConversion(tenant,config,new Clients(),factory,history,source,Options.Create(options));
        var choices=await source.RecordOptions(default);
        if(!new[]{"JAX","TLH"}.All(choices.Terminals.Contains))throw new Exception("Missing dropdown terminals");
        Console.WriteLine(JsonSerializer.Serialize(new{Dropdown=choices.Terminals.Where(t=>t is "JAX" or "TLH").Select(t=>new{Code=t,Name=choices.TerminalNames[t]})}));
        foreach(var (file,count) in new[]{("Atlas.pdf",6)})
        {
            await using var stream=File.OpenRead("/tmp/"+file);
            var result=await conversion.Convert(new FormFile(stream,0,stream.Length,"file",file),null,default,deferAddressLookup:true,reportProgress:p=>Console.WriteLine(file+": "+p));
            if((result as IValueHttpResult)?.Value is not List<OrderDocumentDraft> rows)throw new Exception(JsonSerializer.Serialize((result as IValueHttpResult)?.Value));
            await File.WriteAllTextAsync("/tmp/"+file+".review.json",JsonSerializer.Serialize(rows,new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            if(rows.Count!=count || rows.Any(r=>r.ExtractionError is not null || !r.UseArticleTerminalAccounts || r.BillToAccountId!="ARTICLE"))throw new Exception("Unexpected conversion: "+file+" count="+rows.Count);
            foreach(var (terminal,shipper) in new[]{("JAX","ARTICLEJAX"),("TLH","ARTICLETLH"),("","")})
            {
                var copies=JsonSerializer.Deserialize<List<OrderDocumentDraft>>(JsonSerializer.Serialize(rows))!;
                foreach(var row in copies){row.Order.TerminalCode=terminal;row.Order.TerminalId=null;}
                await source.ResolveDocumentAddresses(copies,default);
                for(int i=0;i<copies.Count;i++)
                {
                    var row=copies[i];
                    if(row.ShipperAccountId!=shipper || row.BillToAccountId!="ARTICLE" || row.Order.Customer!=rows[i].Order.Customer || row.AddressLookupMessages.Any(m=>m.Contains("unavailable",StringComparison.OrdinalIgnoreCase)))throw new Exception("Branch mapping failed");
                }
                Console.WriteLine(JsonSerializer.Serialize(new{File=file,Orders=copies.Count,Terminal=terminal,Shipper=shipper,BillTo="ARTICLE",ConsigneesPreserved=true,LiveAddressesResolved=true}));
            }
            if(file=="Atlas.pdf")
            {
                var expected=new Dictionary<string,(int Lines,decimal Weight)>{{"3860024",(1,202.83m)},{"3861707",(3,381.60m)},{"3833862",(9,859.89m)},{"3864685",(1,114.64m)},{"3866972",(2,238m)},{"3861689",(2,310.85m)}};
                foreach(var row in rows)
                {
                    if(!expected.ContainsKey(row.BillOfLading))throw new Exception("Unexpected Atlas BOL");
                }
            }
            Console.WriteLine(JsonSerializer.Serialize(new{File=file,Passed=true,Orders=rows.Count,ImportId=rows.First().ImportId,Details=rows.Select(r=>new{r.BillOfLading,r.SourcePages,Questions=r.MappingQuestions.Select(q=>q.Field),r.Order.Pieces,r.Order.Weight})}));
        }
        Console.WriteLine("PASS Published conversion services, Article mappings and optional terminal checks. No shipment records created.");
    }
    sealed class Clients:IHttpClientFactory {public HttpClient CreateClient(string name)=>new(new HttpClientHandler{AllowAutoRedirect=false});}
}
