# Trip and workshop scheduling

`TripType` remains unchanged (`0` trip, `1` workshop). Scheduling is independent:

| Field | FixedDate | ChooseDate |
| --- | --- | --- |
| `scheduleMode` | `"FixedDate"` | `"ChooseDate"` |
| `requiresDateSelection` (response only) | `false` | `true` |
| `startDate`, `endDate` (response) | Event's active date range | `null`; do not display an invented event date |
| `availableDates` | One event range | Contributor's discrete date ranges |
| Booking `tripDateId` | Optional when the event has exactly one date | Required |

## Contributor create/update

Existing routes are extended: authenticated `POST /api/trips`, `PUT /api/trips/{id}`, and `GET /api/trips[/{id}]`. Ownership checks remain in place. Omitted `scheduleMode` defaults to FixedDate on creation and preserves the stored mode on update. New date options omit `tripDateId`; existing options retain their returned IDs.

Example POST body (other existing fields are unchanged):

```json
{
  "title": "Community cooking workshop",
  "description": "Choose a contributor-provided session",
  "location": "Bangkok",
  "type": 1,
  "price": 1200,
  "currency": "THB",
  "maxGuests": 8,
  "scheduleMode": "ChooseDate",
  "availableDates": [
    { "startDate": "2030-05-10T09:00:00+07:00", "endDate": "2030-05-10T12:00:00+07:00", "isActive": true },
    { "startDate": "2030-05-17T09:00:00+07:00", "endDate": "2030-05-17T12:00:00+07:00", "isActive": true }
  ]
}
```

ChooseDate requires 1–366 options with explicit timezone, end after start, and no duplicate ranges or IDs. Dates represent discrete sessions, not recurrence rules or arbitrary dates within a range. Values are stored/returned in UTC. The fixed-date legacy `startDate`/`endDate` request remains accepted, including date-only and same-day ranges (date-only values are normalized to UTC).

On PUT, `availableDates` is the complete replacement list. Omit both it and legacy date fields to preserve the schedule. Do not send a truncated list. Server-computed availability fields are ignored on input. Sending both a list and legacy fields uses the list. Keep the IDs from GET when editing, omit IDs only for additions, and remove an unbooked option by omitting it. An option with any booking history cannot be removed or rescheduled; use `isActive: false` to stop new bookings. Scheduling mode cannot change after bookings exist. Capacity cannot be reduced below booked guest totals.

## Public list/detail response and frontend integration

Every date entry returns `tripDateId`, `startDate`, `endDate`, `isActive`, `bookedGuests`, `remainingGuests`, `isBookable`. Entries are sorted by start date and ID. Inactive and past entries remain available for contributor editing but are not bookable. Public list excludes trips without an active future date.

For ChooseDate, `maxGuests` is capacity **per session**, and top-level `bookedGuest` is aggregate attendance across sessions. **Never compare aggregate `bookedGuest` against `maxGuests` to decide whether a ChooseDate event is sold out.** Use the session availability fields. Cancelled bookings (`"Cancel"`) release capacity; existing waiting/pending bookings still consume capacity. Overdue unpaid holds are cancelled by the configurable [payment expiration worker or manual endpoint](booking-payment-expiration.md).

The currently checked Next.js source only renders a single date and does not yet implement this UI. Frontend integration must precede enabling ChooseDate events in production:

- Extend `src/interfaces/Trip.tsx` with `scheduleMode`, `requiresDateSelection`, typed `availableDates`, nullable top-level start/end dates. Extend booking request/response with `tripDateId` and selected date snapshots.
- Contributor dashboard: offer fixed/choose scheduling independently of Trip/Workshop; provide repeatable date/time ranges and active toggles. Preserve stable IDs while editing; send offset-qualified timestamps.
- Experience list, detail, and submission cards: show “Choose your date” for ChooseDate; never call `.split()` on null `startDate`. Sort using the earliest bookable option. Display sold out only when no option is bookable.
- Checkout: require explicit choice, derive guest limit and display dates from the selected option, reset/clamp guest count when changing dates, submit its numeric `tripDateId`. Do not preselect an arbitrary date silently. Show API errors inline and refresh availability if the selected date fills up.
- Contributor bookings and customer confirmation: show selected snapshots, not the event's first available date.

Suggested frontend types:

```ts
type ScheduleMode = "FixedDate" | "ChooseDate";
interface TripDateOption {
  tripDateId: number;
  startDate: string;
  endDate: string;
  isActive: boolean;
  bookedGuests: number;
  remainingGuests: number;
  isBookable: boolean;
}
// New response fields on Trip:
// scheduleMode: ScheduleMode; requiresDateSelection: boolean;
// availableDates: TripDateOption[]; startDate: string | null; endDate: string | null;
```

## Booking

`POST /api/bookings` accepts existing fields plus `tripDateId`. The server validates the option belongs to the requested trip, is active, starts in the future, and has capacity for a positive guest count **before** calling the payment service. A fixed-date request can omit the ID only if exactly one date exists. Selection and booking updates return HTTP 400 with a descriptive message for validation/capacity failures.

Booking responses include `tripDateId`, `selectedStartDate`, `selectedEndDate`; nested `trip.startDate`/`endDate` use those snapshots so the current booking display remains compatible. Legacy ambiguous bookings remain null rather than inventing a date. The booking update route cannot change the selected option or bypass capacity checks.

A PostgreSQL transaction and trip row lock serialize booking capacity checks with other creates, guest-count updates, and contributor schedule updates. The existing provider call runs within this transaction; this does not redesign payment idempotency or recovery after an unknown provider outcome.

## Migration and validation

Apply `20261204141643_AddSelectableTripDates` before using the new build. It adds schedule mode (default FixedDate), nullable booking date ID and snapshots, a restrictive date foreign key, and an index. It backfills historical bookings only when exactly one date exists for their trip. Multi-date historical trips are not silently converted to ChooseDate. Resolve ambiguous historical bookings explicitly before changing their mode. Down removes the new fields and therefore discards selected date history; no production migration has been applied by this task.

Before this change, the database navigation supported many TripDates, but create/update only wrote one and list/detail returned only the first. Bookings recorded no selection. The new regression tests exercise actual PostgreSQL persistence, both response modes, legacy date-only input, invalid/foreign/inactive/past selection, per-date capacity, stable IDs and deactivation, protected booked dates, simultaneous last-place requests, and migration/backfill/rollback.

Run the isolated suite (requires Docker and restored .NET packages):

```sh
python3 tests/run_blog_social_images.py --no-restore --filter 'FullyQualifiedName~TripSchedule'
```
