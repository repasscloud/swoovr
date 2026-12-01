using Swoovr.Domain;

/// <summary>D510 (#768), pure: who may act on a handoff, when its question is erased, and that reading one is logged as sensitive access.</summary>
static class BotHandoffChecks
{
    public static void Run()
    {
        var count = 0;
        void Check(string name, bool condition) { if (!condition) throw new Exception($"Bot handoffs: {name}"); count++; }
        Guid staff = Guid.NewGuid(), other = Guid.NewGuid();
        var open = new BotHandoff { Status = BotHandoffStatus.Assigned, AssigneeId = other, Revision = 3 };
        Check("nothing to act on", BotHandoffPolicy.CanAct(null, 1, staff, false, false) == BotHandoffRefusal.NotFound);
        Check("a stale revision is refused", BotHandoffPolicy.CanAct(open, 2, staff, false, false) == BotHandoffRefusal.Stale);
        Check("someone else's item needs its assignee", BotHandoffPolicy.CanAct(open, 3, staff, false, true) == BotHandoffRefusal.NotAssignee);
        Check("an Admin may act on anyone's item", BotHandoffPolicy.CanAct(open, 3, staff, true, true) == BotHandoffRefusal.None);
        Check("a closed item can't change", BotHandoffPolicy.CanAct(new BotHandoff { Status = BotHandoffStatus.Resolved, Revision = 3 }, 3, staff, true, false) == BotHandoffRefusal.Closed);
        var now = DateTimeOffset.UtcNow;
        Check("the question stays while open", !BotHandoffPolicy.EraseDue(new BotHandoff { Status = BotHandoffStatus.Pending, Question = "q", CreatedAt = now.AddYears(-1) }, now));
        Check("the question stays for 90 days after closing", !BotHandoffPolicy.EraseDue(new BotHandoff { Status = BotHandoffStatus.Resolved, Question = "q", ClosedAt = now.AddDays(-89) }, now));
        Check("then it is erased", BotHandoffPolicy.EraseDue(new BotHandoff { Status = BotHandoffStatus.Cancelled, Question = "q", ClosedAt = now.AddDays(-91) }, now));
        var id = Guid.NewGuid();
        Check("reading one is a sensitive view", StaffAccessPolicy.Classify("GET", $"/api/admin/bot-handoffs/{id}", 200) is ("bot-handoff", var rid, "view") && rid == id.ToString());
        Check("the list is a sensitive query", StaffAccessPolicy.Classify("GET", "/api/admin/bot-handoffs", 200) is ("bot-handoff", null, "query"));
        Check("a reply is a sensitive change", StaffAccessPolicy.Classify("POST", $"/api/admin/bot-handoffs/{id}/reply", 200) is ("bot-handoff", _, "change"));
        Check("the waiting card is a valid card", BotCardPolicy.Valid(BotCopy.PendingCard()));
        Console.WriteLine($"PASS: bot handoffs ({count} checks).");
    }
}
