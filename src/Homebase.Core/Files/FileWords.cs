using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Homebase.Core.Mail;
using Homebase.Core.Notes;

namespace Homebase.Core.Files;

/// <summary>How a kind of file is read, if it can be.</summary>
public enum FileKind { None, Text, Page, Mail, Office, Pdf, Picture }

/// <summary>
/// The words in the kinds of file that say them plainly enough to be read here: text, web pages, saved mail, and the
/// documents Word, Excel, PowerPoint and LibreOffice write, which are XML in a zip (docs/connected-apps.md, What's inside
/// files). A page, a slide or a sheet ends with a form feed, as in a PDF's words, so that what's found can be said to be on one.
/// </summary>
internal static partial class FileWords
{
    public const char PageEnd = '\f';

    /// <summary>The most characters kept of one file: a long book's worth.</summary>
    public const int Longest = 1_000_000;

    /// <summary>The largest file read at all, by what it is. One larger is found by its name.</summary>
    private const long LargestText = 20L << 20, LargestDocument = 200L << 20, LargestPicture = 100L << 20;

    /// <summary>The most that's unpacked of one document: a small zip can hold a great deal of nothing.</summary>
    private const long MostUnpacked = 200L << 20;

    private static readonly Dictionary<string, FileKind> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        [".txt"] = FileKind.Text, [".text"] = FileKind.Text, [".md"] = FileKind.Text, [".markdown"] = FileKind.Text, [".csv"] = FileKind.Text,
        [".tsv"] = FileKind.Text, [".log"] = FileKind.Text, [".json"] = FileKind.Text, [".xml"] = FileKind.Text, [".yaml"] = FileKind.Text,
        [".yml"] = FileKind.Text, [".ics"] = FileKind.Text, [".vcf"] = FileKind.Text, [".srt"] = FileKind.Text, [".tex"] = FileKind.Text,
        [".html"] = FileKind.Page, [".htm"] = FileKind.Page, [".eml"] = FileKind.Mail,
        [".docx"] = FileKind.Office, [".docm"] = FileKind.Office, [".xlsx"] = FileKind.Office, [".xlsm"] = FileKind.Office,
        [".pptx"] = FileKind.Office, [".pptm"] = FileKind.Office, [".odt"] = FileKind.Office, [".ods"] = FileKind.Office, [".odp"] = FileKind.Office,
        [".pdf"] = FileKind.Pdf,
        [".jpg"] = FileKind.Picture, [".jpeg"] = FileKind.Picture, [".png"] = FileKind.Picture, [".heic"] = FileKind.Picture,
        [".heif"] = FileKind.Picture, [".tif"] = FileKind.Picture, [".tiff"] = FileKind.Picture, [".webp"] = FileKind.Picture,
        [".gif"] = FileKind.Picture, [".bmp"] = FileKind.Picture
    };

    public static FileKind KindOf(string name) => Kinds.GetValueOrDefault(Path.GetExtension(name));

    public static long Largest(FileKind kind) => kind switch
    {
        FileKind.Text or FileKind.Page => LargestText, FileKind.Picture => LargestPicture, _ => LargestDocument
    };

    private static readonly XmlReaderSettings Settings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, IgnoreProcessingInstructions = true,
        MaxCharactersInDocument = MostUnpacked, Async = false
    };

    /// <summary>What a file of a kind read here says, or null when it can't be read, such as one that's locked or isn't what its name says.</summary>
    public static async Task<string?> ReadAsync(string path, FileKind kind, CancellationToken cancellationToken)
    {
        try
        {
            return Tidy(kind switch
            {
                FileKind.Text => await TextAsync(path, cancellationToken),
                FileKind.Page => NoteReading.Of(await TextAsync(path, cancellationToken) ?? "") is { } page ? $"{page.Title}\n{page.Text}" : null,
                FileKind.Mail => await MailText.ReadAsync(path, cancellationToken) is { Details: not null } mail
                    ? $"{mail.Details.Subject}\n{mail.Details.Sender}\n{mail.Details.Recipients}\n{mail.Body}\n{mail.Attachments}" : null,
                FileKind.Office => Office(path, cancellationToken),
                _ => null
            });
        }
        catch (Exception error) when (error is InvalidDataException or XmlException or FormatException or DecoderFallbackException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Without what isn't words, and no longer than is kept.</summary>
    public static string? Tidy(string? text)
    {
        if (text is null) return null;
        var kept = new StringBuilder(Math.Min(text.Length, Longest));
        foreach (var character in text)
        {
            if (kept.Length >= Longest) break;
            if (character is '\r' || (char.IsControl(character) && character is not ('\n' or '\t' or PageEnd))) continue;
            kept.Append(character);
        }
        if (kept.Length > 0 && char.IsHighSurrogate(kept[^1])) kept.Length--;
        return kept.ToString();
    }

    private static async Task<string?> TextAsync(string path, CancellationToken cancellationToken)
    {
        await using var file = Open(path);
        // Four bytes to a character at most.
        var bytes = new byte[(int)Math.Min(file.Length, Longest * 4L)];
        var length = await file.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellationToken);
        var said = bytes.AsSpan(0, length);
        if (said.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) return Encoding.Unicode.GetString(said[2..]);
        if (said.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return Encoding.BigEndianUnicode.GetString(said[2..]);
        if (said.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) said = said[3..];
        // Text has no zeros in it. What has is something else by a text's name.
        if (said[..Math.Min(said.Length, 4096)].Contains((byte)0)) return null;
        // Written before everybody settled on UTF-8, it's most likely what Windows wrote then.
        return Utf8(said, file.Length > length) ?? Encoding.Latin1.GetString(said);

        static string? Utf8(ReadOnlySpan<byte> bytes, bool partial)
        {
            // Only some of a long one is read, and that can end in the middle of a character.
            for (var cut = 0; cut < (partial ? 4 : 1) && cut <= bytes.Length; cut++)
                if (System.Text.Unicode.Utf8.IsValid(bytes[..(bytes.Length - cut)])) return Encoding.UTF8.GetString(bytes[..(bytes.Length - cut)]);
            return null;
        }
    }

    private static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);

    // ───────────────────────────── Documents ─────────────────────────────

    private static string Office(string path, CancellationToken cancellationToken)
    {
        using var file = Open(path);
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        var said = new Said(cancellationToken);
        var entries = zip.Entries.GroupBy(entry => entry.FullName, StringComparer.Ordinal).ToDictionary(same => same.Key, same => same.First(), StringComparer.Ordinal);
        if (entries.ContainsKey("word/document.xml"))
        {
            foreach (var part in Numbered(entries, "word/header").Append("word/document.xml").Concat(Numbered(entries, "word/footer"))
                         .Concat(["word/footnotes.xml", "word/endnotes.xml", "word/comments.xml"]))
                if (entries.TryGetValue(part, out var entry)) Words(entry, said, "t", "p");
        }
        else if (entries.ContainsKey("xl/workbook.xml")) Sheets(entries, said);
        else if (entries.ContainsKey("ppt/presentation.xml"))
            foreach (var part in Numbered(entries, "ppt/slides/slide"))
            {
                Words(entries[part], said, "t", "p");
                var notes = part.Replace("ppt/slides/slide", "ppt/notesSlides/notesSlide", StringComparison.Ordinal);
                if (entries.TryGetValue(notes, out var entry)) Words(entry, said, "t", "p");
                said.Text.Append(PageEnd);
            }
        else if (entries.TryGetValue("content.xml", out var content)) Open(content, said);
        else throw new InvalidDataException();
        return said.Text.ToString();
    }

    /// <summary>What's been read of a document so far, and how much has been unpacked for it.</summary>
    private sealed class Said(CancellationToken cancellationToken)
    {
        public StringBuilder Text { get; } = new();
        private long _unpacked;

        public bool Enough => Text.Length >= Longest;

        public XmlReader Read(ZipArchiveEntry entry)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((_unpacked += entry.Length) > MostUnpacked) throw new InvalidDataException();
            return XmlReader.Create(entry.Open(), Settings);
        }
    }

    /// <summary>The parts of one name that are numbered, in order: slide2 before slide10.</summary>
    private static IEnumerable<string> Numbered(Dictionary<string, ZipArchiveEntry> entries, string start) =>
        entries.Keys.Where(name => name.StartsWith(start, StringComparison.Ordinal) && name.EndsWith(".xml", StringComparison.Ordinal))
            .Select(name => (Name: name, Number: int.TryParse(name.AsSpan(start.Length, name.Length - start.Length - 4), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : -1))
            .Where(part => part.Number >= 0).OrderBy(part => part.Number).Select(part => part.Name);

    /// <summary>The words of a part, which are in elements of one name, in paragraphs of another.</summary>
    private static void Words(ZipArchiveEntry entry, Said said, string words, string paragraph)
    {
        using var reader = said.Read(entry);
        var within = false;
        while (!said.Enough && reader.Read())
            switch (reader.NodeType)
            {
                case XmlNodeType.Element when reader.LocalName == words: within = !reader.IsEmptyElement; break;
                case XmlNodeType.EndElement when reader.LocalName == words: within = false; break;
                case XmlNodeType.Element when reader.LocalName is "tab": said.Text.Append('\t'); break;
                case XmlNodeType.Element when reader.LocalName is "br" or "cr": said.Text.Append('\n'); break;
                case XmlNodeType.EndElement when reader.LocalName == paragraph: said.Text.Append('\n'); break;
                case XmlNodeType.Text or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace when within: said.Text.Append(reader.Value); break;
            }
        said.Text.Append('\n');
    }

    /// <summary>A workbook's sheets, a row to a line. Most of its words are in one place, and the cells say which.</summary>
    private static void Sheets(Dictionary<string, ZipArchiveEntry> entries, Said said)
    {
        var shared = new List<string>();
        if (entries.TryGetValue("xl/sharedStrings.xml", out var strings))
        {
            using var reader = said.Read(strings);
            var one = new StringBuilder();
            var within = false;
            long held = 0;
            while (held < Longest * 4L && reader.Read())
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element when reader.LocalName == "si": one.Clear(); if (reader.IsEmptyElement) shared.Add(""); break;
                    case XmlNodeType.Element when reader.LocalName == "t": within = !reader.IsEmptyElement; break;
                    case XmlNodeType.EndElement when reader.LocalName == "t": within = false; break;
                    case XmlNodeType.EndElement when reader.LocalName == "si": shared.Add(one.ToString()); held += one.Length; break;
                    case XmlNodeType.Text or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace when within: one.Append(reader.Value); break;
                }
        }
        foreach (var part in Numbered(entries, "xl/worksheets/sheet"))
        {
            using var reader = said.Read(entries[part]);
            string? type = null;
            var within = false;
            while (!said.Enough && reader.Read())
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element when reader.LocalName == "c": type = reader.GetAttribute("t"); break;
                    case XmlNodeType.Element when reader.LocalName is "v" or "t": within = !reader.IsEmptyElement; break;
                    case XmlNodeType.EndElement when reader.LocalName is "v" or "t": within = false; said.Text.Append('\t'); break;
                    case XmlNodeType.EndElement when reader.LocalName == "row": said.Text.Append('\n'); break;
                    case XmlNodeType.Text when within:
                        if (type != "s") said.Text.Append(reader.Value);
                        else if (int.TryParse(reader.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < shared.Count) said.Text.Append(shared[index]);
                        break;
                }
            said.Text.Append(PageEnd);
        }
    }

    /// <summary>What LibreOffice and others write (OpenDocument): everything it says in one part, with its words straight in its paragraphs.</summary>
    private static void Open(ZipArchiveEntry entry, Said said)
    {
        using var reader = said.Read(entry);
        var depth = 0;
        while (!said.Enough && reader.Read())
            switch (reader.NodeType)
            {
                case XmlNodeType.Element when reader.LocalName is "p" or "h": if (!reader.IsEmptyElement) depth++; break;
                case XmlNodeType.EndElement when reader.LocalName is "p" or "h": if (--depth <= 0) said.Text.Append('\n'); break;
                case XmlNodeType.Element when reader.LocalName is "s" or "tab": said.Text.Append(' '); break;
                case XmlNodeType.Element when reader.LocalName == "line-break": said.Text.Append('\n'); break;
                case XmlNodeType.EndElement when reader.LocalName is "page" or "table" && depth <= 0: said.Text.Append(PageEnd); break;
                case XmlNodeType.Text or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace when depth > 0: said.Text.Append(reader.Value); break;
            }
    }
}
