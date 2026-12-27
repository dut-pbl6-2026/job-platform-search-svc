using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Search.Core.Models;

/// <summary>
/// A place name a job's free-text location may contain. <see cref="NotWithin"/> is a longer
/// name that contains this one but means something else, usually a street: "Nguyễn Huệ"
/// folds to the same words as "Huế".
/// </summary>
public sealed record RegionPlace(string Name, string? NotWithin = null);

/// <summary>
/// The three regions of the <c>region</c> search filter and the place names that put a job in
/// each. The only list of provinces by region in the backend.
/// </summary>
/// <remarks>
/// Current provinces after the 2025 merger (34) plus the former names, since older and crawled
/// jobs may still use them; a former province is in the region it lies in geographically.
/// The central region includes the Central Highlands. Thanh Hóa and Nghệ An are central.
/// </remarks>
public static partial class VietnamRegions
{
    public const string North = "north";
    public const string Central = "central";
    public const string South = "south";

    public static readonly IReadOnlyList<string> Values = [North, Central, South];

    /// <summary>
    /// The ways a job's location writes Ho Chi Minh City. The ICU tokenizer keeps "TP.HCM" and the
    /// "TP.Hồ" of "TP.Hồ Chí Minh" as one word each, so those are listed apart from the bare names.
    /// Declared before the regions: <see cref="SouthPlaces"/> is built from it.
    /// </summary>
    public static readonly IReadOnlyList<string> HoChiMinhSpellings =
        ["Hồ Chí Minh", "TP.Hồ Chí Minh", "HCM", "TP.HCM", "TPHCM", "HCMC", "Sài Gòn", "Saigon"];

    private static readonly IReadOnlyList<RegionPlace> NorthPlaces =
    [
        // Current provinces
        new("Hà Nội", NotWithin: "Xa lộ Hà Nội"),
        new("Hải Phòng"),
        new("Quảng Ninh"),
        new("Bắc Ninh"),
        new("Hưng Yên"),
        new("Thái Nguyên"),
        new("Phú Thọ"),
        new("Ninh Bình"),
        new("Tuyên Quang"),
        new("Lào Cai"),
        new("Lai Châu"),
        new("Điện Biên", NotWithin: "Điện Biên Phủ"),
        new("Sơn La"),
        new("Lạng Sơn"),
        new("Cao Bằng"),
        // Former provinces
        new("Hà Giang"),
        new("Yên Bái"),
        new("Bắc Kạn"),
        new("Vĩnh Phúc"),
        new("Hòa Bình"),
        new("Bắc Giang"),
        new("Thái Bình"),
        new("Hải Dương"),
        new("Hà Nam"),
        new("Nam Định"),
        // Joined "TP.": one word to the ICU tokenizer, so the bare name does not match it.
        new("TP.Hà Nội"),
        new("TP.Hải Phòng"),
    ];

    private static readonly IReadOnlyList<RegionPlace> CentralPlaces =
    [
        // Current provinces
        new("Thanh Hóa"),
        new("Nghệ An"),
        new("Hà Tĩnh"),
        new("Quảng Trị"),
        new("Huế", NotWithin: "Nguyễn Huệ"),
        new("Đà Nẵng"),
        new("Quảng Ngãi"),
        new("Gia Lai"),
        new("Khánh Hòa"),
        new("Đắk Lắk"),
        new("Lâm Đồng"),
        // Former provinces
        new("Quảng Bình"),
        new("Quảng Nam"),
        new("Bình Định"),
        new("Phú Yên"),
        new("Ninh Thuận"),
        new("Bình Thuận"),
        new("Kon Tum"),
        new("Đắk Nông"),
        // Joined "TP.": one word to the ICU tokenizer, so the bare name does not match it.
        new("TP.Đà Nẵng"),
        new("TP.Huế"),
    ];

