using CRM.Api.Features.Tenancy;
using CRM.Core.Entities;
using CRM.Core.Enums;
using CRM.Infrastructure;
using CRM.Infrastructure.Security;
using CRM.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace CRM.Api.Features.Webhooks;

public static class WebhookSettingsEndpoints
{
    public static IEndpointRouteBuilder MapWebhookSettingsEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/webhook-settings")
            .WithTags("Webhook Settings");

        group.MapGet("/", GetAsync)
            .WithMetadata(new TenantContextRequiredAttribute())
            .WithName("GetWebhookSettings")
            .Produces<WebhookSettingsResponse>(StatusCodes.Status200OK);

        group.MapPut("/", UpsertAsync)
            .WithMetadata(new TenantContextRequiredAttribute())
            .WithName("UpdateWebhookSettings")
            .Produces<WebhookSettingsResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem();

        return endpoints;
    }

    private static async Task<IResult> GetAsync(
        CrmDbContext db,
        ITenantContext tenantContext,
        CancellationToken cancellationToken)
    {
        var tenantId = tenantContext.TenantId
            ?? throw new InvalidOperationException("Webhook settings require a resolved Tenant context.");

        var endpoint = await db.TenantWebhookEndpoints
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.TenantId == tenantId, cancellationToken);

        return Results.Ok(endpoint is null
            ? new WebhookSettingsResponse(null, false, WebhookAuthenticationType.None.ToString())
            : ToResponse(endpoint));
    }

    private static async Task<IResult> UpsertAsync(
        WebhookSettingsRequest request,
        CrmDbContext db,
        ITenantContext tenantContext,
        CancellationToken cancellationToken)
    {
        var tenantId = tenantContext.TenantId
            ?? throw new InvalidOperationException("Webhook settings require a resolved Tenant context.");

        var rawUrl = request.Url?.Trim();

        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri) ||
            !WebhookUrlValidator.IsAllowed(uri))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["url"] = ["A valid absolute HTTP or HTTPS URL without user information or a fragment is required."]
            });
        }

        if (rawUrl!.Length > 2048)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["url"] = ["URL cannot exceed 2048 characters."]
            });
        }

        var endpoint = await db.TenantWebhookEndpoints
            .SingleOrDefaultAsync(item => item.TenantId == tenantId, cancellationToken);

        var nowUtc = DateTime.UtcNow;

        if (endpoint is null)
        {
            endpoint = new TenantWebhookEndpoint
            {
                TenantId = tenantId,
                Url = uri.AbsoluteUri,
                IsEnabled = request.IsEnabled,
                AuthenticationType = WebhookAuthenticationType.None,
                CreatedAt = nowUtc,
                UpdatedAt = nowUtc
            };

            db.TenantWebhookEndpoints.Add(endpoint);
        }
        else
        {
            endpoint.Url = uri.AbsoluteUri;
            endpoint.IsEnabled = request.IsEnabled;
            endpoint.AuthenticationType = WebhookAuthenticationType.None;
            endpoint.UpdatedAt = nowUtc;
        }

        await db.SaveChangesAsync(cancellationToken);

        return Results.Ok(ToResponse(endpoint));
    }

    private static WebhookSettingsResponse ToResponse(TenantWebhookEndpoint endpoint) =>
        new(endpoint.Url, endpoint.IsEnabled, endpoint.AuthenticationType.ToString());
}

public sealed record WebhookSettingsRequest(string? Url, bool IsEnabled);

public sealed record WebhookSettingsResponse(
    string? Url,
    bool IsEnabled,
    string AuthenticationType);
