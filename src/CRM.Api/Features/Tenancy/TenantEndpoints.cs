using CRM.Core.Entities;
using CRM.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CRM.Api.Features.Tenancy;

public static class TenantEndpoints
{
    public static IEndpointRouteBuilder MapTenantEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        var tenants = endpoints.MapGroup("/tenants")
            .WithTags("Tenants");

        tenants.MapPost("/", CreateTenantAsync)
            .WithName("CreateTenant")
            .WithDescription("Creates a Tenant. Authentication is intentionally not required yet.")
            .Produces<TenantResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        tenants.MapGet("/", GetAllTenantsAsync)
            .WithName("GetAllTenants")
            .WithDescription("Returns all Tenants, including inactive Tenants.")
            .Produces<IReadOnlyList<TenantResponse>>(StatusCodes.Status200OK);

        tenants.MapGet("/validate/{tenantId:int:min(1)}", ValidateTenantAsync)
            .WithName("ValidateTenant")
            .WithDescription("Checks whether a Tenant exists and is active.")
            .Produces<TenantValidationResponse>(StatusCodes.Status200OK);

        return endpoints;
    }

    private static async Task<IResult> CreateTenantAsync(
        CreateTenantRequest request,
        CrmDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var name = request.Name?.Trim();

        if (string.IsNullOrWhiteSpace(name))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["name"] = ["Name is required and cannot contain only whitespace."]
            });
        }

        if (name.Length > 200)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["name"] = ["Name cannot exceed 200 characters after trimming."]
            });
        }

        var tenant = new Tenant { Name = name };
        dbContext.Tenants.Add(tenant);

        await dbContext.SaveChangesAsync(cancellationToken);

        return Results.Json(
            ToResponse(tenant),
            statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> GetAllTenantsAsync(
        CrmDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var tenants = await dbContext.Tenants
            .AsNoTracking()
            .OrderBy(tenant => tenant.TenantId)
            .ToListAsync(cancellationToken);

        return Results.Ok(tenants.Select(ToResponse).ToList());
    }

    private static async Task<IResult> ValidateTenantAsync(
        int tenantId,
        CrmDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var tenant = await dbContext.Tenants
            .AsNoTracking()
            .Where(item => item.TenantId == tenantId)
            .Select(item => new
            {
                item.TenantId,
                item.Name,
                item.IsActive
            })
            .SingleOrDefaultAsync(cancellationToken);

        return Results.Ok(new TenantValidationResponse(
            tenant is not null && tenant.IsActive,
            tenantId,
            tenant?.Name,
            tenant?.IsActive ?? false));
    }

    private static TenantResponse ToResponse(Tenant tenant) =>
        new(
            tenant.TenantId,
            tenant.Name,
            tenant.IsActive,
            DateTime.SpecifyKind(tenant.CreatedAt, DateTimeKind.Utc));
}