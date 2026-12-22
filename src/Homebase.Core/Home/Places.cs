using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Homebase.Core.Home;

/// <summary>A city or town: what it's called, where it is, and whose clocks it keeps.</summary>
/// <param name="Id">GeoNames' number for it.</param>
/// <param name="Region">The state or province it's in, where that has a name.</param>
/// <param name="Country">Its country, as two letters.</param>
/// <param name="Zone">Its time zone, by its IANA name.</param>
public sealed record Place(int Id, string Name, string? Region, string Country, double Latitude, double Longitude, string Zone);

/// <summary>
/// The world's cities and towns, from GeoNames (docs/home.md, Weather), built into the host by scripts/places.mjs. They're
/// searched here so that where somebody is looking is never asked of anybody else. A host built without them has none.
/// </summary>
public sealed class Places(Func<Stream?> open)
{
    /// <summary>What scripts/places.mjs makes, as it's named in this assembly.</summary>
    public const string Resource = "Homebase.Core.Home.places.tsv.gz";

    public Places() : this(() => typeof(Places).Assembly.GetManifestResourceStream(Resource)) { }

    private sealed record Known(Place Place, string Name, string Within);

    private readonly Lazy<IReadOnlyList<Known>> _all = new(() => Read(open));
    private readonly Lazy<bool> _any = new(() =>
    {
        using var stream = open();
        return stream is not null;
    });

    /// <summary>Whether there are any to look in.</summary>
    public bool Any => _any.Value;

    public Place? Find(int id) => _all.Value.FirstOrDefault(known => known.Place.Id == id)?.Place;

    /// <summary>
    /// Those whose name starts with what's been typed, one called exactly that first, and otherwise the biggest. After a
    /// comma comes where it is: "Portland, Me".
    /// </summary>
    public IReadOnlyList<Place> Search(string? typed, int most = 8)
    {
        var parts = (typed ?? "").Split(',', 2);
        var name = Plain(parts[0]);
        var within = parts.Length > 1 ? Plain(parts[1]) : "";
        if (name.Length < 2) return [];
        // They're kept biggest first, and ordering leaves those that are equal as they were.
        return [.. _all.Value
            .Where(known => known.Name.StartsWith(name, StringComparison.Ordinal)
                && (within.Length == 0 || known.Within.Contains(" " + within, StringComparison.Ordinal)))
            .OrderBy(known => known.Name.Length == name.Length ? 0 : 1)
            .Take(most).Select(known => known.Place)];
    }

    /// <summary>In small letters with no accents, and one space for whatever is between words.</summary>
    internal static string Plain(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (var letter in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(letter) == UnicodeCategory.NonSpacingMark || letter is '\'' or '’' or '.') continue;
            if (char.IsLetterOrDigit(letter)) plain.Append(char.ToLowerInvariant(letter));
            else if (plain.Length > 0 && plain[^1] != ' ') plain.Append(' ');
        }
        return plain.ToString().TrimEnd();
    }

    private static IReadOnlyList<Known> Read(Func<Stream?> open)
    {
        using var packed = open();
        if (packed is null) return [];
        using var reader = new StreamReader(new GZipStream(packed, CompressionMode.Decompress), Encoding.UTF8);
        var all = new List<Known>();
        while (reader.ReadLine() is { } line)
        {
            // Number, name, region, the region's short name, country, the country's name, latitude, longitude, zone.
            var said = line.Split('\t');
            if (said.Length != 9) continue;
            var place = new Place(int.Parse(said[0], CultureInfo.InvariantCulture), said[1], said[2].Length > 0 ? said[2] : null, said[4],
                double.Parse(said[6], CultureInfo.InvariantCulture), double.Parse(said[7], CultureInfo.InvariantCulture), said[8]);
            all.Add(new Known(place, Plain(place.Name), $" {Plain(said[2])} {Plain(said[3])} {Plain(said[4])} {Plain(said[5])}"));
        }
        return all;
    }
}
