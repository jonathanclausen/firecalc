using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace FireCalc.Api.Portfolio;

/// <summary>A minimal .xlsx reader: every sheet's cells as text. Enough for broker exports and SKAT's lists.</summary>
public static class Xlsx
{
    /// <summary>
    /// The most a workbook may unpack to. An .xlsx is a zip, and a small zip can unpack to gigabytes (a zip bomb),
    /// which would take the API down; real broker exports and SKAT's list are a few megabytes.
    /// </summary>
    public const long MaxUnpackedBytes = 16 * 1024 * 1024;

    /// <summary>Same limit on a single row's cells, so a crafted cell reference can't ask for millions of empty columns.</summary>
    public const int MaxColumns = 1000;

    private static readonly XmlReaderSettings ReaderSettings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
    };

    /// <summary>Reads every worksheet's name and cells as text, in workbook order, filling gaps so columns line up.</summary>
    /// <exception cref="InvalidDataException">The file is not a workbook or unpacks to more than <see cref="MaxUnpackedBytes"/>.</exception>
    public static List<(string Name, List<List<string>> Rows)> ReadSheets(byte[] bytes)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        if (zip.Entries.Sum(e => e.Length) > MaxUnpackedBytes) throw new InvalidDataException("The workbook is too large.");
        var budget = new long[] { MaxUnpackedBytes };
        XNamespace main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XNamespace rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XNamespace pkg = "http://schemas.openxmlformats.org/package/2006/relationships";
        XDocument Load(string path)
        {
            // The sizes in the zip's directory can lie, so the bytes actually unpacked are counted as well.
            using var stream = new LimitedStream((zip.GetEntry(path) ?? throw new KeyNotFoundException(path)).Open(), budget);
            using var reader = XmlReader.Create(stream, ReaderSettings);
            return XDocument.Load(reader);
        }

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
                if (column >= MaxColumns) throw new InvalidDataException("The workbook has too many columns.");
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
        foreach (var ch in reference.TakeWhile(char.IsAsciiLetter).Take(4)) index = index * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        return index - 1;
    }

    /// <summary>Reads from a zip entry and fails once the workbook's shared budget of unpacked bytes is spent.</summary>
    private sealed class LimitedStream(Stream inner, long[] budget) : Stream
    {
        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));
        public override int Read(Span<byte> buffer) => Count(inner.Read(buffer));

        private int Count(int read)
        {
            budget[0] -= read;
            if (budget[0] < 0) throw new InvalidDataException("The workbook is too large.");
            return read;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
