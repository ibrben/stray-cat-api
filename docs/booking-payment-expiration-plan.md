# Booking payment deadline implementation plan

Status: backend implemented on `feat/booking-payment-expiration`; see [operational documentation](booking-payment-expiration.md). Client deadline/countdown presentation remains a separate frontend integration.

Implementation decisions: the shared worker/manual service is implemented with a five-minute configurable interval, persisted retry backoff, and a PostgreSQL advisory lock. Beam link expiry is aligned with each new booking deadline. The authoritative link response has no documented payment timestamp, so verified payments are honored while seats remain held; receipts after cancellation go to manual review. The schema migration leaves existing deadlines null, with an explicit idempotent rollout command to enroll legacy unpaid bookings.

## Recommended policy

- Hold seats for 24 elapsed hours after booking creation, using UTC. This is not the end of the next calendar day.
- Make the duration configurable globally through deployment configuration. Store the calculated deadline on each booking so subsequent configuration changes apply only to new bookings.
- Automatically cancel unpaid bookings after their deadline and preserve the booking and cancellation audit.
- Run automatic cleanup inside the API using a configurable worker. Keep an authenticated API endpoint for manual cleanup; both invoke the same expiration service.
- A confirmed online or cash payment must never be cancelled by the expiration worker.
- Payment received after cancellation must not automatically restore a booking: its seats may already belong to another customer. Record the payment for manual review/refund.
- Initially target `Waiting for Payment` only. Legacy `Pending` is not documented as an unpaid checkout state and needs a separate data review before inclusion.

## Existing behavior

`BookingService.CreateBookingAsync` reserves capacity immediately and creates a Beam checkout. Both fixed-date and selectable-date availability exclude bookings with status `Cancel`, so changing an eligible booking to that status already returns its seats to the correct capacity pool. No seat increment or separate inventory counter is needed.

Booking creation and cash confirmation already use a PostgreSQL trip row lock. Online confirmation uses a conditional status update. Expiration must coordinate with both. Existing cash-payment audit fields and the payment-review flag provide a starting point for handling payments received after cancellation.

The Beam adapter currently exposes a boolean verification result, without payment time, and has no implemented checkout invalidation operation. Do not assume a cancelled booking makes its hosted checkout unpayable.

## 1. Configuration and persisted deadline

Introduce validated `BookingPaymentSettings`, bound to:

```json
{
  "BookingPayment": {
    "ExpirationEnabled": true,
    "WorkerEnabled": true,
    "PaymentWindow": "1.00:00:00",
    "SweepInterval": "00:05:00",
    "MaxRunDuration": "00:00:30",
    "BatchSize": 100
  }
}
```

Environment overrides include `BookingPayment__PaymentWindow`, `BookingPayment__WorkerEnabled`, and `BookingPayment__SweepInterval`. Validate positive durations and batch size at startup. Configuration changes take effect after the normal application restart; an admin configuration screen is outside this first implementation.

The switches have separate responsibilities:

| ExpirationEnabled | WorkerEnabled | Behavior |
| --- | --- | --- |
| true | true | Worker runs automatically; manual cleanup is also available. |
| true | false | Worker stays off; manual cleanup and deadline enforcement in payment endpoints remain active. |
| false | either | All timeout enforcement is paused, including worker, manual cancellation sweeps, and payment-endpoint timeout enforcement. Normal payment verification remains active. |

Disabling only the worker must not disable the manual endpoint or change booking deadlines. When expiration is globally disabled, the manual endpoint returns an explicit disabled result without performing a sweep.

Add nullable `PaymentDueAt`, `CancelledAt`, and `CancellationReason` fields to `Booking`, with UTC timestamp storage and an index supporting due waiting-booking scans. Use the existing `Cancel` status and reason `PaymentTimeout` rather than introducing another capacity-affecting status.

At creation, use one captured time from injected `TimeProvider` for `CreatedAt`, `UpdatedAt`, and deadline calculation. Keep the deadline immutable through generic booking updates. The global expiration switch retains stored deadlines; re-enabling processes overdue records under the same verification rules.

## 2. Authoritative payment reconciliation

Extend payment verification to return a structured result: verified paid, verified unpaid, or unavailable/unknown, plus the verified provider payment ID and settlement timestamp when available. Preserve existing merchant, reference, amount, currency, and checkout-URL checks.

