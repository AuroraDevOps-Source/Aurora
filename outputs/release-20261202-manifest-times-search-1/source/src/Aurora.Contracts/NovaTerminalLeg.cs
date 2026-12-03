namespace Aurora.Contracts;

public sealed record NovaTerminalLane(string Origin, string Destination, string? Via1, string? Via2);

public static class NovaTerminalLeg
{
    public static string? Next(string? current, string? destination, IEnumerable<NovaTerminalLane> lanes)
    {
        static string Code(string? value) => (value ?? "").Trim().ToUpperInvariant();
        var origin = Code(current);
        var final = Code(destination);
        if (final.Length == 0 || origin == final) return null;
        if (origin.Length == 0) throw new FormatException("The freight's current terminal is missing.");
        var visited = new HashSet<string> { origin };
        string? next = null;
        while (origin != final)
        {
            var matches = lanes.Where(l => Code(l.Origin) == origin && Code(l.Destination) == final).ToArray();
            if (matches.Length > 1) throw new FormatException($"Nova has multiple terminal routes from {origin} to {final}. Review Terminal Service.");
            var lane = matches.SingleOrDefault();
            var hop = Code(lane?.Via1);
            if (hop.Length == 0) hop = Code(lane?.Via2);
            if (hop.Length == 0) hop = final;
            if (!visited.Add(hop)) throw new FormatException($"Nova terminal routing to {final} contains a cycle at {hop}.");
            next ??= hop;
            origin = hop;
        }
        return next;
    }
}
