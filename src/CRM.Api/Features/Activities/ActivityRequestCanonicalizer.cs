using System.Security.Cryptography;
using System.Text.Json;

namespace CRM.Api.Features.Activities;

internal static class ActivityRequestCanonicalizer
{
    public static string NormalizeTitle(string title) => title.Trim();

    public static string ComputeHash(int tenantId, long contactId, string normalizedTitle)
    {
        using var buffer = new MemoryStream();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteNumber("tenantId", tenantId);
            writer.WriteNumber("contactId", contactId);
            writer.WriteString("title", normalizedTitle);
            writer.WriteEndObject();
        }

        var hash = SHA256.HashData(buffer.ToArray());
        return Convert.ToHexString(hash);
    }
}
