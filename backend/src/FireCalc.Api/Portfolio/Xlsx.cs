using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;

namespace FireCalc.Api.Portfolio;

/// <summary>A minimal .xlsx reader: every sheet's cells as text. Enough for broker exports and SKAT's lists.</summary>
public static class Xlsx
{
    /// <summary>Reads every worksheet's name and cells as text, in workbook order, filling gaps so columns line up.</summary>
    public static List<(string Name, List<List<string>> Rows)> ReadSheets(byte[] bytes)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        XNamespace main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XNamespace rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XNamespace pkg = "http://schemas.openxmlformats.org/package/2006/relationships";
        XDocument Load(string path) =>
            XDocument.Load((zip.GetEntry(path) ?? throw new KeyNotFoundException(path)).Open());

        var strings = zip.GetEntry("xl/sharedStrings.xml") is null
            ? []
            : Load("xl/sharedStrings.xml").Root!.Elements(main + "si")
                .Select(si => string.Concat(si.Descendants(main + "t").Select(t => t.Value)))
                .ToList();

        var targets = Load("xl/_rels/workbook.xml.rels").Root!.Elements(pkg + "Relationship")
            .ToDictionary(r => r.Attribute("Id")!.Value, r => r.Attribute("Target")!.Value);
        return Load("xl/workbook.xml").Root!.Element(main + "sheets")!.Elements(main + "sheet")
            .Select(sheet => (Name: sheet.Attribute("name")?.Value ?? "", Target: targets[sheet.Attribute(rel + "id")!.Value]))
            .Select(s => (s.Name, ReadSheet(Load(s.Target.StartsWith('/') ? s.Target.TrimStart('/') : "xl/" + s.Target), strings, main)))
            .ToList();
    }

    private static List<List<string>> ReadSheet(XDocument doc, List<string> strings, XNamespace main)
    {
        var result = new List<List<string>>();
        foreach (var row in doc.Descendants(main + "row"))
        {
            var cells = new List<string>();
            foreach (var c in row.Elements(main + "c"))
            {
                var column = ColumnIndex(c.Attribute("r")?.Value) ?? cells.Count;
                while (cells.Count < column) cells.Add("");
                var value = c.Element(main + "v")?.Value ?? "";
                cells.Add(c.Attribute("t")?.Value switch
                {
                    "s" => strings[int.Parse(value, CultureInfo.InvariantCulture)],
                    "inlineStr" => string.Concat(c.Descendants(main + "t").Select(t => t.Value)),
                    _ => value,
                });
            }
            result.Add(cells);
        }
        return result;
    }

    private static int? ColumnIndex(string? reference)
    {
        if (string.IsNullOrEmpty(reference)) return null;
        var index = 0;
        foreach (var ch in reference.TakeWhile(char.IsLetter)) index = index * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        return index - 1;
    }
}
