# ADR-0006: Tenant Entity and Management API

- **Status:** Accepted
- **Date:** 2026-12-23

## Context

A Tenant represents a customer organization whose CRM data is isolated from other organizations. The previous implementation accepted a numeric X-Tenant-Id but did not model Tenant as a persisted domain entity. This allowed syntactically valid but nonexistent Tenant identifiers to reach tenant-aware operations.

The current scope intentionally excludes users, memberships, platform administration, subscriptions, tenant settings and authorization.

## Decision

### Domain model

Add `CRM.Core.Entities.Tenant` with:
- `TenantId`: integer identity primary key.
- `Name`: required string, trimmed on creation, maximum 200 characters. Names are not unique.
- `IsActive`: Boolean, defaults to true.
- `CreatedAt`: UTC database-generated timestamp using `SYSUTCDATETIME()`.

Use a normal single-column foreign key from `cntContact.TenantId` and `crmActivity.TenantId` to `Tenants.TenantId`. Do not introduce composite foreign keys or add TenantId redundantly to delivery, outbox or notification entities.

Tenant deletion is not exposed. The foreign keys use NO ACTION so a Tenant with dependent CRM data cannot be deleted accidentally.

### Management endpoints

- `POST /tenants`: creates a Tenant without authentication for the current development scope. Name is trimmed and validated. Duplicate names are allowed.
- `GET /tenants`: returns all Tenants ordered by TenantId, including inactive Tenants.
- `GET /tenants/validate/{tenantId}`: returns isValid, tenantId, name and isActive. A Tenant is valid only when it exists and is active. A missing Tenant returns isValid=false, name=null and isActive=false.

The numeric TenantId is also the Tenant code. No separate code or slug is introduced.

### Tenant request resolution

Tenant-aware endpoints continue to opt in using `TenantContextRequiredAttribute` and receive the TenantId from exactly one `X-Tenant-Id` header.

Middleware validates the header format, verifies the Tenant exists and is active, then populates the scoped TenantContext:
- Missing, repeated or malformed header: HTTP 400.
- Tenant does not exist: HTTP 404.
- Tenant exists but is inactive: HTTP 403.
- Tenant exists and is active: continue the request.

Tenant management endpoints do not require X-Tenant-Id.

The header is a tenant selector, not an authorization mechanism. When authentication is introduced, the authenticated principal must be authorized for the selected Tenant. Tenant creation must then be restricted to Platform Admin.

### Original migration decision (superseded by ADR-0009)

> The following records the 2026-12-23 migration assumption for a development database known to contain only TenantId=1. It is not the current migration behavior. ADR-0009 supersedes it: the current migration preserves every distinct positive TenantId found across both legacy Contact and Activity tables and adds independent single-column foreign keys with `WITH NOCHECK`.

The original migration created the Tenants table and added ordinary foreign keys to existing Contact and Activity rows. For the known legacy dataset, when existing rows referenced only TenantId=1, it created one active Tenant with TenantId=1 and Name=Legacy Organization before adding the foreign keys. It did not create a Tenant when there were no legacy rows. If legacy rows referenced any additional TenantId, the original migration failed and required explicit reconciliation.

Before adding the foreign keys, the original migration checked for orphan TenantIds. If any existing Contact or Activity referenced a TenantId absent from Tenants, it threw a descriptive error and rolled back. The known TenantId=1 legacy data was assigned to Legacy Organization. Any other missing TenantId required explicit reconciliation under the original plan; it did not invent additional Tenant records.

## Consequences

- Tenant identity is persisted and can be validated consistently.
- Tenant-aware API requests cannot use arbitrary positive integers.
- Inactive Tenants remain visible in the list and validation response but cannot use tenant-aware operations.
- The current unauthenticated Tenant creation endpoint is temporary and must be protected before production exposure.
- GET /tenants is unpaginated for the current small scope; add pagination if Tenant volume requires it.
- Current multi-Tenant migration behavior, placeholder names, untrusted FK validation and online-index deployment constraints are documented in ADR-0009.
