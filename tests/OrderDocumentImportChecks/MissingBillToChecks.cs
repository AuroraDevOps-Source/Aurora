using Aurora.Api.Features.Routing;
using Aurora.Contracts;

static class MissingBillToChecks
{
    public static void Run(Action<bool,string> check,NovaRecordDocument template)
    {
        var account=new NovaImportAddress{Code="PAYER",Name="Known payer",Address="100 Nova Street"};
        OrderDocumentDraft Draft(string name="Unknown payer",string code="")=>new()
        {
            NativeStatusId=111,DocumentType="Lykes",BillToAccountId=code,
            Order=new(){BillTo=name,BillToAddress="Printed billing address"}
        };
        Dictionary<string,string?> Header(OrderDocumentDraft draft,int status=111)=>
            NovaDocumentImport.Build(draft,template,status,TimeZoneInfo.Utc).Values["header"];

        var missing=Draft();
        var matches=NovaImportAddress.Apply(missing,[account]);
        check(!matches.ContainsKey("header") && missing.BillToAccountNotFound && missing.NativeStatusId==21,
            "An unmatched Bill To name sets review status 21");
        var header=Header(missing);
        check(header["PB_STATUS"]=="21" && string.IsNullOrEmpty(header["PB_BILL_ID"]),
            "An unmatched Bill To overrides the submitted status and has no native account link");
        check(header["PBBNAME"]=="Unknown payer" && header["PBBADDR1"]=="Printed billing address",
            "Status 21 retains the imported billing details");

        var missingCode=Draft(account.Name,"MISSING");
        NovaImportAddress.Apply(missingCode,[account]);
        header=Header(missingCode);
        check(missingCode.NativeStatusId==21 && missingCode.BillToAccountId=="MISSING" && string.IsNullOrEmpty(header["PB_BILL_ID"]),
            "An unknown printed account code stays reviewable but is not written as a Nova account link");
        check(missingCode.AddressLookupMessages.Any(m=>m.Contains("status set to 21")),
            "The missing-account lookup explains the status change");

        foreach(var code in new[]{"",account.Code})
        {
            var found=Draft(account.Name,code);
            NovaImportAddress.Apply(found,[account]);
            header=Header(found);
            check(!found.BillToAccountNotFound && found.NativeStatusId==111 && header["PB_STATUS"]=="111" && header["PB_BILL_ID"]==account.Code,
                "A Bill To matched by "+(code.Length==0?"name":"code")+" keeps the chosen status and account link");
        }
        var selected21=Draft(account.Name,account.Code);
        selected21.NativeStatusId=21;
        NovaImportAddress.Apply(selected21,[account]);
        check(Header(selected21,21)["PB_BILL_ID"]==account.Code,
            "An operator-selected status 21 does not remove a valid Bill To link");

        var otherMissing=Draft(account.Name);
        otherMissing.Order.Shipper="Unknown shipper";otherMissing.Order.Customer="Unknown consignee";
        NovaImportAddress.Apply(otherMissing,[account]);
        check(otherMissing.NativeStatusId==111 && !otherMissing.BillToAccountNotFound,
            "Missing shipper and consignee matches do not change the order status");
        var blank=Draft("");
        NovaImportAddress.Apply(blank,[]);
        check(blank.NativeStatusId==111 && !blank.BillToAccountNotFound,
            "A blank Bill To does not claim a failed account lookup");

        var reviewed=Draft();reviewed.EditedAddressParts.Add("header");
        NovaImportAddress.Apply(reviewed,[]);
        check(reviewed.NativeStatusId==21 && reviewed.Order.BillToAddress=="Printed billing address",
            "A reviewed billing address still gets status 21 when its account is missing");
        missingCode.BillToAccountId=account.Code;missingCode.NativeStatusId=111;
        NovaImportAddress.Apply(missingCode,[account]);
        check(!missingCode.BillToAccountNotFound && Header(missingCode)["PB_BILL_ID"]==account.Code && missingCode.NativeStatusId==111,
            "A corrected account clears the missing-account result and preserves the newly chosen status");

        var daily=Draft();daily.DailyReportBillToName=daily.Order.BillTo;
        NovaImportAddress.Apply(daily,[],new Dictionary<string,NovaImportAddress?>());
        check(daily.NativeStatusId==21 && daily.BillToAccountNotFound,
            "A daily report with no indexed Bill To match also gets status 21");
        var ambiguous=Draft();ambiguous.DailyReportBillToName=ambiguous.Order.BillTo;
        NovaImportAddress.Apply(ambiguous,[],new Dictionary<string,NovaImportAddress?>{{ambiguous.Order.BillTo,null}});
        check(ambiguous.NativeStatusId==111 && !ambiguous.BillToAccountNotFound && ambiguous.AddressLookupMessages.Contains(NovaImportAddress.AmbiguousBillTo),
            "An ambiguous daily-report account retains its existing review requirement");
        var parsed=OrderDocumentImport.Parse("""[{"BillToAccountNotFound":true,"NativeStatusId":21,"Order":{"BillTo":"Unknown payer"}}]""").Single();
        check(!parsed.BillToAccountNotFound && parsed.NativeStatusId is null,
            "Document extraction cannot assert that a Nova account lookup failed");
    }
}
