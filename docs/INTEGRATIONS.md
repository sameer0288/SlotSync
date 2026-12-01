# External integrations: what's real, what's simulated

> **Both the payment gateway and the calendar provider are SIMULATED.** No money moves and no calendar events are
> created anywhere. The architecture (interfaces, idempotency, outbox, retries, webhooks) is real, so a real provider
> plugs in by implementing one interface.

## Payments — `IPaymentGateway`
Current: `SimulatedPaymentGateway` returns success, or a decline when the client sends `testOutcome: "decline"`.

To go to production with **Razorpay** (India) or **Stripe**:
1. Create a merchant account and get API keys. Put the secret key in an env var or secret store, never in git.
2. Implement `RazorpayPaymentGateway : IPaymentGateway`:
   - Server creates an *order/payment intent* for `AmountMinor` (paise) with our `IdempotencyKey`.
   - Frontend opens the provider's hosted checkout. **Card data never touches our servers**, which keeps PCI scope minimal.
3. Add a **webhook endpoint** that verifies the provider's HMAC signature, then marks the payment Succeeded/Failed.
   The webhook, not the browser redirect, is the source of truth (users close tabs).
4. Refunds: call the provider's refund API with an idempotency key (already modelled: `refund-{paymentId}`).
5. Reconciliation job: a daily comparison of provider settlements against our `Payments` table.
6. Tax and invoices (GST), and host payouts (e.g. Razorpay Route / Stripe Connect) for a real marketplace.

## Calendar — `ICalendarProvider` + outbox
Current: `SimulatedCalendarProvider` logs create/update/delete. Set `Calendar:SimulatedFailureRate` (0.2 in
Development) to watch the retries and backoff in the API logs.

Flow: booking confirmed/rescheduled/cancelled → `CalendarSyncJob` row (same transaction) → `BackgroundWorker`
picks it up → provider call with a 10 s timeout → success, or retry at 2/4/8/16 min → `Failed` after 5 attempts.
Update/Delete wait until the Create has synced, which keeps the operations in order.

To go to production:
- **Google Calendar:** OAuth 2.0 consent per user (`calendar.events` scope), store encrypted refresh tokens,
  call `events.insert/patch/delete`, and use our booking id as the event `id`/`iCalUID` so retries are idempotent.
  Push notifications via `events.watch` (channels expire, so renew them).
- **Microsoft Outlook:** Microsoft Graph `/me/events` with delegated permission `Calendars.ReadWrite`.
  Change notifications via Graph *subscriptions* (validation handshake, renew before expiry).
- Add a `UserCalendarConnections` table (provider, encrypted tokens, expiry) and a "Connect calendar" page.
- Use `Microsoft.Extensions.Http.Resilience` (Polly) on the `HttpClient` for retries, a circuit breaker and timeouts.

## Webhook endpoint (inbound)
`POST /api/integrations/calendar/webhook` with header `X-Webhook-Secret`. The secret is compared in constant time
(`CryptographicOperations.FixedTimeEquals`). Real providers sign the payload instead: verify the HMAC signature and
the timestamp to block replays, and process each notification id once (idempotency).
