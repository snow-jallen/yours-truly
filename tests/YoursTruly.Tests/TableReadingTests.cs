using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using YoursTruly.Core.Import;

namespace YoursTruly.Tests;

/// <summary>Reading a table whose layout is a little less obliging than the report the
/// reader was first written for: centred headings, a page number on a line of its own,
/// a person with no name, a person with one name, and a row split across a break.</summary>
public sealed class TableReadingTests
{
    private const double Size = 10;

    /// <summary>Text at positions, one list per page.</summary>
    internal static byte[] Pdf(params IReadOnlyList<(double X, double Y, string Text)>[] pages)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        foreach (var words in pages)
        {
            var page = builder.AddPage(612, 792);
            foreach (var (x, y, text) in words)
                if (text.Length > 0) page.AddText(text, Size, new PdfPoint(x, y), font);
        }
        return builder.Build();
    }

    private static readonly (string Name, string Email, string Phone)[] Four =
    [
        ("Adelaide Ashgrove", "a.ashgrove@example.com", "(435) 555-0101"),
        ("Barnaby Quilley", "b.quilley@example.com", "(435) 555-0102"),
        ("Verity Winslade", "v.winslade@example.com", "(435) 555-0103"),
        ("Dell Crowther", "d.crowther@example.com", "(435) 555-0104"),
    ];

    [Fact]
    public void Reads_cells_under_headings_centred_over_them()
    {
        // Headings centred over left-aligned cells start well to the right of the cells
        // under them. Judged by where the headings start, every body line began left of
        // the table, ran on into it, and was thrown away as a footer.
        var words = new List<(double, double, string)>
        {
            (112, 700, "Name"), (272, 700, "Email"), (425, 700, "Phone"),
        };
        for (var i = 0; i < Four.Length; i++)
        {
            var y = 676 - i * 22;
            words.Add((50, y, Four[i].Name));
            words.Add((200, y, Four[i].Email));
            words.Add((380, y, Four[i].Phone));
        }

        var sheet = SheetHelp.Read(Pdf(words), "centred.pdf");

        Assert.Equal(SheetShape.Table, sheet.Shape);
        Assert.Equal(["Name", "Email", "Phone"], sheet.Columns);
        Assert.Equal(Four.Select(p => p.Name), sheet.Rows.Select(r => r.Cell(0)));
        Assert.Equal(Four.Select(p => p.Email), sheet.Rows.Select(r => r.Cell(1)));
        Assert.Equal(Four.Select(p => p.Phone), sheet.Rows.Select(r => r.Cell(2)));
    }

    [Fact]
    public void A_heading_row_with_nobody_under_it_is_not_an_empty_list()
    {
        // An empty table used to come back as a sheet of no rows. Applied, that plan
        // would have marked everybody already in the list as gone.
        var pdf = Pdf([(50, 700, "Name"), (200, 700, "Email"), (380, 700, "Phone")]);
        Assert.Throws<ImportException>(() => SheetHelp.Read(pdf, "empty.pdf"));
    }

    [Theory]
    [InlineData("3")]
    [InlineData("- 3 -")]
    [InlineData("3 / 9")]
    public void A_bare_page_number_under_the_last_row_is_not_part_of_it(string mark)
    {
        var words = Table(Four);
        words.Add((420, 40, mark));   // centred-ish, under the phone column

        var sheet = SheetHelp.Read(Pdf(words), "numbered.pdf");

        Assert.Equal(4, sheet.Rows.Count);
        Assert.Equal("(435) 555-0104", sheet.Rows[^1].Cell(2));
    }

    [Fact]
    public void Somebody_with_an_address_and_no_name_is_counted_not_merged()
    {
        // Merged into the person above, they vanished and took that person's address
        // with them. As a row of their own they are counted as unnamed, which is what
        // the import screen tells the user.
        var people = Four.ToArray();
        people[2] = ("", "nobody.named@example.com", "(435) 555-0109");
        var sheet = SheetHelp.Read(Pdf(Table(people)), "unnamed.pdf");
        var mapping = ImportMapping.Guess(sheet);

        Assert.Equal(4, sheet.Rows.Count);
        Assert.Equal("b.quilley@example.com", sheet.Rows[1].Cell(1));
        Assert.Equal(1, Normalizer.Unnamed(sheet, mapping));
    }

    [Fact]
    public void Somebody_with_one_name_in_a_surname_first_file_is_their_own_row()
    {
        (string, string, string)[] people =
        [
            ("Ashgrove, Adelaide", "a.ashgrove@example.com", "(435) 555-0101"),
            ("Quilley, Barnaby", "b.quilley@example.com", "(435) 555-0102"),
            ("Cher", "", ""),
            ("Winslade, Verity", "v.winslade@example.com", "(435) 555-0103"),
            ("Crowther, Dell", "d.crowther@example.com", "(435) 555-0104"),
        ];
        var sheet = SheetHelp.Read(Pdf(Table(people)), "cher.pdf");

        Assert.Equal(5, sheet.Rows.Count);
        Assert.Equal("Quilley, Barnaby", sheet.Rows[1].Cell(0));
        Assert.Equal("Cher", sheet.Rows[2].Cell(0));
    }

    [Fact]
    public void A_row_split_by_a_long_wrapped_name_is_put_back_together()
    {
        // Every row's name wraps over two lines ten points apart, and rows sit 24 apart.
        // The last name's second line sits 17 below its first — far enough to read as a
        // new row — and carries nothing but the rest of the name.
        var words = new List<(double, double, string)>
        {
            (50, 720, "Name"), (200, 720, "Email"), (380, 720, "Phone"),
        };
        string[][] names =
        [
            ["Ashgrove,", "Adelaide"], ["Quilley,", "Barnaby"], ["Winslade,", "Verity"],
            ["Crowther,", "Dell"], ["Ashby,", "Miriam"],
        ];
        var y = 690.0;
        for (var i = 0; i < names.Length; i++)
        {
            words.Add((50, y, names[i][0]));
            words.Add((200, y - 5, $"p{i}@example.com"));
            words.Add((380, y - 5, $"(435) 555-011{i}"));
            words.Add((50, y - 10, names[i][1]));
            y -= 34;
        }
        words.Add((50, y, "Featherstonehaugh,"));
        words.Add((200, y, "f.wilhelmina@example.com"));
        words.Add((380, y, "(435) 555-0119"));
        words.Add((50, y - 17, "Wilhelmina"));

        var sheet = SheetHelp.Read(Pdf(words), "split.pdf");

        Assert.Equal(6, sheet.Rows.Count);
        Assert.Equal("Featherstonehaugh, Wilhelmina", sheet.Rows[^1].Cell(0));
        Assert.Equal("Ashgrove, Adelaide", sheet.Rows[0].Cell(0));
    }

    private static List<(double, double, string)> Table(IEnumerable<(string Name, string Email, string Phone)> people)
    {
        var words = new List<(double, double, string)>
        {
            (50, 700, "Name"), (200, 700, "Email"), (380, 700, "Phone"),
        };
        var y = 676.0;
        foreach (var (name, email, phone) in people)
        {
            words.Add((50, y, name));
            words.Add((200, y, email));
            words.Add((380, y, phone));
            y -= 22;
        }
        return words;
    }
}
