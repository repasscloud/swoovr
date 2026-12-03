namespace Swoovr.Contracts;

// Stable paths/date contract. ExpectedSourceSha256 identifies the exact staff-reviewed text, never raw text in a URL.
/// <remarks>D463: Target names a "profile-detail" (the detail id) or a "photo-caption" (the photo); D533: a "request-introduction" (the
/// connection request); null for every other field.</remarks>
public sealed record ContentRemovalRequest(Guid CommandId,Guid ReportId,string Field,string? ModeId,Guid? MessageId,
    string ExpectedSourceSha256,string Reason,ModerationReportingChoice? Reporting=null,string? Target=null);
public sealed record ContentRemovalReceipt(Guid Id,Guid CaseId,string Field,DateTimeOffset RemovedAt,bool AlreadyApplied);

/// <summary>
/// Only currently authorised case source text, body-only over no-store staff transport. Restricted (D473): a restricted
/// profile detail's text, listed with no text or hash until staff open it with a recorded reason.
/// </summary>
public sealed record ContentRemovalSource(Guid ReportId,string Field,string? ModeId,Guid? MessageId,string Text,string Sha256,string? Target=null,string? Label=null,bool Restricted=false);
public sealed record ContentRemovalEvidence(Guid Id,Guid CaseId,string Field,string? ModeId,Guid? MessageId,DateTimeOffset RemovedAt,string Text,string Reason);
