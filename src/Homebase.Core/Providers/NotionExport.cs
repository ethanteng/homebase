using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Homebase.Core.Providers;

/// <summary>
/// The zips Notion's own Export makes, of a page and the pages inside it or of a whole workspace, as
/// HTML or as Markdown and CSV. Notion can't be signed in to without a secret Uncloud would have to
/// keep for everybody, but any page can be exported, and that is all this needs. A whole workspace
/// comes as a zip with another inside it, which is unpacked and read in its place.
///
/// Notion writes each page's id on the end of its name, and until late 2025 on the folder beside
/// it, which holds the pages and files inside it: "Trip planning 1a2b….html" and "Trip planning
/// 1a2b…/", or since then just "Trip planning/". Those ids are taken off, so what arrives reads the
/// way it did in Notion, and every link between pages, and to their pictures and files, is made over
/// to follow what it points at to where it landed. Pages with the same title side by side are
/// numbered, each together with its folder, so "Notes 2/" is always the folder of "Notes 2.html".
///
/// Since late 2026 a whole workspace is laid out differently again. Each teamspace's pages are in a
/// folder named by an id alone inside the teamspace's, "Home/1a2b…/", which is passed through, so they
/// land in "Home/". And a page's attachments aren't beside it any more but each in a folder of its own
/// in "attachments/" at the top, which the page names them from. Each goes back beside the first page
/// that links to it, in the page's folder as it always was, called what it was in Notion.
///
/// A page is known by its id, and a file inside one by that page's id and where it is beneath it, so
/// a newer export of the same pages brings only pages that are new, wherever they've been moved to
/// and whatever they've been renamed since. HTML pages are told never to run anything, as Evernote's
/// notes are.
/// </summary>
public sealed partial class NotionExport : IExportLayout
{
    public const string ProviderName = "notion";
    public const string Folder = "Notion";

    public string ProviderId => ProviderName;
    public string FolderName => Folder;
    public bool OpensZipsInside => true;

    /// <summary>
    /// Bytes a title may keep. What's added to it — " 2", "_all", ".html" — has to fit in the most a
    /// name may have, which is how disks measure one.
    /// </summary>
    private const int LongestTitle = 120;

    /// <summary>
    /// What an HTML page gains at the top: that it never runs anything, said to the browser, and that
    /// opening it tells no other site where it was opened from. The same as Evernote's notes say.
    /// </summary>
    private const string Header =
        "\n<meta http-equiv=\"Content-Security-Policy\" content=\"script-src 'none'; object-src 'none'; "
        + "frame-src 'none'; base-uri 'none'; form-action 'none'\">\n<meta name=\"referrer\" content=\"no-referrer\">\n";

    /// <summary>
    /// The most a page can grow by: the header, and an allowance for links to files that had to be
    /// numbered, which are the only links that get longer. Every other one loses an id.
    /// </summary>
    private static readonly int MostAdded = Encoding.UTF8.GetByteCount("<head></head>" + Header) + 4096;

    /// <summary>A page's name as Notion writes it: its title, its id, perhaps "_all", and its ending.</summary>
    private sealed record Name(string Title, string Id, string Rest, string Ending)
    {
        /// <summary>Which page this is, shared by the page and the folder of what's inside it.</summary>
        public string Group => $"{Title} {Id}";
    }

    public ExportReading Read(IReadOnlyList<ExportZip> zips, CancellationToken cancellationToken) =>
        Read(zips, new Dictionary<string, string>(), cancellationToken);

    public ExportReading Read(IReadOnlyList<ExportZip> zips, IReadOnlyDictionary<string, string> arrived,
        CancellationToken cancellationToken)
    {
        var notes = new Dictionary<string, string>(StringComparer.Ordinal);
        var found = new List<(ExportZip Zip, ZipItem Item, string Path)>();
        foreach (var zip in zips)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (zip.Problem is { } problem)
            {
                notes[zip.FileName] = problem;
                continue;
            }
            // A zip that was only ever the parts inside it, which are read instead.
            if (zip.Items.Count == 0) continue;
            if (!LooksLikeNotion(zip) && !PartOfWorkspace(zip))
            {
                notes[zip.FileName] = Elsewhere(zip);
                continue;
            }
            var items = zip.Items.Where(item => !Junk(item.Path)).ToArray();
            var wrapper = Wrapper(items);
            foreach (var item in items)
            {
                var path = item.Path[wrapper.Length..];
                // Notion's own list of every page, at the top, whose links are as it was written
                // rather than as they need to be. The pages themselves are all there to look through.
                if (path.Equals("index.html", StringComparison.OrdinalIgnoreCase)) continue;
                found.Add((zip, item, path));
            }
        }