Before implementation, verify Beam's documented settlement-time and link-expiration capabilities. Strict enforcement of “paid on time” requires a trustworthy provider settlement time; webhook arrival time is insufficient. If that time cannot be obtained, explicitly document and settle the fallback policy before enabling strict enforcement. Prefer confirming an already verified payment over cancelling it solely because its webhook arrived late.

With reliable settlement time, a payment completed before `PaymentDueAt` is on time even if its webhook arrives afterward. A payment completed at or after the deadline is late. Record late payments for review and cancel the expired hold rather than confirming it. A payment discovered after seats have already been released goes to review regardless of settlement time; never silently reclaim seats.

When provider verification fails or returns an ambiguous result, retain the hold, log the failure, and retry. This deliberately favors preserving a possibly paid reservation over immediate seat release during a provider outage.

## 3. Shared expiration service, API worker, and manual endpoint

Add one scoped application service for expiration, used by both an API `BackgroundService` and the manual endpoint. Register the hosted worker only when both expiration and the worker are enabled at startup. Run a catch-up sweep at startup, then use `PeriodicTimer` at the configured interval, defaulting to five minutes. Override through `BookingPayment:SweepInterval` or environment variable `BookingPayment__SweepInterval` (for example, `00:05:00`). Await each sweep so the worker never overlaps its own runs. Create and dispose a fresh DI scope for each sweep; never retain a scoped DbContext in the hosted singleton.

The worker runs inside the existing API process, waits asynchronously between sweeps, and needs no separate machine or scheduler. Propagate host shutdown cancellation, log individual sweep failures, and continue on the next interval after transient failures. Deadlines remain persisted across restarts; the startup sweep catches up.

Retain `GET /api/internal/bookings/expire-overdue` for manual invocation, including the previously requested GET integration. POST is normally preferable for a state-changing operation; GET here remains an explicit integration exception. Keep it separate from the read-only health check. Require a dedicated secret in an `X-Cron-Token` header over HTTPS, compare it in constant time, fail closed when unconfigured, and never put it in the URL or logs. Supply the secret through deployment secrets as `BookingPayment__ManualTriggerToken`. The header name is retained for compatibility; no external cron is required. Return `Cache-Control: no-store` and bypass caching for this route at the proxy/CDN. Health checks must remain read-only. An unconfigured manual token disables only manual invocation, not the worker.

Acquire a PostgreSQL advisory lock for the sweep so workers across API replicas and manual requests skip an already-running sweep. Use a nonblocking lock attempt and report `alreadyRunning` on contention. Hold the lock on a dedicated open connection and release it in a `finally` block, including on cancellation. This lock prevents duplicate sweeps; transactional booking guards still handle competing payments and booking operations.

Process a bounded batch with a configurable execution budget shorter than the manual endpoint's proxy timeout. The worker and endpoint use the same limits and return the same service result. Await processing before responding; do not start detached work inside the request. Report counts such as `checked`, `cancelled`, `confirmed`, `reviewRequired`, `deferred`, and whether another sweep is active. Return a retryable failure for systemic database/provider errors, even if some individual transitions already committed; the worker logs the failure and retries on its next scheduled sweep. Repeated calls must be safe. Do not start another item when the run budget is exhausted; subsequent calls continue the backlog. Order candidates fairly and persist retry backoff for failed provider checks so one failing group cannot starve later bookings.

For each candidate:

1. Select an overdue waiting booking with no recorded payment or payment-review evidence.
2. Verify the stored Beam checkout outside the database transaction to avoid holding a trip lock during a network request.
3. If paid, route through the shared reconciliation policy. If unknown, leave it untouched for retry.
4. If verified unpaid, begin a short transaction, acquire the existing trip row lock, reload the booking, and recheck deadline, status, and payment evidence.
5. Conditionally update the eligible booking to `Cancel`, set cancellation time/reason and `UpdatedAt`, and commit. Availability then releases its `GuestCount` automatically.

Use the same trip-before-booking lock order and conditional transitions for online confirmation, cash confirmation, expiration, and manual cancellation. Preserve the organizer permission lock order in cash confirmation. Duplicate workers and retries must produce only one effective transition. Keep paid records protected from deletion; also preserve timeout cancellation records for audit.

