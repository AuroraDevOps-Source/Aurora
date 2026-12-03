using Aurora.Client;
using Aurora.Contracts;

ProductDto[] apps=[new("aurora","Aurora",null,null,false),new("freightops","FreightOps",null,"https://covan.example.invalid/",false),new("hub","Integration Hub",null,"https://hub.example.invalid/",false)];
var menu=new TenantNavigationSettings{Optimization=false,DataEntry=false,FreightOps=true,Hub=false,Nova=false};
Check(ProductWorkspace.LandingRoute(menu,apps)=="/workspace/freightops","enabled FreightOps opens without a per-user role");
menu.FreightOps=false;menu.Hub=true;
Check(ProductWorkspace.LandingRoute(menu,apps)=="/workspace/hub","enabled Hub opens without a per-user role");
menu.Hub=false;menu.DataEntry=true;
Check(ProductWorkspace.LandingRoute(menu,apps)=="/data-entry","Data Entry works independently of Optimization");
menu.DataEntry=false;menu.Optimization=true;
Check(ProductWorkspace.LandingRoute(menu,apps)=="/aurora/orders","Optimization follows the tenant switch");
menu.Optimization=false;
Check(ProductWorkspace.LandingRoute(menu,apps)==null,"disabled tabs never become a landing route");
Console.WriteLine("5 tenant tab navigation checks passed.");
static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
