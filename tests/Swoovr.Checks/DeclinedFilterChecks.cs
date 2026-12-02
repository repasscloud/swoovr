using Swoovr.Domain;

/// <summary>
/// D536 (DEFAULT, #834): Hide people I've declined. Off by default; only the viewer's own declines of requests sent to them;
/// never anything about who declined the viewer; this mode only; withdrawn, cancelled, ended and disconnected never hide; a
/// pending or accepted request between the two in this mode brings them back; a purged record has no effect.
/// </summary>
static class DeclinedFilterChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Declined filter check failed: " + what); checks++; }
        Guid viewer = Guid.NewGuid(), person = Guid.NewGuid(), other = Guid.NewGuid();
        ConnectionRequest R(Guid from, Guid to, ConnectionRequestStatus status, string mode = ConnectionModeIds.Friends) =>
            new() { Id = Guid.NewGuid(), FromAccountId = from, ToAccountId = to, ModeId = mode, Status = status };
        bool Hides(bool on, params ConnectionRequest[] requests) => DeclinedFilterPolicy.Hides(on, viewer, person, ConnectionModeIds.Friends, requests);

        var declinedByViewer = R(person, viewer, ConnectionRequestStatus.Declined);
        Expect(!new ModeFilter().HideDeclined, "off by default");
        Expect(!Hides(false, declinedByViewer), "off: nobody is hidden");
        Expect(Hides(true, declinedByViewer), "on: a request the viewer declined hides its sender");
        // Directionality: the viewer's own request that the person declined never hides them (it would reveal the decline).
        Expect(!Hides(true, R(viewer, person, ConnectionRequestStatus.Declined)), "a decline of the viewer's request never counts");
        // Only Declined: no blanket exclusion of other endings (not approved).
        foreach (var status in new[] { ConnectionRequestStatus.Withdrawn, ConnectionRequestStatus.Cancelled, ConnectionRequestStatus.Ended, ConnectionRequestStatus.Disconnected })
            Expect(!Hides(true, R(person, viewer, status)), status + " never hides");
        // Mode isolation: a decline in another mode doesn't hide them in this one.
        Expect(!Hides(true, R(person, viewer, ConnectionRequestStatus.Declined, ConnectionModeIds.Dating)), "another mode's decline doesn't count");
        // Another person's decline doesn't count for this person.
        Expect(!Hides(true, R(other, viewer, ConnectionRequestStatus.Declined)), "only this person's request");
        // A later pending or accepted request (either way) supersedes the decline.
        Expect(!Hides(true, declinedByViewer, R(person, viewer, ConnectionRequestStatus.Pending)), "a new pending request from them shows them again");
        Expect(!Hides(true, declinedByViewer, R(viewer, person, ConnectionRequestStatus.Pending)), "the viewer's own new request shows them again");
        Expect(!Hides(true, declinedByViewer, R(person, viewer, ConnectionRequestStatus.Accepted)), "a connection shows them again");
        Expect(Hides(true, declinedByViewer, R(person, viewer, ConnectionRequestStatus.Withdrawn)), "a later withdrawn request doesn't undo the decline");
        // Retention: when the declined record is gone (deleted with either account), so is the effect.
        Expect(!Hides(true), "no record, nothing hidden");
        Console.WriteLine($"PASS: {checks} declined filter checks (D536).");
    }
}
