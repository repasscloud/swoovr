# Discovery with small result sets

D270 DEFAULT implements issue43 under the owner’s finite Phase0 queue. A short list is not evidence of population, online availability or market density. Web (and the MAUI app until D520 removed it) explains only the actual successful eligible result: home market, current mode, filters and reciprocal preferences. Members can review filters, select another enabled mode or deliberately plan Travel; guidance makes no writes. Existing eligibility and privacy rules remain authoritative.

Empty results say “No profiles match this view right now.” Failed or malformed responses say the profiles could not load. Stale responses from an older mode selection are discarded; native page disappearance also invalidates pending responses.

Tests use fictional adults in an owned database, actual API eligibility and a deliberately delayed real response to reproduce cross-mode mixing. Separate controlled response projections cover empty/short results, HTTP503/429 and transport failure. They are not evidence of live member supply. Market/matching/Travel suites verify the unchanged server rules. Native builds do not prove OS UI behavior.

Issue82 was already built in D193: after durable block/report-and-block closure, both actual conversation groups receive the neutral closed event. D270 records fresh regression evidence and closes the historical tracking issue through PR125.

Actual local evidence: delayed-mode race13, controlled guidance12, matching80, market148, Travel105, Traveller Search108, serious/live closure67 and accessibility25 pages PASS. Fictional screenshot: [390px result guidance](evidence/2026-10-31-discovery/discovery-guidance.png). Fixture-count and legacy wrong-base harness failures and their fixes are recorded in VALIDATION.md.
