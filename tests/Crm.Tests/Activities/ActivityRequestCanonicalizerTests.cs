using CRM.Api.Features.Activities;

namespace Crm.Tests.Activities;

public sealed class ActivityRequestCanonicalizerTests
{
    [Theory]
    [InlineData("  Meeting  ", "Meeting")]
    [InlineData("\tCall\n", "Call")]
    [InlineData("   ", "")]
    public void NormalizeTitle_TrimsWhitespace(string input, string expected)
    {
        Assert.Equal(expected, ActivityRequestCanonicalizer.NormalizeTitle(input));
    }

    [Fact]
    public void ComputeHash_IsDeterministicForEquivalentInput()
    {
        var first = ActivityRequestCanonicalizer.ComputeHash(7, 42, "Meeting");
        var second = ActivityRequestCanonicalizer.ComputeHash(7, 42, "Meeting");

        Assert.Equal(first, second);
        Assert.Matches("^[A-F0-9]{64}$", first);
    }

    [Fact]
    public void ComputeHash_PreservesTitleCase()
    {
        var upper = ActivityRequestCanonicalizer.ComputeHash(7, 42, "Meeting");
        var lower = ActivityRequestCanonicalizer.ComputeHash(7, 42, "meeting");

        Assert.NotEqual(upper, lower);
    }

    [Theory]
    [InlineData(7, 42, "Meeting", 8, 42, "Meeting")]
    [InlineData(7, 42, "Meeting", 7, 43, "Meeting")]
    [InlineData(7, 42, "Meeting", 7, 42, "Call")]
    public void ComputeHash_ChangesWhenSemanticInputChanges(
        int tenantA, long contactA, string titleA,
        int tenantB, long contactB, string titleB)
    {
        var first = ActivityRequestCanonicalizer.ComputeHash(tenantA, contactA, titleA);
        var second = ActivityRequestCanonicalizer.ComputeHash(tenantB, contactB, titleB);

        Assert.NotEqual(first, second);
    }
}
