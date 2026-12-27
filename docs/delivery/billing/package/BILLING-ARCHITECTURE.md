# Technical architecture (design guidance)
Approved constraints B090–B119. Reuse repository conventions; proposed names below are conceptual, not prescribed schema or routes. Existing .NET API/Blazor/PostgreSQL; future Flutter clients. No new deployed service or Redis.

## Boundaries
Domain: money, pricing, entitlements, lifecycle invariants. Application: commands, approval, operation orchestration, queries. Persistence: transactional ledger/projections, inbox/outbox/jobs. Provider adapters: Stripe first, capability flags rather than fake uniformity. Member and staff APIs separate; no direct provider calls from feature authorization. One verified entitlement engine, locally cached with short TTL and invalidation.

## Conceptual persistence
| Entity | Required properties/invariants |
|---|---|
| BillingCustomer | immutable member reference, environment/provider, provider customer ID; unique both directions per environment/provider |
| Subscription | provider ID, customer, product/price version, interval, currency, raw state, normalised state, renewal intent, paid-through, scheduled change, concurrency version |
| FinancialEntry | immutable provider transaction reference, kind, original currency/minor units, tax/fee/discount, linked original entry, timestamps, recorded settlement FX/amount |
| CatalogueVersion / PriceMapping | immutable version, schema, checksum, draft/published status, market/country/currency/tier/interval/provider, provider IDs, effective dates, overrides and approvals |
| Operation / OperationStep | stable ID, actor, account, command fingerprint, idempotency key, state, provider result, retry schedule and correlation; approval snapshot |
| WebhookInbox | provider/environment/event ID unique, verified payload minimum necessary, received/processing status, retry and error redaction |
| Outbox / DurableJob | transactional event ID, schedule, lease, retries, dedup, dead-letter review |
| FinancialAudit / Approval | append-only actor, before/after, reason, support reference, amounts, approver independent of requester |
| Entitlement | reuse existing source/tier/start/expiry/validity; link paid source to verified subscription; founder flag separate |

## Workflow invariants
Persist operation before provider mutation; reuse idempotency key for identical retry, reconcile unknown results before new attempts including beyond provider retention. Account-level serialization and unique constraints prevent double customer/subscription creation; avoid holding DB transactions across network calls. Verify raw signatures/signed payloads before durable inbox acknowledgement, process asynchronously and dedup events; use authoritative provider state for ordering ambiguities. Commit local projection/ledger/outbox atomically. Handle cancellation and refund as separately durable steps. Never infer successful refund from cancellation. Reconcile verified external actions rather than blind rollback. Preserve valid unexpired entitlements during provider outages, queue/disable mutations safely; no unverified paid access.

## Proposed interfaces (illustrative C#)
```csharp
public interface IBillingProvider
{
    BillingCapabilities Capabilities { get; }
    Task<ProviderSubscription> GetSubscriptionAsync(string id, CancellationToken ct);
    Task<ProviderOperationResult> ExecuteAsync(BillingCommand command, string operationId, CancellationToken ct);
    Task<InvoicePreview> PreviewAsync(BillingChange change, CancellationToken ct);
}
```
Use typed request/result models, explicit unsupported capabilities, environment isolation, decimal calculations and integer monetary storage. Verify exact SDK/provider versions and features before implementation. Do not implement speculative empty mobile services.

## Operational monitoring
Structured redacted logs, correlation IDs, webhook lag/backlog, retry/dead-letter counts, reconciliation discrepancies, provider connectivity, failed operations, alerts. Daily reconciliation and job recovery; preserve financial history. Migration backups, tested upgrade/forward recovery, no destructive redesign. API/SDK pinning and regression tests.
