using System.Text.Json;
using Npgsql;
using FirebirdSql.Data.FirebirdClient;
using Microsoft.AspNetCore.DataProtection;
const string tenant="59bd6e9d-0f28-4a9a-9667-65f4c8b5fea0";
await using var pg=new NpgsqlConnection(Environment.GetEnvironmentVariable("ConnectionStrings__Aurora"));
await pg.OpenAsync();
await using(var context=new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,false),set_config('app.user_id','01a08138-7cb9-7a10-8bd8-450a7bfd755e',false)",pg)) {context.Parameters.AddWithValue("tenant",tenant);await context.ExecuteNonQueryAsync();}
await using var get=new NpgsqlCommand("SELECT nova::text FROM tenant_settings WHERE tenant_id=@tenant",pg);
get.Parameters.AddWithValue("tenant",Guid.Parse(tenant));
using var stored=JsonDocument.Parse((string)(await get.ExecuteScalarAsync())!);
var n=stored.RootElement;
string Field(string key)=>n.GetProperty(key).GetString()!;
if(Field("Host")!="172.23.0.5"||!Field("Database").Equals(@"D:\db\Murrows\OPERATIONS.FDB",StringComparison.OrdinalIgnoreCase))throw new Exception("Unexpected database target");
var protector=DataProtectionProvider.Create(new DirectoryInfo("/keys"),b=>b.SetApplicationName("Aurora")).CreateProtector("Aurora.NovaUserPassword.v1");
var cs=new FbConnectionStringBuilder{DataSource=Field("Host"),Port=n.GetProperty("Port").GetInt32(),Database=Field("Database"),UserID=Field("UserName"),Password=protector.Unprotect(Field("ProtectedPassword")),Charset="UTF8",ConnectionTimeout=10,Pooling=false};
await using var db=new FbConnection(cs.ConnectionString);await db.OpenAsync();
await using var tx=db.BeginTransaction(new FbTransactionOptions{TransactionBehavior=FbTransactionBehavior.Read|FbTransactionBehavior.ReadCommitted|FbTransactionBehavior.RecVersion|FbTransactionBehavior.Wait});
string[] queries=["SELECT MON$DATABASE_NAME FROM MON$DATABASE","SELECT PB_TYPE,PB_STATUS,COUNT(*) AS RECORDS FROM OPS_HEADER WHERE PB_DT_CANC IS NULL GROUP BY PB_TYPE,PB_STATUS","SELECT PB_ID,PBNUM,PBBOL,PBPURORD,PB_STATUS,PB_LOCATION,PBBNAME,PB_BILL_ID,PBBADDR1,PBBADDR2,PBBCITY,PBBSTATE,PBBZIP,PBTPIECE,PBTWEIGH,PB_TTL_CUBE FROM OPS_HEADER WHERE PB_TYPE='O' AND PB_DT_CANC IS NULL AND PBNUM IN (28994945,28996296,28996080,28999324,28979391) ORDER BY PB_ID","SELECT s.OPS_ORDER_ID,s.OPS_TYPE,s.OPS_NAME,s.OPS_ADDR1,s.OPS_ADDR2,s.OPS_CITY,s.OPS_STATE,s.OPS_ZIP,s.OPS_LATITUDE,s.OPS_LONGITUDE FROM OPS_STOP_REC s JOIN OPS_HEADER h ON h.PB_ID=s.OPS_ORDER_ID WHERE h.PBNUM IN (28994945,28996296,28996080,28999324,28979391) ORDER BY s.OPS_ORDER_ID,s.OPS_STOP_NUMBER"];
foreach(var sql in queries){await using var cmd=new FbCommand(sql,db,tx);await using var reader=await cmd.ExecuteReaderAsync();while(await reader.ReadAsync()){var row=new Dictionary<string,object?>();for(int i=0;i<reader.FieldCount;i++)row[reader.GetName(i)]=reader.IsDBNull(i)?null:reader.GetValue(i);Console.WriteLine(JsonSerializer.Serialize(row));}}
await tx.RollbackAsync();


