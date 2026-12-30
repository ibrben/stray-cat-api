# Promotions: frontend implementation handoff

This is the implemented API contract. The original [design proposal](promotion-design-plan.md) records the earlier decisions. Backend implementation includes promotion management, trip assignments, trip payment settings, eligibility/quotes, optional discounted checkout, and booking snapshots. The frontend is not implemented in this repository.

## Required customer experience

For Trip1 priced at THB 1,000, with a 5% promotion accepting only `MobileBanking`:

| Checkout choice | Methods | Payable |
| --- | --- | --- |
| No promotion | Trip's available ordinary methods, including Card when enabled | THB 1,000 |
| Apply promotion | MobileBanking only | THB 950 |

Always show an explicit **No promotion** choice. Assigning a promotion does not change the trip's base price or force the customer to use it. Before creating a booking, changing to an incompatible method requires clearing/changing the promotion and displaying a fresh quote. Never keep the discount while sending a different method.

Attaching an offer days after trip creation is supported. Existing bookings retain their original price, method choice, and promotion snapshots. Changes apply to new bookings. A booking has at most one promotion, applied to the entire guest subtotal; promotions do not stack.

## Payment codes and configuration

`GET /api/payment-methods` is anonymous and returns the seeded catalog:

```json
[
  { "code": "Card", "name": "Card", "isOnline": true },
  { "code": "Cash", "name": "Cash", "isOnline": false },
  { "code": "EWallets", "name": "E-wallets", "isOnline": true },
  { "code": "MobileBanking", "name": "Bank payment (mobile banking)", "isOnline": true },
  { "code": "QrPromptPay", "name": "PromptPay QR", "isOnline": true }
]
```

Codes are case-sensitive. Catalog presence does not imply availability. Render the codes returned by `availablePaymentMethodCodes` in a quote; use catalog names for labels.

Bank payments in this release use **`MobileBanking` through Beam hosted checkout**, with automatic provider verification. This is the bank-app payment group, not a direct transfer to an organizer's account. There is no `BankTransfer` code, slip-upload API, or manual bank-transfer confirmation. PromptPay QR is the separate `QrPromptPay` code. Do not substitute one for another.

Online availability comes from API-host configuration: `Payment__AllowedMethods__Card`, `Payment__AllowedMethods__QrPromptPay`, `Payment__AllowedMethods__MobileBanking`, and `Payment__AllowedMethods__EWallets`. Defaults are Card=false, EWallets=false, PromptPay=true, MobileBanking=true. To offer ordinary card checkout, deployment must enable Card as well as including it on the trip. Cash requires the trip organizer's current `AcceptCash` and active-account flags; confirmation also requires the confirming actor's current cash permission.

```text
Normal methods = trip allowlist intersect currently available routes
Promotion methods = normal methods intersect promotion allowlist
```

## Customer API sequence

These routes are anonymous. Responses from the new quote, catalog, and promotion routes use `Cache-Control: no-store`.

1. Fetch `GET /api/trips/{tripId}` and render schedule choices. Trip responses now include `paymentMethodCodes`, the configured allowlist rather than the live availability list.
2. Select a bookable date and guest count. For `ChooseDate`, `tripDateId` is required for quotes, offers, and booking creation. Fixed-date trips with one date can omit it.
3. Fetch `GET /api/trips/{tripId}/promotions?tripDateId=42&guestCount=1`. The response is an array of currently eligible offers for that selection. An offer includes `id`, `name`, `description`, `discountType`, `discountValue`, `minimumSubtotal`, `maximumDiscountAmount`, `startsAt`, `endsAt`, and `quote` in the format below. An empty array means ordinary checkout is still possible. Invalid dates or unavailable capacity return an error; select a valid date before requesting offers.
4. Request a normal quote with `promotionId: null`, or a promoted quote with the selected offer ID. Quotes can omit the selected payment method to discover the available choices.
5. Once the customer chooses a method, request a quote containing that code. Show its subtotal, discount, fee, and payable amount. Refresh both offers and quote when date, guest count, promotion, or method changes. Ignore obsolete in-flight responses, for example using `AbortController` or a request sequence number.
6. Submit a booking using the selected promotion/method and the displayed quote's subtotal/grand total. Redirect to the returned payment URL for online checkout; cash-only bookings return no payment URL.

### Quote

`POST /api/bookings/quote`

```json
{
  "tripId": 1,
  "tripDateId": 42,
  "guestCount": 1,
  "promotionId": 7,
  "checkoutPaymentMethodCode": "MobileBanking"
}
```

Example response:

```json
{
  "tripId": 1,
  "tripDateId": 42,
  "guestCount": 1,
  "unitPrice": 1000,
  "currencyCode": "THB",
  "totalPrice": 1000,
  "discountAmount": 50,
  "serviceFee": 0,
  "grandTotal": 950,
  "promotionId": 7,
  "promotionName": "Bank offer",
  "checkoutPaymentMethodCode": "MobileBanking",
  "availablePaymentMethodCodes": ["MobileBanking"]
}
```

