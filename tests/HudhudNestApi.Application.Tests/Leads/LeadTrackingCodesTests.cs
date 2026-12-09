using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Leads;

namespace HudhudNestApi.Application.Tests.Leads;

public sealed class LeadTrackingCodesTests
{
    private const string Key1 = "key-one-key-one-key-one-key-one-key-one-0001";
    private const string Key2 = "key-two-key-two-key-two-key-two-key-two-0002";

    private static LeadTrackingCodes Codes(int active, params (int Version, string Key)[] keys)
        => new(Options.Create(new LeadOptions { ActiveTrackingKeyVersion = active, TrackingKeys = keys.ToDictionary(k => k.Version, k => k.Key) }));

    [Fact]
    public void WithoutKeys_TrackingIsOff_AndNothingVerifies()
    {
        var codes = Codes(1);
        Assert.False(codes.Enabled);
        Assert.Null(codes.Issue("HN-AAAA2222"));
        Assert.False(codes.Verify("HN-AAAA2222", "ABC", 1, "AAAA-AAAA-AAAA-AAAA"));
    }

    [Fact]
    public void IssuedCode_HasSixteenSafeCharacters_InGroupsOfFour_AndVerifiesForItsRequestOnly()
    {
        var codes = Codes(1, (1, Key1));
        var issued = codes.Issue("HN-AAAA2222")!;

        Assert.Matches("^[A-HJ-NP-Z2-9]{4}(-[A-HJ-NP-Z2-9]{4}){3}$", issued.Code);
        Assert.Equal(64, issued.Hash.Length);
        Assert.DoesNotContain(issued.Code.Replace("-", ""), issued.Hash, StringComparison.OrdinalIgnoreCase);
        Assert.True(codes.Verify("HN-AAAA2222", issued.Hash, 1, issued.Code));
        Assert.True(codes.Verify("hn-aaaa2222", issued.Hash, 1, issued.Code.ToLowerInvariant().Replace("-", " ")));   // typed any way
        Assert.False(codes.Verify("HN-BBBB3333", issued.Hash, 1, issued.Code));                                       // another request
        Assert.False(codes.Verify("HN-AAAA2222", issued.Hash, 1, "AAAA-AAAA-AAAA-AAAA"));                            // wrong code
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ABCD-EFGH")]                          // too short
    [InlineData("ABCD-EFGH-JKLM-NPQR-STUV")]          // too long
    [InlineData("0000-0000-0000-0000")]                // characters outside the alphabet
    [InlineData("ABCD-EFGH-JKLM-NPQ!")]
    public void MalformedCodes_NeverVerify(string? input)
    {
        var codes = Codes(1, (1, Key1));
        var issued = codes.Issue("HN-AAAA2222")!;
        Assert.Null(LeadTrackingCodes.Normalize(input));
        Assert.False(codes.Verify("HN-AAAA2222", issued.Hash, 1, input));
    }

    [Fact]
    public void CodesAreRandom_AndUnique()
    {
        var codes = Codes(1, (1, Key1));
        var set = Enumerable.Range(0, 500).Select(_ => codes.Issue("HN-AAAA2222")!.Code).ToHashSet();
        Assert.Equal(500, set.Count);
    }

    [Fact]
    public void AlphabetHasNoLookAlikes()
    {
        foreach (var c in "01OI") Assert.DoesNotContain(c, LeadTrackingCodes.Alphabet);
        Assert.Equal(32, LeadTrackingCodes.Alphabet.Length);
    }

    [Fact]
    public void KeyRotation_KeepsOldCodesWorking_NewCodesUseTheActiveKey_AndARemovedKeyStopsWorking()
    {
        var v1 = Codes(1, (1, Key1));
        var old = v1.Issue("HN-AAAA2222")!;

        var rotated = Codes(2, (1, Key1), (2, Key2));
        Assert.True(rotated.Verify("HN-AAAA2222", old.Hash, 1, old.Code));            // the old code still works
        var fresh = rotated.Issue("HN-CCCC4444")!;
        Assert.Equal(2, fresh.KeyVersion);
        Assert.True(rotated.Verify("HN-CCCC4444", fresh.Hash, 2, fresh.Code));
        Assert.False(rotated.Verify("HN-CCCC4444", fresh.Hash, 1, fresh.Code));        // the version decides the key

        var onlyNew = Codes(2, (2, Key2));
        Assert.False(onlyNew.Verify("HN-AAAA2222", old.Hash, 1, old.Code));            // key 1 was retired
    }

    [Fact]
    public void DifferentKeys_GiveDifferentHashes_ForTheSameCode()
    {
        // Same code text cannot be forged without the key: the hash depends on it.
        var a = Codes(1, (1, Key1)).Issue("HN-AAAA2222")!;
        Assert.False(Codes(1, (1, Key2)).Verify("HN-AAAA2222", a.Hash, 1, a.Code));
    }

    [Fact]
    public void Validator_RejectsShortKeys_AndAnActiveVersionThatIsNotConfigured()
    {
        var v = new LeadOptionsValidator();
        Assert.True(v.Validate(null, new LeadOptions()).Succeeded);   // no keys = tracking off, still valid
        Assert.True(v.Validate(null, new LeadOptions { TrackingKeys = { [1] = Key1 } }).Succeeded);
        Assert.False(v.Validate(null, new LeadOptions { TrackingKeys = { [1] = "short" } }).Succeeded);
        Assert.False(v.Validate(null, new LeadOptions { TrackingKeys = { [1] = Key1 }, ActiveTrackingKeyVersion = 2 }).Succeeded);
        Assert.False(v.Validate(null, new LeadOptions { TrackingKeys = { [0] = Key1 }, ActiveTrackingKeyVersion = 0 }).Succeeded);
    }
}
