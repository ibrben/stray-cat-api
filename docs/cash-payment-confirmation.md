# Cash payment confirmation

Deploy database migration `AddCashPaymentConfirmation` and the API before the frontend. The migration defaults every organizer's `AcceptCash` to false. Cash confirmation means cash has already been received; it is not a promise to pay later.

## Grant or revoke permission

Only a database administrator should provision this flag. There is no contributor-editable permission endpoint. In an administrator database session, use a parameterized query with the intended organizer ID (verify the ID/email first):

```sql
UPDATE organizers SET "AcceptCash" = :enabled, "UpdatedAt" = CURRENT_TIMESTAMP
WHERE "Id" = :organizer_id;
```

Bind `enabled` to true to grant, false to revoke; verify exactly one affected row. New users and existing users stay disabled until explicitly granted. `/auth/me` and login user responses expose `acceptCash`; inactive users receive 403 from `/auth/me`. The API reads and locks the live organizer record on every confirmation, including retries. Admin booking scope does not bypass `acceptCash`.

## API and audit

`POST /api/bookings/{id}/confirm-cash` requires bearer authentication and no body. It returns the updated booking. Only `Waiting for Payment` may become `Confirmed`; `Pending` is not a checkout state. A duplicate authorized cash request returns the existing cash confirmation. Ownership or existing configured admin scope is required.

Booking response fields: `paymentMethod` (`Cash`, `Beam`, or null for historical records), `cashConfirmedByUserId`, `cashConfirmedAt` (UTC), `paymentReviewRequired`, `additionalPaymentConfirmationId`, `additionalPaymentReceivedAt`. Generic PUT cannot write these fields, payment status, guest count, or checkout totals. PUT/DELETE now require authenticated ownership/admin scope. Paid records cannot be deleted, including after cancellation.

Before accepting cash the API verifies the stored Beam checkout. An already paid checkout becomes Beam-confirmed and the cash request returns 409. A provider outage returns 503 and leaves the booking unpaid. Cash and Beam use conditional atomic updates so only one primary settlement wins; pending reservations already consume capacity and are not counted twice.

## Outstanding online checkout

The existing Beam adapter supports checkout creation and authoritative payment lookup; it has no supported link-invalidation operation. An unpaid link may remain payable after cash confirmation. Contributors should tell customers not to pay that checkout. Verified late online payments are recorded in the additional-payment fields and `paymentReviewRequired` is set without replacing cash or cancellation history. Both signed webhooks and `/api/payment/status` reconciliation detect this. Review flagged bookings and arrange any refund outside this endpoint. No automatic refund or invented provider cancellation endpoint is included.

## Verification

Use an isolated PostgreSQL database only:

```sh
python3 tests/run_blog_social_images.py --no-restore --filter 'FullyQualifiedName~CashPaymentTests|FullyQualifiedName~BeamPaymentTests|FullyQualifiedName~TripScheduleTests|FullyQualifiedName~TripScheduleMigrationTests'
```

## Payment deadlines

The [payment expiration feature](booking-payment-expiration.md) enforces stored deadlines during cash confirmation. An overdue verified-unpaid booking is cancelled instead of accepting cash. Delayed verified online payments are reconciled first. Turning off only the worker leaves this check and manual cleanup active.
