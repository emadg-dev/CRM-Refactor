# Legacy Activity Delivery Backfill

## Legacy Source Fields

The legacy `dbo.crmActivity` table contains two independent flags:

- `NotificationCreated`: whether the legacy application recorded Notification creation.
- `WebhookSent`: whether the legacy application recorded successful Webhook delivery.

Each flag maps only to its corresponding ActivityDelivery channel.

| Legacy flag | Delivery channel | New status |
|---|---|---|
| NotificationCreated = 1 | Notification (1) | Done (1) |
| NotificationCreated = 0 | Notification (1) | LegacyUnknown (3) |
| WebhookSent = 1 | Webhook (2) | Done (1) |
| WebhookSent = 0 | Webhook (2) | LegacyUnknown (3) |

A zero flag is not evidence that delivery did not happen. The old application may have completed the external side effect but failed before persisting its flag. Therefore, zero maps to LegacyUnknown, never to Pending.

## Execution

Use `database/scripts/BackfillActivityDeliveries.sql` after the schema expansion has been applied.

1. Confirm the target database and verify that the legacy columns exist.
2. Run the script with its default `@ApplyChanges = 0` and review the preview.
3. Set `@ApplyChanges = 1` and execute it against the intended database.
4. Keep the same `@RunId` when resuming an interrupted scan. The checkpoint and each batch commit are atomic.
5. Use a new `@RunId` when a fresh full scan is needed to discover Activities created after an earlier checkpoint.
6. Stop all legacy delivery dispatchers before starting the new Worker. Do not run old and new dispatchers concurrently.

The script processes Activities in ascending identity order and commits bounded batches. A database-wide application lock prevents concurrent Backfill executions, even when they use different RunIds. Existing Delivery rows are not downgraded or overwritten.

### Independent LegacyUnknown reconciliation

Every execution with `@ApplyChanges = 1` performs a separate, batched reconciliation pass after the checkpoint scan. It promotes an existing `LegacyUnknown` Delivery to `Done` when its corresponding legacy success flag is now 1. This pass runs even when the supplied RunId is already complete; a new RunId is not required merely to reconcile flags that changed after a previous run.

The reconciliation does not change `Pending`, `Done`, `Failed` or `Skipped` rows. It uses `READPAST` to avoid waiting on locked Delivery rows; if rows are skipped because another transaction holds them, run the script again after the legacy writer has stopped.

The checkpoint table is operational metadata and is deliberately separate from EF migrations. It can be retained as an audit of completed scans.

## Resend and Manual Resolution

LegacyUnknown records are never automatically sent by either Consumer or retry scheduler. Use `database/scripts/ResolveLegacyActivityDeliveries.sql` only after a human has reviewed the exact Activity, channel, evidence and reason.

- MarkDone is for an independently verified successful delivery.
- Resend explicitly authorizes a new delivery attempt. The script resets only the selected channel to Pending and republishes a fresh `ActivityCreated.v1` Outbox event. The event identifier is rotated so a destination can distinguish the intentional replay from the original event.
- Every operation is recorded in ActivityDeliveryReplayAudit.
- The script requires an explicit ActivityId, channel, action and non-empty review reason. It does not select or resend records automatically.

Before using Resend, verify the Tenant destination configuration and ensure the receiving system can safely process retries and idempotency keys.

## Important Limitations

- Do not run this against Production until the target database, backup/restore plan and legacy schema have been independently confirmed.
- Keep the original legacy flags until the old application has been retired and reconciliation is signed off.
- Do not infer success from the legacy zero flag.
- Do not convert LegacyUnknown to Pending outside the reviewed resolution script.