For full-price card checkout, send `promotionId: null` and `checkoutPaymentMethodCode: "Card"`. The result has `discountAmount: 0`, `grandTotal: 1000`, and null promotion fields. A promoted quote can omit the method, but creating a promoted booking requires one.

The server recalculates all money. `totalPrice` always means the **pre-discount subtotal**. `grandTotal = totalPrice - discountAmount + serviceFee`. Fees remain zero. Discount types are strings `Percentage` and `FixedAmount`; `5` means 5% or THB 5 respectively. Percentages are rounded once per booking to two decimal places, with midpoint rounding away from zero. A percentage cap and minimum subtotal are supported. Free bookings and discounts that round to zero are ineligible.

Quotes do not hold capacity, lock a price, or create a booking. Promotion eligibility is checked at booking creation using UTC: start inclusive, end exclusive. A promotion that ends after a booking is created does not invalidate that booking's reserved price before its normal payment deadline.

### Create booking

Existing route: `POST /api/bookings`

```json
{
  "tripId": 1,
  "tripDateId": 42,
  "guestCount": 1,
  "customerName": "Example customer",
  "customerEmail": "customer@example.com",
  "customerPhoneNo": "0800000000",
  "notes": "",
  "totalPrice": 1000,
  "serviceFee": 0,
  "promotionId": 7,
  "checkoutPaymentMethodCode": "MobileBanking",
  "expectedGrandTotal": 950
}
```

`expectedGrandTotal` is required for promoted bookings and must match the current server quote exactly. Send it for ordinary bookings too to detect stale prices. `promotionId` is nullable. Do not send a discounted value in `totalPrice`, or provide your own discount amount. The server rejects stale totals and incompatible methods rather than silently changing the offer.

The existing `201` response remains `{ "booking": { ... }, "paymentIntentClientSecret": "", "paymentUrl": "https://..." }`. Use `paymentUrl` for online redirection. The booking response adds:

```json
{
  "promotionId": 7,
  "promotionName": "Bank offer",
  "promotionDiscountType": "Percentage",
  "promotionDiscountValue": 5,
  "promotionMinimumSubtotal": 0,
  "promotionMaximumDiscountAmount": null,
  "discountAmount": 50,
  "unitPrice": 1000,
  "currencyCode": "THB",
  "checkoutPaymentMethodCode": "MobileBanking"
}
```

These fields are returned by existing booking reads as well. Render the saved booking amounts after creation. Historical rows have null promotion/unit-price/currency/method snapshots and `discountAmount: 0`; do not infer a past card/bank subtype from `paymentMethod: "Beam"`.

`checkoutPaymentMethodCode` is the frozen selected checkout method; the existing `paymentMethod` remains the settlement route (`Beam`, `Cash`, or null). The selected code is not independent evidence of the actual payment subtype. Beam checkout itself is restricted to the selected method for a promoted booking.

Existing unpromoted clients can omit both new selections. With no method provided, hosted checkout offers only currently available online methods accepted by the trip. Cash must be explicitly selected. A cash-only booking returns `paymentUrl: ""` and `booking.paymentIntentClientSecret: null`; show its waiting state and deadline instead of redirecting. It is confirmed through the existing authenticated `POST /api/bookings/{id}/confirm-cash` staff operation. Promoted online bookings cannot be converted to cash.

Keep the existing payment confirmation flow: online checkout returns to `/confirm?refCode=...`; use `POST /api/payment/status` with `{ "referenceCode": "..." }`. A redirect alone is not proof of payment. Continue rendering deadline/cancellation/payment-review states. Once a booking is created, promotion and method changes require a new booking after cancellation of the unpaid one; do not reuse its payment URL. The existing cancellation operation is authenticated organizer/admin booking management, not an anonymous customer cancellation API. Frontend v1 should offer promotion/method switching before submission and avoid creating another reservation automatically after submission.

## Organizer management contract

All routes below require a bearer JWT for an active organizer. Organizers manage their own resources; configured administrators can manage existing resources across owners. An administrator creating a promotion creates it under their own organizer ID. Assignments always require the promotion and trip to have the same owner, including for admins.

| Method and route | Result |
| --- | --- |
| `GET /api/promotions` | Own promotions; admins see all, including inactive ones |
| `GET /api/promotions/{id}` | One manageable promotion |
| `POST /api/promotions` | Create; returns `201` and promotion DTO |
| `PUT /api/promotions/{id}` | Replace terms and accepted methods; returns updated DTO |
| `DELETE /api/promotions/{id}` | Archive (`isActive=false`); returns `204`, retains history |
| `PUT /api/trips/{tripId}/promotions/{promotionId}` | Attach promotion; idempotent, `204` |
| `DELETE /api/trips/{tripId}/promotions/{promotionId}` | Detach promotion; idempotent, `204` |
| `PUT /api/trips/{tripId}/payment-methods` | Replace trip allowlist; `204` |

