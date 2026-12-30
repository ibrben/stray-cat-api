# Promotion database design and implementation plan

Status: original design proposal, followed by implementation. See [the frontend handoff](promotions-frontend-handoff.md) for the implemented API contract, payment codes, deployment, and verification. The proposal below records the design decisions; the handoff is the source of truth for integration.

## Proposed v1 behavior

- One promotion can be assigned to several trips. One trip can offer several promotions.
- Each trip has its own accepted payment methods, subject to globally available payment routes.
- A customer explicitly chooses one eligible promotion at checkout; promotions do not stack on a booking.
- Each promotion accepts one or more selected payment methods. The customer chooses one of those methods for the booking.
- Applying a promotion to a trip adds an optional discounted checkout choice. Customers can skip it and pay the normal price using the trip's ordinary payment methods. The assignment does not change the trip's base price or payment-method list.
- Discounts support a fixed amount or a percentage of the whole booking's trip subtotal, with an optional percentage discount cap and minimum subtotal.
- Promotions belong to an organizer and can be assigned only to that organizer's trips. Existing configured administrators can manage them within the same ownership rules.
- Eligibility uses the booking creation time. A reservation created during the promotion window keeps its quoted price until its normal payment deadline, even if the promotion ends or is edited meanwhile.
- An assignment applies to every bookable date of the trip. Per-date targeting, promotion codes, automatic selection, usage quotas, per-customer limits, and refunds are separate follow-up features.
- New promoted checkouts use THB, matching the current Beam adapter. Free bookings need a separate checkout flow and are outside this first version.

Confirmed requirements: customers can choose an eligible promotion or normal-price checkout, each promotion accepts one or more selected payment methods, and each trip can define its ordinary accepted methods. The schema below implements those relationships in the design. Keep the composite key on `promotion_payment_methods`; do not make `PromotionId` unique on its own, because a promotion can accept multiple methods. The other v1 behaviors above remain proposed defaults.

## Confirmed checkout example

Create `Trip1` with its ordinary payment methods, including bank transfer and credit card. Two days later, attach a promotion with `DiscountType = Percentage`, `DiscountValue = 5`, and only bank transfer in its accepted-method list. For an illustrative THB 1,000 booking subtotal with no service fee:

| Customer choice | Available payment methods | Discount | Payable |
| --- | --- | --- | --- |
| Use the 5% promotion | Bank transfer only | THB 50 | THB 950 |
| No promotion | All ordinarily available methods for Trip1, including credit card | THB 0 | THB 1,000 |

The first booking saves the selected `PromotionId` and `DiscountAmount = 50`. The second saves `PromotionId = null` and `DiscountAmount = 0`. Attaching the promotion two days after trip creation is allowed and does not alter bookings created earlier. Before creating a booking, customers may clear the promotion and choose credit card; the quote must then visibly return to the normal price. An incompatible method must never retain the discounted amount.

Bank transfer here identifies the required business payment method. Its processing route still needs to be defined: the current adapter has `MobileBanking` and `QrPromptPay`, but no explicit `BankTransfer` route. Do not assume these are interchangeable. If direct manual transfer is intended, design its confirmation and payment evidence separately from cash before enabling it. The database relationships support either processing choice.

## Existing behavior that the implementation must account for

- `Trip.Price` is an integer; booking amounts are decimals. `BookingService.CreateBookingAsync` calculates the subtotal from the catalog and guest count, requires a zero service fee, and checks browser totals against server pricing.
- Existing booking fields are `TotalPrice`, `ServiceFee`, and `GrandTotal`. Payment verification already checks the provider amount against `GrandTotal`.
- `Booking.PaymentMethod` currently means the settlement route: `Beam`, `Cash`, or null. It does not identify card, PromptPay, mobile banking, or e-wallets.
- Beam checkout methods currently come from global `Payment:AllowedMethods` configuration. Its request DTO already has method enablement fields; the current verified response DTO does not expose the actual method used.
- Booking creation always creates a Beam link. Cash confirmation is an authenticated staff operation, requires the confirming actor's live `AcceptCash` permission, and reconciles any outstanding online checkout first.
- Capacity, payment confirmation, cancellation, and expiration already coordinate using PostgreSQL trip row locks and conditional booking updates. Their payment-review and late-payment audit behavior must continue to work.
- Generic booking edits currently recalculate `GrandTotal = TotalPrice + ServiceFee`; that calculation must account for the new discount.
- Trip deletion currently cascades into bookings. The implementation must prevent that path from deleting promotion booking history.

