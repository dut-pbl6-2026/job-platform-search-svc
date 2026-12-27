using Search.Core.Models;

namespace Search.Tests.Core;

public class VietnamRegionsTests
{
    [Theory]
    [InlineData("north", "north")]
    [InlineData(" Central ", "central")]
    [InlineData("SOUTH", "south")]
    public void Normalize_KnownRegion_ReturnsCanonicalValue(string input, string expected)
    {
        VietnamRegions.Normalize(input).Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("abc")]
    [InlineData("Miền Bắc")]
    public void Normalize_BlankOrUnknown_ReturnsNull(string? input)
    {
        VietnamRegions.Normalize(input).Should().BeNull();
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("north", true)]
    [InlineData("Central", true)]
    [InlineData("abc", false)]
    [InlineData("north,south", false)]
    public void IsValid_AcceptsBlankOrKnownRegion(string? input, bool expected)
    {
        VietnamRegions.IsValid(input).Should().Be(expected);
    }

    [Theory]
    [InlineData("Thanh Hóa")]
    [InlineData("Nghệ An")]
    public void ThanhHoaAndNgheAn_AreCentral(string province)
    {
        Names(VietnamRegions.Central).Should().Contain(province);
        Names(VietnamRegions.North).Should().NotContain(province);
    }

    [Fact]
    public void EachRegion_ListsCurrentProvincesAndOldNames()
    {
        // 15 + 10 old names; 11 + 8; 8 + 11 plus seven more ways of writing Hồ Chí Minh and Vũng Tàu.
        // Then the joined "TP." form of the other five centrally run cities: 2, 2 and 1.
        Names(VietnamRegions.North).Should().HaveCount(27);
        Names(VietnamRegions.Central).Should().HaveCount(21);
        Names(VietnamRegions.South).Should().HaveCount(28);
    }

    [Fact]
    public void NoName_IsInTwoRegions()
    {
        var all = VietnamRegions.Values.SelectMany(Names).ToArray();

        all.Should().OnlyHaveUniqueItems(n => n.ToLowerInvariant());
    }

    [Fact]
    public void SouthernSpellingsOfHoChiMinh_AreEachListed()
    {
        // "TP.HCM" is one token to the ICU tokenizer, so "HCM" alone does not match it.
        Names(VietnamRegions.South).Should().Contain(["Hồ Chí Minh", "HCM", "TP.HCM", "TPHCM", "Sài Gòn", "Vũng Tàu"]);
    }

    [Theory]
    [InlineData(VietnamRegions.North, "Hà Nội", "Xa lộ Hà Nội")]
    [InlineData(VietnamRegions.North, "Điện Biên", "Điện Biên Phủ")]
    [InlineData(VietnamRegions.Central, "Huế", "Nguyễn Huệ")]
    public void ProvinceNamedLikeAStreet_ExcludesTheStreet(string region, string province, string street)
    {
        VietnamRegions.PlacesIn(region).Should().ContainSingle(p => p.Name == province)
            .Which.NotWithin.Should().Be(street);
    }

    [Theory]
    [InlineData("Hồ Chí Minh")]
    [InlineData("ho chi minh")]
    [InlineData("TP. Hồ Chí Minh")]
    [InlineData("TP.Hồ Chí Minh")]
    [InlineData("Thành phố Hồ Chí Minh")]
    [InlineData("Ho Chi Minh City")]
    [InlineData("TP.HCM")]
    [InlineData(" tp hcm ")]
    [InlineData("TPHCM")]
    [InlineData("HCMC")]
    [InlineData("Sài Gòn")]
    [InlineData("saigon")]
    public void IsHoChiMinh_AnySpelling_IsTrue(string location)
    {
        VietnamRegions.IsHoChiMinh(location).Should().BeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("TP.")]
    [InlineData("Hà Nội")]
    [InlineData("Quận 1, TP.HCM")]
    [InlineData("Đường Hồ Chí Minh")]
    public void IsHoChiMinh_BlankOrOtherText_IsFalse(string? location)
    {
        VietnamRegions.IsHoChiMinh(location).Should().BeFalse();
    }

    [Fact]
    public void HoChiMinhSpellings_AreAllRecognised()
    {
        VietnamRegions.HoChiMinhSpellings.Should().OnlyContain(s => VietnamRegions.IsHoChiMinh(s));
    }

    [Theory]
    [InlineData("Đà Nẵng", "Đà Nẵng")]
    [InlineData("  Thành phố Đà Nẵng ", "Đà Nẵng")]
    [InlineData("thanh pho da nang", "da nang")]
    [InlineData("TP. Đà Nẵng", "Đà Nẵng")]
    [InlineData("TP.Đà Nẵng", "Đà Nẵng")]
    [InlineData("tp đà nẵng", "đà nẵng")]
    [InlineData("Thành phố Thủ Đức", "Thủ Đức")]
    [InlineData("Tỉnh Bình Dương", "Bình Dương")]
    [InlineData("tinh dak lak", "dak lak")]
    [InlineData("Quận 1, TP.HCM", "Quận 1, TP.HCM")]
    public void LocationNames_AreTheBareNameAndItsJoinedTpForm(string location, string name)
    {
        VietnamRegions.LocationNames(location).Should().Equal(name, $"TP.{name}");
    }

    [Theory]
    [InlineData("Tịnh Biên")]
    [InlineData("tinh bien")] // unaccented "Tịnh Biên", a town, not "tỉnh" + "Biên"
    [InlineData("Thành phố")]
    [InlineData("TP.")]
    [InlineData("Tpbank Tower")]
    public void LocationNames_TextThatOnlyLooksPrefixed_IsKeptWhole(string location)
    {
        VietnamRegions.LocationNames(location)[0].Should().Be(location);
    }

    [Fact]
    public void LocationNames_OfHoChiMinh_AreAllItsSpellings()
    {
        VietnamRegions.LocationNames("Thành phố Hồ Chí Minh").Should().Equal(VietnamRegions.HoChiMinhSpellings);
    }

    [Fact]
    public void PlacesIn_UnknownRegion_IsEmpty()
    {
        VietnamRegions.PlacesIn("abc").Should().BeEmpty();
    }

    private static IEnumerable<string> Names(string region) =>
        VietnamRegions.PlacesIn(region).Select(p => p.Name);
}
