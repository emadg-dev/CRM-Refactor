using CRM.Api.Features.Tenancy;
using Microsoft.AspNetCore.Mvc;

namespace CRM.Api.Features.Activities;

public static class ActivityEndpoints
{
    public static IEndpointRouteBuilder MapActivityEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/activities", RegisterActivityAsync)
            .WithMetadata(new TenantContextRequiredAttribute())
            .WithName("RegisterActivity")
            .WithTags("Activities")
            .WithDescription(
                "Registers an Activity for the Tenant identified by the required X-Tenant-Id header.")
            .Produces<RegisterActivityResponse>(StatusCodes.Status201Created)
            .Produces<RegisterActivityResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return endpoints;
    }

    private static async Task<IResult> RegisterActivityAsync(
        RegisterActivityRequest request,
        HttpRequest httpRequest,
        TenantContext tenantContext,
        ActivityRegistrationService registrationService,
        CancellationToken cancellationToken)
    {
        var validationErrors = new Dictionary<string, string[]>();

        if (request.ContactId <= 0)
        {
            validationErrors["contactId"] = ["ContactId must be greater than zero."];
        }

        var title = request.Title is null
            ? string.Empty
            : ActivityRequestCanonicalizer.NormalizeTitle(request.Title);

        if (string.IsNullOrWhiteSpace(title))
        {
            validationErrors["title"] = ["Title is required and cannot contain only whitespace."];
        }
        else if (title.Length > 200)
        {
            validationErrors["title"] = ["Title cannot exceed 200 characters after trimming."];
        }

        if (!httpRequest.Headers.TryGetValue("Idempotency-Key", out var keyValues) ||
            keyValues.Count != 1)
        {
            validationErrors["Idempotency-Key"] = ["Exactly one Idempotency-Key header is required."];
        }

        var requestKey = keyValues.Count == 1
            ? keyValues[0]?.Trim()
            : null;

        if (string.IsNullOrWhiteSpace(requestKey))
        {
            validationErrors["Idempotency-Key"] = ["Idempotency-Key cannot be empty or whitespace."];
        }
        else if (requestKey.Length > 200)
        {
            validationErrors["Idempotency-Key"] = ["Idempotency-Key cannot exceed 200 characters after trimming."];
        }

        if (validationErrors.Count > 0)
        {
            return Results.ValidationProblem(validationErrors);
        }

        var result = await registrationService.RegisterAsync(
            tenantContext.TenantId,
            request.ContactId,
            title,
            requestKey!,
            cancellationToken);

        return result.Status switch
        {
            ActivityRegistrationStatus.Created =>
                Results.Json(result.Response, statusCode: StatusCodes.Status201Created),

            ActivityRegistrationStatus.Duplicate =>
                Results.Ok(result.Response),

            ActivityRegistrationStatus.Conflict =>
                Results.Conflict(new ProblemDetails
                {
                    Title = "Idempotency key conflict",
                    Detail = "This Idempotency-Key has already been used with different request content.",
                    Status = StatusCodes.Status409Conflict
                }),

            ActivityRegistrationStatus.ContactNotFound =>
                Results.NotFound(new ProblemDetails
                {
                    Title = "Contact not found",
                    Detail = "The Contact does not exist in the specified Tenant.",
                    Status = StatusCodes.Status404NotFound
                }),

            _ => Results.Problem(statusCode: StatusCodes.Status500InternalServerError)
        };
    }
}