## Relationships

```mermaid
erDiagram
    organizers ||--o{ promotions : owns
    trips ||--o{ trip_payment_methods : accepts
    payment_methods ||--o{ trip_payment_methods : identifies
    trips ||--o{ trip_promotions : offers
    promotions ||--o{ trip_promotions : assigned_to
    promotions ||--o{ promotion_payment_methods : accepts
    payment_methods ||--o{ promotion_payment_methods : identifies
    trips ||--o{ bookings : receives
    promotions o|--o{ bookings : applied_to
    payment_methods o|--o{ bookings : selected_for_checkout
```

The five new tables are `promotions`, `trip_promotions`, `payment_methods`, `trip_payment_methods`, and `promotion_payment_methods`. A nullable promotion reference on `bookings` enforces at most one promotion per booking without needing a redemption table in v1.

## New tables

### `promotions`

Use integer identity keys to match the existing entities, explicit decimal precision for new monetary fields, and UTC `timestamp with time zone` for instants.

| Column | PostgreSQL type | Meaning |
| --- | --- | --- |
| `Id` | integer PK | Promotion identity |
| `OrganizerId` | integer FK, required | Owner; references `organizers.Id` |
| `Name` | varchar(200), required | Customer-visible promotion name |
| `Description` | varchar(1000), nullable | Terms or explanation |
| `DiscountType` | varchar(20), required | `FixedAmount` or `Percentage` |
| `DiscountValue` | numeric(18,2), required | Amount in currency units, or percentage points such as `10.00` |
| `CurrencyCode` | varchar(3), required | `THB` in v1; must match the trip |
| `MinimumSubtotal` | numeric(18,2), default 0 | Minimum trip subtotal before discount and service fee |
| `MaximumDiscountAmount` | numeric(18,2), nullable | Optional cap for percentage discounts |
| `StartsAt` | timestamptz, required | Inclusive booking-window start |
| `EndsAt` | timestamptz, nullable | Exclusive booking-window end; null means no scheduled end |
| `IsActive` | boolean, default false | Explicit activation/archive control |
| `CreatedAt` | timestamptz, required | Creation audit |
| `UpdatedAt` | timestamptz, required | Last edit audit |

Database checks:

- Known discount type; `DiscountValue > 0`; percentages must be at most 100.
- `MinimumSubtotal >= 0`.
- A discount cap must be positive and may be set only for percentage discounts.
- `EndsAt IS NULL OR EndsAt > StartsAt`.
- `CurrencyCode = 'THB'` for this release.

Index `(OrganizerId, IsActive)` for management queries. Restrict owner deletion. Archive promotions using `IsActive = false`; do not hard-delete promotions referenced by bookings.

### `trip_promotions`

| Column | Type | Meaning |
| --- | --- | --- |
| `TripId` | integer FK | References `trips.Id` |
| `PromotionId` | integer FK | References `promotions.Id` |
| `CreatedAt` | timestamptz | Assignment audit |

Composite primary key `(TripId, PromotionId)` prevents duplicate assignments. Add an index on `PromotionId` for reverse lookups. Assignment deletion removes future eligibility and leaves existing bookings intact. No assignments means the promotion is unavailable, rather than applying to every trip.

The application checks that the promotion and trip have the same organizer on assignment and checkout. Restrict foreign-key deletion; explicitly detach unused assignments before deleting an otherwise deletable trip or promotion. Organizer transfers would need to revalidate assignments and are outside this release.

### `payment_methods`

| Column | Type | Meaning |
| --- | --- | --- |
| `Code` | varchar(32) PK | Stable application payment-method code |
| `Name` | varchar(100), required | Display label |
| `IsOnline` | boolean, required | Whether checkout goes through the online provider |

Seed the catalog through a migration:

| Code | Name | IsOnline |
| --- | --- | --- |
| `Cash` | Cash | false |
| `QrPromptPay` | PromptPay QR | true |
| `MobileBanking` | Mobile banking | true |
| `Card` | Card | true |
| `EWallets` | E-wallets | true |

Catalog presence does not enable a method. Keep the current global payment configuration as the online enablement authority; use live cash permissions for cash. Trip and promotion allowlists can narrow that availability. Restrict deletion of referenced codes. This is a seeded catalog, not a customer-editable settings endpoint. Add a distinct `BankTransfer` code when its processing route is defined; extend the availability and confirmation logic for that route rather than aliasing it to cash or mobile banking.

