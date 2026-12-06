using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// Issue 841 (D554) on real PostgreSQL: the NotificationZonesAndChannels migration keeps every member's choices. A mode muted
/// before it stays muted (push and email both off); a member who chose a zone other than the default keeps it as a fixed zone,
/// and everyone else follows their device. Going back down removes rows that allow a channel, so an older host can't read them
/// as muted. A partial row (push off, email on) and the device zone are stored as written.
/// </summary>
static class NotificationChannelPersistenceChecks
{
    private const string Before = "20261204030135_PhotoReverification";

    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_notification_channels_" + Guid.NewGuid().ToString("N");
        await using (var create = new NpgsqlCommand("CREATE DATABASE " + name, admin)) await create.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(original) { Database = name, Pooling = false }.ConnectionString;
            var options = new DbContextOptionsBuilder<SwoovrDbContext>().UseNpgsql(connection).Options;
            await using (var migrate = new SwoovrDbContext(options)) await migrate.Database.MigrateAsync();
            await RunAsync(options, check);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var drop = new NpgsqlCommand("DROP DATABASE " + name + " WITH (FORCE)", admin); await drop.ExecuteNonQueryAsync();
        }
    }

    private static async Task RunAsync(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var now = DateTimeOffset.UtcNow;
        Guid stays = Guid.NewGuid(), travels = Guid.NewGuid(), partial = Guid.NewGuid();
        await using (var db = new SwoovrDbContext(options))
        {
            foreach (var id in new[] { stays, travels, partial })
                db.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/members", Subject = "channels-" + id, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
            await db.SaveChangesAsync();
            db.NotificationModeMutes.Add(new NotificationModeMute { AccountId = partial, ModeId = ConnectionModeIds.Dating, Push = false, Email = true });
            await db.SaveChangesAsync();
            // Back to the schema before D554, where a row meant "muted" and the zone was always fixed.
            await db.GetService<IMigrator>().MigrateAsync(Before);
        }
        await using (var db = new SwoovrDbContext(options))
        {
            check("D554 down: a row allowing a channel is removed, not left to read as muted",
                await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM notification_mode_mutes").SingleAsync() == 0);
            await db.Database.ExecuteSqlRawAsync("INSERT INTO notification_mode_mutes (account_id, mode_id) VALUES ({0}, {1})", stays, ConnectionModeIds.Business);
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO notification_settings (account_id, messages, requests, connections, travel, push, email, private_previews, time_zone, chat_photos, updated_at) "
                + "VALUES ({0}, true, true, true, true, true, true, true, 'Australia/Adelaide', true, {2}), ({1}, true, true, true, true, true, true, true, 'Europe/London', true, {2})",
                stays, travels, now);
            await db.Database.MigrateAsync();
        }
        await using (var db = new SwoovrDbContext(options))
        {
            var mute = await db.NotificationModeMutes.AsNoTracking().SingleAsync(m => m.AccountId == stays);
            check("D554 up: a mode muted before stays muted (push and email both off)", mute is { ModeId: ConnectionModeIds.Business, Push: false, Email: false });
            var settings = await db.NotificationSettings.AsNoTracking().Where(s => s.AccountId == stays || s.AccountId == travels).ToDictionaryAsync(s => s.AccountId);
            check("D554 up: the default zone now follows the device", settings[stays] is { ZoneFollowsDevice: true, TimeZone: "Australia/Adelaide", DeviceTimeZone: null });
            check("D554 up: a zone the member chose stays fixed", settings[travels] is { ZoneFollowsDevice: false, TimeZone: "Europe/London" });
            db.NotificationModeMutes.Add(new NotificationModeMute { AccountId = partial, ModeId = ConnectionModeIds.Friends, Push = false, Email = true });
            db.NotificationSettings.Add(new NotificationSettings { AccountId = partial, DeviceTimeZone = "Asia/Kathmandu", DeviceTimeZoneAt = now, UpdatedAt = now });
            await db.SaveChangesAsync();
        }
        await using (var db = new SwoovrDbContext(options))
        {
            check("D554 a partial row is stored as written", await db.NotificationModeMutes.AsNoTracking().SingleAsync(m => m.AccountId == partial) is { Push: false, Email: true });
            var s = await db.NotificationSettings.AsNoTracking().SingleAsync(x => x.AccountId == partial);
            check("D554 a new row follows the device and keeps its report", s.ZoneFollowsDevice && s.DeviceTimeZone == "Asia/Kathmandu" && NotificationPolicy.EffectiveZone(s).Id == "Asia/Kathmandu");
        }
        // PR 924 review: the notification worker shares one context for a sweep. A member who changes a mode's channels between
        // two deliveries in that sweep is read afresh, not from the first delivery's tracked row.
        await using (var sweep = new SwoovrDbContext(options))
        {
            var first = await Swoovr.Api.Notifications.Notifier.ModeChannelsAsync(sweep, partial, CancellationToken.None);
            await using (var member = new SwoovrDbContext(options))
                await member.NotificationModeMutes.Where(m => m.AccountId == partial).ExecuteUpdateAsync(u => u.SetProperty(m => m.Email, false));
            var second = await Swoovr.Api.Notifications.Notifier.ModeChannelsAsync(sweep, partial, CancellationToken.None);
            check("PR 924 review: a channel change between two deliveries in one sweep is honoured",
                first[ConnectionModeIds.Friends] is { Push: false, Email: true } && second[ConnectionModeIds.Friends] is { Push: false, Email: false });
        }
    }
}
