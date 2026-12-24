# ADR-0002: Activity Registration Contract and Idempotency

- **Status:** Accepted
- **Date:** 2026-12-23
- **Scope:** Stage 2, Activity registration API

## Context

A client may retry an Activity registration request after a timeout or connection loss. The system must prevent duplicate Activities and side effects while detecting reuse of the same key with different content. Multiple concurrent requests may also arrive with the same key.

## Decision

### Endpoint Contract

- Method: `POST`
- Route: `/tenants/{tenantId}/activities`
- Base input: `ContactId` and `Title`, with exactly one required `Idempotency-Key` header.
- TenantId, ContactId and Title are validated before persistence.
- The Contact must exist and belong to the Tenant in the route. Otherwise return 404 to avoid disclosing a Contact in another Tenant.
- New request: 201 Created.
- Same Tenant and same Idempotency-Key with identical effective content: 200 OK and return the existing Activity.
- Same Tenant and same key with different effective content: 409 Conflict.
- Invalid input or key: 400 Bad Request.

### Time

- `CreatedAt` is the server-side Activity registration time, not the client request time and not the source system's event occurrence time.
- The database UTC clock generates it using the `SYSUTCDATETIME()` default.
- If source event occurrence time is needed in the future, model it in a separate field such as `OccurredAt`; it must not replace CreatedAt.

### Canonicalization and RequestHash

The hash is calculated from a versioned canonical representation, never from raw incoming JSON.

Canonicalization contract, version 1:

1. Include `TenantId`, `ContactId` and `Title`; exclude the Idempotency-Key itself and transport-only metadata.
2. Trim leading and trailing whitespace from Title using .NET string trimming.
3. Preserve Title casing. For example, `Meeting` and `meeting` are different values.
4. Do not apply Unicode normalization or case folding. After trimming, distinct Unicode code-point sequences remain distinct.
5. Represent numeric identifiers as JSON numbers and Title as a JSON string.
6. Serialize properties in this exact order: `version`, `tenantId`, `contactId`, `title`. The version field is numeric value 1.
7. Encode the canonical JSON as UTF-8 and calculate SHA-256. Store the 64-character uppercase hexadecimal digest in RequestHash.
8. The serializer configuration and canonical field order are implementation contract; JSON property order in the incoming request has no effect.

The Idempotency-Key header is trimmed, must contain 1–200 characters and is case-sensitive. Its casing is preserved. The database column uses a binary collation so the unique index and lookups enforce exact key equality.

### Registration Transaction

Perform the following operations in one SQL transaction with no intermediate Commit:

1. Check for an existing Activity by TenantId and Idempotency-Key; if found, compare RequestHash.
2. Validate that the Contact belongs to the Tenant.
3. Insert CrmActivity with RequestKey and RequestHash; let the database generate CreatedAt.
4. Update Contact.LastActivityAt only if the Activity timestamp is later than the current value.
5. Insert Notification ActivityDelivery with Pending status.
6. Insert Webhook ActivityDelivery with Pending status.
7. Insert an OutboxMessage for the ActivityCreated event.
8. Commit; return a successful response only after Commit.

If any step fails, roll back the entire transaction.

### Concurrent Requests

- The filtered unique index on `(TenantId, RequestKey)` is the final uniqueness authority; an application-level check alone is insufficient.
- For SQL Server errors 2601 or 2627, terminate the failed transaction and read the existing Activity again.
- Matching hashes return 200; different hashes return 409.
- If no existing record is found, do not classify the error as a duplicate without further investigation.

## Options Considered

| Topic | Options | Decision and Rationale |
|---|---|---|
| CreatedAt | Client timestamp / Server registration time | Server time; independent of client clock and time zone. |
| Source occurrence time | Merge into CreatedAt / Separate field | Separate field if needed; these represent different concepts. |
| Hash input | Raw JSON / Canonical representation | Canonical representation; property order and serializer must not change semantic equality. |
| Title normalization | No normalization / Trim and preserve case / Trim and case-fold | Trim and preserve case; remove accidental surrounding whitespace without collapsing meaningful case differences. |
| Unicode | Normalize to NFC/NFKC / Preserve code points | Preserve code points for v1; normalization would change the equality contract and must be an explicit future version. |
| Algorithm | Non-cryptographic hash / SHA-256 | SHA-256; fixed output and extremely low collision probability. |
| Key comparison | Database default collation / Binary collation | Binary collation; opaque Idempotency-Key values are case-sensitive. |
| Uniqueness | Application-only check / Unique Index | Unique Index; concurrency is enforced by the durable data store. |
| Transaction boundary | Multiple Commits / One Commit | One SQL transaction; prevents partial state. |

## Consequences

- Exact canonicalization rules are now fixed for v1 and must be covered by golden tests.
- A future change to canonicalization requires a new hash version; do not silently change v1 behavior.
- Fields outside Activity semantics, such as TraceId and request receipt time, are excluded from the hash.
- A late-arriving Activity must not move LastActivityAt backwards.
- Activity, both Delivery rows and Outbox are committed together or not persisted at all.
- HTTP 200 is reserved for an identical-content retry; reuse of a key with different content is a conflict.
- RequestKey equality is case-sensitive at both application and database levels.

## Related

- [ADR-0001](0001-activity-lifecycle-and-delivery.md)
- [ADR-0003](0003-outbox-publishing-retention-and-legacy.md)
- [ADR-0004](0004-api-request-files.md)
- [ADR-0005](0005-tenant-identification-header.md)

## Subsequent Amendment

The route and TenantId transport decision in this ADR were superseded by ADR-0005 on 2026-12-23. The current endpoint is `POST /activities`, with TenantId supplied through the `X-Tenant-Id` header and resolved by request-scoped middleware. All other decisions in this ADR remain in force.