### `trip_payment_methods`

| Column | Type | Meaning |
| --- | --- | --- |
| `TripId` | integer FK | References `trips.Id` |
| `PaymentMethodCode` | varchar(32) FK | References `payment_methods.Code` |

Composite primary key `(TripId, PaymentMethodCode)` prevents duplicates. Restrict foreign-key deletion and explicitly remove these rows when deleting an otherwise deletable trip. An empty set accepts nothing; it must not mean all methods. Trip creation/settings explicitly store the selected methods. This is a per-trip allowlist, while global configuration still controls whether the underlying route is available at all.

Changing this list affects new checkouts. It must not reprice existing bookings or replace their frozen selected method. Trip-method edits take the existing trip row lock so they serialize with booking creation. A promotion cannot make a method available that the trip does not accept.

### `promotion_payment_methods`

| Column | Type | Meaning |
| --- | --- | --- |
| `PromotionId` | integer FK | References `promotions.Id` |
| `PaymentMethodCode` | varchar(32) FK | References `payment_methods.Code` |

Composite primary key `(PromotionId, PaymentMethodCode)` prevents duplicates. Require at least one accepted method before activating a promotion; validate the parent and method rows atomically because an ordinary row CHECK cannot enforce a minimum child count.

An empty method set accepts nothing. Globally disabled online methods and methods absent from the trip's allowlist remain unavailable even if assigned to a promotion. A promotion with no currently available methods for a trip cannot be applied to a new booking. Its restrictions do not alter the trip's ordinary checkout options when no promotion is selected.

## Booking changes and immutable pricing

Keep existing meanings: `TotalPrice` is the original trip subtotal, `ServiceFee` is the server-calculated fee, and `GrandTotal` is the amount payable after discount and fee. In this release the service fee remains zero.

Add these fields to `bookings`:

| Column | Type | Meaning |
| --- | --- | --- |
| `PromotionId` | integer nullable FK | Applied promotion; delete restricted |
| `PromotionName` | varchar(200), nullable | Name at checkout |
| `PromotionDiscountType` | varchar(20), nullable | Discount type at checkout |
| `PromotionDiscountValue` | numeric(18,2), nullable | Discount value at checkout |
| `PromotionMinimumSubtotal` | numeric(18,2), nullable | Eligibility threshold at checkout |
| `PromotionMaximumDiscountAmount` | numeric(18,2), nullable | Discount cap at checkout |
| `DiscountAmount` | numeric(18,2), required, default 0 | Actual discount applied to this booking |
| `UnitPrice` | numeric(18,2), nullable for legacy rows | Catalog unit price at checkout |
| `CurrencyCode` | varchar(3), nullable for legacy rows | Checkout currency snapshot |
| `CheckoutPaymentMethodCode` | varchar(32), nullable FK | Chosen method, fixed when the checkout is created |

Add an index on `PromotionId`. A promoted booking requires the promotion snapshots, unit price, currency, and chosen method. The cap snapshot remains nullable when no cap applies. An unpromoted booking has `PromotionId = null`, promotion snapshots null, and `DiscountAmount = 0`.

The selected checkout method is intentionally separate from the existing settlement route `PaymentMethod`. For example, a confirmed card booking has `CheckoutPaymentMethodCode = Card` and `PaymentMethod = Beam`. The selected field records checkout intent; it must not be reported as independently verified evidence of the method actually used.

Pricing:

```text
TotalPrice = UnitPrice * GuestCount
raw discount = DiscountValue                         for FixedAmount
raw discount = TotalPrice * DiscountValue / 100      for Percentage
DiscountAmount = round(raw discount, 2, AwayFromZero)
DiscountAmount = min(DiscountAmount, percentage cap if present, TotalPrice)
GrandTotal = TotalPrice - DiscountAmount + ServiceFee
```

Calculate in decimal, casting the catalog price before multiplying. Apply and round the discount once per booking, rather than per guest. For example, three guests at THB 1,000 with 10% off produce subtotal THB 3,000, discount THB 300, and payable THB 2,700.

