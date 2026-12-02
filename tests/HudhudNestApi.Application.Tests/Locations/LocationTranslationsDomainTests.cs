using HudhudNestApi.Domain.Lookups.Entities;

namespace HudhudNestApi.Application.Tests.Locations;

/// <summary>The legacy lookup rows keep German and Turkish names trimmed, and blank input clears them.</summary>
public sealed class LocationTranslationsDomainTests
{
    [Fact]
    public void Governorate_SetTranslations_TrimsAndClears()
    {
        var g = Governorate.Create("دمشق", "Damascus");
        g.SetTranslations(" Damaskus ", " Şam ");
        Assert.Equal("Damaskus", g.NameDe);
        Assert.Equal("Şam", g.NameTr);
        g.SetTranslations("  ", null);
        Assert.Null(g.NameDe);
        Assert.Null(g.NameTr);
    }

    [Fact]
    public void District_SetTranslations_TrimsAndClears()
    {
        var d = District.Create(1, "المزة", "Mezzeh");
        d.SetTranslations("Mezzeh ", "Mezze");
        Assert.Equal("Mezzeh", d.NameDe);
        Assert.Equal("Mezze", d.NameTr);
        d.SetTranslations(null, " ");
        Assert.Null(d.NameDe);
        Assert.Null(d.NameTr);
    }

    [Fact]
    public void Neighborhood_SetTranslations_TrimsAndClears()
    {
        var n = Neighborhood.Create(1, "فيلات شرقية", "Villat Sharqiya");
        n.SetTranslations("Ost-Villen", " Doğu Villaları");
        Assert.Equal("Ost-Villen", n.NameDe);
        Assert.Equal("Doğu Villaları", n.NameTr);
        n.SetTranslations("", "");
        Assert.Null(n.NameDe);
        Assert.Null(n.NameTr);
    }
}
