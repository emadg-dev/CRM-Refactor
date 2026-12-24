using CRM.Infrastructure.Security;

namespace CRM.Tests.Security;

public sealed class WebhookUrlValidatorTests
{
    [Theory]
    [InlineData("https://example.com/hooks")]
    [InlineData("http://localhost:5057/hooks")]
    [InlineData("http://127.0.0.1:5057/hooks")]
    [InlineData("http://10.1.2.3/hooks")]
    [InlineData("http://192.168.1.10/hooks")]
    [InlineData("http://crm.internal/hooks")]
    public void IsAllowed_AcceptsHttpAndHttpsDestinationsWithoutHostRangeRestrictions(string value)
    {
        var uri = new Uri(value, UriKind.Absolute);
        Assert.True(WebhookUrlValidator.IsAllowed(uri));
    }

    [Theory]
    [InlineData("ftp://example.com/file")]
    [InlineData("file:///etc/passwd")]
    [InlineData("https://user:password@example.com/hooks")]
    [InlineData("https://example.com/hooks#fragment")]
    public void IsAllowed_RejectsUnsupportedOrUnsafeUriSyntax(string value)
    {
        var uri = new Uri(value, UriKind.Absolute);
        Assert.False(WebhookUrlValidator.IsAllowed(uri));
    }

    [Fact]
    public void IsAllowed_RejectsRelativeUri()
    {
        var uri = new Uri("/hooks", UriKind.Relative);
        Assert.False(WebhookUrlValidator.IsAllowed(uri));
    }
}
