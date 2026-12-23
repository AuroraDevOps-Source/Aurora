using System.Globalization;
using Aurora.Contracts;
using Microsoft.AspNetCore.Components;

namespace Aurora.Client.Pages.Shared;

public partial class NovaRecords
{
    int? _gvwrLb;
    static decimal? Feet(string? s)=>decimal.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out var v)?v:null;
    static string? DisplayValue(string key,string? value)=>key.StartsWith("EH_INT_") && Feet(value) is {} ft
        ? decimal.Round(ft*12,5).ToString("G29",CultureInfo.InvariantCulture) : value;
    void ChangeInterior(string part,string key,string? inches)
    {
        var fields=_values[part];
        fields[key]=(Feet(inches)/12m)?.ToString(CultureInfo.InvariantCulture);
        decimal? Dimension(string k)=>Feet(fields[k])*12m is {} v ? decimal.Round(v,5) : null;
        var cube=EquipmentTypeTemplate.Cube(Dimension("EH_INT_LENGTH"),Dimension("EH_INT_WIDTH"),Dimension("EH_INT_HEIGHT"));
        if(cube is {} capacity)fields["EH_MAX_CUBE"]=capacity.ToString(CultureInfo.InvariantCulture);
    }
    EquipmentTypeTemplate[] _equipmentTypes=[];
    EquipmentTypeTemplate? _equipmentTypeDetails;
    void SelectEquipmentType(ChangeEventArgs e)
    {
        var selected=_equipmentTypes.SingleOrDefault(t=>t.Code==e.Value?.ToString());
        if(selected is null||_busy)return;
        _equipmentTypeDetails=selected.Copy();
        _gvwrLb=selected.GvwrLb;
        _equipmentProfile=TypeFleetPlanning.FromTemplate(selected).RoutingProfile;
        foreach(var pair in selected.Fields())_values["header"][pair.Key]=pair.Value;
    }
    string EquipmentFieldLabel(NovaField field)=>Kind!="fleet"?field.Label:field.Key switch
    {
        "EH_UNIT_TYPE"=>"Equipment kind",
        "EH_EMPTY_WEIGHT"=>"Empty weight (lb)","EH_MAX_WEIGHT"=>"Payload capacity (lb)","EH_MAX_CUBE"=>"Cubic Planning Capacity (ft³)",
        "EH_TOT_VAR_COST_MI"=>"Cost per mile ($)",
        _ when field.Key.StartsWith("EH_INT_")=>field.Label+" (in)",
        _=>field.Kind=="dimension"?field.Label+" (ft)":field.Label
    };
}
