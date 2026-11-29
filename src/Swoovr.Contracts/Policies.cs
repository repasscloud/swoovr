namespace Swoovr.Contracts;
public sealed record ApprovedPolicyDocumentView(string Version,string ContentSha256,DateTimeOffset EffectiveAt,string Terms,string CommunityGuidelines);
public sealed record MemberPolicyView(string? RequiredVersion,string? ContentSha256,DateTimeOffset? EffectiveAt,bool Accepted,DateTimeOffset? AcceptedAt,string? ReadPath);
public sealed record PolicyAcceptanceRequest(string? Version,bool Confirm);

/// <summary>D474 (#663): whether the member has acknowledged the Privacy Notice in force. Acknowledging it is not consent to
/// collecting any sensitive detail (D473 asks for that separately, at the point of collection).</summary>
public sealed record PrivacyNoticeState(string Version, bool Acknowledged, DateTimeOffset? AcknowledgedAt);
public sealed record PrivacyNoticeAcknowledgement(string? Version);
