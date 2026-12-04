using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Api.Evidence;
using Swoovr.Api.Retention;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Moderation;

public sealed class ContentRemovalRefusal(int status,string code):Exception("Content removal refused.")
{public int Status{get;}=status;public string Code{get;}=code;}

/// <summary>Case-scoped field removal with independent encrypted evidence and exact-source comparison.</summary>
public sealed class ContentRemovalService(SwoovrDbContext db,EvidenceKeys keys,EvidencePreservation evidence,ModerationTransparencyRecorder reporting,Verification.IdentityKeys identityKeys,TimeProvider clock)
{
    private sealed record Snapshot(string Text,string Reason,string ExpectedSha256);
    private static ContentRemovalRefusal Refuse(int status,string code)=>new(status,code);
    public async Task<ContentRemovalReceipt> RemoveAsync(Guid actor,Guid caseId,ContentRemovalRequest request,DateTimeOffset now,CancellationToken token)
    {
        if(request.CommandId==Guid.Empty||request.ReportId==Guid.Empty||!ContentRemovalPolicy.ValidTarget(request.Field,request.ModeId,request.MessageId,request.Target)
            ||string.IsNullOrWhiteSpace(request.Reason)||request.Reason.Trim().Length>ContentRemovalPolicy.ReasonMax)
            throw Refuse(400,"invalid-content-removal");
        var subject=await db.ModerationCases.Where(c=>c.Id==caseId).Select(c=>(Guid?)c.SubjectAccountId).SingleOrDefaultAsync(token);
        if(subject is null)throw Refuse(404,"content-not-available");
        // Every lock needed by member mutation is acquired before preservation; no generic moderation filter wraps this endpoint.
        await using var state=await AccountLifecycleLease.AcquireAsync(db,subject.Value,token);
        await using var barrier=await PreservationLease.ExclusiveAsync(db,token);
        await using var caseMutex=await PreservationLease.CaseAsync(db,caseId,token);
        var review=await db.ModerationCases.SingleOrDefaultAsync(c=>c.Id==caseId,token);
        if(review is null)throw Refuse(404,"content-not-available");
        await db.Entry(review).ReloadAsync(token);
        if(review.SubjectAccountId!=subject.Value)throw Refuse(409,"content-review-changed");
        var staff=await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a=>a.Id==actor&&a.Realm==AccountRealm.Staff&&a.Status==AccountStatus.Active,token);
        var role=staff?.IsRootAdmin==true||await db.RoleGrants.AnyAsync(g=>g.AccountId==actor&&g.Role==AccountRole.Admin,token)?AccountRole.Admin
            :await db.RoleGrants.AnyAsync(g=>g.AccountId==actor&&g.Role==AccountRole.TrustSafety,token)?AccountRole.TrustSafety:await db.RoleGrants.AnyAsync(g=>g.AccountId==actor&&g.Role==AccountRole.Support,token)?AccountRole.Support:AccountRole.Unknown;
        if(staff is null)throw Refuse(403,"content-removal-not-permitted");
        var profile=await db.MemberProfiles.SingleOrDefaultAsync(p=>p.AccountId==subject.Value,token);
        var people=await SafetyRetention.CaseAccountsAsync(db,caseId,token);
        var conflicted=await StaffAccessEndpoints.ExcludedAsync(db,actor,people,token);
        if(!ContentRemovalPolicy.Allows(role,review.Queue,profile?.Employee==true,conflicted))throw Refuse(403,"content-removal-not-permitted");
        var report=await db.Reports.AsNoTracking().SingleOrDefaultAsync(r=>r.Id==request.ReportId&&r.CaseId==caseId&&r.SubjectAccountId==subject.Value,token);
        if(report is null)throw Refuse(404,"content-not-available");
        if(keys.CurrentVersion is not{}version)throw Refuse(503,"evidence-not-configured");
        var prior=await db.Set<ContentRemoval>().AsNoTracking().SingleOrDefaultAsync(r=>r.Id==request.CommandId,token);
        if(prior is not null)
        {
            if(prior.CaseId!=caseId||prior.ReportId!=request.ReportId||prior.ActorAccountId!=actor||prior.Field!=request.Field
                ||prior.ModeId!=request.ModeId||prior.MessageId!=request.MessageId||prior.Target!=request.Target)throw Refuse(409,"content-command-reused");
            if(prior.SealedSnapshot is null||prior.EvidenceDisposedAt is not null)throw Refuse(409,"content-evidence-expired");
            Snapshot original;
            try{original=JsonSerializer.Deserialize<Snapshot>(Open(prior))
                ??throw Refuse(503,"evidence-not-configured");}
            catch(Exception error)when(error is System.Security.Cryptography.CryptographicException or KeyNotFoundException or JsonException or ArgumentException)
            {throw Refuse(503,"evidence-not-configured");}
            if(original.ExpectedSha256!=request.ExpectedSourceSha256||original.Reason!=request.Reason.Trim())throw Refuse(409,"content-command-reused");
            return new(prior.Id,caseId,prior.Field,prior.RemovedAt,true);
        }
        if(review.Status==CaseStatus.Closed||review.EvidencePurgedAt is not null)throw Refuse(409,"content-review-closed");
        MemberMode? mode=null;Message? message=null;Meetup? plan=null;ProfileAttributeValue? detail=null;MediaItem? photo=null;ConnectionRequest? connection=null;string? text;
        if(request.Field=="meetup-venue")
        {
            // Issue 586 (D444): a meet-up's place, only for a plan whose card is in this report's evidence.
            if(report.SubjectType is not(ReportSubject.Message or ReportSubject.Conversation))throw Refuse(409,"message-not-in-report");
            var carrier=await db.Messages.AsNoTracking().SingleOrDefaultAsync(m=>m.Id==request.MessageId&&m.SenderAccountId==subject.Value&&m.Kind==MessageKind.Meetup&&m.MeetupId!=null,token);
            if(carrier is null||carrier.DeletedAt!=null)throw Refuse(404,"content-not-available");
            plan=await db.Meetups.SingleOrDefaultAsync(m=>m.Id==carrier.MeetupId&&m.MessageId==carrier.Id&&m.ProposerAccountId==subject.Value,token);
            if(plan is null||plan.Venue.Length==0)throw Refuse(404,"content-not-available");
            await db.Entry(plan).ReloadAsync(token);
            var snapshots=await ReportEvidence.OpenAsync(db,keys,db.CaseEvidence.Where(e=>e.CaseId==caseId&&e.ReportId==request.ReportId),token);
            if(!snapshots.Any(e=>ContentRemovalPolicy.ReportContainsMessage(e.Kind,e.Snapshot??"",carrier.Id)))throw Refuse(409,"message-not-in-report");
            text=plan.Venue;
        }
        else if(request.Field=="message")
        {
            if(report.SubjectType is not(ReportSubject.Message or ReportSubject.Conversation))throw Refuse(409,"message-not-in-report");
            // PR 785 review: a Swoovr team reply in a bot chat (sent from the bot's side) is removable like any text.
            message=await db.Messages.SingleOrDefaultAsync(m=>m.Id==request.MessageId&&m.SenderAccountId==subject.Value&&(m.Kind==MessageKind.Text||m.Kind==MessageKind.StaffReply||m.Kind==MessageKind.Location||m.Kind==MessageKind.Meetup&&m.Body!=""),token);
            if(message is null||message.DeletedAt!=null||message.ModerationRemovedAt!=null)throw Refuse(404,"content-not-available");
            await db.Entry(message).ReloadAsync(token);
            var snapshots=await ReportEvidence.OpenAsync(db,keys,db.CaseEvidence.Where(e=>e.CaseId==caseId&&e.ReportId==request.ReportId),token);
            if(!snapshots.Any(e=>ContentRemovalPolicy.ReportContainsMessage(e.Kind,e.Snapshot??"",message.Id)))throw Refuse(409,"message-not-in-report");
            text=message.Body;
        }
        else if(request.Field=="request-introduction")
        {
            // D533 (issue 838): the introduction on the request this report is about, sent by the case's subject.
            if(report.SubjectType!=ReportSubject.Request||!Guid.TryParse(report.SubjectRef,out var reportedRequest)||reportedRequest.ToString("D")!=request.Target)
                throw Refuse(409,"request-not-in-report");
            connection=await db.ConnectionRequests.SingleOrDefaultAsync(r=>r.Id==reportedRequest&&r.FromAccountId==subject.Value,token);
            if(connection is null)throw Refuse(404,"content-not-available");
            await db.Entry(connection).ReloadAsync(token);
            text=connection.Introduction;
        }
        else
        {
            // D463 (PR 662 review): a reported photo's caption can be removed from that photo report too.
            var reportedPhoto=report.SubjectType is ReportSubject.Photo or ReportSubject.Voice&&request.Field=="photo-caption"&&Guid.TryParse(report.SubjectRef,out var reportedId)&&reportedId.ToString("D")==request.Target;
            if(report.SubjectType is not(ReportSubject.Profile or ReportSubject.Bot)&&!reportedPhoto||profile is null)throw Refuse(409,"profile-not-in-report");
            await db.Entry(profile).ReloadAsync(token);
            if(request.Field=="mode-about")
            {
                mode=await db.MemberModes.SingleOrDefaultAsync(m=>m.AccountId==subject.Value&&m.ModeId==request.ModeId,token);
                if(mode is null)throw Refuse(404,"content-not-available");
                await db.Entry(mode).ReloadAsync(token);text=mode.About;
            }
            // D463 (#448): one free-text profile detail, while the member still has that text.
            else if(request.Field=="profile-detail")
            {
                detail=await db.ProfileAttributeValues.SingleOrDefaultAsync(v=>v.AccountId==subject.Value&&v.AttributeId==request.Target,token);
                if(detail is null)throw Refuse(404,"content-not-available");
                await db.Entry(detail).ReloadAsync(token);
                // D473: a restricted detail's text is sealed; staff opened it with a recorded reason to get its source hash.
                var json=detail.SealedValue is null?detail.Value:new Swoovr.Api.Profiles.RestrictedDetails(false,identityKeys.Encryption).Open(detail);
                text=json is null?null:ProfileAttributes.TextOf(json);
            }
            // D463 (#569): one photo's caption.
            else if(request.Field=="photo-caption")
            {
                var photoId=Guid.Parse(request.Target!);
                photo=await db.MediaItems.SingleOrDefaultAsync(i=>i.Id==photoId&&i.AccountId==subject.Value&&i.RemovedAt==null,token);
                if(photo is null)throw Refuse(404,"content-not-available");
                await db.Entry(photo).ReloadAsync(token);text=photo.Caption;
            }
            else text=request.Field=="picture-text"?profile.PictureText:profile.About;
        }
        if(string.IsNullOrEmpty(text)||!ContentRemovalPolicy.SameSource(text,request.ExpectedSourceSha256))throw Refuse(409,"content-source-changed");
        // Recapture every applicable live obligation before source loss. Failure leaves the source intact.
        await evidence.PreserveBeforeDeletionAsync(subject.Value,now,token);
        var originalJson=JsonSerializer.Serialize(new Snapshot(text,request.Reason.Trim(),request.ExpectedSourceSha256));
        var sealedSnapshot=EvidenceSeal.Seal(version,keys.Encryption[version],originalJson);
        await using var transaction=await db.Database.BeginTransactionAsync(token);
        var removal=new ContentRemoval{Id=request.CommandId,CaseId=caseId,ReportId=request.ReportId,SubjectAccountId=subject.Value,ActorAccountId=actor,
            Field=request.Field,ModeId=request.ModeId,MessageId=request.MessageId,Target=request.Target,RemovedAt=now,SealedSnapshot=sealedSnapshot,SnapshotHash=EvidenceSeal.Hash(originalJson)};
        db.Set<ContentRemoval>().Add(removal);
        ModerationTransparencyMetadata metadata;
        try{metadata=await ModerationTransparencyRecorder.ChoiceAsync(db,caseId,request.Reporting,token);}
        catch(ArgumentException){throw Refuse(400,"invalid-reporting-metadata");}
        await reporting.StageContentRemovalAsync(removal,now,metadata,token);
        if(plan is not null)
        {
            // CONFIRMED (owner, 28 November 2026): a plan without a place can't happen, so an open one is called off.
            plan.Venue="";
            if(plan.Status is MeetupStatus.Pending or MeetupStatus.Accepted)(plan.Status,plan.AnsweredAt,plan.AnsweredBy)=(MeetupStatus.Cancelled,now,null);
        }
        else if(message is not null){message.Body="";message.ModerationRemovedAt=now;message.ModerationRemovalId=request.CommandId;}
        else if(connection is not null)connection.Introduction=null;
        else if(mode is not null){mode.About=null;mode.ShareCoreAbout=false;mode.UpdatedAt=now;}
        // D463: the removed detail is gone from every mode (the member can write a new one, screened again); a caption is cleared.
        else if(detail is not null)db.ProfileAttributeValues.Remove(detail);
        else if(photo is not null)(photo.Caption,photo.CaptionRevision)=(null,null);
        else if(request.Field=="picture-text")profile!.PictureText=null;
        else profile!.About=null;
        db.CaseEvidence.Add(new(){Id=Guid.NewGuid(),CaseId=caseId,ReportId=request.ReportId,Kind="content-removal",MediaIds=[],CapturedAt=now,
            Snapshot=JsonSerializer.Serialize(new{removalId=request.CommandId,field=request.Field,modeId=request.ModeId,messageId=request.MessageId,target=request.Target})});
        var notice=new MemberNotice{Id=Guid.NewGuid(),AccountId=subject.Value,Kind=NoticeKind.ContentRemoved,CreatedAt=now};
        db.MemberNotices.Add(notice);
        db.Notifications.Add(new(){Id=Guid.NewGuid(),AccountId=subject.Value,Kind=NotificationKind.Account,SubjectId=notice.Id,CreatedAt=now,UpdatedAt=now});
        review.UpdatedAt=now;
        Audit.Record(db,now,actor,"account","content.removed","content-removal",request.CommandId.ToString(),request.Field);
        await db.SaveChangesAsync(token);
        if(message is null&&plan is null&&connection is null)await Swoovr.Api.Profiles.ProfilePrivacy.CaptureAsync(db,subject.Value,now,ProfileChangeOrigin.Staff,token);
        // Original removal/evidence/notice sources are saved under the existing state/barrier/case authority.
        await ReportOutcomeCapture.InTransactionAsync(db,caseId,now,token);
        await transaction.CommitAsync(token);
        return new(request.CommandId,caseId,request.Field,now,false);
    }
    private string Open(ContentRemoval removal)
    {
        if(removal.SealedSnapshot is null)throw Refuse(404,"content-evidence-expired");
        var json=EvidenceSeal.Open(keys.Encryption,removal.SealedSnapshot);
        if(!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(EvidenceSeal.Hash(json),removal.SnapshotHash))throw Refuse(503,"evidence-not-configured");
        return json;
    }
    private async Task<Guid> SubjectAsync(Guid id,CancellationToken token)=>await db.ModerationCases.Where(c=>c.Id==id).Select(c=>(Guid?)c.SubjectAccountId).SingleOrDefaultAsync(token)??throw Refuse(404,"content-not-available");
    private async Task<ModerationCase> AuthorizeReadAsync(Guid actor,Guid id,Guid subject,CancellationToken token)
    {
        var review=await db.ModerationCases.AsNoTracking().SingleOrDefaultAsync(c=>c.Id==id&&c.SubjectAccountId==subject,token)??throw Refuse(404,"content-not-available");
        var staff=await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a=>a.Id==actor&&a.Realm==AccountRealm.Staff&&a.Status==AccountStatus.Active,token);
        var role=staff?.IsRootAdmin==true||await db.RoleGrants.AnyAsync(g=>g.AccountId==actor&&g.Role==AccountRole.Admin,token)?AccountRole.Admin:await db.RoleGrants.AnyAsync(g=>g.AccountId==actor&&g.Role==AccountRole.TrustSafety,token)?AccountRole.TrustSafety:await db.RoleGrants.AnyAsync(g=>g.AccountId==actor&&g.Role==AccountRole.Support,token)?AccountRole.Support:AccountRole.Unknown;
        var affiliated=await db.MemberProfiles.AnyAsync(p=>p.AccountId==subject&&p.Employee,token);
        if(staff is null||!ContentRemovalPolicy.Allows(role,review.Queue,affiliated,await StaffAccessEndpoints.ExcludedAsync(db,actor,await SafetyRetention.CaseAccountsAsync(db,id,token),token)))throw Refuse(403,"content-removal-not-permitted");
        return review;
    }
    public async Task<IReadOnlyList<ContentRemovalSource>> SourcesAsync(Guid actor,Guid id,CancellationToken token)
    {
        var subject=await SubjectAsync(id,token);await using var owner=await AccountLifecycleLease.AcquireAsync(db,subject,token);
        await using var barrier=await PreservationLease.ExclusiveAsync(db,token);await using var mutex=await PreservationLease.CaseAsync(db,id,token);
        var review=await AuthorizeReadAsync(actor,id,subject,token);if(review.Status==CaseStatus.Closed||review.EvidencePurgedAt!=null)return [];
        var result=new List<ContentRemovalSource>();
        foreach(var report in await db.Reports.AsNoTracking().Where(r=>r.CaseId==id&&r.SubjectAccountId==subject).OrderByDescending(r=>r.CreatedAt).Take(20).ToListAsync(token))
        {
            void Add(string field,string? mode,Guid? message,string? value,string? target=null,string? label=null){if(!string.IsNullOrEmpty(value)&&result.Count<50)result.Add(new(report.Id,field,mode,message,value,ContentRemovalPolicy.Hash(value),target,label));}
            if(report.SubjectType is ReportSubject.Profile or ReportSubject.Bot)
            {
                Add("about",null,null,await db.MemberProfiles.Where(p=>p.AccountId==subject).Select(p=>p.About).SingleOrDefaultAsync(token));
                Add("picture-text",null,null,await db.MemberProfiles.Where(p=>p.AccountId==subject).Select(p=>p.PictureText).SingleOrDefaultAsync(token));
                foreach(var mode in await db.MemberModes.AsNoTracking().Where(m=>m.AccountId==subject).OrderBy(m=>m.ModeId).ToListAsync(token))Add("mode-about",mode.ModeId,null,mode.About);
                // D463: free-text details and photo captions (catalogue order; newest photos first).
                var texts=ProfileAttributes.All.Where(a=>a.Kind==AttributeKind.Text).Select(a=>a.Id).ToList();
                foreach(var v in (await db.ProfileAttributeValues.AsNoTracking().Where(v=>v.AccountId==subject&&texts.Contains(v.AttributeId)).ToListAsync(token)).OrderBy(v=>texts.IndexOf(v.AttributeId)))
                    // D473: a restricted detail is listed without its text or hash; staff open it with a recorded reason.
                    if(v.SealedValue is not null){if(result.Count<50)result.Add(new(report.Id,"profile-detail",null,null,"","",v.AttributeId,ProfileAttributes.Find(v.AttributeId)!.Label,true));}
                    else Add("profile-detail",null,null,ProfileAttributes.TextOf(v.Value),v.AttributeId,ProfileAttributes.Find(v.AttributeId)!.Label);
                foreach(var c in await db.MediaItems.AsNoTracking().Where(i=>i.AccountId==subject&&i.RemovedAt==null&&i.Caption!=null).OrderByDescending(i=>i.CreatedAt).Select(i=>new{i.Id,i.Caption}).Take(20).ToListAsync(token))
                    Add("photo-caption",null,null,c.Caption,c.Id.ToString("D"),"Photo caption");
            }
            // D463 (PR 662 review): a photo report offers that photo's caption.
            // D525: a voice report offers that clip's written introduction the same way.
            else if(report.SubjectType is ReportSubject.Photo or ReportSubject.Voice&&Guid.TryParse(report.SubjectRef,out var photoRef))
                Add("photo-caption",null,null,await db.MediaItems.Where(i=>i.Id==photoRef&&i.AccountId==subject&&i.RemovedAt==null).Select(i=>i.Caption).SingleOrDefaultAsync(token),photoRef.ToString("D"),
                    report.SubjectType==ReportSubject.Voice?"Voice introduction text":"Photo caption");
            // D533 (issue 838): a request report offers that request's introduction, when the subject sent it.
            else if(report.SubjectType==ReportSubject.Request&&Guid.TryParse(report.SubjectRef,out var requestRef))
                Add("request-introduction",null,null,await db.ConnectionRequests.Where(r=>r.Id==requestRef&&r.FromAccountId==subject).Select(r=>r.Introduction).SingleOrDefaultAsync(token),requestRef.ToString("D"),"Request introduction");
            else if(report.SubjectType is ReportSubject.Message or ReportSubject.Conversation)
            {
                var snapshots=await ReportEvidence.OpenAsync(db,keys,db.CaseEvidence.Where(e=>e.CaseId==id&&e.ReportId==report.Id&&(e.Kind=="message"||e.Kind=="conversation")),token);
                var reportedIds=new HashSet<Guid>();
                foreach(var snapshot in snapshots)
                    try
                    {
                        using var parsed=JsonDocument.Parse(snapshot.Snapshot??"{}");
                        if(parsed.RootElement.ValueKind==JsonValueKind.Object&&parsed.RootElement.TryGetProperty("messages",out var rows)&&rows.ValueKind==JsonValueKind.Array)
                            foreach(var row in rows.EnumerateArray().Take(100))
                                if(row.ValueKind==JsonValueKind.Object&&row.TryGetProperty("id",out var value)&&value.ValueKind==JsonValueKind.String&&value.TryGetGuid(out var messageId))reportedIds.Add(messageId);
                    }
                    catch(JsonException){ }
                foreach(var message in await db.Messages.AsNoTracking().Where(m=>m.SenderAccountId==subject&&reportedIds.Contains(m.Id)&&(m.Kind==MessageKind.Text||m.Kind==MessageKind.StaffReply||m.Kind==MessageKind.Location||m.Kind==MessageKind.Meetup&&m.Body!="")&&m.DeletedAt==null&&m.ModerationRemovedAt==null).OrderByDescending(m=>m.SentAt).ToListAsync(token))
                    if(snapshots.Any(e=>ContentRemovalPolicy.ReportContainsMessage(e.Kind,e.Snapshot??"",message.Id)))Add("message",null,message.Id,message.Body);
                // Issue 586 (D444): the place of each of their meet-ups whose card is in the report.
                var places=await (from m in db.Messages.AsNoTracking()
                                  join p in db.Meetups.AsNoTracking() on m.MeetupId equals p.Id
                                  where m.SenderAccountId==subject&&reportedIds.Contains(m.Id)&&m.Kind==MessageKind.Meetup&&m.DeletedAt==null&&p.ProposerAccountId==subject&&p.Venue!=""
                                  orderby m.SentAt descending
                                  select new{m.Id,p.Venue}).ToListAsync(token);
                foreach(var place in places)
                    if(snapshots.Any(e=>ContentRemovalPolicy.ReportContainsMessage(e.Kind,e.Snapshot??"",place.Id)))Add("meetup-venue",null,place.Id,place.Venue);
            }
        }
        return result;
    }
    public async Task<ContentRemovalEvidence> EvidenceAsync(Guid actor,Guid id,Guid removalId,CancellationToken token)
    {
        var subject=await SubjectAsync(id,token);await using var owner=await AccountLifecycleLease.AcquireAsync(db,subject,token);
        await using var barrier=await PreservationLease.ExclusiveAsync(db,token);await using var mutex=await PreservationLease.CaseAsync(db,id,token);
        var review=await AuthorizeReadAsync(actor,id,subject,token);
        var row=await db.Set<ContentRemoval>().AsNoTracking().SingleOrDefaultAsync(r=>r.Id==removalId&&r.CaseId==id,token);
        if(row is null||row.SealedSnapshot is null||row.EvidenceDisposedAt!=null||review.EvidencePurgedAt!=null)throw Refuse(404,"content-evidence-expired");
        // D473 (PR 706 review): a removed restricted detail keeps its restriction in the evidence. Reading it needs the same
        // role (Trust & Safety, Legal or Admin) and live restricted-details-open grant as opening it on the account, and
        // the read is recorded like that opening (ids only).
        if(row.Field=="profile-detail"&&ProfileAttributes.Find(row.Target??"")?.Restricted==true)
        {
            var staffAccount=await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a=>a.Id==actor,token);
            var roles=await db.RoleGrants.Where(g=>g.AccountId==actor).Select(g=>g.Role).ToListAsync(token);
            if(staffAccount?.IsRootAdmin==true)roles.Add(AccountRole.Admin);
            if(!StaffAccessPolicy.MayOpenRestrictedDetails(roles.Contains))throw Refuse(403,"content-removal-not-permitted");
            var now=clock.GetUtcNow();
            if(await StaffAccessEndpoints.GrantAsync(db,actor,StaffAccessPolicy.RestrictedDetailsOpen,now,token) is not { } grant)throw Refuse(403,"elevated-access-required");
            db.IdentityAccesses.Add(new IdentityAccess{AccountId=subject,ActorAccountId=actor,Purpose=grant.Purpose,ReasonCode="restricted-details",At=now});
            Audit.Record(db,now,actor,"account","restricted-details.opened","content-removal",row.Id.ToString());
            await db.SaveChangesAsync(token);
        }
        try
        {
            var snapshot=JsonSerializer.Deserialize<Snapshot>(Open(row))??throw Refuse(503,"evidence-not-configured");
            return new(row.Id,id,row.Field,row.ModeId,row.MessageId,row.RemovedAt,snapshot.Text,snapshot.Reason);
        }
        catch(Exception error)when(error is System.Security.Cryptography.CryptographicException or KeyNotFoundException or JsonException or ArgumentException){throw Refuse(503,"evidence-not-configured");}
    }

}
