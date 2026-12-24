# ADR-0009: Production-Safe Tenant Migration

- **Status:** Accepted
- **Date:** 2026-12-24
- **Supersedes:** The legacy-data migration assumptions in ADR-0006

## Context

The original Tenant migration assumed all legacy rows used TenantId=1 and blocked when another ID appeared. That assumption was too restrictive for a real multi-Tenant legacy database. The Contact and Activity tables may contain different TenantId sets, and their tables may be large enough that unbounded index creation or FK validation causes unacceptable deployment blocking.

## Decisions

### Preserve all existing Tenant identities

- Build the distinct TenantId set from the union of `dbo.cntContact.TenantId` and `dbo.crmActivity.TenantId`.
- Reject non-positive IDs; do not silently remap them.
- Create a Tenant row for every missing positive ID while preserving the original numeric ID through `IDENTITY_INSERT`.
- Use `Legacy Organization` for TenantId=1 and deterministic placeholder names (`Legacy Tenant <id>`) for other legacy IDs. These names are placeholders to be reviewed by the operator; identity is preserved.
- Add separate single-column foreign keys from Contact.TenantId and Activity.TenantId to Tenants.TenantId. Do not introduce a composite Contact/Tenant foreign key.

### Limit validation work during cutover

- Add the foreign keys with `WITH NOCHECK` so existing multi-million-row tables are not synchronously scanned during the schema deployment. The constraints are enabled for subsequent writes but remain untrusted until a separately planned validation operation succeeds.
- Keep tenant indexes and request-key indexes in separate, idempotent migrations.
- Use `ONLINE = ON` for supported SQL Server editions/tiers and run these index operations outside a transaction. Unsupported editions require an explicitly scheduled offline-index window.
- The Migrator uses a 300-second SQL command timeout for the migration chain.

### Verification

- The migration integration test uses a Contact-only TenantId and a separate Activity-only TenantId, proving that the Tenant set is the union of both legacy tables.
- Verify both independent FKs, their enabled/untrusted state, the absence of a composite Activity-to-Contact FK, and the expected indexes.
- Compare source TenantId sets, Tenant rows and orphan counts during a real cutover rehearsal. Do not treat successful FK creation with `WITH NOCHECK` as proof that historical data was validated.

## Consequences

- Existing positive Tenant IDs are preserved without assuming a single legacy organization.
- Tenant names for previously unregistered IDs are placeholders and require business review.
- The FKs protect new writes but require a later, separately planned trust-validation step for historical rows.
- Online index support depends on SQL Server edition/version or Azure SQL tier; an offline window is required otherwise.
- The migration has been tested on SQL Server Developer with a representative temporary database, not on Production. A backup, schema inspection and rehearsal remain mandatory.

## Related

- [ADR-0006](0006-tenant-entity-and-management-api.md)
- [ADR-0007](0007-tenant-query-isolation-and-relational-integrity.md)