namespace CRM.Infrastructure.Security;

/// <summary>
/// Validates the syntax and supported scheme of tenant-configured webhook destinations.
/// Destination hostnames and IP ranges are intentionally unrestricted.
/// </summary>
public static class WebhookUrlValidator
{
    public static bool IsAllowed(Uri uri) =>
        uri.IsAbsoluteUri &&
        (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) &&
        !string.IsNullOrWhiteSpace(uri.Host) &&
        string.IsNullOrEmpty(uri.UserInfo) &&
        string.IsNullOrEmpty(uri.Fragment);
}