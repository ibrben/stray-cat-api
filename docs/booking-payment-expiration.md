# Booking payment expiration

New bookings receive a persisted UTC `paymentDueAt`, defaulting to 24 elapsed hours after creation. The Beam checkout uses the exact same deadline. Changes to the configured payment window affect new bookings only.

An API worker runs a catch-up sweep at startup and then every **five minutes** by default. It waits asynchronously between sweeps and creates a fresh DI scope for each run. The API host must remain running for automatic cleanup. Missed work is picked up after restart. No external cron job is required.

## Configuration

These settings are in the `BookingPayment` section of API configuration. ASP.NET environment overrides use double underscores:

| Environment variable | Default | Purpose |
| --- | --- | --- |
| `BookingPayment__ExpirationEnabled` | `true` | Global timeout enforcement switch. |
| `BookingPayment__WorkerEnabled` | `true` | Automatic worker on/off; manual cleanup remains available when false. |
| `BookingPayment__PaymentWindow` | `1.00:00:00` | Payment window for new bookings. |
| `BookingPayment__SweepInterval` | `00:05:00` | Interval between automatic sweeps. |
| `BookingPayment__MaxRunDuration` | `00:00:30` | Time budget per sweep. |
| `BookingPayment__RetryDelay` | `00:15:00` | Backoff for an attempted booking that remains unpaid/unknown after a failed or interrupted check. |
| `BookingPayment__BatchSize` | `100` | Maximum candidates attempted per sweep. |
| `BookingPayment__ManualTriggerToken` | empty | Secret for the manual endpoint; provide through deployment secrets. |

Configuration changes require an API restart. Duration values must be positive. Payment windows are limited to 365 days, sweep/retry intervals to one day, run duration to five minutes, and batch size to 1–1000. Invalid settings fail startup validation.

To use manual cleanup only, set expiration enabled and worker disabled. To pause all timeout enforcement, set expiration disabled. The latter retains deadlines and skips worker/manual cancellation and cash-deadline enforcement; normal online payment verification continues. New checkouts created while globally disabled have no provider expiry. Changing configuration does not alter or reopen existing Beam links, so pausing the API cannot undo an expiry already set at Beam.

## Cleanup and payment safety

The indexed scan selects overdue `Waiting for Payment` bookings without payment evidence or a payment-review flag. It does not expire legacy `Pending` bookings or records without deadlines.

Before cancellation, cleanup retrieves the stored checkout from Beam and validates its merchant, reference, amount, currency, URL and link ID. Only a matching `ACTIVE`, `EXPIRED`, or `DISABLED` link counts as verified unpaid. Missing/mismatched data, unsupported states, provider errors and unknown links retain their seats and are retried. A negative paid check alone is never treated as proof of nonpayment.

The authoritative payment-link response does not expose a documented settlement timestamp. This implementation uses the conservative fallback: a verified `PAID` booking is confirmed while it still holds seats, even if reconciliation happens after its deadline. Webhook arrival time is not used as payment time. New checkout expiry limits payment beyond the deadline, but an external payment can still race with cleanup.

Cancellation acquires the existing trip row lock and conditionally rechecks the deadline, waiting status and payment evidence. It sets status `Cancel`, `cancellationReason: PaymentTimeout`, `cancelledAt`, and `updatedAt`. Existing availability calculations then release exactly the booking's guest count. Timeout records cannot be physically deleted through the normal booking endpoint. Cash confirmation after the deadline reconciles Beam first and cancels a verified unpaid booking instead of accepting cash.

Online confirmation, cash confirmation, manual cancellation and expiration serialize through the trip lock. A PostgreSQL session advisory lock additionally prevents overlapping whole sweeps across API workers and manual callers, including replicas. Payment checks occur outside the cleanup transaction. Each attempted booking gets persisted retry backoff before provider I/O so slow/failing candidates cannot repeatedly starve later candidates. A sweep is bounded by both batch size and time budget.