        // An id folder that an earlier import already put files inside of. A later export has to keep
        // using it: leaving it out, or taking it over as a page's folder, would put what comes next
        // somewhere else and know the files already in it by a new key, so they'd arrive again.
        var keptIds = arrived.Values.SelectMany(local => local.Split('/')[..^1]).Where(part => BareId().IsMatch(part))
            .ToHashSet(StringComparer.Ordinal);
        var owners = Owners(found.Select(entry => entry.Path), keptIds);
        string KeyOf(string path) => Key(path, owners);
        // The first of any file that's in two zips, or in two exports of the same pages.
        var keys = new HashSet<string>(StringComparer.Ordinal);
        found = found.Where(entry => keys.Add(KeyOf(entry.Path))).ToList();

        // A teamspace's id folder is passed through, unless what arrived from an earlier export of it is
        // inside one: what comes next goes beside what's there, not into a folder of its own.
        bool PassedThrough(string folder) =>
            !owners.ContainsKey(folder) && folder[(folder.LastIndexOf('/') + 1)..] is var last
                                        && BareId().IsMatch(last) && !keptIds.Contains(last);
        var shared = found.Select(entry => entry.Path).Where(path => SharedAttachment(path, owners)).ToHashSet(StringComparer.Ordinal);
        var landed = Folders(found.Select(entry => entry.Path).Where(path => !shared.Contains(path)), owners, PassedThrough,
            out var titles, cancellationToken);
        var beside = shared.Count == 0 ? [] : Linking(found, shared, cancellationToken);

