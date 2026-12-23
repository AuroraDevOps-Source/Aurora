using Aurora.Contracts;
using Aurora.Modules.Routing;
using Aurora.Modules.Routing.Optimization;
using System.Text.Json.Nodes;

static class DwellChecks
{
    public static void Run(Action<bool,string> check,Action<Action,string> reject)
    {
        var dock=new DwellInput{Shipment="LTL",Pallets=4};
        var wg=new DwellInput{Shipment="White Glove",Service="WG4 Assembly"};
        check(WorkflowDwell.Resolve(dock,"White Glove","WG4").Service==wg.Service,"saved service code resolves to WG4");
        check(WorkflowDwell.Resolve(dock,"Small Parcel","WG4").Service=="","incompatible promise cannot assign assembly to parcel");
        check(StopDwell.Calculate(wg with {Product="Canopy bed",ProductMinutes=100}).Minutes==100,"custom product estimate sets assembly minimum");
        var customer=new CustomerPlanning{MinutesPerPiece=5,MinutesPerCube=1};
        check(StopDwell.Calculate(wg with {CustomerSeconds=customer.ServiceSeconds(0,4,20,55,null)}).Minutes==75,"piece and cube handling can exceed service minimum");
        check(StopDwell.Calculate(dock).Minutes==45 && StopDwell.Calculate(dock with {Kind="Pickup",Pallets=7}).Minutes==60,"commercial dock pallet tiers");
        check(StopDwell.Calculate(dock with {Liftgate=true,Inside=true}).Minutes==87.5,"accessorials added to dock tier");
        check(StopDwell.Calculate(wg with {Product="Bedroom suite",Flights=2}).Minutes==115,"product floor plus stairs");
        check(StopDwell.Calculate(wg with {Service="WG6 Installation and haul-away",HaulAway=true,Inside=true}).Minutes==120,"included services counted once");
        check(StopDwell.Calculate(new(){Kind="Terminal",CustomerSeconds=100}).Minutes==105,"terminal ignores final customer rate");
        check(StopDwell.Calculate(new(){FallbackSeconds=600}).Minutes==10,"unknown shipment respects source fallback");
        check(StopDwell.Calculate(new(){Shipment="Small Parcel",Pieces=3}).Minutes==20,"multi-piece parcel");
        check(StopDwell.Calculate(dock with {CustomerSeconds=600,SetupSeconds=120}).Minutes==12,"existing customer rate and setup");
        reject(()=>StopDwell.Calculate(wg with {Kind="Pickup"}),"delivery-only service rejected at pickup");
        reject(()=>StopDwell.Calculate(wg with {Flights=int.MaxValue}),"reject excessive dwell");
        var root=RoutingInput.Parse("""
            {"locations":[{"id":"a"},{"id":"b"}],"vehicles":[{"id":"truck"}],
             "orders":{"deliveries":[{"id":"a","delivery":{"locationId":"a"}},{"id":"b","delivery":{"locationId":"b"}}]},
             "reporting":{"orders":{"a":{"destinationKey":"site"},"b":{"destinationKey":"site"}}}}
            """);
        var json=root.ToJsonString();
        foreach(var id in new[]{"a","b"})json=StopDwell.Edit(json,id,dock);
        root=RoutingInput.Parse(CustomerPlanningRequest.GroupLocations(RoutingInput.Prepare(json)));
        check(RoutingInput.Items(root["locations"]).Single()["stopProperties"]!["preparationDuration"]!.GetValue<int>()==1200 &&
              RoutingInput.Orders(root).Sum(o=>RoutingInput.CustomerTask(o)!["duration"]!.GetValue<int>())==3000,
              "shared PTV visit has one setup and two handling tasks");
        var changed=RoutingInput.Parse(StopDwell.Edit(root.ToJsonString(),"b",wg));
        FleetSettings.ReadFrom(changed).ApplyTo(changed);
        check(RoutingInput.Orders(changed).Select(o=>RoutingInput.CustomerTask(o)!["duration"]!.GetValue<int>()).SequenceEqual(new[]{1500,3600}),
            "order edit and fleet changes preserve independent durations");
        check(RoutingInput.Items(changed["locations"]).Count()==2,"changing shared setup isolates the edited location");
        var origin=new TerminalDto{Id=Guid.NewGuid(),Code="A",Latitude=40,Longitude=-80};
        var end=new TerminalDto{Id=Guid.NewGuid(),Code="B",Latitude=41,Longitude=-81};
        var seed=RoutingInput.Parse(json);
        seed["reporting"]!["terminal"]="A";
        seed["locations"]!.AsArray().Add(new JsonObject{["id"]="DEPOT"});
        seed["depots"]=new JsonArray(new JsonObject{["id"]="DEPOT",["locationId"]="DEPOT"});
        seed["vehicles"]![0]!["start"]=new JsonObject{["locationId"]="DEPOT"};
        seed["vehicles"]![0]!["end"]=new JsonObject{["locationId"]="DEPOT"};
        var transfer=LineHaulPlanning.Prepare(seed.ToJsonString(),origin,end);
        var updated=StopDwell.Edit(transfer,"a",new(){Kind="Terminal",Service="Quick turn"});
        var restored=RoutingInput.Parse(LineHaulPlanning.RestoreDestination(transfer,updated));
        check(RoutingInput.Items(restored["locations"]).Single(l=>RoutingInput.Text(l["id"])=="NODE-B")["stopProperties"]!["preparationDuration"]!.GetValue<int>()==1800
            && RoutingInput.Orders(restored).All(o=>RoutingInput.CustomerTask(o)!["duration"]!.GetValue<int>()==0),"linehaul restore keeps a single shared transfer setup");
    }
}
