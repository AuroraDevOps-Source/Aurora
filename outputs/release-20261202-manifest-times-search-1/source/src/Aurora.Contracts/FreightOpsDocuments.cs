using System.Text.Json;

namespace Aurora.Contracts;

public sealed record DataEntryDestination(string Provider, string? Url = null, string? SetupMessage = null, bool Enabled = true);
public sealed record FreightOpsDocumentBatch(Guid ImportId, FreightOpsDocumentOrder[] Orders);
public sealed record FreightOpsDocumentCreate(Guid ImportId, Guid RowId, FreightOpsDocumentOrder Order);
public sealed record FreightOpsDocumentCreated(string ProNumber, FreightOpsDocumentWarning[] Warnings);
public sealed record FreightOpsDocumentWarning(string? Title, string? Description);
public sealed record FreightOpsAccountMatch(string? Code, string Status, FreightOpsDocumentParty[] Candidates);
public sealed record FreightOpsAccountMatches(FreightOpsAccountMatch Shipper, FreightOpsAccountMatch Consignee);

// Deliberately contains no tracking IDs, workflow state, or overwrite/quantity override switches.
// Measurements use FreightOps' per-shipping-unit convention throughout extraction, review and creation.
public sealed class FreightOpsDocumentOrder
{
    public string ProNumber { get; set; } = "";
    public string? OriginTerminal { get; set; }
    public string? BillType { get; set; }
    public string? RouteVia { get; set; }
    public string? PayTerms { get; set; }
    public DateTime? OrderDate { get; set; }
    public string? Bol { get; set; }
    public string? ExRef { get; set; }
    public string? Comment { get; set; }
    public FreightOpsDocumentParty Shipper { get; set; } = new();
    public FreightOpsDocumentParty CarrierConsignee { get; set; } = new();
    public FreightOpsDocumentParty? ShipperConsignee { get; set; }
    public FreightOpsDocumentParty? BillTo { get; set; }
    public List<FreightOpsDocumentLine> LineItems { get; set; } = [];

    public void Validate()
    {
        ProNumber = ProNumber?.Trim() ?? "";
        if (ProNumber.Length is 0 or >200 || ProNumber.Any(char.IsControl))
            throw new FormatException("Enter the FreightOps PRO number, including any letters or leading zeroes.");
        foreach (var (party, label) in new[] { (Shipper, "shipper"), (CarrierConsignee, "consignee") })
            if (party?.Address is null || string.IsNullOrWhiteSpace(party.Code) || string.IsNullOrWhiteSpace(party.Name))
                throw new FormatException($"Enter the {label} account code, name and address before creating the order.");
        if (LineItems is null || LineItems.Count is 0 or >1000 || LineItems.Any(l => l?.Sku is null ||
            string.IsNullOrWhiteSpace(l.Sku.Sku) || l.Quantity <= 0 || l.Weight < 0 || l.Cubes < 0))
            throw new FormatException("Each freight line needs a SKU, a positive whole quantity and nonnegative unit weight and cube.");
        if (LineItems.Select(l => l.Sku.Sku.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != LineItems.Count)
            throw new FormatException("Each freight line must have a distinct SKU. Review duplicate SKUs before creating the order.");
        foreach (var line in LineItems) line.Sku.Sku = line.Sku.Sku.Trim();
    }
}

public sealed class FreightOpsDocumentParty
{
    public string? Code { get; set; }
    public string? Name { get; set; }
    public FreightOpsDocumentAddress Address { get; set; } = new();
    public FreightOpsDocumentContact? Contact { get; set; }
    public string[]? Ack { get; set; }
    public string[]? Po { get; set; }
    public string[]? Notes { get; set; }
    public string? Bol { get; set; }
}
public sealed class FreightOpsDocumentAddress
{
    public string? Address1 { get; set; }
    public string? Address2 { get; set; }
    public string? AptSuite { get; set; }
    public string? City { get; set; }
    public string? State { get; set; }
    public string? PostalCode { get; set; }
    public string? Country { get; set; }
}
public sealed class FreightOpsDocumentContact
{
    public string? Attn { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
}
public sealed class FreightOpsDocumentLine
{
    public int Quantity { get; set; }
    public FreightOpsDocumentSku Sku { get; set; } = new();
    public decimal Weight { get; set; }
    public decimal Cubes { get; set; }
    public string? PackType { get; set; }
    public string? Po { get; set; }
    public string? Bol { get; set; }
    public string? Ack { get; set; }
    public string? Attn { get; set; }
    public string? Exref { get; set; }
    public string? Notes { get; set; }
}
public sealed class FreightOpsDocumentSku
{
    public string Sku { get; set; } = "";
    public string? Description { get; set; }
    public FreightOpsDocumentVendor? Vendor { get; set; }
}
public sealed class FreightOpsDocumentVendor
{
    public string? Code { get; set; }
    public string? Name { get; set; }
}
