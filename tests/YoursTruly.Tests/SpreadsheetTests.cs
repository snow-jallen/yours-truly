using System.IO.Compression;
using System.Text;
using YoursTruly.Core.Import;

namespace YoursTruly.Tests;

/// <summary>A spreadsheet of people — a .csv from anywhere, a Google Form's responses,
/// an .xlsx — read into the same sheet a PDF becomes. Every file here is built in code.</summary>
public sealed class SpreadsheetTests
{
    private static ContactSheet Read(byte[] bytes, string fileName) =>
        ContactSheetReader.Read(new MemoryStream(bytes), fileName);

    private static byte[] Utf8WithBom(string text) => [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(text)];

    [Fact]
    public void Reads_a_csv_with_quotes_commas_and_line_breaks_inside_fields()
    {
        var csv = Utf8WithBom(
            "Thunder FC roster,,,\r\n" +
            "Name,Email,Phone,Notes\r\n" +
            "\"Ashgrove, Adelaide\",a.ashgrove@example.com,(435) 555-0101,\"Keeper\r\nloves \"\"rain\"\"\"\r\n" +
            "\"Quilley, Barnaby\",b.quilley@example.com,435-555-0102,\r\n" +
            "\r\n" +
            "\"Winslade, Verity\",v.winslade@example.com,,Striker\r\n");

        var sheet = Read(csv, "roster.csv");

        Assert.Equal(SheetShape.Table, sheet.Shape);
        Assert.True(sheet.HeadingsFound);
        Assert.Equal(["Name", "Email", "Phone", "Notes"], sheet.Columns);
        Assert.Equal(3, sheet.Rows.Count);
        Assert.Equal("Ashgrove, Adelaide", sheet.Rows[0].Cell(0));
        Assert.Equal("Keeper\r\nloves \"rain\"", sheet.Rows[0].Cell(3));
        Assert.Equal("", sheet.Rows[2].Cell(2));

        var people = sheet.People();
        Assert.Equal(3, people.Count);
        Assert.Equal("Ashgrove", people[0].LastName);
        Assert.Equal("+14355550102", people[1].PhoneE164);
    }

    [Theory]
    [InlineData(';')]
    [InlineData('\t')]
    public void Works_out_the_delimiter(char delimiter)
    {
        var d = delimiter.ToString();
        var csv = Encoding.UTF8.GetBytes(
            $"Name{d}E-mail{d}Mobile\n" +
            $"Adelaide Ashgrove{d}a.ashgrove@example.com{d}(435) 555-0101\n" +
            $"Barnaby Quilley{d}b.quilley@example.com{d}(435) 555-0102\n");

        var sheet = Read(csv, "export.csv");

        Assert.Equal(["Name", "E-mail", "Mobile"], sheet.Columns);
        Assert.Equal("b.quilley@example.com", sheet.Rows[1].Cell(1));
    }

    [Theory]
    [InlineData(';')]
    [InlineData('\t')]
    public void Works_out_the_delimiter_of_a_file_longer_than_the_sample(char delimiter)
    {
        // The delimiter is judged on the opening rows; a file with more of them than
        // that must still be judged, not fall back to a comma.
        var d = delimiter.ToString();
        var text = new StringBuilder($"Name{d}E-mail{d}Mobile\n");
        for (var i = 1; i <= 60; i++)
            text.Append($"Person {i}{d}person{i}@example.com{d}(435) 555-{i:0000}\n");

        var sheet = Read(Encoding.UTF8.GetBytes(text.ToString()), "export.csv");

        Assert.Equal(["Name", "E-mail", "Mobile"], sheet.Columns);
        Assert.Equal(60, sheet.Rows.Count);
        Assert.Equal("person60@example.com", sheet.Rows[59].Cell(1));
    }