    private static readonly IReadOnlyList<RegionPlace> SouthPlaces =
    [
        // Current provinces
        .. HoChiMinhSpellings.Select(spelling => new RegionPlace(spelling)),
        new("Đồng Nai"),
        new("Tây Ninh"),
        new("Cần Thơ"),
        new("Vĩnh Long"),
        new("Đồng Tháp"),
        new("Cà Mau"),
        new("An Giang"),
        // Former provinces
        new("Bình Dương"),
        new("Bình Phước"),
        new("Bà Rịa - Vũng Tàu"),
        new("Long An"),
        new("Tiền Giang"),
        new("Bến Tre"),
        new("Trà Vinh"),
        new("Hậu Giang"),
        new("Sóc Trăng"),
        new("Bạc Liêu"),
        new("Kiên Giang"),
        // Another spelling
        new("Vũng Tàu"),
        // Joined "TP.": one word to the ICU tokenizer, so the bare name does not match it.
        new("TP.Cần Thơ"),
    ];

    /// <summary>
    /// True when the whole value is a way of writing Ho Chi Minh City, whatever its case, accents,
    /// spacing or "TP." / "Thành phố" / "City" around the name. A longer address ("Quận 1, TP.HCM") is not.
    /// </summary>
    public static bool IsHoChiMinh(string? location)
    {
        var name = LettersOnly(location);
        foreach (var prefix in (string[])["thanhpho", "tp"])
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal))
            {
                name = name[prefix.Length..];
                break;
            }
        }

        return name is "hochiminh" or "hochiminhcity" or "hcm" or "hcmc" or "saigon";
    }

    /// <summary>
    /// The phrases to look for in a job's location when a visitor types <paramref name="location"/>: the name
    /// without its "TP." / "Thành phố" / "Tỉnh", which also finds jobs that write the prefix as a separate
    /// word, and the joined "TP.Đà Nẵng", which the ICU tokenizer reads as the words "TP.Đà" and "Nẵng".
    /// </summary>
    public static IReadOnlyList<string> LocationNames(string location)
    {
        if (IsHoChiMinh(location))
        {
            return HoChiMinhSpellings;
        }

        var name = WithoutPrefix(location.Trim().Normalize(NormalizationForm.FormC));
        return [name, $"TP.{name}"];
    }

    private static string WithoutPrefix(string location)
    {
        var match = AdministrativePrefix().Match(location);
        var name = location[match.Length..];

        // Typed without accents, "tinh" is also the first word of towns such as Tịnh Biên.
        return match.Groups["unaccentedTinh"].Success && !IsProvince(name) ? location : name;
    }

    private static bool IsProvince(string name) =>
        Values.SelectMany(PlacesIn).Any(place => LettersOnly(place.Name) == LettersOnly(name));

    [GeneratedRegex(@"^(?:th[àa]nh\s+ph[ốo]\s+|tp\s*\.\s*|tp\s+|tỉnh\s+|(?<unaccentedTinh>tinh\s+))(?=\S)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AdministrativePrefix();

    /// <summary>"TP. Hồ Chí Minh" → "tphochiminh", "Đắk Lắk" → "daklak".</summary>
    private static string LettersOnly(string? value)
    {
        var letters = new StringBuilder();
        foreach (var c in (value ?? string.Empty).Normalize(NormalizationForm.FormD))
        {
            // FormD splits an accented letter into the letter and its marks, which are not letters.
            if (char.IsLetterOrDigit(c))
            {
                // FormD leaves "đ" whole: it is a letter of its own, not "d" and a mark.
                var lower = char.ToLower(c, CultureInfo.InvariantCulture);
                letters.Append(lower == 'đ' ? 'd' : lower);
            }
        }

        return letters.ToString();
    }

    /// <summary>The canonical region for a query value ("North" → "north"); null when blank or unknown.</summary>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return Values.FirstOrDefault(v => string.Equals(v, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>True when the value is blank (no filter) or one of <see cref="Values"/>.</summary>
    public static bool IsValid(string? value) =>
        string.IsNullOrWhiteSpace(value) || Normalize(value) is not null;

    /// <summary>The place names of a region; empty for an unknown region.</summary>
    public static IReadOnlyList<RegionPlace> PlacesIn(string? region) => Normalize(region) switch
    {
        North => NorthPlaces,
        Central => CentralPlaces,
        South => SouthPlaces,
        _ => [],
    };
}