Create/update promotion body:

```json
{
  "name": "Bank offer",
  "description": "5% off when paying through mobile banking",
  "discountType": "Percentage",
  "discountValue": 5,
  "currencyCode": "THB",
  "minimumSubtotal": 0,
  "maximumDiscountAmount": null,
  "startsAt": "2026-12-01T00:00:00Z",
  "endsAt": null,
  "isActive": true,
  "paymentMethodCodes": ["MobileBanking"]
}
```

The returned promotion DTO includes these fields plus `id`, `organizerId`, `tripIds`, `createdAt`, and `updatedAt`. PUT uses a full body; submit existing values for unchanged terms. Send timestamps with explicit UTC/offsets. Values support at most two decimal places. `maximumDiscountAmount` is positive or null and applies only to Percentage; percentages are greater than zero and at most 100. Payment codes must be a nonempty, distinct list. Create, then attach the returned ID to one or more trips. `tripIds` in the read DTO is not writable; use the assignment routes.

Trip payment settings body:

```json
{ "paymentMethodCodes": ["MobileBanking", "Card", "QrPromptPay", "EWallets"] }
```

The existing trip create/update DTO also accepts `paymentMethodCodes`. Omitted/null on create defaults to all four supported online methods; omitted/null on update preserves the current list. An explicit empty list or unknown code is rejected. Configuring a globally disabled method does not activate its route. Read the current configured list from trip detail. Attaching a promotion changes neither this list nor `price`.

## Errors and frontend handling

- `400`: invalid input, unsupported code, ineligible promotion, missing selected method, stale expected total, invalid date, insufficient capacity, or no available payment route. New promotion/quote routes return `{ "message": "..." }`; automatic model validation returns ASP.NET validation ProblemDetails. Existing booking/trip routes can return plain-text error strings, so handle both forms.
- `401`: no valid authentication on management routes. `403`: inactive account, wrong owner, or missing cash permission. `404`: missing management resource. A missing trip/promotion during quote or booking validation returns `400`.
- `409`: a disallowed state transition or deletion of a trip with booking history. New management routes also use `409` for an invalid state. Ordinary customer booking capacity failures remain `400` through the existing controller.
- `503`: hosted checkout/provider verification temporarily unavailable. Do not interpret this as confirmed payment. Refresh booking state before retrying any action that could charge or confirm.

On a failed quote or stale booking request, refresh offers and the quote, show the new price/eligibility, and let the customer review it. Never silently drop an explicitly selected promotion or switch its method. On normal checkout, no eligible promotions is a valid state.

## Deployment and backend verification

Apply migration `20261230070141_AddPromotionsAndTripPaymentMethods` before deploying code that reads the new fields. It adds five tables and booking snapshots, keeps historical amounts unchanged, backfills all supported online method codes on existing trips, and adds Cash for trips whose owner has `AcceptCash`. Live global flags still filter availability. Trips with booking history are retained; unpublish instead of deleting them. Promoted bookings are retained even while unpaid. Schema downgrade is blocked once a promoted booking exists to preserve discount history.

From the `StrayCat` directory, with the deployment connection configured through the normal API configuration:

```sh
dotnet ef database update --project StrayCat.Infrastructure --startup-project StrayCat.API
```

The migration has not been applied to the application database by this implementation task. Deploy the backend before the frontend; enable the desired global methods and configure trip allowlists before activating offers.

Regression tests cover optional bank/card pricing, method intersections, ownership/admin rules, activation windows, minimums/caps/rounding, frozen snapshots, stale quotes, cash-only lifecycle, discounted provider payloads, provider failure, migration/backfill/rollback, and concurrent promotion editing. Run against an isolated PostgreSQL instance only:

Implementation verification completed on isolated PostgreSQL 16: all 96 tests in the promotion/payment/scheduling regression run passed, followed by all 33 tests in the final focused run including two additional deletion/snapshot/downgrade checks. The projects build successfully, and EF reports no model changes pending since the migration. EF CLI commands now use a design-time context factory that reads API JSON/environment configuration without starting API workers or seeding.

```sh
python3 tests/run_blog_social_images.py --no-restore --filter 'FullyQualifiedName~Promotion|FullyQualifiedName~BeamPaymentTests|FullyQualifiedName~TripSchedule|FullyQualifiedName~CashPaymentTests|FullyQualifiedName~BookingExpiration'
```

Provider references: [per-link payment method restrictions](https://docs.beamcheckout.com/payment-links/payment-links), [payment-link integration](https://docs.beamcheckout.com/payment-links/payment-links-integration). Discounted orders use one booking-level item at the final amount, preserving the guest count in its description and keeping line totals equal to the charged net amount. Tests mock provider HTTP and never charge real money.