    [Fact]
    public void Reads_a_google_form_export()
    {
        var csv = Encoding.UTF8.GetBytes(
            "Timestamp,Your name,Email address,Phone number,Which team?\n" +
            "2026/09/01 10:14:03 AM MDT,Adelaide Ashgrove,a.ashgrove@example.com,4355550101,U12 Blue\n" +
            "2026/09/01 11:02:47 AM MDT,Barnaby Quilley,b.quilley@example.com,4355550102,U12 Blue\n");

        var sheet = Read(csv, "Sign-ups (Responses) - Form Responses 1.csv");
        var mapping = ImportMapping.Guess(sheet);

        Assert.Equal(ImportField.Name, mapping.Columns[1].Field);
        Assert.Equal(ImportField.Email, mapping.Columns[2].Field);
        Assert.Equal(ImportField.Phone, mapping.Columns[3].Field);
        Assert.Equal(2, sheet.People().Count);
    }

    [Fact]
    public void Without_a_heading_row_names_the_columns_for_what_is_in_them()
    {
        var csv = Encoding.UTF8.GetBytes(
            "Adelaide Ashgrove,U12,a.ashgrove@example.com,(435) 555-0101\n" +
            "Barnaby Quilley,U12,b.quilley@example.com,(435) 555-0102\n" +
            "Verity Winslade,U14,v.winslade@example.com,(435) 555-0103\n");

        var sheet = Read(csv, "list.csv");

        Assert.Equal(SheetShape.Records, sheet.Shape);
        Assert.False(sheet.HeadingsFound);
        Assert.Equal(["Name", "Column B", "Email", "Phone"], sheet.Columns);
        Assert.Equal(3, sheet.People().Count);
    }

