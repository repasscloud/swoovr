using System.Globalization;
using Swoovr.Contracts;
namespace Swoovr.Client;
public static class MeetingSafetyText
{
    public const string Disclaimer="Meeting safety is voluntary and available to all members, including Free. It does not guarantee physical safety. Swoovr does not monitor emergencies or dispatch responders. Alerts may fail or arrive late; agree with your trusted contact about what to do.";
    public const string Composer="Opening the SMS composer does not confirm that a message was sent or delivered.";
    public static string Problem(string? code)=>code switch
    {
        "meeting-safety-check-in-not-due"=>"This check-in is not due yet. You can extend it or mark home safe.",
        "trusted-contact-limit"=>"You can keep up to three active trusted contacts.",
        "trusted-contact-invitation-unavailable"=>"An invitation cannot be sent now. Ask your contact directly and try later; do not repeatedly invite someone who has declined.",
        "trusted-contact-confirmation-required"=>"Choose one to three contacts who have confirmed consent.",
        "invalid-meeting-safety-plan" or "invalid-meeting-safety-check-in"=>"Check the meeting times, time zone and confirmed contacts. End after now; additional check-ins must fall within the meeting.",
        "invalid-trusted-contact"=>"Enter a name and a valid email address or international mobile number beginning with +.",
        "meeting-safety-sms-unavailable"=>"SMS is not configured here. Use email for now.",
        _=>"Meeting safety could not complete this action. Check your connection and try again. Do not rely on an unconfirmed alert."
    };
    public static string Status(string value)=>value switch{"home_safe"=>"Member marked home safe","missed_check_in"=>"Missed / unconfirmed check-in","help_requested"=>"Help requested","check_in_due"=>"Check-in due","ended"=>"Monitoring ended; safety was not asserted","cancelled"=>"Cancelled","revoked"=>"Monitoring revoked","expired"=>"Monitoring expired",_=>value};
    public static string Delivery(string value)=>value switch{"rate-limited"=>"Not sent: send limit reached; contact directly",
        "accepted" or "local-sink-accepted" or "simulated"=>"Provider accepted; delivery unconfirmed","unknown"=>"Provider acceptance unknown; not automatically retried","retry"=>"Known unsuccessful attempt; retry pending","rejected" or "failed"=>"Notification failed","centre-recorded"=>"App notification recorded; device delivery unconfirmed","suppressed"=>"No longer eligible to send",_=>value};
    public static string Time(DateTimeOffset value,string zone)
    {try{return TimeZoneInfo.ConvertTime(value,TimeZoneInfo.FindSystemTimeZoneById(zone)).ToString("d MMM yyyy HH:mm zzz",CultureInfo.InvariantCulture)+" ("+zone+")";}catch(TimeZoneNotFoundException){return value.ToString("u")+" UTC";}catch(InvalidTimeZoneException){return value.ToString("u")+" UTC";}}
    /// <summary>D488 (DEFAULT, issue 711): a new session's start, final check-in and public place, filled in from an
    /// accepted meet-up still ahead, as datetime-local values in the member's zone. A meet-up without a length gets the
    /// form's usual two hours; a place staff removed is left blank. Null (keep the usual defaults) for anything else.</summary>
    public static MeetupPrefill? Prefill(MeetupView? meetup,string zone,DateTimeOffset now)
    {
        if(meetup is not{State:"accepted"}||meetup.StartsAt<=now||TooFarAhead(meetup,now))return null;
        TimeZoneInfo target;try{target=TimeZoneInfo.FindSystemTimeZoneById(zone);}catch(TimeZoneNotFoundException){return null;}catch(InvalidTimeZoneException){return null;}
        string Local(DateTimeOffset value)=>TimeZoneInfo.ConvertTime(value,target).ToString("yyyy-MM-dd'T'HH:mm",CultureInfo.InvariantCulture);
        // D491 (issue 712): a Swoovr place fills in its name and full address.
        var where=MeetupText.Where(meetup);
        var place=meetup.Venue==RemovedVenue?"":where.Length>PlaceMax?where[..PlaceMax]:where;
        var ends=meetup.StartsAt.AddMinutes(meetup.DurationMinutes??DefaultMinutes);
        return new(Local(meetup.StartsAt),Local(ends),place,zone,meetup.StartsAt.ToUniversalTime(),ends.ToUniversalTime());
    }
    /// <summary>PR 730 review: an accepted meet-up further ahead than a safety session may start
    /// (<see cref="MeetingSafetyLimits.StartDaysAhead"/> days) fills nothing in; the member is asked to come back nearer the day.</summary>
    public static bool TooFarAhead(MeetupView? meetup,DateTimeOffset now)=>meetup is{State:"accepted"}&&meetup.StartsAt>now.AddDays(MeetingSafetyLimits.StartDaysAhead);
    public static string TooFarText=>$"Your meet-up is more than {MeetingSafetyLimits.StartDaysAhead} days away. Come back closer to the day to set up a safety check.";
    /// <summary>PR 730 review: a prefilled field the member left unchanged keeps the meet-up's exact instant, so a local
    /// time that occurs twice (a daylight-saving change) still means the right one. Any other value goes through
    /// <see cref="TryUtc(string,string,out DateTimeOffset)"/>. Each field resolves only against its own original (PR 730
    /// review round 2): across a rollback, start and end can share the same local text yet be an hour apart. An optional
    /// check-in is added from the end value, so it resolves against the end.</summary>
    public static bool TryUtc(string local,string zone,MeetupPrefill? fill,PrefillField field,out DateTimeOffset utc)
    {
        if(fill is not null&&fill.Zone==zone)
        {
            var (text,instant)=field==PrefillField.Start?(fill.Start,fill.StartsAt):(fill.End,fill.EndsAt);
            if(local==text){utc=instant;return true;}
        }
        return TryUtc(local,zone,out utc);
    }
    public const int DefaultMinutes=120,PlaceMax=160;
    /// <summary>The place text a meet-up shows once staff removed it (ContentRemovalPolicy.RemovedVenue, issue 586).</summary>
    public const string RemovedVenue="Removed by Swoovr.";
    public static bool TryUtc(string local,string zone,out DateTimeOffset utc)
    {
        utc=default;if(!DateTime.TryParse(local,CultureInfo.InvariantCulture,DateTimeStyles.None,out var time))return false;
        time=DateTime.SpecifyKind(time,DateTimeKind.Unspecified);
        try{var target=TimeZoneInfo.FindSystemTimeZoneById(zone);if(target.IsInvalidTime(time)||target.IsAmbiguousTime(time))return false;utc=new(TimeZoneInfo.ConvertTimeToUtc(time,target));return true;}
        catch(TimeZoneNotFoundException){return false;}catch(InvalidTimeZoneException){return false;}
    }
}
/// <summary>D488 (issue 711): datetime-local start and final check-in, and the public venue / area, for a new session.
/// Zone, StartsAt and EndsAt keep the exact instants behind Start and End (PR 730 review: repeated daylight-saving hours).</summary>
public sealed record MeetupPrefill(string Start,string End,string Place,string Zone,DateTimeOffset StartsAt,DateTimeOffset EndsAt);
/// <summary>Which form field a value came from, so a prefilled value resolves only to that field's own instant.</summary>
public enum PrefillField{Start,End,CheckIn}
