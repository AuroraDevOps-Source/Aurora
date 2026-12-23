using System.Net.Http.Json;
using Microsoft.JSInterop;
using Aurora.Client.Pages.Manifests;
using Aurora.Client.Pages.Shared;
using Aurora.Contracts;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

var api = new PreviewApi();
using var services = new ServiceCollection().AddLogging()
    .AddSingleton<IJSRuntime, PreviewJS>()
    .AddSingleton<NavigationManager,PreviewNavigation>()
    .AddSingleton(new HttpClient(api) { BaseAddress = new("https://preview.invalid/") }).BuildServiceProvider();
await using var renderer = new CheckRenderer(services, services.GetRequiredService<ILoggerFactory>());
await renderer.Dispatcher.InvokeAsync(() => renderer.Check(api));

// Exercise the actual Blazor diff and bound event handlers, including the transition from list to editor.
#pragma warning disable BL0006
sealed class CheckRenderer(IServiceProvider services, ILoggerFactory log) : Renderer(services, log)
{
    public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();
    protected override Task UpdateDisplayAsync(in RenderBatch batch) => Task.CompletedTask;
    protected override void HandleException(Exception ex) => throw new Exception("Component render failed", ex);
    IEnumerable<RenderTreeFrame> Frames(int id)
    {
        var frames = GetCurrentRenderTreeFrames(id);
        return frames.Array.Take(frames.Count);
    }
    IEnumerable<RenderTreeFrame> Attributes(int id, string name) =>
        Frames(id).Where(f => f.FrameType == RenderTreeFrameType.Attribute && f.AttributeName == name);
    int Child<T>(int parent) => Frames(parent).Single(f => f.FrameType == RenderTreeFrameType.Component && f.ComponentType == typeof(T)).ComponentId;
    async Task<int> Open<T>(string key, object value)
    {
        var id = AssignRootComponentId(InstantiateComponent(typeof(T)));
        await RenderRootComponentAsync(id, ParameterView.FromDictionary(new Dictionary<string,object?> { [key] = value }));
        return id;
    }
    public async Task Check(PreviewApi api)
    {
        var count = 0;
        void Assert(bool condition, string label)
        {
            if (!condition) throw new Exception(label);
            count++;
        }
        var customers = await Open<NovaMasters>("Kind", "customers");
        var row = Child<EditGridRow>(customers);
        await DispatchEventAsync(Attributes(row, "ondblclick").Single().AttributeEventHandlerId, null, new MouseEventArgs());
        var dock = Child<DockHoursEditor>(customers);
        Assert(Child<CustomerPlanningEditor>(customers) != dock, "Both customer editors opened");
        var times = Attributes(dock, "value").Select(f => f.AttributeValue).ToArray();
        Assert(times.Contains("09:00") && times.Contains("17:00"), "Saved hours rendered after opening the Nova record");

        var manifest = await Open<ManifestDispatch>("ManifestId", 42L);
        Task Select(int field, string value) => DispatchEventAsync(Attributes(manifest,"onchange").ElementAt(field).AttributeEventHandlerId,
            null, new ChangeEventArgs { Value = value });
        // The planning lock checkbox precedes the three selects.
        const int driver = 1, truck = 2, status = 3;
        string[] Values()
        {
            var frames = Frames(manifest).ToArray();
            return frames.Select((f,i) => (f,i)).Where(x => x.f.FrameType == RenderTreeFrameType.Element && x.f.ElementName == "select")
                .Select(x => frames.Skip(x.i+1).TakeWhile(a => a.FrameType == RenderTreeFrameType.Attribute)
                    .Single(a => a.AttributeName == "value").AttributeValue.ToString()!).ToArray();
        }
        await Select(driver, "1");
        Assert(Values().SequenceEqual(["1","11","ASG"]), "Driver suggests the usual truck and Assigned");
        await Select(driver, "2");
        Assert(Values().SequenceEqual(["2","12","ASG"]), "Changing the driver replaces the suggested truck");
        await Select(truck, "13");
        await Select(driver, "1");
        Assert(Values().SequenceEqual(["1","13","ASG"]), "A manual truck selection is preserved");
        await Select(driver, "0");
        Assert(Values().SequenceEqual(["0","13","UNAS"]), "An incomplete selection clears the automatic status");
        await Select(truck, "12");
        Assert(Values().SequenceEqual(["2","12","ASG"]), "Truck suggests its default driver");
        await Select(status, "DPCH");
        await Select(truck, "11");
        Assert(Values().SequenceEqual(["1","11","DPCH"]), "Explicit dispatch choice is preserved");
        Assert(api.Writes == 0, "Suggestions never save or dispatch");
        var doc = api.Manifest;
        var defaultTruck = doc.Trucks[1];
        Assert((doc with { Trucks = [defaultTruck with { Unavailable = "Already booked" }] }).SuggestedTruck(2) is null, "No booked unit suggested");
        Assert((doc with { Trucks = [defaultTruck, defaultTruck with { Id = 14 }] }).SuggestedTruck(2) is null, "No ambiguous default");
        Assert((doc with { Trucks = [defaultTruck with { Terminal = "MCO" }] }).SuggestedTruck(2) is null, "No cross-terminal pairing");
        Assert((doc with { PlannedTruckId = 13 }).SuggestedTruck(1) is null, "Planned truck respected");
        Assert((doc with { PlannedDriverId = 1 }).SuggestedDriver(12) is null, "Planned driver respected");
        Assert((doc with { Trucks = [doc.Trucks[0] with { DefaultDriverId = 2 }] }).SuggestedTruck(1) is null, "Conflicting defaults stay manual");
        Assert(!(doc with { Issues = ["Held"] }).CanAssign(1,11), "Blocked manifest cannot be assigned");

        var orders = AssignRootComponentId(InstantiateComponent(typeof(NovaRecords)));
        bool Spinner() => Frames(orders).Any(f => f.FrameType == RenderTreeFrameType.Component && f.ComponentType == typeof(EditPopup));
        api.PendingOrders = new();
        var opening = RenderRootComponentAsync(orders, ParameterView.FromDictionary(new Dictionary<string,object?> { ["Kind"] = "orders" }));
        Assert(Spinner(), "Orders shows a popup while the first page is pending");
        var popup = Child<EditPopup>(orders);
        Assert(Frames(popup).Any(f => f.FrameType == RenderTreeFrameType.Markup && f.MarkupContent.Contains("aurora-orbit.svg"))
            || Attributes(popup,"src").Any(a=>a.AttributeValue.ToString()=="images/aurora-orbit.svg"), "Popup shows Aurora orbit");
        api.PendingOrders.SetResult(new HttpResponseMessage { Content = JsonContent.Create(new NovaRecordPage([],false)) });
        await opening;
        api.PendingOrders = null;
        Assert(!Spinner(), "Spinner removed after empty result");
        Task Filter(int index, string value) => DispatchEventAsync(Attributes(orders,"onchange").ElementAt(index).AttributeEventHandlerId,
            null, new ChangeEventArgs { Value = value });
        Assert(api.OrderFilter.Contains("readyOnly=true"), "Orders opens in planning view");
        await Filter(1, "held");
        Assert(api.OrderFilter.Contains("workQueue=held"), "Holds are available separately");
        await Filter(1, "appointments");
        Assert(api.OrderFilter.Contains("workQueue=appointments"), "Appointments have their own view");
        await Filter(1, "");
        await Filter(2, "110");
        Assert(api.OrderFilter.Contains("status=110") && !api.OrderFilter.Contains("workQueue="), "All orders allows a native status filter");
        await Filter(1, "ready");
        Assert(api.OrderFilter.Contains("readyOnly=true") && !api.OrderFilter.Contains("status="), "Returning to planning clears native filters");
        api.PendingOrders = new();
        var failing = Filter(1,"held");
        Assert(Spinner(), "Order view change shows spinner");
        api.PendingOrders.SetException(new HttpRequestException("Test load failed"));
        await failing;
        Assert(!Spinner() && Attributes(orders,"role").Any(a => a.AttributeValue.ToString() == "alert"), "Load error replaces popup");
        Console.WriteLine($"{count} planner interaction checks passed.");
    }
}
#pragma warning restore BL0006

