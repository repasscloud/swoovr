using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Swoovr.Domain;

/// <summary>Immutable restricted evidence: metadata only outside the existing versioned EvidenceSeal envelope.</summary>
public sealed class ContentRemoval
{
    public Guid Id {get;set;}
    public Guid CaseId {get;set;}
    public Guid ReportId {get;set;}
    public Guid SubjectAccountId {get;set;}
    public Guid ActorAccountId {get;set;}
    public string Field {get;set;}="";
    public string? ModeId {get;set;}
    public Guid? MessageId {get;set;}
    /// <summary>D463: what a profile-detail (the detail id) or photo-caption (the photo id) removal names; null otherwise.</summary>
    public string? Target {get;set;}
    public DateTimeOffset RemovedAt {get;set;}
    /// <summary>Cleared only by guarded case-content disposal; minimal decision metadata has its separate clock.</summary>
    public byte[]? SealedSnapshot {get;set;}
    public byte[] SnapshotHash {get;set;}=[];
    public DateTimeOffset? EvidenceDisposedAt {get;set;}
}

public static class ContentRemovalPolicy
{
    public const int ReasonMax=1000;
    /// <summary>Issue 586 (D444): what both members see in place of a meet-up's removed place.</summary>
    public const string RemovedVenue="Removed by Swoovr.";
    public static string Hash(string source)=>Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
    public static bool SameSource(string source,string? expected)
    {
        if(expected is not{Length:64})return false;
        try{return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(Hash(source)),Convert.FromHexString(expected));}
        catch(FormatException){return false;}
    }
    public static bool ValidTarget(string field,string? mode,Guid? message,string? target=null)=>(target is null||field is "profile-detail" or "photo-caption" or "request-introduction")&&field switch
    {
        "about"=>mode is null&&message is null,
        // D463 (#448): one free-text profile detail, named by its catalogue id.
        "profile-detail"=>mode is null&&message is null&&ProfileAttributes.Find(target) is{Kind:AttributeKind.Text},
        // D463 (#569): one photo's caption, named by the photo.
        "photo-caption"=>mode is null&&message is null&&Guid.TryParse(target,out var photo)&&photo!=Guid.Empty&&target==photo.ToString("D"),
        // Issue 389 (D382): the text picture.
        "picture-text"=>mode is null&&message is null,
        "mode-about"=>mode is not null&&ConnectionModeIds.All.Contains(mode)&&message is null,
        "message"=>mode is null&&message is{}id&&id!=Guid.Empty,
        // Issue 586 (D444): a meet-up's place, named by the message that carries the meet-up card.
        "meetup-venue"=>mode is null&&message is{}plan&&plan!=Guid.Empty,
        // D533 (issue 838): a connection request's introduction, named by the request.
        "request-introduction"=>mode is null&&message is null&&Guid.TryParse(target,out var request)&&request!=Guid.Empty&&target==request.ToString("D"),
        _=>false,
    };
    // DEFAULT under D133: ordinary support queue/non-affiliated content; admins also handle admin/affiliated cases.
    public static bool Allows(AccountRole role,CaseQueue queue,bool affiliated,bool conflicted)=>!conflicted
        &&(role==AccountRole.Admin||role is AccountRole.Support or AccountRole.TrustSafety&&queue==CaseQueue.Support&&!affiliated);
    public static bool ReportContainsMessage(string kind,string snapshot,Guid message)
    {
        if(kind is not("message" or "conversation"))return false;
        try
        {
            using var doc=JsonDocument.Parse(snapshot);
            return doc.RootElement.ValueKind==JsonValueKind.Object&&doc.RootElement.TryGetProperty("messages",out var rows)
                &&rows.ValueKind==JsonValueKind.Array&&rows.EnumerateArray().Any(row=>row.ValueKind==JsonValueKind.Object
                    &&row.TryGetProperty("id",out var id)&&id.ValueKind==JsonValueKind.String&&id.TryGetGuid(out var parsed)&&parsed==message);
        }
        catch(JsonException){return false;}
    }
}
