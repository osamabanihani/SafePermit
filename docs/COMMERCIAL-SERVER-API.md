# Commercial workspace and online payment (phase 7)

## Who
- **Platform owner**: role `PLATFORM_OWNER`, created only from the console: `dotnet run --project src/SafePermit.Web -- --create-platform-owner` (password from `SAFEPERMIT_PLATFORM_OWNER_PASSWORD` or a prompt). It has no company role, no access to company data, and is never listed or editable from the employee admin. A company Admin is never an owner.
- Owner pages live under `/platform-owner/` (sign-in at `/platform-owner/login/`); the pages are guarded server-side, their scripts and styles are public, and every record comes from the API.

## Owner API (`/api/owner/*`, policy PlatformOwner)
Shapes follow `docs/PLATFORM-OWNER-API.proposed.json`. Every write needs the `X-CSRF-TOKEN` header and an `Idempotency-Key` (16–100 chars `[A-Za-z0-9-]`): the same key and payload returns the first result, a different payload is `409 IDEMPOTENCY_CONFLICT`.
`GET session`, `DELETE session`, `PATCH profile`, `POST password`, `GET commercial-snapshot`, `POST lead-events | companies | company-billing-links | quotes | quote-decisions | agreements | invoices | manual-transfers | setup-confirmations`.
Transitions, dates and money (exact minor units, JOD 3 decimals, USD 2) are validated on the server; every change writes `commercial_audit_events`.

## Company side
`POST /api/commercial/demo-requests` (public, rate limited, idempotent). Company Admin: `GET /api/billing`, `PUT /api/billing/profile`, `POST /api/billing/requests` (quotation or renewal), `POST /api/billing/invoices/{id}/checkout`. The billing key is `account:<admin user id>` and is linked to a customer only by the owner.

## Online payment (Stripe hosted checkout)
- Configuration (server only, never in a page): `Payments:Stripe:SecretKey`, `Payments:Stripe:WebhookSecret`, optional `Payments:Stripe:ApiBase`, `Payments:Stripe:ToleranceSeconds` (300), `Payments:OnlineCurrencies` (default `USD`), `PublicBaseUrl`. Without keys online payment is off (`503 PAYMENTS_NOT_CONFIGURED`).
- The site never handles card data. `checkout` creates a Stripe Checkout session for an `ISSUED` invoice of the Admin's own customer and returns its URL.
- `POST /api/payments/stripe/webhook` (anonymous; the signature is the proof): verifies `Stripe-Signature` (`t=…,v1=HMAC-SHA256(secret, t.body)`, 5-minute window), stores the event id (a redelivery changes nothing), and for `checkout.session.completed` marks the invoice paid and the agreement `paid-awaiting-setup` only if session, invoice reference, amount, currency and status all match. Mismatches are stored as `REJECTED` and audited; the return page proves nothing.
- A bank transfer recorded for an invoice that was also paid online (or the reverse) is refused or rejected and needs a manual refund review.

## Not done
Tax invoices, refund policy, email delivery, JOD online payment, real Stripe keys and a live end-to-end test against Stripe.

## Tests
xUnit `CommercialTests` (14) and `Configuration=Release node --test tests/server/commercial-payments.test.cjs`.
