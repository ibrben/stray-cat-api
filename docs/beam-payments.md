# Beam checkout completion

The API creates Beam payment links using camelCase JSON. The return URL is built from `Frontend:Url` as `/confirm?refCode=<encoded reference>`. There is no title or payment-status assertion in this URL. Existing `/exp/{id}/confirm?ref=...` links redirect to the new confirmation page.

## Configuration

Set these environment variables on the API host (not in the Next.js environment):

- `Frontend__Url=https://www.homestray.art` (local development: `http://localhost:3000`). The old `FRONTEND_URL` variable is accepted for existing deployments; the canonical variable takes precedence.
- `Payment__Url=https://api.beamcheckout.com` for production or `https://playground.api.beamcheckout.com` for testing.
- `Payment__ApiId`: Beam merchant ID.
- `Payment__ApiKey`: merchant API key for the selected Beam environment.
- `Payment__WebhookSecret`: base64 HMAC key from the Beam webhook settings; this is separate from the merchant API key.

ASP.NET loads environment variables automatically. A local `.env` file is loaded by Docker Compose's `env_file`; plain `dotnet run` does not load it. Use environment variables or .NET user secrets when running directly.

In Beam Lighthouse, register the public HTTPS endpoint `https://<API host>/api/payment/beam/webhook` and subscribe to `payment_link.paid`. Use the matching environment's HMAC key above. This merchant-account registration is required after deployment; code cannot register the webhook on its own.

## Confirmation

Webhooks verify the raw body with base64-decoded HMAC-SHA256 and a constant-time comparison. The server then retrieves the payment link from Beam with merchant credentials and checks PAID status, merchant, reference, amount in satang, THB currency and the exact stored checkout URL. Only a waiting booking may become confirmed; conditional database updates make concurrent and duplicate deliveries idempotent. Unknown bookings return 503 so Beam retries if the booking transaction has not committed yet. Unavailable verification never confirms a booking.

The return page POSTs `/api/payment/status` with the reference. This reconciles the stored link through the same verification path, then displays the current booking state. It polls a bounded number of times and offers a manual retry. Returning from checkout alone never marks a booking paid. Catalog prices determine checkout totals; browser-supplied totals must agree. Booking edits cannot replace payment status or change an existing checkout's amount/quantity.

The existing stored checkout URL identifies its Beam payment link, and PaymentConfirmationId records the verified link ID. The [payment expiration feature](booking-payment-expiration.md) adds a separate migration for deadlines and cancellation audit. New Beam links share the stored booking deadline, defaulting to 24 hours. Verified payments discovered after cancellation are recorded for manual review without restoring seats.

## Verification

Run `dotnet test StrayCat.SocialImages.Tests/StrayCat.SocialImages.Tests.csproj --filter FullyQualifiedName~BeamPaymentTests` for mocked Beam HTTP and webhook tests. Run `python3 tests/run_blog_social_images.py --no-restore --filter FullyQualifiedName~TripScheduleTests` for isolated PostgreSQL confirmation, replay and pricing tests. No test charges a card or contacts Beam.

References: https://docs.beamcheckout.com/payment-links/payment-links-integration and https://docs.beamcheckout.com/webhook-authentication.
