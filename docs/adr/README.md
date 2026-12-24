# Architecture Decision Records

| ADR | Decision | Status |
|---|---|---|
| [0001](0001-activity-lifecycle-and-delivery.md) | Activity lifecycle and independent delivery channels | Accepted |
| [0002](0002-activity-registration-and-idempotency.md) | Transactional Activity registration and idempotency | Accepted |
| [0003](0003-outbox-publishing-retention-and-legacy.md) | Outbox publishing, retention and legacy compatibility | Accepted |
| [0004](0004-api-request-files.md) | A runnable HTTP request file for every API endpoint | Accepted |
| [0005](0005-tenant-identification-header.md) | Resolve Tenant context from the request header | Accepted |
| [0006](0006-tenant-entity-and-management-api.md) | Persisted Tenant entity and management endpoints | Accepted |
| [0007](0007-tenant-query-isolation-and-relational-integrity.md) | Global query isolation and Tenant-safe relational integrity | Accepted |
| [0008](0008-tenant-webhook-configuration-and-delivery.md) | Tenant Webhook configuration and durable HTTP retry | Accepted |
| [0009](0009-production-safe-tenant-migration.md) | Preserve multi-Tenant legacy data with production-safe migrations | Accepted |
| [0010](0010-durable-notification-recovery-and-skip-state.md) | Database-backed Notification recovery and terminal Skipped state | Accepted |

## Open decisions

- Authentication and authorization, including restricting Tenant creation to Platform Admin and binding the selected Tenant to the authenticated principal.
- Pagination for Tenant listing if Tenant volume grows.
- Validate and, when safe, trust the `WITH NOCHECK` Tenant foreign keys after historical data has been independently reconciled.