using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Swoovr.Client;
using Swoovr.Contracts;

namespace Swoovr.Web.Client.Notifications;

/// <summary>
/// Issue 472 (D397): the member's unread notification count, shared by every badge on the page (the Me tab and the
/// Notifications menu item) so they always agree. The count is the notification centre's own Unread (GET
/// /api/me/notifications), so it matches what /me/notifications lists. It refreshes while at least one badge is shown:
/// every 30 seconds (DEFAULT), on each in-app navigation, and at once when the Notifications page reads or marks items.
/// D493 (issue 733): also live. While a badge is shown it listens on the messaging hub (through the web host's relay) and
/// reads again when the API pushes "counts" (a notification, request or chat read changed) or a message from someone else
/// arrives, and when the member comes back to the tab. The 30-second refresh stays as the fallback.
/// All WebAssembly components in the browser share this one instance.
/// </summary>
public sealed class UnreadNotifications(MemberClient members, NavigationManager navigation, IJSRuntime js) : IDisposable
{
    /// <summary>Pushes that arrive together (a request and its notification) are read once.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(250);

    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    private readonly SemaphoreSlim refreshing = new(1, 1);
    private CancellationTokenSource? polling;
    private int watchers;
    private bool zoneReported;

    private async Task ReportZoneAsync()
    {
        try
        {
            // PR 924 review: ask the browser first, so a device that really is on UTC reports it.
            string? browser = null;
            try { browser = await js.InvokeAsync<string?>("SwoovrDeviceZone.id"); } catch (JSException) { }
            var zone = TimeZoneInfo.Local;
            if (NotificationText.DeviceZone(browser, zone.Id, zone.HasIanaId) is { } id) await members.ReportDeviceTimeZoneAsync(id);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or TaskCanceledException or TimeZoneNotFoundException or JSDisconnectedException) { }
    }
    private MessagesHubClient? hub;
    private DotNetObjectReference<UnreadNotifications>? self;
    private int settling;
    private long requested, applied;

    /// <summary>The newest centre the server has answered with, or null before the first answer.</summary>
    public NotificationCentre? Centre { get; private set; }

    /// <summary>The last known count, or null before the first answer (badges stay hidden until then).</summary>
    public int? Count => Centre?.Unread;

    /// <summary>Issue 540: connection requests waiting for an answer, from the same answer (no second poll).</summary>
    public int? PendingRequests => Centre?.PendingRequests;

    /// <summary>Issue 541: unread messages across the member's chats, from the same answer (no second poll).</summary>
    public int? UnreadChats => Centre?.UnreadChats;

    public event Action? Changed;

    /// <summary>
    /// Loads the centre and its count. Answers apply in the order they were asked for: one that started before the answer
    /// already shown (a poll overlapping a read) is dropped, so it can't put an older count back. A failed read (signed
    /// out, refused) keeps the last one and returns false.
    /// </summary>
    public async Task<bool> LoadAsync(CancellationToken cancellationToken = default)
    {
        var order = ++requested;
        if ((await members.NotificationsAsync(cancellationToken)).Value is not { } centre) return false;
        if (order < applied) return true; // a newer answer is already in Centre
        applied = order;
        var before = (Count, PendingRequests, UnreadChats);
        Centre = centre;
        if ((Count, PendingRequests, UnreadChats) != before) Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// After the member changes something the counts depend on (issue 540: answering a request). Unlike RefreshAsync it
    /// never skips while a poll is in flight: it asks again, and LoadAsync's ordering drops the older poll's answer if it
    /// arrives later (PR 556 review). A failed read keeps the last counts.
    /// </summary>
    public async Task ChangedByMemberAsync(CancellationToken cancellationToken = default)
    {
        try { await LoadAsync(cancellationToken); }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or TaskCanceledException) { }
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (!await refreshing.WaitAsync(0, cancellationToken)) return;
        try
        {
            await LoadAsync(cancellationToken);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or TaskCanceledException) { }
        finally { refreshing.Release(); }
    }

    /// <summary>A badge starts watching: the first one starts polling.</summary>
    public void Watch()
    {
        // Issue 841 (D554): once per page load in the browser (never in prerendering), tell the API this device's IANA time zone,
        // so quiet hours follow the member when they travel. A refusal or failure changes nothing.
        if (!zoneReported && OperatingSystem.IsBrowser()) { zoneReported = true; _ = ReportZoneAsync(); }
        if (watchers++ > 0) return;
        polling = new CancellationTokenSource();
        navigation.LocationChanged += OnLocationChanged;
        _ = PollAsync(polling.Token);
        _ = ListenAsync(polling.Token);
    }

    /// <summary>A badge stops watching: the last one stops polling.</summary>
    public void Unwatch()
    {
        if (watchers == 0 || --watchers > 0) return;
        navigation.LocationChanged -= OnLocationChanged;
        polling?.Cancel();
        polling?.Dispose();
        polling = null;
        _ = StopListeningAsync();
    }

    /// <summary>D493: open the live connection for the badges. Without it (signed out, the relay refused) polling carries on.</summary>
    private async Task ListenAsync(CancellationToken cancellationToken)
    {
        var live = new MessagesHubClient(new Uri(navigation.BaseUri + "bff/hubs/messages"));
        live.Counts += Pushed;
        live.Message += m => { if (!m.Mine) Pushed(); };
        live.Reconnected += Pushed;
        try
        {
            await live.StartAsync(cancellationToken);
            if (cancellationToken.IsCancellationRequested) { await live.DisposeAsync(); return; }
            hub = live;
            // PR 738 review: anything that changed between the first poll and the connection opening wasn't pushed.
            Pushed();
        }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or OperationCanceledException or TaskCanceledException)
        {
            await live.DisposeAsync();
            return;
        }
        try
        {
            self ??= DotNetObjectReference.Create(this);
            await js.InvokeVoidAsync("SwoovrLiveCounts.watch", cancellationToken, self);
        }
        catch (Exception error) when (error is JSException or InvalidOperationException or OperationCanceledException or TaskCanceledException) { }
    }

    private async Task StopListeningAsync()
    {
        var live = hub;
        hub = null;
        try { await js.InvokeVoidAsync("SwoovrLiveCounts.unwatch"); }
        catch (Exception error) when (error is JSException or InvalidOperationException or OperationCanceledException or TaskCanceledException) { }
        if (live is not null) await live.DisposeAsync();
    }

    /// <summary>The member came back to the tab (live-counts.js).</summary>
    [JSInvokable]
    public Task Visible() => ChangedByMemberAsync();

    private void Pushed()
    {
        if (Interlocked.Exchange(ref settling, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(Settle);
            Interlocked.Exchange(ref settling, 0);
            await ChangedByMemberAsync();
        });
    }

    private async Task PollAsync(CancellationToken cancellationToken)
    {
        await RefreshAsync(cancellationToken);
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken)) await RefreshAsync(cancellationToken);
        }
        catch (OperationCanceledException) { }
    }

    private void OnLocationChanged(object? sender, Microsoft.AspNetCore.Components.Routing.LocationChangedEventArgs e) => _ = RefreshAsync();

    public void Dispose()
    {
        navigation.LocationChanged -= OnLocationChanged;
        polling?.Cancel();
        polling?.Dispose();
        _ = hub?.DisposeAsync().AsTask();
        self?.Dispose();
        refreshing.Dispose();
    }
}
