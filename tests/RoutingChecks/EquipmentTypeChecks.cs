using Aurora.Contracts;
using System.Text.Json;

static class EquipmentTypeChecks
{
    public static void Run(Action<bool,string> check)
    {
        check(EquipmentTypeTemplate.Cube(180,90,78)==731 && EquipmentTypeTemplate.Cube(null,90,78)==null,"inch dimensions produce whole cubic feet only when complete");
        var exact=new InteriorMeasurements(190m/12,91m/12,80m/12);
        var rounded=exact.AsDimensions().Fields(true);
        exact.Restore(rounded);
        check(decimal.Round(decimal.Parse(rounded["EH_INT_WIDTH"]!,System.Globalization.CultureInfo.InvariantCulture)*12,3)==91,"unit dimensions retain exact inches across Nova rounding");
        check(RoadRouteRequestDto.WeightQuery(null)=="" && RoadRouteRequestDto.WeightQuery(26000).Contains("[totalPermittedWeight]=11794"),"GVWR converts pounds to kilograms and preserves missing ratings");
        var account=new CustomerPlanning();
        check(account.ServiceSeconds(900,1,10,2,null)==900,"blank service falls back to configured seconds");
        account.FixedServiceMinutes=5;account.LearningBasis="piece";
        check(account.LearnRate([(25,10),(20,5)])==null && account.ServiceSeconds(900,10,1,1,null)==300,"sparse visits use fixed service");
        var rate=account.LearnRate([(25,10),(20,5),(6,1),(0,3),(15,0)]);
        check(rate==2 && account.ServiceSeconds(900,10,1,1,rate)==1500,"median handling rate excludes invalid samples and adds fixed time once");
        account.LearningBasis="lb";account.RequireTwic=true;account.RequireNcic=true;
        check(account.ServiceSeconds(900,1,20,1,rate)==2700 && account.RequiredCredentials().SequenceEqual(new[]{"TWIC","NCIC"}),"weight rate and multiple account qualifications");
        var supplied=new EquipmentTypeTemplate{Code="28 TDRY",Description="28' Pup Dry Van Trailer",InteriorWidth=8.17m,InteriorHeight=8.25m,ExteriorLength=40,Cubes=819,EmptyWeight=null,Payload=5000,PerMile=2.68m,Axles=2};
        supplied.Validate();var fields=supplied.Fields();
        check(fields["EH_INT_WIDTH"]=="8.17"&&fields["EH_INT_HEIGHT"]=="8.25"&&fields["EH_MAX_CUBE"]=="819"&&fields["EH_LENGTH"]=="40","equipment defaults preserve supplied precision, explicit cube and exterior length");
        check(fields["EH_EMPTY_WEIGHT"] is null&&fields["EH_MAX_WEIGHT"]=="5000"&&fields["EH_TOT_VAR_COST_MI"]=="2.68","equipment profile keeps blank empty weight distinct from payload and per-mile costs");
        var native=supplied.Fields(true);check(native["EH_INT_WIDTH"]=="8.2"&&native["EH_INT_HEIGHT"]=="8.3"&&supplied.InteriorHeight==8.25m,"native dimension precision does not mutate stored equipment defaults");
        var stored=JsonSerializer.Deserialize<EquipmentRoutingProfile>(JsonSerializer.Serialize(new EquipmentRoutingProfile(){EquipmentType=supplied}))!;
        stored.EquipmentType!.RestoreExactDimensions(native);
        check(native["EH_INT_WIDTH"]=="8.17"&&native["EH_INT_HEIGHT"]=="8.25","saved Aurora equipment dimensions reopen exactly");
        native["EH_INT_WIDTH"]="7.5";stored.EquipmentType.RestoreExactDimensions(native);
        check(native["EH_INT_WIDTH"]=="7.5","external Nova dimension edits are not hidden by old profile defaults");
        var changed=supplied.WithFields(native);check(changed.InteriorWidth==7.5m&&supplied.InteriorWidth==8.17m,"per-vehicle overrides do not alter the reusable profile");
        check(TypeFleetPlanning.FromTemplate(supplied).RoutingProfile=="USA_8_SEMITRAILER_5AXLE","legacy reference types retain their routing profile");
        supplied.RoutingProfile="USA_1_PICKUP";
        check(TypeFleetPlanning.FromTemplate(supplied).RoutingProfile=="USA_1_PICKUP","explicit PTV selection overrides description-based defaults");
        var roundTrip=JsonSerializer.Deserialize<EquipmentTypeTemplate>(JsonSerializer.Serialize(supplied))!;
        check(roundTrip.Profile()=="USA_1_PICKUP"&&roundTrip.WithFields(native).Profile()=="USA_1_PICKUP","PTV selection survives persistence and per-unit capacity edits");
        supplied.RoutingProfile="INVALID";try{supplied.Validate();throw new Exception("Invalid profile accepted");}catch(FormatException){check(true,"unsupported PTV profiles are rejected");}
        supplied.RoutingProfile="USA_5_DELIVERY";
        fields["EH_AXLES"]="2.5";try{supplied.WithFields(fields);throw new Exception("Fractional axle accepted");}catch(FormatException){check(true,"fractional axle counts are rejected before saving");}
    }
}
