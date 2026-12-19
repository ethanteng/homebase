using System.IO.Compression;
using System.Text;
using Homebase.Core.Files;
using Microsoft.Extensions.Logging.Abstractions;

namespace Homebase.Tests.Apps;

/// <summary>Reading what's in files: each kind as it's written, and those that aren't what their names say.</summary>
public sealed class FileWordsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("homebase-words-").FullName;
    private readonly FileReader _reader = new(new FileReaderPrograms(null, null, null), NullLogger<FileReader>.Instance);

    public void Dispose()
    {
        _reader.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    internal static byte[] Zip(params (string Name, string Text)[] parts)
    {
        using var made = new MemoryStream();
        using (var zip = new ZipArchive(made, ZipArchiveMode.Create))
            foreach (var (name, text) in parts)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(text);
            }
        return made.ToArray();
    }

    private const string W = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";
    internal static byte[] Word(params string[] paragraphs) => Zip(("word/document.xml",
        $"<?xml version=\"1.0\"?><w:document {W}><w:body>{string.Concat(paragraphs.Select(text => $"<w:p><w:r><w:t xml:space=\"preserve\">{text}</w:t></w:r></w:p>"))}</w:body></w:document>"));

    private async Task<string?> ReadAsync(string name, byte[] bytes)
    {
        var path = Path.Combine(_folder, name);
        await File.WriteAllBytesAsync(path, bytes);
        return (await _reader.ReadAsync(path, CancellationToken.None)).Text;
    }

    [Fact]
    public async Task Documents_say_what_they_say_a_paragraph_a_row_and_a_slide_at_a_time()
    {
        Assert.Equal("Roof warranty\nTwenty years\tfrom\nMay", (await ReadAsync("a.docx", Zip(("word/document.xml",
            $"<w:document {W}><w:body><w:p><w:r><w:t>Roof </w:t></w:r><w:r><w:t>warranty</w:t></w:r></w:p><w:p><w:r><w:t>Twenty years</w:t><w:tab/><w:t>from</w:t><w:br/><w:t>May</w:t></w:r></w:p></w:body></w:document>"))))!.Trim());

        var slides = await ReadAsync("a.pptx", Zip(("ppt/presentation.xml", "<p/>"),
            ("ppt/slides/slide10.xml", "<p xmlns:a=\"a\"><a:p><a:t>Tenth</a:t></a:p></p>"), ("ppt/slides/slide2.xml", "<p xmlns:a=\"a\"><a:p><a:t>Second</a:t></a:p></p>")));
        Assert.Equal(["Second", "Tenth"], slides!.Split('\f', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));

        var sheet = await ReadAsync("a.xlsx", Zip(("xl/workbook.xml", "<workbook/>"),
            ("xl/sharedStrings.xml", "<sst><si><t>Tile</t></si><si><r><t>Rid</t></r><r><t>ge</t></r></si></sst>"),
            ("xl/worksheets/sheet1.xml", "<worksheet><sheetData><row><c t=\"s\"><v>0</v></c><c><v>14.5</v></c></row><row><c t=\"s\"><v>1</v></c><c t=\"inlineStr\"><is><t>here</t></is></c><c t=\"s\"><v>99</v></c></row></sheetData></worksheet>")));
        Assert.Equal("Tile\t14.5\t\nRidge\there\t\t\n\f", sheet);

        Assert.Equal("Garden plan\nPlant  beans", (await ReadAsync("a.odt", Zip(("mimetype", "application/vnd.oasis.opendocument.text"), ("content.xml",
            "<office:d xmlns:office=\"o\" xmlns:text=\"t\"><text:h>Garden plan</text:h><text:p>Plant <text:s/><text:span>beans</text:span></text:p></office:d>"))))!.Trim());
    }

    [Fact]
    public async Task Text_is_read_however_it_was_written()
    {
        Assert.Equal("Café", await ReadAsync("a.txt", Encoding.UTF8.GetBytes("Café")));
        Assert.Equal("Café", await ReadAsync("b.txt", [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("Café")]));
        Assert.Equal("Café", await ReadAsync("c.txt", [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("Café")]));
        Assert.Equal("Café", await ReadAsync("d.csv", Encoding.Latin1.GetBytes("Café")));
        Assert.Null(await ReadAsync("e.txt", [1, 0, 2, 0, 3]));
        Assert.Equal("Title\nWords", (await ReadAsync("f.html", "<html><head><script>no()</script></head><body><h1>Title</h1><p>Words</p></body></html>"u8.ToArray()))!.Trim());
        Assert.Contains("The boiler", await ReadAsync("g.eml", "Subject: Boiler\r\nFrom: a@b.test\r\nTo: c@d.test\r\nContent-Type: text/plain\r\n\r\nThe boiler is fixed.\r\n"u8.ToArray()));
    }

    [Fact]
    public async Task What_isnt_what_its_name_says_is_nothing_and_breaks_nothing()
    {
        Assert.Null(await ReadAsync("a.docx", "not a zip"u8.ToArray()));
        Assert.Null(await ReadAsync("b.docx", Zip(("something.xml", "<x/>"))));
        Assert.Null(await ReadAsync("c.docx", Zip(("word/document.xml", "<w:document><w:p>"))));
        // Something from outside, and something that grows as it's read.
        Assert.Null(await ReadAsync("d.docx", Zip(("word/document.xml", "<!DOCTYPE x [<!ENTITY a SYSTEM \"file:///etc/hosts\">]><x>&a;</x>"))));
        Assert.Null(await ReadAsync("e.docx", Zip(("word/document.xml", "<!DOCTYPE x [<!ENTITY a \"aaaaaaaaaa\"><!ENTITY b \"&a;&a;&a;&a;&a;&a;\">]><x>&b;</x>"))));
        Assert.Null(await ReadAsync("f.pages", Zip(("Index.zip", "x"))));
        // Nothing here to read these with.
        Assert.Null(await ReadAsync("g.pdf", "%PDF-1.4"u8.ToArray()));
        Assert.Null(await ReadAsync("h.jpg", [0xFF, 0xD8]));
        Assert.False(_reader.Reads("g.pdf"));
        // Gone by the time it's read: another time, perhaps.
        Assert.True((await _reader.ReadAsync(Path.Combine(_folder, "nowhere.txt"), CancellationToken.None)).Again);
    }

    [Fact]
    public async Task A_small_file_that_unpacks_to_a_great_deal_is_given_up_on_soon()
    {
        var path = Path.Combine(_folder, "bomb.docx");
        using (var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create))
        {
            using var entry = zip.CreateEntry("word/document.xml").Open();
            entry.Write("<w:document xmlns:w=\"w\"><w:p><w:t>"u8);
            var blank = new byte[1 << 20];
            Array.Fill(blank, (byte)'a');
            for (var at = 0; at < 300; at++) entry.Write(blank);
            entry.Write("</w:t></w:p></w:document>"u8);
        }
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null((await _reader.ReadAsync(path, CancellationToken.None)).Text);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 5);
    }

    [Theory]
    [InlineData("github-recovery-codes.txt", "1a2b3-c4d5e\n2b3c4-d5e6f\n3c4d5-e6f7a\n4d5e6-f7a8b\n5e6f7-a8b9c", "recovery codes")]
    [InlineData("codes.txt", "SAVE YOUR BACKUP CODES\n1. 1234 5678\n2. 2345 6789\n3. 3456 7890\n4. 4567 8901", "recovery codes")]
    [InlineData("Chrome Passwords.csv", "name,url,username,password,note\nbank,https://bank.test,ada,hunter2,", "saved passwords")]
    [InlineData("export.csv", "folder,favorite,type,name,notes,fields,login_uri,login_username,login_password,login_totp\n", "saved passwords")]
    [InlineData("id_ed25519.txt", "-----BEGIN OPENSSH PRIVATE KEY-----\nabc", "private key")]
    [InlineData("wallet.txt", "Seed phrase: abandon ability able about above absent absorb abstract absurd abuse access accident", "recovery phrase")]
    [InlineData("code.eml", "Your verification code\nBank\nada@example.test\n482913 is your verification code.", "code")]
    public void Files_that_let_somebody_in_are_told_from_others(string name, string text, string why) => Assert.Contains(why, SecretFiles.LooksLike(name, text), StringComparison.OrdinalIgnoreCase);

    [Theory]
    [InlineData("Roof warranty.txt", "Covered for 20 years from May 14, 2024. Claims need the password on your receipt.")]
    [InlineData("stock.csv", "sku,name,count\nAB12,Tile,4\nAB13,Ridge,9\nAB14,Nail,7\nAB15,Felt,2")]
    [InlineData("recovery.txt", "How my knee recovery went: 4 weeks of rest, then a backup plan.")]
    [InlineData("notes.txt", "The secret phrase in the play is said twice, once by each of the two brothers, and nobody hears.")]
    public void And_ordinary_ones_arent_held_back(string name, string text) => Assert.Null(SecretFiles.LooksLike(name, text));

    [Fact]
    public void What_matched_is_given_with_what_is_around_it_and_its_page()
    {
        var text = $"{string.Concat(Enumerable.Repeat("Lorem ipsum dolor. ", 60))}\f{string.Concat(Enumerable.Repeat("Sit amet. ", 60))}The roof is under wárranty for twenty years. {string.Concat(Enumerable.Repeat("Consectetur. ", 60))}";
        var excerpt = Assert.Single(FileExcerpts.Of(text, "warranty ROOF", 3));
        Assert.Equal(2, excerpt.Page);
        Assert.Contains("The roof is under wárranty for twenty years.", excerpt.Text);
        Assert.StartsWith("…", excerpt.Text);
        Assert.InRange(excerpt.Text.Length, 100, 330);
        Assert.Empty(FileExcerpts.Of("The proof", "roof", 3));
        Assert.Null(Assert.Single(FileExcerpts.Of("Roof", "roof", 3)).Page);
    }
}
