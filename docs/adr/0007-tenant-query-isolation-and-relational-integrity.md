# ADR-0007: Tenant Query Isolation and Relational Integrity

- **Status:** Accepted
- **Date:** 2026-12-23
- **Scope:** EF Core data access and Contact/Activity relational integrity

## Context

Tenant resolution through `X-Tenant-Id` establishes a trusted, request-scoped TenantContext, but it does not by itself prevent an accidentally unscoped EF Core query from reading another Tenant's rows. Repeating explicit TenantId predicates in every repository and service is error-prone.

The original Tenant model used independent single-column foreign keys from Activity and Contact to Tenant. Those constraints did not prevent an Activity from referencing a Contact owned by a different Tenant.

Delivery, Outbox and Notification rows do not carry TenantId directly; their ownership is inherited through Activity.

## Decision

### Tenant context and query isolation

- Infrastructure defines `ITenantContext`, exposing a nullable TenantId for the current execution scope.
- The API's scoped TenantContext implements this interface. The middleware resolves and validates the requested Tenant before a tenant-aware endpoint executes.
- CrmDbContext receives the same scoped ITenantContext instance used by the middleware.
- Global query filters apply to Contact and Activity and compare their TenantId with the current context TenantId.
- An unresolved context (null TenantId) returns no Contact, Activity, ActivityDelivery, OutboxMessage or Notification rows. Tenant management queries remain available because Tenant is not filtered.
- ActivityDelivery, OutboxMessage and Notification are filtered through their owning Activity; no redundant TenantId column is added to these tables.
- Normal application queries must not repeat TenantId predicates. A missing or cross-Tenant entity is indistinguishable from a nonexistent entity and API resource lookups return HTTP 404.
- Do not use `FindAsync` for tenant-owned lookups. It may return an already tracked entity without issuing a filtered database query. Use normal LINQ queries instead.
- `IgnoreQueryFilters()` is reserved for explicitly reviewed system-wide operations, such as a future Outbox publisher that must claim messages across all Tenants. Such code must be isolated and documented.

### Writes and execution scopes

- TenantId for a new Activity is obtained from ITenantContext, never from request body data.
- The same scoped TenantContext instance is registered for ITenantContext and the API middleware.
- A DbContext must never be reused across Tenant scopes. Background processing must establish an explicit Tenant context for Tenant-specific work, or use a narrowly scoped filter bypass for system-wide work.
- Query filters do not validate inserted or modified TenantId values by themselves; write paths must derive TenantId from trusted context. The ordinary Contact FK only verifies that the referenced Contact exists; it intentionally does not enforce same-Tenant ownership.

### Relational integrity

- Keep TenantId directly on Contact and Activity.
- Keep TenantId off ActivityDelivery, OutboxMessage and Notification; their Tenant ownership is derived through Activity.
- Keep the ordinary single-column foreign key from Activity.ContactId to Contact.Id.
- Keep the existing independent single-column Tenant foreign keys.
- Do not use a composite foreign key or alternate key to encode Tenant ownership.

## Options considered

| Option | Decision | Rationale |
|---|---|---|
| Repeat explicit TenantId predicates in each query | Rejected as the default | Every new query would depend on developers remembering the predicate. |
| EF Core global query filters | Accepted | Provides consistent default isolation at the DbContext boundary. |
| Add TenantId to every dependent table | Rejected | Duplicates ownership data and introduces consistency obligations. |
| Filter dependent records through Activity | Accepted | Preserves a single source of tenant ownership. |
| Keep an ordinary ContactId foreign key and an independent TenantId foreign key | Accepted | Referential existence is enforced by SQL; tenant visibility and write ownership are handled by the scoped application context. |
| Composite Activity-to-Contact foreign key | Rejected | Tenant visibility is handled by query filters and TenantId is assigned from trusted request context. |

## Consequences and limitations

- Tenant-owned queries return only rows for the current Tenant by default.
- An unresolved context fails closed for tenant-owned data.
- Tenant management remains unfiltered and must be protected by authorization before production exposure.
- Global query filters are not authorization. Carefully review every use of `IgnoreQueryFilters()`, raw SQL and direct ADO.NET access.
- EF Core query filters do not protect writes. TenantId must be assigned from trusted context. The ordinary Contact FK verifies Contact existence, not same-Tenant ownership.
- Future Worker implementations must distinguish cross-Tenant system work from Tenant-specific consumer work.
- Formal automated regression tests remain required for query isolation, tracked-entity behavior, filter bypasses and server-derived TenantId assignment.

## Related

- [ADR-0005](0005-tenant-identification-header.md)
- [ADR-0006](0006-tenant-entity-and-management-api.md)
