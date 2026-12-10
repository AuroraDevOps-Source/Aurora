using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using FirebirdSql.Data.FirebirdClient;

namespace Aurora.Integrations.Nova;

public sealed partial class FirebirdRoutingSource
{
    private static string PlanningState(SourceOrder row) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
    {
        row.BillToCode,row.DestinationTerminal,row.CustomerCode,row.Pieces,row.Weight,row.Cube,
        row.Customer,row.Address,row.Address2,row.Address3,row.Country,row.City,row.State,row.PostalCode,row.Latitude,row.Longitude,
        row.AppointmentFrom,row.AppointmentTo
    }))));

    private static async Task<string> ReadPlanningState(FbConnection db,FbTransaction tx,long stop,CancellationToken ct)
    {
        var row=await db.QuerySingleAsync<SourceOrder>(new CommandDefinition("""
            SELECT TRIM(h.PB_BILL_ID) AS BillToCode,TRIM(s.OPS_DELIVERY_TERMINAL) AS DestinationTerminal,
                TRIM(s.OPS_ACCTID) AS CustomerCode,h.PBTPIECE AS Pieces,h.PBTWEIGH AS Weight,h.PB_TTL_CUBE AS Cube,
                s.OPS_NAME AS Customer,s.OPS_ADDR1 AS Address,s.OPS_CITY AS City,s.OPS_STATE AS State,s.OPS_ZIP AS PostalCode,
                s.OPS_ADDR2 AS Address2,s.OPS_ADDR3 AS Address3,s.OPS_COUNTRY AS Country,
                s.OPS_LATITUDE AS Latitude,s.OPS_LONGITUDE AS Longitude,s.OPS_APPT_LOW AS AppointmentFrom,s.OPS_APPT_HIGH AS AppointmentTo
            FROM OPS_STOP_REC s JOIN OPS_HEADER h ON h.PB_ID=s.OPS_ORDER_ID WHERE s.OPS_STOP_ID=@stop
            """,new{stop},tx,cancellationToken:ct));
        return PlanningState(row);
    }
}
