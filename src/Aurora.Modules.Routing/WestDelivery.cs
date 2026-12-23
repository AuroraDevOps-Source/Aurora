using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace Aurora.Modules.Routing;

public static class WestDelivery
{
    public record Row(int Line, string Terminal, int Stop, string Pro);
    static readonly XNamespace Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    public static Row[] Read(Stream stream)
    {
        try { return Parse(stream); }
        catch (Exception e) when (e is InvalidDataException or XmlException or IOException or OverflowException)
        { throw new FormatException("Cannot read this workbook. Save a fresh XLSX copy."); }
    }

    static Row[] Parse(Stream stream)
    {
        using var zip = new ZipArchive(stream);
        if (zip.Entries.Count > 500 || zip.Entries.Sum(e => e.Length) > 16000000)
            throw new FormatException("Workbook too large. Export one route.");
        XElement Load(ZipArchiveEntry entry)
        {
            using var input = entry.Open();
            using var reader = XmlReader.Create(input, new() { MaxCharactersInDocument = 16000000, DtdProcessing = DtdProcessing.Prohibit });
            return XElement.Load(reader);
        }
        string Text(XElement cell) => string.Concat(cell.Descendants(Ns+"t").Select(t => t.Value));
        var strings = zip.GetEntry("xl/sharedStrings.xml") is {} shared
            ? Load(shared).Elements(Ns+"si").Select(Text).ToArray() : [];
        var sheets = zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/") && e.FullName.EndsWith(".xml")).ToArray();
        if (sheets.Length != 1) throw new FormatException("Choose one worksheet per delivery manifest.");
        var rows = new List<Row>();
        var errors = new List<string>();
        string[]? columns = null;
        string[] headers = ["OrgTrm","Stop","Pro"];
        foreach (var row in Load(sheets[0]).Descendants(Ns+"row"))
        {
            if (!int.TryParse((string?)row.Attribute("r"), out var line) || line < 1)
                throw new FormatException("Invalid worksheet row reference.");
            var cells = new Dictionary<string,XElement>();
            foreach (var cell in row.Elements(Ns+"c"))
            {
                var col = new string(((string?)cell.Attribute("r") ?? "").TakeWhile(char.IsAsciiLetterUpper).ToArray());
                if (col.Length == 0 || !cells.TryAdd(col,cell)) throw new FormatException($"Row {line}: invalid column reference.");
            }
            string Value(XElement? cell)
            {
                if (cell == null) return "";
                var raw = cell.Element(Ns+"v")?.Value ?? "";
                return (string?)cell.Attribute("t") switch {
                    "inlineStr" => Text(cell),
                    "s" when int.TryParse(raw,out var i) && i >= 0 && i < strings.Length => strings[i],
                    null or "n" => raw,
                    _ => throw new FormatException($"Row {line}: use plain values.")
                };
            }
            if (!cells.Values.Any(c => c.HasElements)) continue;
            if (columns == null)
            {
                columns = headers.Select(h => {
                    var found = cells.Where(c => Value(c.Value)==h).ToArray();
                    if (found.Length != 1) throw new FormatException($"Expected exactly one {h} header on row {line}.");
                    return found[0].Key;
                }).ToArray();
                continue;
            }
            var selected = columns.Select(c => cells.GetValueOrDefault(c)).ToArray();
            if (selected.Any(c => c?.Element(Ns+"f") != null))
            { errors.Add($"Row {line}: replace formulas with values."); continue; }
            var values = selected.Select(Value).ToArray();
            Add(rows,errors,line,values,(string?)selected[2]?.Attribute("t") is "s" or "inlineStr");
        }
        return Finish(rows,errors);
    }

    public static Row[] ReadCsv(Stream file)
    {
        using var csv = new Microsoft.VisualBasic.FileIO.TextFieldParser(file, new System.Text.UTF8Encoding(false,true), true, true)
        { TrimWhiteSpace=false, HasFieldsEnclosedInQuotes=true };
        csv.SetDelimiters(",");
        try
        {
            var headers = csv.ReadFields() ?? throw new FormatException("The CSV is empty.");
            int[] Find(string name) => Enumerable.Range(0,headers.Length).Where(i=>headers[i]==name).ToArray();
            if (Find("STOP") is not [var stop] || Find("OrigTrm") is not [var origin] ||
                Find("Pro") is not { Length: 1 or 2 } pros)
                throw new FormatException("Use the American West CSV with STOP, OrigTrm and one or two Pro columns.");
            List<Row> rows = [];
            List<string> errors = [];
            while (!csv.EndOfData)
            {
                var line = checked((int)csv.LineNumber);
                var cells = csv.ReadFields();
                if (cells == null || cells.Length!=headers.Length)
                    throw new FormatException($"Row {line}: column count differs from the header.");
                // Only the trailing summary with no shipment fields may be skipped.
                if (cells[stop]=="TOTAL" && csv.EndOfData && cells.Select((v,i)=>
                    v=="" || i==stop || headers[i] is "Pcs" or "Weight" or "CubeFt" or "Revenue").All(ok=>ok))
                    break;
                if (pros.Length==2 && cells[pros[0]]!=cells[pros[1]])
                    errors.Add($"Row {line}: Pro columns disagree. Verify the original identifier.");
                Add(rows,errors,line,[cells[origin],cells[stop],cells[pros[0]]],true);
            }
            return Finish(rows,errors);
        }
        catch (Microsoft.VisualBasic.FileIO.MalformedLineException e)
        { throw new FormatException($"Row {e.LineNumber}: check CSV quoting."); }
        catch (System.Text.DecoderFallbackException)
        { throw new FormatException("Save the CSV as UTF-8."); }
    }

    static void Add(List<Row> rows,List<string> errors,int line,string[] values,bool textPro)
    {
        if (string.IsNullOrWhiteSpace(values[0]) || values[0]!=values[0].Trim() ||
            rows.Count>0 && values[0]!=rows[0].Terminal) errors.Add($"Row {line}: use one origin terminal.");
        if (!int.TryParse(values[1], NumberStyles.None, CultureInfo.InvariantCulture, out var stop) || stop<1)
            errors.Add($"Row {line}: enter a positive Stop.");
        if (!textPro ||
            values[2].Length is 0 or >80 || values[2]!=values[2].Trim())
            errors.Add($"Row {line}: supply the original Pro as text including any leading zeroes.");
        else if (rows.FirstOrDefault(r=>r.Pro==values[2]) is {} prior)
            errors.Add($"Row {line}: Pro repeats row {prior.Line}. Remove the duplicate.");
        rows.Add(new(line,values[0],stop,values[2]));
        if (rows.Count>200 || errors.Count>=200) throw new FormatException("Check the file. Limit each route to 200 shipments.");
    }

    static Row[] Finish(List<Row> rows,List<string> errors)
    {
        if (errors.Count>0) throw new FormatException(string.Join("\n",errors));
        if (rows.Count==0) throw new FormatException("Supply at least one shipment.");
        return rows.OrderBy(r=>r.Stop).ThenBy(r=>r.Pro,StringComparer.Ordinal).ToArray();
    }
}