Enforce nonnegative amounts, `DiscountAmount <= TotalPrice`, and the grand-total equation. For new promoted bookings require a positive discount and positive `GrandTotal`; a rounded-zero discount or a fully discounted booking is ineligible for this release. Audit historical rows before validating new arithmetic constraints; do not rewrite historical charges to make them fit.

Snapshot fields, chosen method, and price fields cannot be changed through generic booking edits. Promotion edits or assignment removal affect new bookings only. Changing a promoted booking's method requires cancelling the unpaid booking and creating a new priced booking; it must not reuse an old discounted link.

## Eligibility and payment enforcement

Resolve available methods separately for the two checkout choices:

```text
normal checkout methods = trip methods intersect currently available routes
promoted checkout methods = normal checkout methods intersect promotion methods
```

With `PromotionId = null`, charge the normal price and do not check any promotion's accepted-method list. If a method is explicitly selected for normal checkout, validate it against the normal checkout methods. For compatible older requests without a selected method, show only those normal checkout methods in the provider checkout. A promotion assignment alone never forces promotion selection.

At both preview and booking creation, check trip/date availability, capacity, and available payment routes for every booking. When a promotion is selected, also check:

1. The trip and date are bookable and have capacity under existing scheduling rules.
2. The promotion is active and assigned to this trip, with matching ownership and currency.
3. `StartsAt <= now` and `EndsAt IS NULL OR now < EndsAt`, using injected `TimeProvider`.
4. The server-calculated subtotal meets the minimum and produces a valid discount/payable amount.
5. The chosen method belongs to the intersection of the trip's allowed methods, the promotion's allowed methods, and currently available routes.

For promoted online checkout, enable only the selected method in the Beam request and disable every other method. Intersect with the global allowlist; never fall back to all methods. Before implementation is released, verify the provider's documented method-filter behavior and discounted order-item requirements. Current DTO fields alone are not proof of provider enforcement.

The checkout order's item amounts must reconcile exactly with the discounted `NetAmount`, including discounts that do not divide evenly across guests. Do not simply reduce the net amount while leaving inconsistent original line totals. Confirm the provider-supported representation during implementation; use an accurate booking-level line item if supported, or a documented discount representation.

Continue verifying merchant, reference, checkout identity, currency, and the saved `GrandTotal`. If the provider exposes a trustworthy actual payment method, extend the verification result and check it against the selected method. If it does not, rely only on validated provider-enforced checkout restrictions and do not invent actual-method evidence. Any verified receipt that violates policy goes to payment review; never silently reprice or lose payment evidence.

For cash promotions:

- Proposed availability rule: offer cash when the trip organizer has `AcceptCash`; the confirming staff member must also satisfy the existing live permission and ownership/admin checks.
- Create an explicitly cash-only booking with `CheckoutPaymentMethodCode = Cash` and no Beam URL. The existing waiting status, capacity hold, and payment deadline still apply.
- Adjust cash confirmation and expiration to recognize that this new cash-only booking has no external checkout to reconcile. Do not treat arbitrary legacy bookings with missing URLs as verified unpaid.
- Block cash confirmation of promoted online bookings. Preserve the current cash-conversion behavior for legacy/unpromoted bookings if otherwise authorized.
- Keep permission revocation effective. If cash confirmation becomes unavailable, allow expiry or cancellation and a new booking; do not silently switch its payment method.

## Implementation plan

