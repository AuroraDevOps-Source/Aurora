namespace Aurora.Contracts;

public sealed record WestDeliveryResult(string State, string Number, int Shipments, int Stops, string? Preview, string? Origin = null);
