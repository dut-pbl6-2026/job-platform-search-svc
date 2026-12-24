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
public static class VietnamRegions
{
    public const string North = "north";
    public const string Central = "central";
    public const string South = "south";

    public static readonly IReadOnlyList<string> Values = [North, Central, South];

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
    ];

    private static readonly IReadOnlyList<RegionPlace> SouthPlaces =
    [
        // Current provinces
        new("Hồ Chí Minh"),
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
        // Other spellings. The ICU tokenizer keeps "TP.HCM" as one word, so each is listed.
        new("HCM"),
        new("TP.HCM"),
        new("TPHCM"),
        new("Sài Gòn"),
        new("Vũng Tàu"),
    ];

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