1. **Review the remaining v1 choices.** Optional promotion selection at checkout, ordinary-price checkout using trip methods, and one or more accepted payment methods per promotion are confirmed. Define whether bank transfer means a provider-supported channel or direct manual transfer before implementing that payment route. The remaining proposed defaults are cash support, one promotion per booking, booking-level discounts, no usage quotas, and organizer-owned promotions.
2. **Add schema and EF mappings.** Introduce the five entities/catalog mappings and booking snapshot fields. Add keys, FK delete restrictions, indexes, and checks. Add navigation properties without changing existing trip prices or historical booking totals. Seed method codes. Protect promotion booking history from direct booking deletion and cascading trip deletion; return a clear conflict when a trip has retained promotion bookings.
3. **Add trip payment settings and promotion management.** Add organizer-scoped per-trip accepted-method settings, plus organizer/admin-scoped promotion CRUD, archive, trip assignment, and promotion accepted-method management. Reject cross-owner assignments and activation without accepted methods. Edit each parent and its assignments/methods atomically using the documented parent locks. Deactivation must remain possible when a configured method becomes globally disabled.
4. **Centralize pricing and eligibility.** Add an application pricing service used by both preview and booking creation. Accept trip/date, guest count, optional promotion ID, and chosen payment method. Return original subtotal, discount, fee, grand total, currency, eligibility errors, and available methods. A preview does not reserve capacity or guarantee a future price; always revalidate at booking creation.
5. **Integrate booking checkout.** Extend request/response DTOs with additive promotion and checkout-method fields. Continue treating browser totals only as stale-quote checks, with the existing `TotalPrice` input representing pre-discount subtotal. Add an expected grand total for promoted quotes if stale-discount detection is needed; never use it as the price authority. Persist the snapshots and amounts in the existing booking transaction. For consistency, lock the trip first, then the selected promotion before reading its terms and child rows; promotion management must lock its parent row before changing those rows. Retain trip-before-booking lock order and the cash permission-lock prefix. Provider failure must roll back booking creation as the existing flow does. Holding locks during the current provider call remains an existing latency trade-off; a separate durable checkout workflow is outside this feature.
6. **Integrate payment routes.** Pass the selected online method into the provider adapter, construct reconciled discounted line items, and verify the frozen payable amount. Add the cash-only creation/expiry path if cash is included. Update generic booking edit arithmetic so it cannot erase discounts. Preserve duplicate-confirmation, additional-payment, late-payment, and cancellation behavior.
7. **Expose the API and frontend contract.** Proposed routes: organizer-scoped `/api/promotions` management, trip assignment under `/api/trips/{tripId}/promotions`, per-trip payment settings under `/api/trips/{tripId}/payment-methods`, public eligible promotions for a trip, and `POST /api/bookings/quote` for price preview. Public reads expose applicable terms, not organizer management data. Checkout displays an explicit no-promotion choice, original subtotal, discount, accepted method choices, and final total. With no promotion selected, use the normal price and the trip's ordinary available methods. If the customer changes to an incompatible method before booking creation, require clearing/changing the promotion and show the updated quote.
8. **Migrate and roll out.** Keep existing booking references/snapshots null and initialize only `DiscountAmount = 0`. Populate existing trips' method rows from the current supported configuration and applicable cash permissions to preserve ordinary checkout availability; audit the result before enforcing the new trip allowlist. Do not infer past payment subtypes from `Beam`, or reconstruct historical unit prices from today's trip price. Audit amounts before validating checks. Deploy additive schema/backend support before the frontend. Do not activate promotions until method filtering and the pricing/payment tests pass.

## Planned verification

No tests need to run for this design-only change. Implementation verification should use the existing isolated PostgreSQL harness and mocked provider HTTP, with no live charges.

- Percentage and fixed discounts, minimum subtotal, optional caps, multiple guests, decimal rounding, rounded-zero discount, zero payable, and client-tampered totals.
- Start/end boundaries, promotion edits after preview, expired/archived promotions, missing assignment, cross-owner access, disabled methods, and an empty accepted-method set.
- Trip1 created with multiple methods, a 5% bank-transfer-only promotion attached two days later, discounted transfer versus full-price card checkout, clearing the promotion before booking, and unchanged earlier bookings.
- Trip/promotion/global method intersections, rejection when there is no overlap, normal checkout unaffected by promotion restrictions, and trip-method edits serialized with booking creation.
- Repeated assignments/method rows rejected by keys; snapshot completeness and amount checks enforced; legacy migration preserves all charged totals and unknown methods.
- Checkout payload enables only the selected method and reconciles line totals to the discounted amount, including uneven per-guest discounts.
- Promotion editing or detachment during booking creation yields one coherent snapshot; existing unpaid and paid snapshots remain unchanged afterward.
- Generic booking edits retain discounts; normal booking and trip deletion cannot remove retained promotion history.
- Cash-only creation, live permission revocation, cash confirmation, expiry without a link, and prohibition on cash conversion for online-only promotions.
- Duplicate webhooks, competing cash/online confirmation, expiration races, provider failure, cancelled-booking receipts, and payment-review evidence retain their current guarantees.
- Existing unpromoted bookings, compatible checkout requests, capacity behavior, and migrated trip payment availability continue working.

If usage quotas are requested later, introduce a reservation/redemption ledger with transactional holds, release on cancellation/expiration, and idempotent settlement. Counting only confirmed bookings is insufficient to enforce a limit during concurrent unpaid checkouts; do not add a naive usage counter in v1.
