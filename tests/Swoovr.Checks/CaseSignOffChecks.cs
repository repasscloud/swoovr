using Swoovr.Domain;

/// <summary>
/// Q207 (D522, #743): decisions on cases about staff are proposed and signed off by an admin and the Trust and Safety Leader,
/// neither of them the proposer and never one person twice (except when no other admin can approve, Q218.2 A). Q218.1 A: at
/// most two leaders, the owner and one named deputy, and either signs off when the other proposed or is conflicted.
/// </summary>
static class CaseSignOffChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Case sign-off check failed: " + what); checks++; }
        var (proposer, admin, leader, other) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        CaseSignOff Fresh() => new() { Id = Guid.NewGuid(), ProposedBy = proposer, State = CaseSignOffState.Proposed, Action = "warn" };

        // When sign-off applies: only a subject who is staff (the Admin queue also holds serious incidents about members).
        Expect(CaseSignOffPolicy.Required(true), "staff subject needs sign-off");
        Expect(!CaseSignOffPolicy.Required(false), "member case doesn't, whatever the queue");

        // The proposer never approves or rejects, even as admin and leader.
        var o = Fresh();
        Expect(CaseSignOffPolicy.Approve(o, proposer, true, true, true).Refusal == SignOffRefusal.OwnProposal, "proposer can't approve");
        Expect(CaseSignOffPolicy.Reject(o, proposer, true, true) == SignOffRefusal.OwnProposal, "proposer can't reject");

        // An admin gives the admin part; the leader then gives the leader part; complete.
        var (r, a, l) = CaseSignOffPolicy.Approve(o, admin, true, false, false);
        Expect(r == SignOffRefusal.None && a && !l, "admin approves as admin");
        o.AdminApprovedBy = admin;
        Expect(!CaseSignOffPolicy.Complete(o), "one approval isn't enough");
        Expect(CaseSignOffPolicy.Approve(o, admin, true, false, false).Refusal == SignOffRefusal.AlreadyApproved, "admin can't approve twice");
        Expect(CaseSignOffPolicy.Approve(o, other, true, false, false).Refusal == SignOffRefusal.NotEligible, "a second admin has nothing to give");
        (r, a, l) = CaseSignOffPolicy.Approve(o, leader, true, true, false);
        Expect(r == SignOffRefusal.None && !a && l, "leader approves as leader");
        o.LeaderApprovedBy = leader;
        Expect(CaseSignOffPolicy.Complete(o), "admin + leader completes");

        // Leader first: they give only the leader part while another admin exists; the admin part needs someone else.
        o = Fresh();
        (r, a, l) = CaseSignOffPolicy.Approve(o, leader, true, true, false);
        Expect(r == SignOffRefusal.None && !a && l, "leader first gives only the leader part");
        o.LeaderApprovedBy = leader;
        Expect(CaseSignOffPolicy.Approve(o, leader, true, true, false).Refusal == SignOffRefusal.AlreadyApproved, "leader can't add the admin part too");
        Expect(CaseSignOffPolicy.Approve(o, leader, true, true, true).Refusal == SignOffRefusal.AlreadyApproved, "not even later, once alone");
        (r, a, l) = CaseSignOffPolicy.Approve(o, admin, true, false, false);
        Expect(r == SignOffRefusal.None && a && !l, "then an admin completes it");

        // DEFAULT (D522): with no other eligible admin, the leader gives both parts at once.
        o = Fresh();
        (r, a, l) = CaseSignOffPolicy.Approve(o, leader, true, true, true);
        Expect(r == SignOffRefusal.None && a && l, "leader alone gives both parts");

        // The admin who approved can't come back as leader.
        o = Fresh(); o.AdminApprovedBy = leader;
        Expect(CaseSignOffPolicy.Approve(o, leader, true, true, false).Refusal == SignOffRefusal.AlreadyApproved, "one person never gives both parts in turn");

        // Non-admins can't approve or reject; decided proposals are closed.
        o = Fresh();
        Expect(CaseSignOffPolicy.Approve(o, other, false, false, false).Refusal == SignOffRefusal.NotEligible, "support can't approve");
        Expect(CaseSignOffPolicy.Reject(o, other, false, false) == SignOffRefusal.NotEligible, "support can't reject");
        Expect(CaseSignOffPolicy.Reject(o, admin, true, false) == SignOffRefusal.None, "an admin rejects");
        o.State = CaseSignOffState.Rejected;
        Expect(CaseSignOffPolicy.Approve(o, leader, true, true, false).Refusal == SignOffRefusal.NotPending, "rejected stays rejected");
        Expect(CaseSignOffPolicy.Reject(o, admin, true, false) == SignOffRefusal.NotPending, "can't reject twice");
        o.State = CaseSignOffState.Approved;
        Expect(CaseSignOffPolicy.Approve(o, admin, true, false, false).Refusal == SignOffRefusal.NotPending, "applied stays applied");

        // Q218.1 A (owner, 6 December 2026): the owner and one named deputy hold leader; either signs off when the other proposed.
        Expect(CaseSignOffPolicy.MaxLeaders == 2 && CaseSignOffPolicy.CanAppointLeader(0) && CaseSignOffPolicy.CanAppointLeader(1) && !CaseSignOffPolicy.CanAppointLeader(2),
            "at most two leaders: the owner and one deputy");
        var deputy = Guid.NewGuid();
        var byLeader = new CaseSignOff { Id = Guid.NewGuid(), ProposedBy = leader, State = CaseSignOffState.Proposed, Action = "warn" };
        Expect(CaseSignOffPolicy.Approve(byLeader, leader, true, true, true).Refusal == SignOffRefusal.OwnProposal, "the proposing leader can't approve");
        (r, a, l) = CaseSignOffPolicy.Approve(byLeader, deputy, true, true, false);
        Expect(r == SignOffRefusal.None && !a && l, "the deputy gives the leader part when the other leader proposed");
        byLeader.LeaderApprovedBy = deputy;
        (r, a, l) = CaseSignOffPolicy.Approve(byLeader, admin, true, false, false);
        Expect(r == SignOffRefusal.None && a && !l && (byLeader.AdminApprovedBy = admin) == admin && CaseSignOffPolicy.Complete(byLeader), "another admin completes it");
        // Q218.2 A: the deputy as the only other admin gives both parts at once (audited admin+leader).
        var alone = new CaseSignOff { Id = Guid.NewGuid(), ProposedBy = leader, State = CaseSignOffState.Proposed, Action = "warn" };
        (r, a, l) = CaseSignOffPolicy.Approve(alone, deputy, true, true, true);
        Expect(r == SignOffRefusal.None && a && l, "the deputy gives both when no other admin can");
        Console.WriteLine($"Case sign-off checks passed ({checks}).");
    }
}
