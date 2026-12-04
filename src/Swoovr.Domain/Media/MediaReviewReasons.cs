namespace Swoovr.Domain;

public sealed record MediaReviewMetadata(string Code,string? Notes);
public sealed record MediaReviewReasonDefinition(string Code,string Decision,bool RequiresNotes=false,bool Selectable=true);

/// <summary>DEFAULT review taxonomy; never changes eligibility or the existing escalation path.</summary>
public static class MediaReviewReasons
{
    public static IReadOnlyList<MediaReviewReasonDefinition> All { get; }=Array.AsReadOnly<MediaReviewReasonDefinition>([
        new("APPROVED_STANDARD","approve"),new("APPROVED_NON_EXPLICIT","approve"),new("APPROVED_AFTER_REVIEW","approve"),new("APPROVED_FALSE_POSITIVE","approve"),
        // #231 (owner, 6 November 2026; supersedes D178): adult photo, private albums only. The endpoint also requires an album
        // upload from an ID Verified owner (ExplicitMediaPolicy.AlbumApprovalAllowed).
        new("APPROVED_ALBUM_EXPLICIT","approve"),
        // D423 (#546): an adult photo sent straight to chat; it reaches the recipient only if they may receive it now.
        new("APPROVED_CHAT_EXPLICIT","approve"),
        // Issue 419 (owner, 22 November 2026): explicit content from a member who isn't ID Verified.
        new("REJECT_EXPLICIT_NO_ID","reject"),
        new("REJECT_EXPLICIT_BETA","reject"),new("REJECT_IMPERSONATION","reject"),new("REJECT_MISLEADING","reject"),new("REJECT_PRIVACY","reject"),new("REJECT_VIOLENCE","reject"),
        new("REJECT_HATE","reject"),new("REJECT_SPAM","reject"),new("REJECT_IMAGE_QUALITY","reject"),new("REJECT_OTHER","reject",true),
        new("ESCALATE_CHILD_SAFETY","escalate"),new("ESCALATE_NON_CONSENSUAL","escalate"),new("ESCALATE_OTHER","escalate"),
        new("LEGACY_APPROVE","approve",Selectable:false),new("LEGACY_REJECT","reject",Selectable:false),new("LEGACY_ESCALATE","escalate",Selectable:false),
    ]);

    public static MediaReviewMetadata? Create(string? decision,string? code,string? notes)
    {
        if(decision is not("approve" or "reject" or "escalate")||notes is{Length:>MediaPolicy.ReasonMax})return null;
        var legacy=code is null;
        code??=decision switch{"approve"=>"LEGACY_APPROVE","reject"=>"LEGACY_REJECT",_=>"LEGACY_ESCALATE"};
        var reason=All.SingleOrDefault(r=>r.Code==code&&r.Decision==decision&&(legacy||r.Selectable));
        notes=string.IsNullOrWhiteSpace(notes)?null:notes.Trim();
        if(reason is null||reason.RequiresNotes&&notes is null)return null;
        // D297: approvals use structured codes only; no client may silently discard submitted approval notes.
        if(decision=="approve"){if(notes is not null)return null;notes=null;}
        return new(code,notes);
    }
}