    [Fact]
    public void A_spreadsheet_with_nobody_in_it_says_so()
    {
        var csv = Encoding.UTF8.GetBytes("Item,Price\nTea,2\nCake,3\n");
        var error = Assert.Throws<ImportException>(() => Read(csv, "shopping.csv"));
        Assert.Contains("shopping.csv", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_heading_row_with_nothing_under_it_says_so()
    {
        var csv = Encoding.UTF8.GetBytes("Name,Email,Phone\n,,\n");
        Assert.Throws<ImportException>(() => Read(csv, "empty.csv"));
    }

    [Fact]
    public void Reads_a_latin1_file_saved_by_an_old_spreadsheet()
    {
        var csv = Encoding.Latin1.GetBytes("Name,Email\nSiobhán Ní Bhriain,s.nibhriain@example.com\nZoë Brandt,z.brandt@example.com\n");
        var sheet = Read(csv, "old.csv");
        Assert.Equal("Siobhán Ní Bhriain", sheet.Rows[0].Cell(0));
    }

    [Fact]
    public void Reads_the_first_sheet_of_an_xlsx()
    {
        var sheet = Read(Workbook(), "roster.xlsx");

        Assert.Equal(SheetShape.Table, sheet.Shape);
        Assert.Equal(["Name", "Email", "Mobile", "Birthday", "Team"], sheet.Columns);
        Assert.Equal(3, sheet.Rows.Count);

        var first = sheet.Rows[0];
        Assert.Equal("Adelaide Ashgrove", first.Cell(0));          // shared string
        Assert.Equal("a.ashgrove@example.com", first.Cell(1));     // inline string
        Assert.Equal("4355550101", first.Cell(2));                 // a number, not 4.3555501E9
        Assert.Equal("17 Jan 1990", first.Cell(3));                // a date, not 32890
        Assert.Equal("U12 Blue", first.Cell(4));                   // rich text, run together

        // A cell left out of the row is a blank, not a reason to shift the rest left.
        Assert.Equal("", sheet.Rows[1].Cell(1));
        Assert.Equal("Thunder", sheet.Rows[1].Cell(4));

        var people = sheet.People();
        Assert.Equal(1, people[0].BirthMonth);
        Assert.Equal(17, people[0].BirthDay);
        Assert.Equal("+14355550101", people[0].PhoneE164);
    }

    [Fact]
    public void A_file_called_xlsx_that_is_not_one_says_so()
    {
        var error = Assert.Throws<ImportException>(() => Read("Name,Email\n"u8.ToArray(), "roster.xlsx"));
        Assert.Contains("save it again", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_damaged_workbook_says_so()
    {
        byte[] broken = [0x50, 0x4B, 0x03, 0x04, 1, 2, 3, 4, 5];
        var error = Assert.Throws<ImportException>(() => Read(broken, "roster.xlsx"));
        Assert.Contains("could not open", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_old_excel_file_is_turned_away_with_directions()
    {
        var error = Assert.Throws<ImportException>(() => Read([0xD0, 0xCF, 0x11, 0xE0], "roster.xls"));
        Assert.Contains(".xlsx or as CSV", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, "A")]
    [InlineData(25, "Z")]
    [InlineData(26, "AA")]
    [InlineData(701, "ZZ")]
    [InlineData(702, "AAA")]
    public void Names_a_column_by_its_letter(int column, string expected) =>
        Assert.Equal(expected, SpreadsheetReader.Letters(column));

    /// <summary>A minimal .xlsx: the parts Excel writes that matter here, and nothing else.</summary>
    internal static byte[] Workbook()
    {
        const string main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

        var parts = new Dictionary<string, string>
        {
            ["[Content_Types].xml"] =
                """<?xml version="1.0" encoding="UTF-8"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="xml" ContentType="application/xml"/></Types>""",
            ["xl/workbook.xml"] =
                $"""<?xml version="1.0" encoding="UTF-8"?><workbook xmlns="{main}" xmlns:r="{rel}"><sheets><sheet name="People" sheetId="1" r:id="rId7"/><sheet name="Other" sheetId="2" r:id="rId8"/></sheets></workbook>""",
            ["xl/_rels/workbook.xml.rels"] =
                """<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId8" Type="worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId7" Type="worksheet" Target="worksheets/people.xml"/></Relationships>""",
            ["xl/sharedStrings.xml"] =
                $"""<?xml version="1.0" encoding="UTF-8"?><sst xmlns="{main}"><si><t>Name</t></si><si><t>Email</t></si><si><t>Mobile</t></si><si><t>Birthday</t></si><si><t>Team</t></si><si><t>Adelaide Ashgrove</t></si><si><r><t>U12</t></r><r><t xml:space="preserve"> Blue</t></r><rPh><t>ignored</t></rPh></si><si><t>Barnaby Quilley</t></si><si><t>Thunder</t></si><si><t>Verity Winslade</t></si></sst>""",
            ["xl/styles.xml"] =
                $"""<?xml version="1.0" encoding="UTF-8"?><styleSheet xmlns="{main}"><numFmts count="1"><numFmt numFmtId="164" formatCode="d mmm yyyy"/></numFmts><cellStyleXfs count="1"><xf numFmtId="14"/></cellStyleXfs><cellXfs count="3"><xf numFmtId="0"/><xf numFmtId="164"/><xf numFmtId="14"/></cellXfs></styleSheet>""",
            ["xl/worksheets/sheet1.xml"] =
                $"""<?xml version="1.0" encoding="UTF-8"?><worksheet xmlns="{main}"><sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>Not this sheet</t></is></c></row></sheetData></worksheet>""",
            ["xl/worksheets/people.xml"] =
                $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <worksheet xmlns="{main}"><sheetData>
                <row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="s"><v>1</v></c><c r="C1" t="s"><v>2</v></c><c r="D1" t="s"><v>3</v></c><c r="E1" t="s"><v>4</v></c></row>
                <row r="2"><c r="A2" t="s"><v>5</v></c><c r="B2" t="inlineStr"><is><t>a.ashgrove@example.com</t></is></c><c r="C2"><v>4355550101</v></c><c r="D2" s="1"><v>32890</v></c><c r="E2" t="s"><v>6</v></c></row>
                <row r="3"><c r="A3" t="s"><v>7</v></c><c r="C3" t="str"><v>(435) 555-0102</v></c><c r="D3" s="2"><v>33000</v></c><c r="E3" t="s"><v>8</v></c></row>
                <row r="5"><c r="A5" t="s"><v>9</v></c><c r="B5" t="inlineStr"><is><t>v.winslade@example.com</t></is></c></row>
                </sheetData></worksheet>
                """,
        };

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (path, xml) in parts)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
                writer.Write(xml);
            }
        return buffer.ToArray();
    }
}
