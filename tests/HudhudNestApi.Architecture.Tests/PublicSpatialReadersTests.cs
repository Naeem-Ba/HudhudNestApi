using System.Text.RegularExpressions;

namespace HudhudNestApi.Architecture.Tests;

/// <summary>
/// R-04: a public reader must filter, count and order by "PublicGeoLocation" (the grid-cell centre for a listing whose
/// exact spot is hidden), never by the exact "GeoLocation". If a public reader measures from the exact point, repeated
/// searches from many centres reveal where a hidden listing really is, even when the response is rounded.
/// </summary>
public sealed class PublicSpatialReadersTests
{
    // Public readers that touch listing coordinates in SQL. Office branch addresses (AgencyDirectoryReader) are
    // deliberately published commercial addresses and are not listed here.
    private static readonly string[] PublicListingSpatialReaders =
    [
        "HudhudNestApi.Infrastructure/Repositories/PropertyGeoSearchRepository.cs",
        "HudhudNestApi.Infrastructure/Marketing/HomeCardCandidateReader.cs"
    ];

    // A reference to the exact column of the Properties table: p."GeoLocation", capped."GeoLocation", "Properties"."GeoLocation".
    private static readonly Regex ExactColumn = new(@"\b(p|capped|""Properties"")\s*\.\s*""GeoLocation""", RegexOptions.Compiled);

    [Fact(DisplayName = "Public listing search readers never use the exact GeoLocation column (R-04)")]
    public void PublicReaders_DoNotUseTheExactColumn()
    {
        var root = FindRepositoryRoot();
        foreach (var relative in PublicListingSpatialReaders)
        {
            var path = Path.Combine(root, relative);
            Assert.True(File.Exists(path), $"{relative} was not found; update this guard if the reader moved.");

            var source = File.ReadAllText(path);
            var match = ExactColumn.Match(source);
            Assert.False(match.Success, $"{relative} uses the exact column ({match.Value}). Use \"PublicGeoLocation\".");
            Assert.Contains("\"PublicGeoLocation\"", source);
        }
    }

    [Fact(DisplayName = "The public geo column and its partial GiST index are created by additive migrations (R-04)")]
    public void Migrations_AreAdditive()
    {
        var root = FindRepositoryRoot();
        var dir = Path.Combine(root, "HudhudNestApi.Infrastructure", "Migrations");

        var column = File.ReadAllText(Path.Combine(dir, "20261217200000_AddPropertyPublicGeoLocation.cs"));
        Assert.Contains("GENERATED ALWAYS AS", column);
        Assert.Contains("STORED", column);
        Assert.DoesNotContain("DROP COLUMN \"GeoLocation\"", column);
        Assert.DoesNotContain("ALTER COLUMN \"GeoLocation\"", column);

        var index = File.ReadAllText(Path.Combine(dir, "20261217200100_AddPropertyPublicGeoLocationIndex.cs"));
        Assert.Contains("CREATE INDEX CONCURRENTLY", index);
        Assert.Contains("USING GIST", index);
        Assert.Contains("suppressTransaction: true", index);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "HudhudNestApi.sln"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Repository root not found.");
    }
}
