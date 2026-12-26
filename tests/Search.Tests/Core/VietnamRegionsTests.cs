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
        // 15 + 10 old names; 11 + 8; 8 + 11 plus five ways of writing Hồ Chí Minh and Vũng Tàu.
        Names(VietnamRegions.North).Should().HaveCount(25);
        Names(VietnamRegions.Central).Should().HaveCount(19);
        Names(VietnamRegions.South).Should().HaveCount(24);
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

    [Fact]
    public void PlacesIn_UnknownRegion_IsEmpty()
    {
        VietnamRegions.PlacesIn("abc").Should().BeEmpty();
    }

    private static IEnumerable<string> Names(string region) =>
        VietnamRegions.PlacesIn(region).Select(p => p.Name);
}
