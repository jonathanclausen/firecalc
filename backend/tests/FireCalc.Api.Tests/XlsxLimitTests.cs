using System.IO.Compression;
using System.Text;
using FireCalc.Api.Portfolio;

namespace FireCalc.Api.Tests;

/// <summary>A small upload must not unpack into something that takes the API down.</summary>
public class XlsxLimitTests
{
    private static byte[] Workbook(string sharedStrings, string sheet = "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData/></worksheet>")
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, string text)
            {
                using var w = new StreamWriter(zip.CreateEntry(path, CompressionLevel.SmallestSize).Open(), Encoding.UTF8);
                w.Write(text);
            }
            Add("xl/workbook.xml", "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"A\" r:id=\"rId1\"/></sheets></workbook>");
            Add("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\"/></Relationships>");
            Add("xl/worksheets/sheet1.xml", sheet);
            Add("xl/sharedStrings.xml", sharedStrings);
        }
        return ms.ToArray();
    }

    [Fact]
    public void A_zip_bomb_is_refused()
    {
        var huge = "<sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><si><t>" + new string('a', 40 * 1024 * 1024) + "</t></si></sst>";
        var bytes = Workbook(huge);
        Assert.True(bytes.Length < 1024 * 1024, $"The test file should be small, was {bytes.Length}.");
        Assert.Throws<InvalidDataException>(() => Xlsx.ReadSheets(bytes));
    }

    [Fact]
    public void Entities_and_doctypes_are_refused()
    {
        const string lol = "<?xml version=\"1.0\"?><!DOCTYPE sst [<!ENTITY a \"aaaaaaaaaa\"><!ENTITY b \"&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;\">]><sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><si><t>&b;</t></si></sst>";
        Assert.Throws<System.Xml.XmlException>(() => Xlsx.ReadSheets(Workbook(lol)));
    }

    [Fact]
    public void A_cell_far_to_the_right_is_refused()
    {
        var sheet = "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData><row><c r=\"ZZZZ1\" t=\"inlineStr\"><is><t>x</t></is></c></row></sheetData></worksheet>";
        Assert.Throws<InvalidDataException>(() => Xlsx.ReadSheets(Workbook("<sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"/>", sheet)));
    }

    [Fact]
    public void A_normal_workbook_still_reads()
    {
        var sheet = "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData><row><c r=\"B1\" t=\"s\"><v>0</v></c></row></sheetData></worksheet>";
        var sheets = Xlsx.ReadSheets(Workbook("<sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><si><t>Hej</t></si></sst>", sheet));
        Assert.Equal(["", "Hej"], sheets[0].Rows[0]);
    }
}