sealed class PreviewNavigation : NavigationManager
{
    public PreviewNavigation() => Initialize("https://preview.invalid/", "https://preview.invalid/aurora/orders");
}

sealed class PreviewJS : IJSRuntime
{
    public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => ValueTask.FromResult(default(T)!);
    public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args) => InvokeAsync<T>(identifier,args);
}

sealed class PreviewApi : HttpMessageHandler
{
    public TaskCompletionSource<HttpResponseMessage>? PendingOrders { get; set; }
    public int Writes { get; private set; }
    public string OrderFilter { get; private set; } = "";
    public NovaDispatchDocument Manifest { get; } = new(42,"v1","Unassigned",new(2026,12,16),"TPA",null,null,null,null,true,false,null,
        [new(1,"Driver A","TPA",null){AssignedTruckId=11},new(2,"Driver B","TPA",null)],
        [new(11,"Truck A","TPA",null),new(12,"Truck B","TPA",null){DefaultDriverId=2},new(13,"Spare","TPA",null)],[])
        { StatusCode="UNAS", AllowedStatuses=["ASG","DPCH"] };
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.Method != HttpMethod.Get) Writes++;
        if (request.RequestUri!.AbsolutePath.EndsWith("/records/orders")) OrderFilter = request.RequestUri.Query;
        if (request.RequestUri.AbsolutePath.EndsWith("/records/orders") && PendingOrders is not null) return PendingOrders.Task;
        var schedule = new DockHoursSchedule();
        schedule.Week.Single(d=>d.Day==DayOfWeek.Monday).Windows.Add(new(){Open="09:00",Close="17:00"});
        object result = request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/aurora/firebird/masters/customers" => new NovaMasterPage([new("ACME","Acme","Tampa")],false),
            "/api/v1/aurora/firebird/masters/customers/ACME" => new NovaMasterDocument("ACME","1",[new("AC_ADDR1","Address","text",40,false,"123 Commerce Dr")]),
            "/api/v1/aurora/firebird/customers/ACME/planning" => new CustomerPlanning(),
            "/api/v1/aurora/firebird/fleet" => new EquipmentCatalogDto([],[]),
            "/api/v1/aurora/customers/ACME/dock-hours" => new CustomerDockHours{ Locations=[new(){Address=new(){Address="123 Commerce Dr"},Schedule=schedule}] },
            "/api/v1/aurora/firebird/manifests/42/dispatch" => Manifest,
            "/api/v1/aurora/firebird/record-options" => new NovaRecordOptions(["TPA"], [new(110, "Available")]),
            "/api/v1/aurora/firebird/refresh" => new FirebirdSyncResult(0,[],[],[]),
            "/api/v1/tms/terminals" => Array.Empty<TerminalDto>(),
            "/api/v1/tms/orders" => Array.Empty<TmsOrder>(),
            "/api/v1/aurora/drafts" => Array.Empty<OpenOrderDraftDto>(),
            "/api/v1/aurora/firebird/records/orders" => new NovaRecordPage([],false),
            _ => throw new Exception("Unexpected request " + request.RequestUri.AbsolutePath)
        };
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=JsonContent.Create(result)});
    }
}
