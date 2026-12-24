# ADR-0004: Runnable HTTP Request Files for API Endpoints

- **Status:** Accepted
- **Date:** 2026-12-23
- **Scope:** All API endpoints

## Context

An endpoint should be easy to exercise manually during development without having to reconstruct requests from documentation or create ad-hoc Postman collections. Request examples should evolve alongside the endpoint implementation.

## Decision

- Every API endpoint must have a dedicated runnable HTTP request file.
- Store request files under `src/CRM.Api/Requests/<feature>/`.
- Use one file per endpoint, named after the endpoint/action.
- Include the HTTP method, route, required headers and representative request body.
- Include relevant success, validation, not-found, conflict and idempotency scenarios when applicable.
- Use variables for host, identifiers and reusable values.
- Never store credentials, access tokens or production data in request files.
- If a request needs development data, provide a separate explicit development seed script. Do not silently seed or mutate a database during API startup.
- Keep the existing root `CRM.Api.http` file for API-wide requests such as OpenAPI discovery; endpoint-specific requests belong in their own files.

## Options Considered

| Option | Evaluation |
|---|---|
| Rely only on OpenAPI/Swagger | Useful for discovery, but does not preserve repeatable scenario-based requests. |
| Maintain a shared Postman collection only | Requires a separate tool and can drift from the repository. |
| Keep runnable HTTP files beside the API project | Selected; versionable, reviewable and supported by common IDE HTTP clients. |

## Consequences

- Each new endpoint adds one request file to the same change.
- Request files become executable examples and a lightweight manual regression suite.
- Development seed data is explicit and must only be run against an isolated development database.
- Request files must be updated whenever route, headers, DTOs or response behavior changes.

## Related

- [ADR-0002](0002-activity-registration-and-idempotency.md)
