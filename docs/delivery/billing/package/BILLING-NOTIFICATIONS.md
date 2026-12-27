# Billing notifications
| Event | Timing / content |
|---|---|
| Purchase or immediate upgrade | verified success; in-app and transactional email, receipt access |
| Scheduled change | confirmation, effective date/amount and change/cancel action; applied notification as design guidance |
| Monthly renewal | next date visible; reminders opt-in or required |
| Annual renewal | 30 and 7 days before |
| Complimentary expiry | 7 and 1 day before; resulting tier and options |
| Founding discount expiry | 30 and 7 days before; next price and cancellation |
| Payment failure | immediately, midway through grace, before expiry; secure payment management action |
| Cancellation | immediately in-app/email; exact paid-through, restore where eligible |
| Refund | amount/currency/status/transaction, confirmation and expected provider processing |

Essential billing/security/legal notifications independent of marketing preferences. Optional reminders configurable. Durable outbox, dedup across retries and provider communications; local timestamps displayed clearly, store canonical instants. Do not send obsolete reminders after cancellation/change. Staff history and authorized resend with audit. Provider-specific/legal mandatory notices take precedence. Test timing, time zones, retries, expiry and duplicate events.