        var files = new List<ExportFile>(found.Count);
        var pages = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (zip, item, path) in found)
        {
            var split = path.LastIndexOf('/');
            var name = path[(split + 1)..];
            string folder, called;
            var page = Parse(name, file: true);
            if (shared.Contains(path))
            {
                page = null;
                (folder, called) = beside.TryGetValue(path, out var linked)
                    ? (BesidePage(linked.Page, landed, titles), AttachmentName(name, linked.Alias))
                    : (Attachments, Readable(name));
            }
            else
            {
                folder = landed[split < 0 ? "" : path[..split]];
                called = page is null ? Readable(name) : titles[(folder, page.Group)] + page.Rest + page.Ending;
            }
            // Notion's zips are dated when the export was made, which says nothing about the page.
            files.Add(new ExportFile(KeyOf(path), folder, called, zip, item, null)
            {
                Rewrite = HasLinks(Path.GetExtension(name)) ? Rewriter(path, KeyOf) : null,
            });
            // Each folder at the top says how many pages are inside it.
            if (page is not null && HasLinks(page.Ending) && folder.Length > 0)
            {
                var top = folder.Split('/')[0];
                pages[top] = pages.GetValueOrDefault(top) + 1;
            }
        }

        var details = pages.ToDictionary(pair => pair.Key, pair => pair.Value == 1 ? "1 page" : $"{pair.Value:N0} pages",
            StringComparer.Ordinal);
        return new ExportReading(files, details, notes);
    }

    /// <summary>
    /// The page each folder in the export holds what's inside of. Until late 2025 Notion named the
    /// folder after the page, id and all; since then by the page's title alone, so it's the page of
    /// that title beside it — the first, if there are several. A database's page in a Markdown export
    /// is its table. A folder named by an id alone is a page's only when that page is beside it and
    /// nothing has already arrived inside the folder; otherwise it's a teamspace's, or still the
    /// folder an earlier import made, which is no page.
    /// </summary>
    private static Dictionary<string, Name> Owners(IEnumerable<string> paths, IReadOnlySet<string> keptIds)
    {
        var folders = new SortedSet<string>(StringComparer.Ordinal);
        var pages = new Dictionary<string, SortedDictionary<string, Name>>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            var parts = path.Split('/');
            for (var depth = 1; depth < parts.Length; depth++) folders.Add(string.Join('/', parts[..depth]));
            if (Parse(parts[^1], file: true) is { } page)
            {
                var at = string.Join('/', parts[..^1]);
                if (!pages.TryGetValue(at, out var here)) pages[at] = here = new(StringComparer.Ordinal);
                here.TryAdd(page.Group, page);
            }
        }
        var owners = new Dictionary<string, Name>(StringComparer.Ordinal);
        foreach (var folder in folders)
        {
            var split = folder.LastIndexOf('/');
            var name = folder[(split + 1)..];
            if (Parse(name, file: false) is { } named) owners[folder] = named;
            else if (!pages.TryGetValue(split < 0 ? "" : folder[..split], out var beside)) continue;
            // A folder named by an id alone is the page's of that id, if there's one beside it. Not
            // when an earlier import already filled that folder: it would be named for the page now,
            // and every file in it would be known by the page's id instead of the path it arrived
            // with, so the next export would bring those files again.
            else if (BareId().IsMatch(name))
            {
                if (!keptIds.Contains(name) && beside.Values.FirstOrDefault(page => page.Id == name) is { } same)
                    owners[folder] = same;
            }
            else if (beside.Values.FirstOrDefault(page => Title(page.Title, "") == Title(name, "")) is { } page)
                owners[folder] = page;
        }
        return owners;
    }

    /// <summary>
    /// Where each folder in the export lands: the same folders, with Notion's ids taken off their
    /// names, and pages with one title side by side told apart by number, each together with its own
    /// folder. Numbers go in the order of what Notion called them, so the same export always lands
    /// the same way. <paramref name="titles"/> is what each page is called where it lands, by that
    /// folder and which page it is. A folder <paramref name="passedThrough"/> says to leave out
    /// lands where the one it's in does, and what's in it is named together with what's there.
    /// </summary>
    private static Dictionary<string, string> Folders(IEnumerable<string> paths, IReadOnlyDictionary<string, Name> owners,
        Func<string, bool> passedThrough, out Dictionary<(string Folder, string Group), string> titles,
        CancellationToken cancellationToken)
    {
        // The folder a folder's contents are named in: its own, or for one passed through, the first
        // one above it that isn't.
        static string Parent(string folder) => folder.LastIndexOf('/') is var split and >= 0 ? folder[..split] : "";
        string Holder(string folder)
        {
            while (folder.Length > 0 && passedThrough(folder)) folder = Parent(folder);
            return folder;
        }

        // What each folder in the export holds that needs a name, each folder by where it is in the
        // export and which page it is — or, for a folder that isn't a page's, its own name — with
        // what it would like to be called.
        var children = new Dictionary<string, (Dictionary<string, (string Group, string Title)> Folders, Dictionary<string, string> Pages)>(
            StringComparer.Ordinal);
        (Dictionary<string, (string Group, string Title)> Folders, Dictionary<string, string> Pages) Of(string folder)
        {
            if (!children.TryGetValue(folder, out var held))
                children[folder] = held = (new(StringComparer.Ordinal), new(StringComparer.Ordinal));
            return held;
        }
        var through = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            var parts = path.Split('/');
            for (var depth = 0; depth < parts.Length - 1; depth++)
            {
                var child = string.Join('/', parts[..(depth + 1)]);
                if (passedThrough(child))
                {
                    through.Add(child);
                    continue;
                }
                Of(Holder(string.Join('/', parts[..depth]))).Folders.TryAdd(child, owners.TryGetValue(child, out var owner)
                    ? (owner.Group, Title(owner.Title, "Untitled"))
                    : (parts[depth], Title(parts[depth], "Untitled folder")));
            }
            if (Parse(parts[^1], file: true) is { } page)
                Of(Holder(string.Join('/', parts[..^1]))).Pages.TryAdd(page.Group, Title(page.Title, "Untitled"));
        }

        var landed = new Dictionary<string, string>(StringComparer.Ordinal) { [""] = "" };
        titles = [];
        // Folders from the export that land in one place — from two zips, or two that were only told
        // apart by their ids — are named together, a level at a time.
        var level = new List<string> { "" };
        while (level.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var next = new List<string>();
            foreach (var together in level.Where(children.ContainsKey).GroupBy(folder => landed[folder], StringComparer.Ordinal))
            {
                var where = together.Key;
                var wanted = new SortedDictionary<string, string>(StringComparer.Ordinal);
                foreach (var folder in together)
                {
                    foreach (var (group, title) in children[folder].Pages) wanted.TryAdd(group, title);
                    foreach (var (group, title) in children[folder].Folders.Values) wanted.TryAdd(group, title);
                }
                var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (group, title) in wanted)
                {
                    var candidate = title;
                    for (var number = 2; !taken.Add(candidate); number++) candidate = $"{title} {number}";
                    titles[(where, group)] = candidate;
                }
                foreach (var folder in together)
                    foreach (var (child, (group, _)) in children[folder].Folders)
                    {
                        var name = titles[(where, group)];
                        landed[child] = where.Length == 0 ? name : $"{where}/{name}";
                        next.Add(child);
                    }
            }
            level = next;
        }
        foreach (var folder in through) landed[folder] = landed[Holder(folder)];
        return landed;
    }

    /// <summary>A title as a file can be called, or <paramref name="otherwise"/> when nothing of it is left.</summary>
    private static string Title(string title, string otherwise) =>
        EvernoteSource.Clean(title, LongestTitle) is { Length: > 0 } cleaned ? cleaned : otherwise;

    /// <summary>
    /// An attachment's name as it was meant. Notion writes some, in Cyrillic say, with their letters
    /// spelled out the way a link spells them, "%D0%BA…", and never otherwise has a "%" in one.
    /// </summary>
    private static string Readable(string name)
    {
        if (!name.Contains('%')) return name;
        // A "%" that isn't a real encoding is left as written. One bad name must not stop the import.
        if (Decoded(name) is not { } meant) return name;
        return meant.Contains('/') || meant.Contains('\\') || meant.Any(char.IsControl) ? name : meant;
    }

    /// <summary>Where an attachment no page links to goes.</summary>
    private const string Attachments = "Attachments";

    /// <summary>
    /// Whether a file is one of the attachments Notion has kept apart from the pages since late 2026,
    /// each alone in a folder of its own id inside "attachments/" at the top, and named by the pages
    /// that link to it with the name it was given.
    /// </summary>
    private static bool SharedAttachment(string path, IReadOnlyDictionary<string, Name> owners) =>
        path.Split('/') is [AttachmentsFolder, var id, _] && FileId().IsMatch(id) && !owners.ContainsKey(AttachmentsFolder);

    private const string AttachmentsFolder = "attachments";

    /// <summary>
    /// The page each shared attachment goes beside, and what that page calls it: the first page, in
    /// the order of where pages are in the export, that links to it. One no page links to isn't here.
    /// </summary>
    private static Dictionary<string, (string Page, string? Alias)> Linking(
        IEnumerable<(ExportZip Zip, ZipItem Item, string Path)> found, IReadOnlySet<string> shared, CancellationToken cancellationToken)
    {
        var linking = new Dictionary<string, (string Page, string? Alias)>(StringComparer.Ordinal);
        var pages = found.Where(entry => Parse(entry.Path[(entry.Path.LastIndexOf('/') + 1)..], file: true) is { } page
                                         && HasLinks(page.Ending))
            .OrderBy(entry => entry.Path, StringComparer.Ordinal);
        foreach (var (zip, item, path) in pages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (linking.Count == shared.Count) break;
            if (Text(zip, item) is not { } text) continue;
            var from = path.LastIndexOf('/') is var split and >= 0 ? path[..split] : "";
            var html = Path.GetExtension(path).Equals(".html", StringComparison.OrdinalIgnoreCase);
            foreach (var (link, alias) in Links(text, html))
                if (InExport(link, from).FirstOrDefault(shared.Contains) is { } target) linking.TryAdd(target, (path, alias));
        }
        return linking;
    }

    /// <summary>
    /// A page's text, read to find what it links to, or null when it can't be: too large, damaged, or
    /// not text. It's left to arrive however it can, as every other file does.
    /// </summary>
    private static string? Text(ExportZip zip, ZipItem item)
    {
        if (item.Size > LargestRead) return null;
        try
        {
            using var stream = ZipIndex.Open(zip.File, item);
            using var bytes = new MemoryStream((int)item.Size);
            stream.CopyTo(bytes);
            return new UTF8Encoding(false, true).GetString(bytes.GetBuffer(), 0, (int)bytes.Length);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or LibraryException
                                          or DecoderFallbackException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The largest page read to find what it links to: as large as one that's made over on its way home.</summary>
    private const long LargestRead = 64L << 20;

    /// <summary>
    /// Every link in a page, with the name it gives what it links to when it gives one: Notion writes
    /// an attachment's own name beside the link to it. A Markdown page's links are only those outside
    /// its code.
    /// </summary>
    private static List<(string Link, string? Alias)> Links(string text, bool html)
    {
        var links = new List<(string Link, string? Alias)>();
        void Tags(string part)
        {
            foreach (Match tag in Tag().Matches(part))
            {
                string? alias = null;
                var addresses = new List<string>(2);
                foreach (Match attribute in AnyAttribute().Matches(tag.Value))
                {
                    var value = WebUtility.HtmlDecode(attribute.Groups["value"].Value);
                    switch (attribute.Groups["name"].Value.ToLowerInvariant())
                    {
                        // Where Notion writes down which file a link or a picture is counts too, as it
                        // does when the link is made over.
                        case "href" or "src" or "data-notion-file" or "data-notion-image": addresses.Add(value); break;
                        case "data-notion-file-alias": alias = value; break;
                    }
                }
                foreach (var address in addresses) links.Add((address, alias));
            }
        }
        if (html) Tags(text);
        else
            OutsideCode(text, part =>
            {
                Tags(part);
                Markdown(part, link =>
                {
                    links.Add((link, null));
                    return null;
                });
                return part;
            });
        return links;
    }

    /// <summary>
    /// The folder of the page at <paramref name="page"/> in the export, where it lands: beside the page,
    /// named as it is, as Notion kept a page's attachments until late 2026.
    /// </summary>
    private static string BesidePage(string page, IReadOnlyDictionary<string, string> landed,
        IReadOnlyDictionary<(string Folder, string Group), string> titles)
    {
        var split = page.LastIndexOf('/');
        var folder = landed[split < 0 ? "" : page[..split]];
        var name = titles[(folder, Parse(page[(split + 1)..], file: true)!.Group)];
        return folder.Length == 0 ? name : $"{folder}/{name}";
    }

    /// <summary>
    /// What an attachment is called where it lands: the name it was given in Notion, which the page
    /// linking to it says, with the ending the file really has; or its own name, when no page says.
    /// </summary>
    private static string AttachmentName(string file, string? alias)
    {
        var own = Readable(file);
        if (string.IsNullOrWhiteSpace(alias)) return own;
        var ending = Path.GetExtension(own);
        return Path.GetExtension(alias).Equals(ending, StringComparison.OrdinalIgnoreCase) ? alias : alias + ending;
    }

    /// <summary>Percent-encoding undone once, or null when it isn't a real encoding.</summary>
    private static string? Decoded(string text)
    {
        try
        {
            return Uri.UnescapeDataString(text).Normalize(NormalizationForm.FormC);
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// What a file in the export is known by, the same in every export it's in: a page by its id, and
    /// anything inside a page's folder by that page's id and where it is beneath it.
    /// </summary>
    private static string Key(string path, IReadOnlyDictionary<string, Name> owners)
    {
        var parts = path.Split('/');
        if (Parse(parts[^1], file: true) is { } page) return $"{page.Id}{page.Rest}{page.Ending}";
        for (var at = parts.Length - 1; at > 0; at--)
            if (owners.TryGetValue(string.Join('/', parts[..at]), out var owner))
                return $"{owner.Id}/{string.Join('/', parts[at..])}";
        return "/" + path;
    }

    /// <summary>
    /// A page's name, or its folder's, as Notion writes them, or null for anything else, such as a
    /// picture on a page: only pages and their tables are named with an id, and a picture can be
    /// called by 32 letters and numbers of its own. A folder has a title before its id.
    /// </summary>
    private static Name? Parse(string name, bool file)
    {
        var match = (file ? PageFile() : PageFolder()).Match(name);
        if (!match.Success) return null;
        var ending = match.Groups["ending"].Value;
        if (file && !IsPage(ending)) return null;
        return new Name(match.Groups["title"].Value, match.Groups["id"].Value, match.Groups["rest"].Value, ending);
    }

    /// <summary>Whether a file with this ending is a page or a database's table, which Notion names with an id.</summary>
    private static bool IsPage(string ending) =>
        HasLinks(ending) || ending.Equals(".csv", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a file with this ending has links in it to make over: HTML and Markdown do.</summary>
    private static bool HasLinks(string ending) =>
        ending.Equals(".html", StringComparison.OrdinalIgnoreCase) || ending.Equals(".md", StringComparison.OrdinalIgnoreCase);

    /// <summary>What a Mac adds to a zip it makes, which was never in Notion: "__MACOSX/", ".DS_Store" and the like.</summary>
    private static bool Junk(string path) =>
        path.Split('/').Any(part => part.StartsWith('.') || part.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A folder every file in a zip is inside that isn't a page's: "Export-…/" in a workspace's, or
    /// the one a zip gets when somebody opens Notion's and makes another of what was in it.
    /// </summary>
    private static string Wrapper(IReadOnlyList<ZipItem> items)
    {
        string? top = null;
        foreach (var item in items)
        {
            var split = item.Path.IndexOf('/');
            if (split < 0) return "";
            var first = item.Path[..split];
            if (top is null) top = first;
            else if (top != first) return "";
        }
        // A page's folder, even with no page beside it, is part of what was exported.
        return top is null || Parse(top, file: false) is not null ? "" : top + "/";
    }

    /// <summary>
    /// Whether a zip is one Notion made: there are pages or databases' tables in it, named the way
    /// Notion names them.
    /// </summary>
    public static bool LooksLikeNotion(ExportZip zip) =>
        zip.Items.Any(item => Parse(item.Path[(item.Path.LastIndexOf('/') + 1)..], file: true) is { Title.Length: > 0 });

    /// <summary>
    /// Whether a zip is one of the parts a whole workspace comes in: everything in it is inside
    /// "Export-&lt;id&gt;/", as in every part. A part can hold only some pages' pictures and files, with
    /// the pages themselves in another part, so it can't be told by having a page in it.
    /// </summary>
    private static bool PartOfWorkspace(ExportZip zip)
    {
        var items = zip.Items.Where(item => !Junk(item.Path)).ToArray();
        return items.Length > 0 && items.All(item => item.Path.IndexOf('/') is var split and > 0
                                                     && WorkspaceFolder().IsMatch(item.Path[..split]));
    }

    /// <summary>
    /// Whether a zip came from Notion, for somebody who added it somewhere else: one of its pages, or
    /// the zip a whole workspace comes in, which holds "Export-…-Part-1.zip".
    /// </summary>
    public static bool IsFromNotion(ExportZip zip) =>
        LooksLikeNotion(zip) || PartOfWorkspace(zip) || zip.Items.Any(item => WorkspacePart().IsMatch(item.Path));

    /// <summary>What to say about a zip that isn't Notion's, pointing to where it goes when that can be told.</summary>
    private static string Elsewhere(ExportZip zip)
    {
        if (zip.Items.Any(item => item.Path.StartsWith("Takeout/", StringComparison.Ordinal)))
            return "This is from Google. Add it under Google instead.";
        if (AppleExport.LooksLikeApple(zip)) return "This is from Apple. Add it under iCloud instead.";
        return "This isn’t a zip file from Notion.";
    }

    /// <summary>
    /// How a page is made over on its way home: its links follow what they point at to where that
    /// landed, and an HTML page is told never to run anything.
    /// </summary>
    /// <param name="path">Where the page is in the export, which its links are written from.</param>
    private static ExportRewrite Rewriter(string path, Func<string, string> keyOf)
    {
        var html = Path.GetExtension(path).Equals(".html", StringComparison.OrdinalIgnoreCase);
        var from = path.LastIndexOf('/') is var split and >= 0 ? path[..split] : "";
        return new ExportRewrite(MostAdded, (bytes, folder, landed) =>
        {
            string text;
            try
            {
                text = new UTF8Encoding(false, true).GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                // Not text Uncloud can read, so left exactly as it is.
                return bytes;
            }
            string? Follow(string link) => Relink(link, from, folder, html ? ".html" : ".md", keyOf, landed);
            // Markdown pages have HTML in them too, for what Markdown can't say, such as a callout.
            string Tags(string part) => Attribute().Replace(part, match =>
                Follow(WebUtility.HtmlDecode(match.Groups["value"].Value)) is { } relinked
                    ? $"{match.Groups["name"].Value}=\"{Attr(relinked)}\""
                    : match.Value);
            // An HTML page's code is escaped, so nothing in it looks like a tag; a Markdown page's is
            // as written, and is left that way.
            text = html ? Safe(Tags(text)) : OutsideCode(text, part => Markdown(Tags(part), Follow));
            return Encoding.UTF8.GetBytes(text);
        });
    }

    /// <summary>
    /// Where a link from a page should point now, or null to leave it as it is. One to another page
    /// or file in the export follows it to where it landed, and so does one to a page on Notion's
    /// website that came home. Anything else, such as a web page, is left alone.
    /// </summary>
    /// <param name="from">The folder the page is in, in the export.</param>
    /// <param name="folder">The folder the page lands in.</param>
    /// <param name="ending">What a page ends in in this export, for a link to one on Notion's website.</param>
    private static string? Relink(string link, string from, string folder, string ending,
        Func<string, string> keyOf, Func<string, string?> landed)
    {
        if (link.Length == 0 || link.StartsWith('#')) return null;
        var hash = link.IndexOf('#');
        var fragment = hash < 0 ? "" : link[hash..];
        var address = hash < 0 ? link : link[..hash];
        string? Found(string key) => landed(key) ?? Instead(key, landed);
        if (Web().IsMatch(address))
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out var web) || !IsNotion(web.Host)) return null;
            // Notion's own addresses end in the page's id, after its title and a dash or on its own.
            var id = IdAtEnd().Match(web.AbsolutePath.TrimEnd('/'));
            if (!id.Success) return null;
            return Found(id.Groups["id"].Value + ending) is { } page ? Relative(folder, page) + fragment : null;
        }
        foreach (var path in InExport(address, from))
            if (Found(keyOf(path)) is { } target)
                return Relative(folder, target) + fragment;
        return null;
    }

    /// <summary>
    /// Where in the export a link from a page in <paramref name="from"/> may lead, the likelier first,
    /// or nothing when it leads anywhere else: to a website, an e-mail address, or above the top of
    /// the export. Notion spells a name out in a link the way a link has to, and spells out again
    /// any "%" the name already had — except, since late 2026, in a link to an attachment kept apart,
    /// whose name can have "%28" in it as written. So a link is what it says once its spelling is
    /// undone, or else just what it says.
    /// </summary>
    private static IEnumerable<string> InExport(string link, string from)
    {
        var address = link.IndexOf('#') is var hash and >= 0 ? link[..hash] : link;
        // Anything else with a scheme, such as an e-mail address, or from the top of a website.
        if (address.Length == 0 || address.StartsWith('/') || Scheme().IsMatch(address)) yield break;
        if (address.IndexOf('?') is var question and >= 0) address = address[..question];
        // A "%" that isn't a real encoding is left as written, so one bad link can't stop the page.
        var meant = Decoded(address) is { } decoded ? Resolve(decoded, from) : null;
        if (meant is not null) yield return meant;
        if (address.Contains('%') && Resolve(address, from) is { } written && written != meant) yield return written;
    }

    /// <summary>A path written from a folder in the export, as a path from the top, or null when it climbs out.</summary>
    private static string? Resolve(string address, string from)
    {
        var parts = new List<string>(from.Length == 0 ? [] : from.Split('/'));
        foreach (var part in address.Split('/'))
        {
            if (part is "" or ".") continue;
            if (part != "..") parts.Add(part);
            // Above the top of the export it isn't anything that came home.
            else if (parts.Count == 0) return null;
            else parts.RemoveAt(parts.Count - 1);
        }
        return parts.Count == 0 ? null : string.Join('/', parts);
    }

    /// <summary>
    /// The same page in another form, for a link to one that isn't there: a Markdown page links to a
    /// database inside it by its table, which Notion often leaves out, though the database's page is in.
    /// </summary>
    private static string? Instead(string key, Func<string, string?> landed)
    {
        if (PageKey().Match(key) is not { Success: true } page) return null;
        // Last, the table with every row, which is sometimes all of a database Notion puts in.
        foreach (var ending in new[] { ".md", ".html", ".csv", "_all.csv" })
            if (landed(page.Groups["id"].Value + ending) is { } found) return found;
        return null;
    }

    /// <summary>Whether an address is one of Notion's own, where a page is opened or shared.</summary>
    private static bool IsNotion(string host) =>
        host.Equals("notion.so", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".notion.so", StringComparison.OrdinalIgnoreCase)
        || host.Equals("notion.com", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".notion.com", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".notion.site", StringComparison.OrdinalIgnoreCase);

    /// <summary>A link from a folder to a file, each part of it written the way a link has to be.</summary>
    private static string Relative(string folder, string target)
    {
        var from = folder.Length == 0 ? [] : folder.Split('/');
        var to = target.Split('/');
        var same = 0;
        while (same < from.Length && same < to.Length - 1 && from[same] == to[same]) same++;
        var link = new StringBuilder();
        for (var up = same; up < from.Length; up++) link.Append("../");
        return link.Append(string.Join('/', to[same..].Select(Uri.EscapeDataString))).ToString();
    }

    /// <summary>
    /// Markdown's links, made over: the address in "[words](address)" and "![picture](address)", in
    /// angle brackets or not, with any round brackets inside it that pair up.
    /// </summary>
    private static string Markdown(string text, Func<string, string?> follow)
    {
        var made = new StringBuilder(text.Length);
        var at = 0;
        for (var open = text.IndexOf("](", StringComparison.Ordinal); open >= 0; open = text.IndexOf("](", at, StringComparison.Ordinal))
        {
            var start = open + 2;
            made.Append(text, at, start - at);
            at = start;
            if (start < text.Length && text[start] == '<')
            {
                var close = text.IndexOfAny(['>', '\n'], start + 1);
                if (close > 0 && text[close] == '>' && follow(text[(start + 1)..close]) is { } bracketed)
                {
                    made.Append('<').Append(bracketed).Append('>');
                    at = close + 1;
                }
                continue;
            }
            var end = start;
            for (var depth = 0; end < text.Length && !char.IsWhiteSpace(text[end]); end++)
                if (text[end] == '(') depth++;
                else if (text[end] == ')' && depth-- == 0) break;
            if (end > start && follow(text[start..end]) is { } relinked)
            {
                made.Append(relinked);
                at = end;
            }
        }
        return made.Append(text, at, text.Length - at).ToString();
    }

    /// <summary>
    /// A Markdown page with <paramref name="change"/> made to all but its code: a fenced block, or a
    /// span in backticks, is something somebody wrote out, and a link-shaped example in one is kept
    /// exactly as it was.
    /// </summary>
    private static string OutsideCode(string text, Func<string, string> change)
    {
        var made = new StringBuilder(text.Length);
        var prose = new StringBuilder();
        void Change()
        {
            made.Append(Spans(prose.ToString(), change));
            prose.Clear();
        }
        // The fence a block was opened with, while inside one: only a line of at least as many of
        // the same character closes it, and a block never closed runs to the end of the page.
        (char Mark, int Length)? fence = null;
        for (var at = 0; at < text.Length;)
        {
            var end = text.IndexOf('\n', at) is var newline and >= 0 ? newline + 1 : text.Length;
            var line = text[at..end];
            at = end;
            if (fence is not { } open)
            {
                if (FenceOpen().Match(line) is { Success: true } opening)
                {
                    Change();
                    fence = (opening.Groups["fence"].Value[0], opening.Groups["fence"].Value.Length);
                    made.Append(line);
                }
                else prose.Append(line);
                continue;
            }
            made.Append(line);
            var trimmed = line.TrimEnd('\n', '\r', ' ', '\t');
            var indent = trimmed.Length - trimmed.TrimStart(' ').Length;
            if (indent <= 3 && trimmed.Length - indent >= open.Length && trimmed[indent..].All(mark => mark == open.Mark))
                fence = null;
        }
        Change();
        return made.ToString();
    }

    /// <summary>
    /// Text with <paramref name="change"/> made to all but its code spans: a run of backticks to the
    /// next run of just as many. A run with none to close it is only backticks.
    /// </summary>
    private static string Spans(string text, Func<string, string> change)
    {
        var made = new StringBuilder(text.Length);
        int from = 0, at = 0;
        while ((at = text.IndexOf('`', at)) >= 0)
        {
            var run = Run(text, at);
            var close = -1;
            for (var look = text.IndexOf('`', at + run); look >= 0; look = text.IndexOf('`', look + Run(text, look)))
                if (Run(text, look) == run)
                {
                    close = look;
                    break;
                }
            if (close < 0)
            {
                at += run;
                continue;
            }
            made.Append(change(text[from..at])).Append(text, at, close + run - at);
            from = at = close + run;
        }
        return made.Append(change(text[from..])).ToString();
    }

    /// <summary>How many backticks in a row start at <paramref name="at"/>.</summary>
    private static int Run(string text, int at)
    {
        var end = at;
        while (end < text.Length && text[end] == '`') end++;
        return end - at;
    }

    /// <summary>
    /// An HTML page, told never to run anything: said first among what the page says about itself,
    /// so it holds for everything after it.
    /// </summary>
    private static string Safe(string html)
    {
        if (HeadTag().Match(html) is { Success: true } head) return html.Insert(head.Index + head.Length, Header);
        var start = DocumentStart().Match(html);
        return html.Insert(start.Success ? start.Index + start.Length : 0, "<head>" + Header + "</head>");
    }

    /// <summary>Text made safe to put between an attribute's quotes.</summary>
    private static string Attr(string value) =>
        value.Replace("&", "&amp;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);

    /// <summary>A line that opens a fenced code block in Markdown: three or more backticks or tildes.</summary>
    [GeneratedRegex(@"^ {0,3}(?<fence>`{3,}|~{3,})")]
    private static partial Regex FenceOpen();

    /// <summary>A page's file name as Notion writes it, with or without a title before the id.</summary>
    [GeneratedRegex(@"^(?<title>.*?) ?(?<id>[0-9a-f]{32})(?<rest>_all)?(?<ending>\.[A-Za-z]{2,4})$")]
    private static partial Regex PageFile();

    /// <summary>A page's folder's name as Notion wrote it until late 2025. A teamspace's can end in a space.</summary>
    [GeneratedRegex(@"^(?<title>.+?) (?<id>[0-9a-f]{32}) *$")]
    private static partial Regex PageFolder();

    /// <summary>The folder everything in a part of a whole workspace's export is inside.</summary>
    [GeneratedRegex(@"^Export-[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", RegexOptions.IgnoreCase)]
    private static partial Regex WorkspaceFolder();

    /// <summary>The zip inside the one a whole workspace is downloaded as.</summary>
    [GeneratedRegex(@"^Export-[0-9a-f-]{36}-Part-\d+\.zip$", RegexOptions.IgnoreCase)]
    private static partial Regex WorkspacePart();

    /// <summary>What a page is known by: its id, and which form of it it is.</summary>
    [GeneratedRegex(@"^(?<id>[0-9a-f]{32})(?:_all)?\.[A-Za-z]{2,4}$")]
    private static partial Regex PageKey();

    /// <summary>A page's id at the end of one of Notion's addresses.</summary>
    [GeneratedRegex(@"(?:^|[/-])(?<id>[0-9a-f]{32})$")]
    private static partial Regex IdAtEnd();

    /// <summary>An address on the web.</summary>
    [GeneratedRegex(@"^https?://", RegexOptions.IgnoreCase)]
    private static partial Regex Web();

    /// <summary>An address that starts with a scheme of any kind, such as "mailto:".</summary>
    [GeneratedRegex(@"^[a-zA-Z][a-zA-Z0-9+.-]*:")]
    private static partial Regex Scheme();

    /// <summary>
    /// A link's or a picture's address, in double quotes as Notion writes them, and where Notion also
    /// writes down which file a link or a picture is.
    /// </summary>
    [GeneratedRegex(@"(?<=<[a-zA-Z][^<>]*\s)(?<name>href|src|data-notion-file|data-notion-image)=""(?<value>[^""]*)""")]
    private static partial Regex Attribute();

    /// <summary>A tag, with whatever is written in it.</summary>
    [GeneratedRegex(@"<[a-zA-Z][^<>]*>")]
    private static partial Regex Tag();

    /// <summary>Any attribute in a tag, in double quotes as Notion writes them.</summary>
    [GeneratedRegex(@"(?<=\s)(?<name>[a-zA-Z_:][-a-zA-Z0-9_:.]*)=""(?<value>[^""]*)""")]
    private static partial Regex AnyAttribute();

    /// <summary>A page's id with nothing else: the name of a teamspace's folder since late 2026.</summary>
    [GeneratedRegex(@"^[0-9a-f]{32}$")]
    private static partial Regex BareId();

    /// <summary>The name of the folder an attachment is alone in, in "attachments/" at the top: its id.</summary>
    [GeneratedRegex(@"^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$")]
    private static partial Regex FileId();

    /// <summary>Where an HTML page starts saying things about itself.</summary>
    [GeneratedRegex(@"<head(?:\s[^<>]*)?>", RegexOptions.IgnoreCase)]
    private static partial Regex HeadTag();

    /// <summary>A page's doctype and opening html tag, which anything that goes before the rest goes after.</summary>
    [GeneratedRegex(@"^﻿?\s*(?:<!doctype[^<>]*>\s*)?(?:<html(?:\s[^<>]*)?>)?", RegexOptions.IgnoreCase)]
    private static partial Regex DocumentStart();
}