If Beam payment is verified after cancellation, cancellation remains intact and no seats are reclaimed. The API records `latePaymentConfirmationId`, `latePaymentReceivedAt`, and `paymentReviewRequired`. An online payment after a cash settlement continues to use `additionalPaymentConfirmationId` and `additionalPaymentReceivedAt`. Duplicate verified deliveries preserve the original receipt timestamp. Review and any refund are manual; this feature performs no automatic refunds. Both webhooks and payment-status reconciliation detect late receipts. Worker reconciliation logs outcomes without sending LINE notifications, keeping the sweep within its processing budget.

## Manual endpoint

Both methods invoke the same service:

```http
POST /api/internal/bookings/expire-overdue
X-Cron-Token: <configured manual trigger secret>
```

`GET` on the same route is also supported for the requested HTTP trigger integration. Because GET changes state here, disable any proxy/CDN caching for this route. Responses use `Cache-Control: no-store`. Keep this operation separate from read-only health checks. Use HTTPS and send the secret in the header, never in a query string. The application does not log this header.

Missing/invalid tokens return 401; an unconfigured token returns 503 and does not affect the worker. Success returns the run summary, including `checked`, `cancelled`, `confirmed`, `reviewRequired`, `deferred`, `failed`, `budgetExhausted`, `alreadyRunning`, and `disabled`. An overlapping invocation returns `alreadyRunning: true` without waiting. Systemic errors or failed provider checks return 503; previously committed transitions remain committed and retries are safe. Unknown results are deferred rather than cancelled. A budget-limited sweep returns its summary; the next run continues remaining work.

## Migration and rollout

1. Set both expiration and the worker to false for the initial rollout. Apply migration `AddBookingPaymentExpiration` before deploying/running the updated API against that database. It adds nullable fields and the partial deadline index without changing historical booking statuses or deadlines.
2. Inspect and reconcile legacy waiting bookings. Confirmed, cancelled, pending and payment-review records are excluded from cleanup.
3. Optionally enroll eligible legacy waiting bookings using the explicit command below. It sets null deadlines to one captured rollout time plus the configured payment window (24 hours by default). It does not cancel anything, change existing deadlines or modify existing Beam links. Repeating it leaves already enrolled bookings unchanged.

```sh
dotnet run --project StrayCat.API -- --backfill-booking-payment-deadlines
```

4. Configure the manual secret, enable expiration with the worker still disabled, restart, and validate a manual sweep. Then enable the worker and restart. New bookings automatically receive deadlines, whether or not the worker is enabled.
5. Monitor structured sweep logs for completion, cancellations, deferrals, provider failures and exhausted budgets. Monitor the oldest overdue hold and successful sweep times when automatic cleanup is enabled. Track `paymentReviewRequired` records for manual follow-up. Increase processing capacity if overdue backlog grows.

The new booking response fields are additive. Clients can display the deadline in local time and distinguish timeout cancellation using `cancellationReason`. Frontend deadline/countdown and review-message UI changes are a separate client integration; server-side seat release and payment checks do not depend on them.

## Verification

Run against an ephemeral PostgreSQL database using the existing harness:

```sh
python3 tests/run_blog_social_images.py --no-restore --filter 'FullyQualifiedName~BookingExpiration|FullyQualifiedName~BeamPaymentTests|FullyQualifiedName~CashPaymentTests|FullyQualifiedName~TripScheduleTests|FullyQualifiedName~TripScheduleMigrationTests'
```

Tests cover exact deadline boundaries, configurable windows, audit protection, session capacity, duplicate sweeps, overlapping manual/worker calls, cash/online races, delayed/late payments, retry fairness, shutdown/cancellation, worker configuration, endpoint authentication, and migration/backfill behavior. Tests do not contact Beam or charge money.

This repository tracks some build outputs. To avoid stale incremental binaries during verification, first run `dotnet build StrayCat.SocialImages.Tests/StrayCat.SocialImages.Tests.csproj --no-restore --no-incremental`, then add `--no-build` to the harness command above to test that exact assembly in the temporary database.

Provider references: [payment links](https://docs.beamcheckout.com/payment-links/payment-links), [webhook resource schemas](https://docs.beamcheckout.com/webhook-event-types).
