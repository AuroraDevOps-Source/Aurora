using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aurora.Contracts;
using Dapper;
using FirebirdSql.Data.FirebirdClient;

using Aurora.Modules.Routing;

namespace Aurora.Integrations.Nova;

public sealed partial class FirebirdRoutingSource
{
    private sealed record Field(string Column,string Label,string Kind="text",int Length=80,bool ReadOnly=false);
    private static readonly Field[] FleetFields = [
        new("EH_UNIT_ID","Unit number",Length:14,ReadOnly:true),new("EH_UNIT_TYPE","Equipment type ID","number",ReadOnly:true),
        new("EH_DOMICILE","Terminal code",Length:12),new("EH_MAKE","Make",Length:50),new("EH_MODEL","Model",Length:50),new("EH_YEAR","Year","integer"),
        new("EH_VIN","VIN",Length:50),new("EH_TAG_NUMBER","License plate",Length:15),new("EH_TAG_STATE","Plate state",Length:2),
        new("EH_TOT_FIXED_COST_HR","Per Hour","number"),new("EH_TOT_VAR_COST_MI","Per Mile","number"),
        new("EH_EMPTY_WEIGHT","Empty weight","number"),new("EH_MAX_WEIGHT","Maximum weight","number"),new("EH_MAX_CUBE","Cubic Planning Capacity","integer"),
        new("EH_LENGTH","Exterior length","dimension"),new("EH_WIDTH","Exterior width","dimension"),new("EH_HEIGHT","Exterior height","dimension"),
        new("EH_INT_LENGTH","Interior length","dimension"),new("EH_INT_WIDTH","Interior width","dimension"),new("EH_INT_HEIGHT","Interior height","dimension"),
        new("EH_AXLES","Axles","integer"),new("EH_STD_START_TM","Default start (HHmm)","clock",4),new("EH_STD_END_TM","Default end (HHmm)","clock",4),
        new("EH_MAX_OPS_MINS_PER_DAY","Maximum operating minutes per day","integer"),new("EH_MAX_ROUTE_DURATION","Maximum route duration","integer"),
        new("EH_BREAK_DURATION","Break duration","integer"),new("EH_START_BREAK_AFTER_MINS","Break after (minutes)","integer")];
    private static readonly Field[] OrderFields = [
        new("PBNUM","PRO number","integer",ReadOnly:true),new("PB_STATUS","Status","integer"),new("PB_LOCATION","Terminal",ReadOnly:true),
        new("PBBOL","BOL / reference"),new("PBPURORD","Purchase order"),new("PB_CUST_ORD","Customer order"),
        new("PBTPIECE","Total pieces","number"),new("PBTWEIGH","Total weight","number"),new("PB_TTL_CUBE","Total cubes","number"),
        new("PBBNAME","Bill-to name",Length:40),new("PBBADDR1","Bill-to address",Length:50),new("PBBADDR2","Bill-to address 2",Length:50),
        new("PBBCITY","Bill-to city",Length:35),new("PBBSTATE","Bill-to state",Length:2),new("PBBZIP","Bill-to ZIP",Length:9),new("PBBCOUNTRY","Bill-to country",Length:4),
        new("PBBCONTACTNAME","Bill-to contact",Length:40),new("PBBCONTACTPHONE","Bill-to phone",Length:32),new("PBBCONTACTEMAIL","Bill-to email",Length:150),
        new("PB_BILL_ID","Bill-to account","account-id",12)];
    private static readonly Field[] StopFields = [
        new("OPS_NAME","Name",Length:40),new("OPS_ADDR1","Address",Length:50),new("OPS_ADDR2","Address 2",Length:50),new("OPS_ADDR3","Address 3",Length:50),
        new("OPS_CITY","City",Length:35),new("OPS_STATE","State",Length:2),new("OPS_ZIP","ZIP",Length:9),new("OPS_COUNTRY","Country",Length:4),
        new("OPS_CONTACT","Contact",Length:40),new("OPS_PHONE","Phone",Length:32),new("OPS_CONTACT_EMAIL","Email",Length:150),
        new("OPS_BOL","BOL"),new("OPS_PO","Purchase order"),new("OPS_APPT_LOW","Appointment start","datetime-local"),new("OPS_APPT_HIGH","Appointment end","datetime-local"),
        new("OPS_LATITUDE","Latitude","latitude"),new("OPS_LONGITUDE","Longitude","longitude"),new("OPS_ACCTID","Account","account-id",12)];
    private static void RecordKind(string kind) { if(kind is not ("fleet" or "orders"))throw new FormatException("Unknown Nova record type."); }
    public async Task<NovaRecordOptions> RecordOptions(CancellationToken ct)
    {
        await using var db=await Open(ct);
        var terminals=(await db.QueryAsync<TerminalDto>(new CommandDefinition("SELECT TRIM(LM_ID) AS Code, TRIM(LM_NAME) AS Name FROM LOCMAST ORDER BY LM_ID",cancellationToken:ct))).ToArray();
        var statuses=(await db.QueryAsync<NovaManifestStatus>(new CommandDefinition("SELECT CAST(CTS_ID AS INTEGER) AS Id,TRIM(CTS_DESC) AS Name FROM CT_STAT WHERE CTS_ORDER_VISIBLE='Y' OR CTS_ID=110 ORDER BY CTS_DESC",cancellationToken:ct))).ToArray();
        var types=(await db.QueryAsync<NovaEquipmentType>(new CommandDefinition("SELECT CTT_ID AS Id, TRIM(CTT_DESC) AS Name FROM CT_TYPE WHERE CTT_CODE<>'DRV' ORDER BY CTT_DESC",cancellationToken:ct))).ToArray();
        return new(terminals.Select(t=>t.Code).ToArray(),statuses){EquipmentTypes=types,TerminalNames=terminals.ToDictionary(t=>t.Code,t=>t.Name ?? "")};
    }
    public async Task<NovaRecordPage> RecordList(string kind,string? search,int page,CancellationToken ct,string? terminal=null,int? status=null,bool readyOnly=false,bool unknownTerminal=false,string? workQueue=null)
    {
        RecordKind(kind);
        if(workQueue is not null && (kind!="orders" || readyOnly || status is not null || workQueue is not ("held" or "appointments")))
            throw new FormatException("Choose one order view.");
        if(page<0 || page>100000 || search?.Length>100)throw new FormatException("Invalid search or page.");
        var pageSize = kind == "orders" ? 250 : 50;
        await using var db=await Open(ct);
        int[] pickupStatuses=[-1];
        if(kind=="orders")
        {
            await using var pg=await factory.OpenConnectionAsync(ct);
            var configured=await PickupReadyStatuses(pg,null,ct);
            if(configured.Length>0)pickupStatuses=configured;
        }
        var filter=string.IsNullOrWhiteSpace(search)?"":kind=="fleet"
            ? " AND (h.EH_UNIT_ID CONTAINING @search OR h.EH_DOMICILE CONTAINING @search OR h.EH_MAKE CONTAINING @search)"
            : " AND (CAST(h.PB_ID AS VARCHAR(30)) CONTAINING @search OR h.PB_ID=@nativeOrderId OR CAST(h.PBNUM AS VARCHAR(30)) CONTAINING @search OR h.PBBOL CONTAINING @search OR EXISTS(SELECT 1 FROM OPS_STOP_REC s WHERE s.OPS_ORDER_ID=h.PB_ID AND (s.OPS_NAME CONTAINING @search OR s.OPS_CITY CONTAINING @search)))";
        var sql=kind=="fleet" ? """
            SELECT h.EH_ID AS Id, TRIM(h.EH_UNIT_ID) AS Number, TRIM(t.CTT_DESC) AS Description,
                COALESCE(TRIM(h.EH_MAKE),'') AS Make, COALESCE(TRIM(h.EH_MODEL),'') AS Model,
                COALESCE(TRIM(h.EH_DOMICILE),'') AS Terminal, 'Active' AS Status,
                h.EH_MAX_WEIGHT AS Weight, h.EH_MAX_CUBE AS Cubes,
                h.EH_TOT_FIXED_COST_HR AS PerHour, h.EH_TOT_VAR_COST_MI AS PerMile,
                l.LM_ID AS KnownTerminal, TRIM(l.LM_ADDR1) AS Street, TRIM(l.LM_CITY) AS City, TRIM(l.LM_ZIP) AS PostalCode
            FROM EQUIP_HEADER h JOIN CT_TYPE t ON t.CTT_ID=h.EH_UNIT_TYPE
            LEFT JOIN LOCMAST l ON l.LM_ID=h.EH_DOMICILE
            WHERE h.EH_DELETE_DATE IS NULL AND t.CTT_CODE<>'DRV'
            """ : $"""
            SELECT h.PB_ID AS Id, COALESCE(CAST(NULLIF(h.PBNUM,0) AS VARCHAR(30)), 'FB-' || CAST(h.PB_ID AS VARCHAR(30))) AS Number,
                COALESCE((SELECT FIRST 1 TRIM(s.OPS_NAME) FROM OPS_STOP_REC s WHERE s.OPS_ORDER_ID=h.PB_ID AND s.OPS_TYPE=CASE WHEN h.PB_STATUS IN @pickupStatuses THEN 'P' ELSE 'D' END ORDER BY s.OPS_STOP_NUMBER),'') AS Description,
                {NativeRoutingSql.Terminal("h","currentStop")} AS Terminal, COALESCE(TRIM(t.CTS_DESC),'Unknown') AS Status,
                COALESCE(TRIM(t.CTS_CODE),'') AS StatusCode,
                CASE WHEN h.PB_STATUS IN @pickupStatuses THEN 'Pickup' ELSE 'Delivery' END AS WorkType,
                (SELECT FIRST 1 s.OPS_APPT_LOW FROM OPS_STOP_REC s WHERE s.OPS_ORDER_ID=h.PB_ID AND s.OPS_TYPE=CASE WHEN h.PB_STATUS IN @pickupStatuses THEN 'P' ELSE 'D' END ORDER BY s.OPS_STOP_NUMBER) AS AppointmentFrom,
                (SELECT FIRST 1 s.OPS_APPT_HIGH FROM OPS_STOP_REC s WHERE s.OPS_ORDER_ID=h.PB_ID AND s.OPS_TYPE=CASE WHEN h.PB_STATUS IN @pickupStatuses THEN 'P' ELSE 'D' END ORDER BY s.OPS_STOP_NUMBER) AS AppointmentTo,
                (SELECT FIRST 1 s.OPS_LATITUDE FROM OPS_STOP_REC s WHERE s.OPS_ORDER_ID=h.PB_ID AND s.OPS_TYPE=CASE WHEN h.PB_STATUS IN @pickupStatuses THEN 'P' ELSE 'D' END ORDER BY s.OPS_STOP_NUMBER) AS Latitude,
                (SELECT FIRST 1 s.OPS_LONGITUDE FROM OPS_STOP_REC s WHERE s.OPS_ORDER_ID=h.PB_ID AND s.OPS_TYPE=CASE WHEN h.PB_STATUS IN @pickupStatuses THEN 'P' ELSE 'D' END ORDER BY s.OPS_STOP_NUMBER) AS Longitude,
                l.LM_ID AS KnownTerminal,
                (SELECT COUNT(*) FROM OPS_STOP_REC s WHERE s.OPS_ORDER_ID=h.PB_ID AND s.OPS_TYPE=CASE WHEN h.PB_STATUS IN @pickupStatuses THEN 'P' ELSE 'D' END AND (s.OPS_DELIVERED_TIME IS NOT NULL OR (s.OPS_TYPE='P' AND s.OPS_PICKED_UP='Y'))) AS CompletedDeliveries,
                (SELECT COUNT(*) FROM OPS_STOP_REC s WHERE s.OPS_ORDER_ID=h.PB_ID AND s.OPS_TYPE=CASE WHEN h.PB_STATUS IN @pickupStatuses THEN 'P' ELSE 'D' END) AS Deliveries,
                (SELECT COUNT(*) FROM OPS_STOP_REC s WHERE s.OPS_ORDER_ID=h.PB_ID AND s.OPS_TYPE=CASE WHEN h.PB_STATUS IN @pickupStatuses THEN 'P' ELSE 'D' END
                    AND (s.OPS_LATITUDE IS NULL OR s.OPS_LONGITUDE IS NULL OR s.OPS_LATITUDE NOT BETWEEN -90 AND 90
                    OR s.OPS_LONGITUDE NOT BETWEEN -180 AND 180 OR (s.OPS_LATITUDE=0 AND s.OPS_LONGITUDE=0))) AS MissingCoordinates
            FROM OPS_HEADER h
            LEFT JOIN OPS_STOP_REC currentStop ON currentStop.OPS_STOP_ID=(SELECT FIRST 1 cs.OPS_STOP_ID FROM OPS_STOP_REC cs
                WHERE cs.OPS_ORDER_ID=h.PB_ID AND cs.OPS_TYPE=CASE WHEN h.PB_STATUS IN @pickupStatuses THEN 'P' ELSE 'D' END
                ORDER BY cs.OPS_STOP_NUMBER,cs.OPS_STOP_ID)
            LEFT JOIN CT_STAT t ON t.CTS_ID={NativeRoutingSql.Status("h","currentStop")}
            LEFT JOIN LOCMAST l ON l.LM_ID=({NativeRoutingSql.Terminal("h","currentStop")}) WHERE h.PB_TYPE='O' AND h.PB_DT_CANC IS NULL
            """;
        if(unknownTerminal)filter+=" AND l.LM_ID IS NULL";
        else if(!string.IsNullOrWhiteSpace(terminal))filter+=kind=="fleet"?" AND h.EH_DOMICILE=@terminal":$" AND ({NativeRoutingSql.Terminal("h","currentStop")})=@terminal";
        int[] readyStatuses=[];
        if(kind=="orders" && readyOnly)
        {
            await using var pg=await factory.OpenConnectionAsync(ct);
            readyStatuses=await ReadyStatuses(pg,null,ct);
            filter+=$" AND EXISTS(SELECT 1 FROM OPS_STOP_REC s WHERE s.OPS_ORDER_ID=h.PB_ID AND {NativeRoutingSql.Ready()})";
        }
        else if(kind=="orders" && status is not null)filter+=$" AND {NativeRoutingSql.Status("h","currentStop")}=@status";
        var args=new DynamicParameters(new { search=search?.Trim(),nativeOrderId=NovaOrderSearch.NativeId(search),terminal,status,readyStatuses,pickupStatuses,first=page*pageSize+1,last=page*pageSize+pageSize+1 });
        if(kind=="orders" && (readyOnly || workQueue is not null))
        {
            // Apply Aurora flags before Firebird pagination so hidden rows never consume a page.
            await using var pg=await factory.OpenConnectionAsync(ct);
            var flags=(await pg.QueryAsync<QueueFlag>(new CommandDefinition("""
                SELECT order_id AS OrderId, hold FROM aurora_order_routing
                WHERE tenant_id=@TenantId AND source_key=@SourceKey AND (hold OR appointment_required)
                """,new{tenant.TenantId,Options.SourceKey},cancellationToken:ct))).ToArray();
            var held=FlaggedOrders(flags.Where(f=>f.Hold && workQueue!="appointments"),"held",args);
            var required=FlaggedOrders(flags.Where(f=>!f.Hold && workQueue!="held"),"required",args);
            // Nova uses a lone start as a confirmed fixed time. A hold takes precedence.
            var awaiting=$"({required} AND (currentStop.OPS_APPT_LOW IS NULL OR (currentStop.OPS_APPT_HIGH IS NOT NULL AND currentStop.OPS_APPT_HIGH < currentStop.OPS_APPT_LOW)))";
            filter+=workQueue switch
            {
                "held"=>$" AND {held}",
                "appointments"=>$" AND {awaiting} AND currentStop.OPS_DELIVERED_TIME IS NULL AND (currentStop.OPS_TYPE IS DISTINCT FROM 'P' OR COALESCE(currentStop.OPS_PICKED_UP,'N')<>'Y')",
                _=>$" AND NOT {held} AND NOT {awaiting}"
            };
        }
        var rows=(await db.QueryAsync<RecordRow>(new CommandDefinition(sql+filter+(kind=="fleet"?" ORDER BY h.EH_UNIT_ID":" ORDER BY h.PB_ID DESC")+" ROWS @first TO @last",args,cancellationToken:ct))).ToArray();
        var routing=kind=="orders"?await OrderRouting(rows.Take(pageSize).Select(r=>r.Id).ToArray(),ct):new Dictionary<long,OrderRoutingRow>();
        var manifests=new Dictionary<long,long[]>();
        if(kind=="orders" && rows.Length>0)
        {
            var links=await db.QueryAsync<OrderManifestLink>(new CommandDefinition("""
                SELECT s.OPS_ORDER_ID AS OrderId, m.PB_ID AS ManifestNumber
                FROM OPS_STOP_REC s JOIN OPS_HEADER m ON m.PB_ID=s.OPS_MANIFEST_NUMBER
                WHERE s.OPS_ORDER_ID IN @ids AND m.PB_TYPE='M' AND m.PB_DT_CANC IS NULL AND NOT EXISTS(SELECT 1 FROM CT_STAT ms WHERE ms.CTS_ID=m.PB_STATUS AND TRIM(ms.CTS_CODE)='CPLT')
                UNION
                SELECT s.OPS_ORDER_ID AS OrderId, m.PB_ID AS ManifestNumber
                FROM OPS_STOP_REC s JOIN OPS_MANIFEST_STOPS link ON link.OSM_PKUP_DELV_ID=s.OPS_STOP_ID
                JOIN OPS_STOP_REC route ON route.OPS_STOP_ID=link.OSM_STOP_ID
                JOIN OPS_HEADER m ON m.PB_ID=route.OPS_ORDER_ID
                WHERE s.OPS_ORDER_ID IN @ids AND m.PB_TYPE='M' AND m.PB_DT_CANC IS NULL AND NOT EXISTS(SELECT 1 FROM CT_STAT ms WHERE ms.CTS_ID=m.PB_STATUS AND TRIM(ms.CTS_CODE)='CPLT')
                """,new { ids=rows.Take(pageSize).Select(r=>r.Id).ToArray() },cancellationToken:ct));
            manifests=links.GroupBy(l=>l.OrderId).ToDictionary(g=>g.Key,g=>g.Select(l=>l.ManifestNumber).Distinct().Order().ToArray());
        }
        return new(rows.Take(pageSize).Select(r=>new NovaRecordSummary(r.Id,r.Number,r.Description,r.Terminal,r.Status)
        {
            Make=r.Make, Model=r.Model,
            WorkType=r.WorkType,
            Hold=routing.GetValueOrDefault(r.Id)?.Hold??false,Hot=routing.GetValueOrDefault(r.Id)?.Hot??false,AppointmentRequired=routing.GetValueOrDefault(r.Id)?.AppointmentRequired??false,
            StatusCode=r.StatusCode,
            AppointmentFrom=r.AppointmentFrom, AppointmentTo=r.AppointmentTo, TimeZone=Options.TimeZoneId,
            Latitude=r.Latitude, Longitude=r.Longitude,
            Completed=r.Deliveries>0 && r.CompletedDeliveries==r.Deliveries,
            ManifestNumbers=manifests.GetValueOrDefault(r.Id)??[],
            ReceivingTerminal=r.WorkType=="Pickup"?null:routing.GetValueOrDefault(r.Id)?.ReceivingTerminal,
            Issues=kind=="fleet"
                ? DataRequirements.Fleet(r.Terminal,r.KnownTerminal is not null,r.Street,r.City,r.PostalCode,r.Weight,r.Cubes).Concat(DataRequirements.VehicleCosts(r.PerHour,r.PerMile)).ToArray()
                : DataRequirements.Order(r.Deliveries,r.WorkType!="Pickup" && routing.GetValueOrDefault(r.Id)?.ReceivingTerminal is not null?0:r.MissingCoordinates,r.Terminal,r.KnownTerminal is not null).Select(i=>r.WorkType=="Pickup"?i with {Message=i.Message.Replace("delivery","pickup",StringComparison.OrdinalIgnoreCase)}:i)
                    .Concat(r.CompletedDeliveries > 0 ? new[] { new DataRequirementIssue("order-delivered", "This stop is already completed in Nova.") } : []).ToArray()
        }).ToArray(),rows.Length>pageSize);
    }
    private sealed record QueueFlag(long OrderId,bool Hold);
    private static string FlaggedOrders(IEnumerable<QueueFlag> flags,string prefix,DynamicParameters args)
    {
        // Keep each IN list below Firebird's limit, even on large queues.
        var groups=new List<string>();
        foreach(var ids in flags.Select(f=>f.OrderId).Chunk(500))
        {
            var name=prefix+groups.Count+"_ids";
            args.Add(name,ids);
            groups.Add($"h.PB_ID IN @{name}");
        }
        return groups.Count==0?"(1=0)":"("+string.Join(" OR ",groups)+")";
    }
    private sealed class RecordRow {
        public string Make {get;set;}="";
        public string Model {get;set;}="";
        public string StatusCode {get;set;}="";
        public DateTime? AppointmentFrom {get;set;} public DateTime? AppointmentTo {get;set;}
        public double? Latitude {get;set;} public double? Longitude {get;set;}
        public long Id {get;set;} public string Number {get;set;}=""; public string Description {get;set;}=""; public string Terminal {get;set;}=""; public string Status {get;set;}="";
        public string WorkType {get;set;}="Delivery";
        public string? KnownTerminal {get;set;} public string? Street {get;set;} public string? City {get;set;} public string? PostalCode {get;set;}
        public double? PerHour {get;set;} public double? PerMile {get;set;}
        public double? Weight {get;set;} public double? Cubes {get;set;} public int Deliveries {get;set;} public int MissingCoordinates {get;set;}
        public int CompletedDeliveries {get;set;}
    }
    private sealed class OrderManifestLink { public long OrderId {get;set;} public long ManifestNumber {get;set;} }
    private sealed class StopIdentity { public long Id {get;set;} public string Kind {get;set;}=""; }
    private static string? Value(object? value)=>value is null or DBNull?null:value is DateTime date?date.ToString("yyyy-MM-ddTHH:mm:ss",CultureInfo.InvariantCulture):Convert.ToString(value,CultureInfo.InvariantCulture)?.TrimEnd();
    private static string Revision(NovaRecordPart[] parts)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(parts))));
    private static async Task<NovaRecordPart> ReadPart(FbConnection db,FbTransaction tx,string table,string key,long id,string part,string title,Field[] fields,CancellationToken ct)
    {
        var row=(IDictionary<string,object>)await db.QuerySingleAsync(new CommandDefinition($"SELECT {string.Join(',',fields.Select(f=>f.Column))} FROM {table} WHERE {key}=@id",new{id},tx,cancellationToken:ct));
        return new(part,title,fields.Select(f=>new NovaField(f.Column,f.Label,f.Kind,f.Length,f.ReadOnly,Value(row[f.Column]))).ToArray());
    }
    public async Task<long> ResolveOrderPro(string pro,CancellationToken ct)
    {
        var byId=pro.StartsWith("FB-",StringComparison.Ordinal);
        if(!long.TryParse(byId?pro[3..]:pro,out var number) || number<=0)throw new FormatException("A positive numeric PRO is required.");
        await using var db=await Open(ct);
        var ids=(await db.QueryAsync<long>(new CommandDefinition($"SELECT FIRST 2 PB_ID FROM OPS_HEADER WHERE {(byId?"PB_ID":"PBNUM")}=@number AND PB_TYPE='O' AND PB_DT_CANC IS NULL",new{number},cancellationToken:ct))).ToArray();
        if(ids.Length==0)throw new KeyNotFoundException("Order no longer exists or is not editable here.");
        if(ids.Length>1)throw new FormatException("More than one order has this PRO. Open it from the orders list.");
        return ids[0];
    }
    public async Task<NovaRecordDocument> ReadRecord(string kind,long id,CancellationToken ct)
    {
        RecordKind(kind);await using var db=await Open(ct);
        await using var tx=db.BeginTransaction(new FbTransactionOptions { TransactionBehavior=FbTransactionBehavior.Read|FbTransactionBehavior.Concurrency|FbTransactionBehavior.Wait });
        return await ReadRecord(db,tx,kind,id,false,ct);
    }
    private static async Task<NovaRecordDocument> ReadRecord(FbConnection db,FbTransaction tx,string kind,long id,bool locking,CancellationToken ct)
    {
        var sql=kind=="fleet"?"SELECT EH_ID FROM EQUIP_HEADER WHERE EH_ID=@id AND EH_DELETE_DATE IS NULL AND EH_UNIT_TYPE IN (SELECT CTT_ID FROM CT_TYPE WHERE CTT_CODE<>'DRV')":"SELECT PB_ID FROM OPS_HEADER WHERE PB_ID=@id AND PB_TYPE='O' AND PB_DT_CANC IS NULL";
        if(await db.QuerySingleOrDefaultAsync<long?>(new CommandDefinition(sql+(locking?" WITH LOCK":""),new{id},tx,cancellationToken:ct)) is null)throw new KeyNotFoundException("Record no longer exists or is not editable here.");
        var parts=new List<NovaRecordPart>();
        parts.Add(await ReadPart(db,tx,kind=="fleet"?"EQUIP_HEADER":"OPS_HEADER",kind=="fleet"?"EH_ID":"PB_ID",id,"header",kind=="fleet"?"Vehicle":"Order & bill-to",kind=="fleet"?FleetFields:OrderFields,ct));
        if(kind=="orders")
        {
            var stops=await db.QueryAsync<StopIdentity>(new CommandDefinition("SELECT OPS_STOP_ID AS Id, TRIM(OPS_TYPE) AS Kind FROM OPS_STOP_REC WHERE OPS_ORDER_ID=@id AND OPS_TYPE IN ('P','D') ORDER BY OPS_STOP_ID"+(locking?" WITH LOCK":""),new{id},tx,cancellationToken:ct));
            foreach(var stop in stops)parts.Add(await ReadPart(db,tx,"OPS_STOP_REC","OPS_STOP_ID",stop.Id,$"stop-{stop.Id}",stop.Kind=="P"?"Shipper / pickup":"Consignee / delivery",StopFields,ct));
        }
        var array=parts.ToArray();
        return new(id,kind=="fleet"?$"Vehicle · {array[0].Fields[0].Value}":$"Order · {id}",Revision(array),array);
    }
    private static object? ParseField(NovaField field,string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return null;
        if(field.Kind is "number" or "dimension" or "integer" or "latitude" or "longitude")
        {
            if(!decimal.TryParse(value,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var n) ||
                (field.Kind=="latitude" ? n is < -90 or >90 : field.Kind=="longitude" ? n is < -180 or >180 : n<0) ||
                (field.Kind=="integer" && (n!=decimal.Truncate(n) || n>int.MaxValue)) ||
                (field.Kind=="dimension" && (n>99999999 || decimal.Round(n,1)!=n)) ||
                (field.Kind=="number" && (n>999999999999 || decimal.Round(n,3)!=n)))throw new FormatException($"Enter a valid {field.Label.ToLowerInvariant()}.");
            return n;
        }
        if(field.Kind=="datetime-local")
        {
            if(!DateTime.TryParseExact(value,["yyyy-MM-ddTHH:mm","yyyy-MM-ddTHH:mm:ss"],CultureInfo.InvariantCulture,DateTimeStyles.None,out var dt))throw new FormatException($"Enter a valid {field.Label.ToLowerInvariant()}.");
            return DateTime.SpecifyKind(dt,DateTimeKind.Unspecified);
        }
        if(value.Length>field.MaxLength)throw new FormatException($"{field.Label} allows {field.MaxLength} characters.");
        if(field.Kind=="clock" && !TimeOnly.TryParseExact(value,"HHmm",CultureInfo.InvariantCulture,DateTimeStyles.None,out _))throw new FormatException("Use four digits for shift times, such as 0600 or 1800.");
        return value.Trim();
    }
    public async Task<NovaRecordDocument> SaveRecord(string kind,long id,NovaRecordEdit input,CancellationToken ct,bool rollbackOnly=false)
    {
        RecordKind(kind);
        string[] locationWarnings=[];
        if(kind=="orders" && addressLookup is not null)
        {
            var snapshot=await ReadRecord(kind,id,ct);
            if(input.Revision!=snapshot.Revision)throw new FormatException("This record changed in Nova. Close and reopen it before saving.");
            ValidateRecordFields(snapshot,input,true);
            // Resolve addresses before acquiring any Nova write locks; recheck the revision below.
            (input,locationWarnings)=await addressLookup.ResolveOrder(input,snapshot,ct);
        }
        await using var db=await Open(ct);
        await using var tx=db.BeginTransaction(new FbTransactionOptions{TransactionBehavior=FbTransactionBehavior.Write|FbTransactionBehavior.ReadCommitted|FbTransactionBehavior.NoRecVersion|FbTransactionBehavior.Wait,WaitTimeout=TimeSpan.FromSeconds(10)});
        var current=await ReadRecord(db,tx,kind,id,true,ct);
        if(input.Revision!=current.Revision)throw new FormatException("This record changed in Nova. Close and reopen it before saving.");
        if(input.Values is null || input.Values.Count!=current.Parts.Length)throw new FormatException("Incomplete record. Reload before saving.");
        foreach(var part in current.Parts)
        {
            if(!input.Values.TryGetValue(part.Key,out var values) || values.Count!=part.Fields.Length || part.Fields.Any(f=>!values.ContainsKey(f.Key)))throw new FormatException("Incomplete fields. Reload before saving.");
            var edits=new Dictionary<string,object?>();
            foreach(var field in part.Fields)
            {
                var value=values[field.Key];
                if(value==field.Value)continue;
                if(field.ReadOnly)throw new FormatException($"{field.Label} cannot be changed here.");
                edits[field.Key]=ParseField(field,value);
            }
            if(kind=="orders" && part.Key=="header" && edits.TryGetValue("PB_STATUS",out var status))
            {
                if(status is null || await db.ExecuteScalarAsync<int>(new CommandDefinition(
                    "SELECT COUNT(*) FROM CT_STAT WHERE CTS_ID=@status AND (CTS_ORDER_VISIBLE='Y' OR CTS_ID=110)",
                    new{status},tx,cancellationToken:ct))!=1)
                    throw new FormatException("Choose a valid order status.");
            }
            foreach(var key in new[]{"PB_BILL_ID","OPS_ACCTID"})
                if(edits.TryGetValue(key,out var account) && account is string accountId && !string.IsNullOrWhiteSpace(accountId)
                    && !await db.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT 1 FROM ACCOUNT WHERE AC_CUST=@accountId) FROM RDB$DATABASE",new{accountId},tx,cancellationToken:ct)))
                    throw new FormatException("Choose an account in this Nova database or enter the name manually.");
            if(part.Key.StartsWith("stop-"))
            {
                var start=(DateTime?)ParseField(part.Fields.Single(f=>f.Key=="OPS_APPT_LOW"),values["OPS_APPT_LOW"]);
                var end=(DateTime?)ParseField(part.Fields.Single(f=>f.Key=="OPS_APPT_HIGH"),values["OPS_APPT_HIGH"]);
                if((edits.ContainsKey("OPS_APPT_LOW") || edits.ContainsKey("OPS_APPT_HIGH")) && ((start is null)!=(end is null) || end<start))throw new FormatException("Provide both appointment times, with end at or after start.");
                if(addressLookup is null && edits.Keys.Any(k=>k is "OPS_ADDR1" or "OPS_ADDR2" or "OPS_ADDR3" or "OPS_CITY" or "OPS_STATE" or "OPS_ZIP" or "OPS_COUNTRY") && !edits.ContainsKey("OPS_LATITUDE") && !edits.ContainsKey("OPS_LONGITUDE"))
                { edits["OPS_LATITUDE"]=null;edits["OPS_LONGITUDE"]=null; }
                var lat=edits.TryGetValue("OPS_LATITUDE",out var a)?a:ParseField(part.Fields.Single(f=>f.Key=="OPS_LATITUDE"),values["OPS_LATITUDE"]);
                var lon=edits.TryGetValue("OPS_LONGITUDE",out var b)?b:ParseField(part.Fields.Single(f=>f.Key=="OPS_LONGITUDE"),values["OPS_LONGITUDE"]);
                if((lat is null)!=(lon is null))throw new FormatException("Provide both latitude and longitude, or leave both blank.");
            }
            if(edits.TryGetValue("EH_DOMICILE",out var terminal) && terminal is string code && !await db.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT 1 FROM LOCMAST WHERE LM_ID=@code) FROM RDB$DATABASE",new{code},tx,cancellationToken:ct)))throw new FormatException("Choose an existing Nova terminal code.");
            if(edits.Count==0)continue;
            var isStop=part.Key.StartsWith("stop-");var table=isStop?"OPS_STOP_REC":kind=="fleet"?"EQUIP_HEADER":"OPS_HEADER";var pk=isStop?"OPS_STOP_ID":kind=="fleet"?"EH_ID":"PB_ID";
            var args=new DynamicParameters();args.Add("id",isStop?long.Parse(part.Key[5..],CultureInfo.InvariantCulture):id);
            var sets=edits.Select((e,i)=>{args.Add("v"+i,e.Value);return e.Key+"=@v"+i;}).ToArray();
            if(await db.ExecuteAsync(new CommandDefinition($"UPDATE {table} SET {string.Join(',',sets)} WHERE {pk}=@id",args,tx,cancellationToken:ct))!=1)throw new FormatException("Record changed while saving.");
        }
        var saved=await ReadRecord(db,tx,kind,id,false,ct);
        if(rollbackOnly)await tx.RollbackAsync(ct);else await tx.CommitAsync(ct);
        return saved with { LocationWarnings=locationWarnings };
    }
}
