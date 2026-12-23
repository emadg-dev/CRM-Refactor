using System.Globalization;
using CRM.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CRM.Api.Features.Tenancy;

public sealed class TenantContextMiddleware(
    TenantContext tenantContext,
    CrmDbContext dbContext) : IMiddleware
{
    private const string TenantHeaderName = "X-Tenant-Id";

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var requiresTenantContext = context.GetEndpoint()?
            .Metadata.GetMetadata<TenantContextRequiredAttribute>() is not null;

        if (!requiresTenantContext)
        {
            await next(context);
            return;
        }

        if (!context.Request.Headers.TryGetValue(TenantHeaderName, out var values) ||
            values.Count != 1)
        {
            await WriteValidationProblemAsync(
                context,
                TenantHeaderName,
                "Exactly one X-Tenant-Id header is required.");
            return;
        }

        var rawTenantId = values[0]?.Trim();

        if (!int.TryParse(
                rawTenantId,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var tenantId) ||
            tenantId <= 0)
        {
            await WriteValidationProblemAsync(
                context,
                TenantHeaderName,
                "X-Tenant-Id must be a positive integer.");
            return;
        }

        var isActive = await dbContext.Tenants
            .AsNoTracking()
            .Where(tenant => tenant.TenantId == tenantId)
            .Select(tenant => (bool?)tenant.IsActive)
            .SingleOrDefaultAsync(context.RequestAborted);

        if (isActive is null)
        {
            await WriteProblemAsync(
                context,
                StatusCodes.Status404NotFound,
                "Tenant not found",
                "The specified Tenant does not exist.");
            return;
        }

        if (!isActive.Value)
        {
            await WriteProblemAsync(
                context,
                StatusCodes.Status403Forbidden,
                "Tenant inactive",
                "The specified Tenant is inactive.");
            return;
        }

        tenantContext.SetTenantId(tenantId);
        await next(context);
    }

    private static Task WriteValidationProblemAsync(
        HttpContext context,
        string field,
        string error)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;

        return Results.ValidationProblem(new Dictionary<string, string[]>
        {
            [field] = [error]
        }).ExecuteAsync(context);
    }

    private static Task WriteProblemAsync(
        HttpContext context,
        int statusCode,
        string title,
        string detail)
    {
        context.Response.StatusCode = statusCode;

        return Results.Problem(
            statusCode: statusCode,
            title: title,
            detail: detail).ExecuteAsync(context);
    }
}