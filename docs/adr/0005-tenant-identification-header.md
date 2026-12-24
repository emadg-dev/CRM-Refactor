# ADR-0005: Tenant Identification Through a Request Header

- **Status:** Accepted
- **Date:** 2026-12-23
- **Scope:** Tenant context resolution for HTTP API endpoints

## Context

The initial Activity registration route embedded TenantId in the URL:

`POST /tenants/{tenantId}/activities`

This couples resource routes to tenant selection and would require repeating the tenant segment across future endpoints. The API needs a consistent way to resolve the tenant for each request without changing the tenant-scoped persistence and idempotency rules.

## Decision

- Activity registration uses `POST /activities`.
- The caller supplies exactly one `X-Tenant-Id` request header.
- The header value is trimmed and must parse as a positive 32-bit integer using invariant numeric rules. Missing, repeated, malformed, zero or negative values return HTTP 400.
- A scoped `TenantContext` stores the resolved TenantId for the lifetime of the request.
- `TenantContextMiddleware` runs after endpoint routing and resolves the header only for endpoints marked with `TenantContextRequiredAttribute`. New tenant-aware endpoints opt in through this metadata instead of hard-coding URL prefixes in the middleware.
- Endpoints consume the scoped context rather than parsing the header themselves.
- The endpoint passes the resolved TenantId to the existing registration service. The TenantId remains part of the canonical idempotency hash and the database uniqueness scope `(TenantId, RequestKey)`.
- Contact ownership is still checked against the resolved TenantId. A missing Contact or a Contact belonging to another Tenant returns HTTP 404.
- The header is tenant-selection context, not proof of authorization. Once authentication and authorization are implemented, the server must verify that the authenticated principal is permitted to access the selected Tenant. A caller must not gain cross-tenant access merely by changing this header.
- OpenAPI and runnable HTTP request files must describe and send the required header.

## Options Considered

| Option | Decision | Rationale |
|---|---|---|
| TenantId in every resource route | Rejected | Repeats tenant routing concerns in every URL and couples resource paths to tenancy. |
| `X-Tenant-Id` header resolved by middleware | Accepted | Keeps resource routes clean and centralizes request-scoped tenant resolution and validation. |
| TenantId only in the request body | Rejected | Mixes tenant context with resource data and requires every DTO to carry it. |
| Infer TenantId from authentication claims immediately | Deferred | The current API has no authentication implementation. The header provides explicit development/integration context now; authorization binding to the principal is mandatory when auth is introduced. |

## Consequences

- Activity registration URL is now `POST /activities`; clients must send `X-Tenant-Id`.
- TenantId is not added to the Activity request body.
- Future tenant-aware endpoints should consume the same scoped TenantContext rather than independently parsing headers or adding TenantId route segments.
- Tenant-aware endpoints must opt in using `TenantContextRequiredAttribute`; unmarked endpoints such as OpenAPI remain accessible without a Tenant header.
- This decision supersedes the route-location portion of ADR-0002. All other ADR-0002 decisions, including CreatedAt, canonicalization, idempotency, transaction boundaries and response semantics, remain in force.

## Related

- [ADR-0002](0002-activity-registration-and-idempotency.md)
- [ADR-0004](0004-api-request-files.md)
