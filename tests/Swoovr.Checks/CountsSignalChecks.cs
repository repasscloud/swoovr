using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Notifications;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

// D493 (DEFAULT, issue 733): which members a save pushes "counts" to. Tracking only; nothing connects to a database.
static class CountsSignalChecks
{
    public static void Run()
    {
        var count = 0;
        void Check(bool value, string label) { if (!value) throw new Exception("Counts signal: " + label); count++; }
        var options = new DbContextOptionsBuilder<SwoovrDbContext>().UseNpgsql("Host=counts-signal.invalid").Options;
        Guid ada = Guid.NewGuid(), bea = Guid.NewGuid(), cal = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        using (var db = new SwoovrDbContext(options))
            Check(CountsSignalInterceptor.Affected(db).Count == 0, "a save with nothing tracked signals no one");

        using (var db = new SwoovrDbContext(options))
        {
            db.Notifications.Add(new Notification { Id = Guid.NewGuid(), AccountId = ada, Kind = NotificationKind.Account, CreatedAt = now, UpdatedAt = now });
            Check(CountsSignalInterceptor.Affected(db).SetEquals([ada]), "a new notification signals its member only");
        }
        using (var db = new SwoovrDbContext(options))
        {
            var (low, high) = ConnectionRequest.Pair(bea, cal);
            db.ConnectionRequests.Add(new ConnectionRequest { Id = Guid.NewGuid(), FromAccountId = bea, ToAccountId = cal, PairLow = low, PairHigh = high });
            Check(CountsSignalInterceptor.Affected(db).SetEquals([bea, cal]), "a request signals both members (pending count, then its answer)");
        }
        using (var db = new SwoovrDbContext(options))
        {
            var read = new ConversationRead { ConversationId = Guid.NewGuid(), AccountId = cal, ReadAt = now };
            db.Attach(read);
            Check(CountsSignalInterceptor.Affected(db).Count == 0, "an unchanged row signals no one");
            read.ReadAt = now.AddMinutes(1);
            db.ChangeTracker.DetectChanges();
            Check(CountsSignalInterceptor.Affected(db).SetEquals([cal]), "reading a chat signals the reader");
        }
        using (var db = new SwoovrDbContext(options))
        {
            db.Messages.Add(new Message { Id = Guid.NewGuid(), ConversationId = Guid.NewGuid(), SenderAccountId = ada, Body = "Fictional", SentAt = now });
            Check(CountsSignalInterceptor.Affected(db).Count == 0, "a message is left to the hub's own message push");
        }
        Console.WriteLine($"PASS: counts signal (D493, issue 733), {count} checks.");
    }
}