A provider can accept money between verification and cancellation because its checkout is external to the database. The late-payment review path handles this unavoidable race. Align provider checkout expiration with the stored deadline only if Beam documents and supports that feature.

Automatic scheduling is owned by the API worker. Normal release latency is approximately one configured sweep interval plus processing time; outages or backlog may extend it. The API process must remain running for automatic cleanup. Manual calls are available whenever the API is reachable, including when the worker is disabled. Monitor successful sweep completion and backlog to detect a stopped worker or insufficient processing throughput, and expose the configured worker state for operations. Do not exclude overdue waiting bookings from capacity merely by timestamp, since that would release seats before payment reconciliation.

## 4. Confirmation endpoints and customer experience

- Apply the shared deadline policy in online confirmation, cash confirmation, webhook processing, and payment-status reconciliation. Cash confirmation after the deadline must reconcile and expire the booking rather than accept a new cash settlement. Existing confirmed-cash retries remain idempotent.
- Allow verified payment reconciliation for timeout-cancelled bookings and record late receipts without changing their cancellation state. Reuse or extend the existing review audit fields with clear semantics for the first payment on a cancelled booking; do not label every late receipt as a second payment.
- Return success to authenticated, verified webhook deliveries once a late payment has been durably recorded, so handled payments do not cause endless retries.
- Expose `paymentDueAt`, `cancelledAt`, and `cancellationReason` in booking responses. The server remains authoritative.
- In the frontend, show the deadline in the customer's local time, an expired/cancelled explanation, and a way to create a new booking subject to availability. Hide the payment action once the deadline passes and refresh server status. Show a review message if payment was received after cancellation.
- Keep existing booking status strings compatible. The frontend display can say “Expired — payment deadline passed” when the cancellation reason is `PaymentTimeout`.

## 5. Migration and rollout

1. Add schema fields/index and deploy backend support with expiration and the worker disabled.
2. Inspect existing waiting bookings and legacy pending records, including existing payment evidence. Report affected counts and reconcile payments before bulk action.
3. Recommended transition policy: give existing eligible waiting bookings a fresh 24-hour deadline from a single rollout timestamp, avoiding immediate mass cancellation. Record this as a rollout exception to the creation-based rule. Leave historical paid/cancelled records unchanged.
4. Deploy deadline/status presentation, configure the manual-trigger secret, then enable expiration with the worker still disabled. Validate one manual sweep before enabling the worker and restarting the API. Newly created bookings already have their stored deadlines.
5. Log sweep outcomes and monitor cancelled counts, oldest overdue hold, provider failures, and late-payment review counts. Alert on a growing overdue backlog or a worker that stops completing sweeps.

## 6. Verification

Use `TimeProvider` for deterministic boundary tests and the existing isolated PostgreSQL integration harness for database locking and capacity behavior.

- Default 24-hour calculation, custom duration, invalid configuration, UTC boundary, and existing-deadline stability after configuration changes.
- Before the deadline, exactly at it, and after it; paid, cash-confirmed, pending, manual-cancelled, and review-flagged bookings stay protected as appropriate.
- Timeout cancellation returns exactly the guest count for the selected session and preserves other sessions and legacy capacity behavior.
- Competing expiration workers, booking creation, online confirmation, cash confirmation, and manual cancellation do not oversell or overwrite payment audit.
- Delayed on-time webhook, late payment before cancellation, payment after cancellation, duplicate webhook, and payment during the verification/cancellation gap.
- Provider timeout, malformed response, unknown checkout, process restart, disabled expiration, and startup catch-up.
- All expiration/worker switch combinations, configured interval, fresh DI scopes, no overlapping worker sweeps, continued scheduling after transient failures, and graceful shutdown.
- Missing/invalid manual token, cache prevention, concurrent manual and worker sweeps across API replicas, advisory-lock release, request cancellation, execution budget, fair retries, and accurate partial-failure reporting. Verify manual cleanup works with the worker disabled and the worker works without a manual token.
- Migration/backfill preserves historical records, generic edits cannot change deadlines or audit fields, and timeout cancellation history cannot be deleted through the ordinary booking endpoint.

## Implementation order

Schema and settings → structured payment reconciliation → shared transactional transitions → configurable API worker and authenticated manual endpoint → DTOs and frontend → migration/backfill verification → validate manual cleanup and enable worker.
