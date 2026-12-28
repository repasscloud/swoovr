using Swoovr.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Swoovr.Admin;
using Swoovr.Admin.Components;

// The administration app (D136): a separate Blazor host with server-side rendering only, signed in through the Keycloak
// staff realm. It calls the protected admin API server-side with the staff member's token, which never reaches the
// browser (the cookie holds only a session key). Every rule is enforced by the API; this app only presents it.
var builder = WebApplication.CreateBuilder(args);
HostRuntime.Configure(builder,HostKind.Admin);
builder.Services.AddRazorComponents();
builder.Services.AddHttpContextAccessor();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<TicketStore>();
builder.Services.AddSingleton<StaffSessionRenewal>();
builder.Services.AddTransient<StaffTokenHandler>();
builder.Services.AddHttpClient<Swoovr.Client.AdminClient>(http =>
{
    http.BaseAddress = new Uri(builder.Configuration["Api:BaseUrl"] ?? "http://127.0.0.1:5080/");
    http.Timeout = TimeSpan.FromSeconds(10);
}).AddHttpMessageHandler<StaffTokenHandler>();
// Issue 222: support files to and from the helpdesk may take minutes; only ticket uploads and attachment downloads use this.
// Elevation completion uses the newly validated callback token, never the previous cookie's token handler.
builder.Services.AddHttpClient("StaffElevation", http =>
{
    http.BaseAddress = new Uri(builder.Configuration["Api:BaseUrl"] ?? "http://127.0.0.1:5080/");
    http.Timeout = TimeSpan.FromSeconds(10);
}).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
// D529 (PR 872 review): Admin › Places › Retrieve details waits longer than the API's overall preview deadline (20 s).
builder.Services.AddHttpClient(Swoovr.Admin.PlaceAdminText.PreviewClient, http =>
{
    http.BaseAddress = new Uri(builder.Configuration["Api:BaseUrl"] ?? "http://127.0.0.1:5080/");
    http.Timeout = Swoovr.Admin.PlaceAdminText.PreviewTimeout;
}).AddHttpMessageHandler<StaffTokenHandler>();
builder.Services.AddHttpClient(Swoovr.Admin.AdminTransfers.Client, http =>
{
    http.BaseAddress = new Uri(builder.Configuration["Api:BaseUrl"] ?? "http://127.0.0.1:5080/");
    http.Timeout = TimeSpan.FromMinutes(11);
}).AddHttpMessageHandler<StaffTokenHandler>();
// A staff reply may carry the owner's 150 MB of files (D330); the request limit is raised for that page's posts only (below).
// D509 (issue 767): the conversation flow editor posts a field per step and option (up to 200 steps of 8 options).
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o => { o.MultipartBodyLengthLimit = Swoovr.Contracts.SupportAttachmentPolicy.MaxUploadRequestBytes; o.ValueCountLimit = 16384; });

var cookieSecurity = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
var auth = builder.Services.AddAuthentication(options =>
{
    options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
});
auth.AddCookie(options =>
{
    options.Cookie.Name = "swoovr.admin";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = cookieSecurity;
    // DEFAULT: staff sessions last at most 8 hours; sensitive actions still need a recent sign-in (API, D481: 2 hours for
    // Admin, Legal and Trust & Safety, 4 hours for Support; 15 minutes for the sensitive helpdesk queues, D327).
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.SlidingExpiration = false;
    options.Events.OnValidatePrincipal = context => context.HttpContext.RequestServices.GetRequiredService<StaffSessionRenewal>().ValidateAsync(context);
});
builder.Services.AddOptions<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme)
    .Configure<TicketStore>((options, store) => options.SessionStore = store);
auth.AddOpenIdConnect(options =>
{
    options.Authority = builder.Configuration["Keycloak:Authority"] ?? "http://localhost:8180/realms/swoovr-staff-dev";
    options.ClientId = builder.Configuration["Keycloak:ClientId"] ?? "swoovr-admin-web";
    options.ClientSecret = builder.Configuration["Keycloak:ClientSecret"];
    options.RequireHttpsMetadata = !builder.Environment.IsDevelopment() || builder.Configuration.GetValue("Keycloak:RequireHttpsMetadata", true);
    options.ResponseType = OpenIdConnectResponseType.Code;
    options.ResponseMode = OpenIdConnectResponseMode.Query;
    options.UsePkce = true;
    options.SaveTokens = true;
    options.MapInboundClaims = false;
    options.GetClaimsFromUserInfoEndpoint = false;
    options.TokenValidationParameters.NameClaimType = "given_name";
    options.Scope.Clear();
    foreach (var scope in new[] { "openid", "profile", "email" }) options.Scope.Add(scope);
    foreach (var cookie in new[] { options.CorrelationCookie, options.NonceCookie }) { cookie.SameSite = SameSiteMode.Lax; cookie.SecurePolicy = cookieSecurity; }
    // "Sign in again" (a stale-session answer from the API) forces a fresh password + code at Keycloak.
    options.Events.OnTicketReceived = async context =>
    {
        if (context.Properties is { } properties && properties.Items.Remove("mfa-challenge", out var challenge) && challenge is not null)
        {
            var accepted = false;
            if (properties.GetTokenValue("access_token") is { } token)
            {
                try
                {
                    var http = context.HttpContext.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient("StaffElevation");
                    http.DefaultRequestHeaders.Authorization = new("Bearer", token);
                    var result = await new Swoovr.Client.AdminClient(http).CompleteMfaElevationAsync(challenge, context.HttpContext.RequestAborted);
                    accepted = result.Ok && result.Value?.Elevated == true;
                }
                catch (Exception error) when (error is HttpRequestException or TaskCanceledException) { }
            }
            context.ReturnUri = accepted ? "/access?mfa=verified" : "/access?mfa=denied";
        }
    };
    options.Events.OnRedirectToIdentityProvider = context =>
    {
        if (context.Properties.Items.TryGetValue("security-action", out var action) && action is "CONFIGURE_TOTP" or "CONFIGURE_RECOVERY_AUTHN_CODES") context.ProtocolMessage.SetParameter("kc_action", action);
        if (context.Properties.Items.ContainsKey("reauth")) { context.ProtocolMessage.MaxAge = "0"; context.ProtocolMessage.Prompt = "login"; }
        return Task.CompletedTask;
    };
});
builder.Services.AddAuthorization();

var app = builder.Build();
HostRuntime.Use(app,HostKind.Admin);
HostRuntime.MapPortalHealth(app);
if (!app.Environment.IsDevelopment()) { app.UseExceptionHandler("/error", createScopeForErrors: true); app.UseHsts(); }
app.Use(async(context,next)=>
{
    if(context.Request.Path.StartsWithSegments("/code-reports")||context.Request.Path.StartsWithSegments("/beta-scorecard")||context.Request.Path.StartsWithSegments("/beta"))context.Response.Headers.CacheControl="no-store";
    // Issue 222: a support request's reply form may carry the owner's file list (D330); every other request keeps the default limit.
    if(Swoovr.Admin.AdminTransfers.IsTicketPost(context.Request)&&context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is {IsReadOnly:false} size)
        size.MaxRequestBodySize=Swoovr.Contracts.SupportAttachmentPolicy.MaxUploadRequestBytes;
    await next(context);
});
app.UseAuthentication();
app.UseAuthorization();
// #196: URL entry is checked against live API permissions, not navigation or provider role claims.
app.Use(async (context, next) =>
{
    var path = context.Request.Path;
    if (context.User.Identity?.IsAuthenticated == true && context.GetEndpoint() is not null
        && path != "/" && !path.StartsWithSegments("/sign-in") && !path.StartsWithSegments("/sign-out")
        && !path.StartsWithSegments("/signed-out") && !path.StartsWithSegments("/error")
        && !System.IO.Path.HasExtension(path.Value))
    {
        var workspace = await context.RequestServices.GetRequiredService<Swoovr.Client.AdminClient>().WorkspaceAsync(context.RequestAborted);
        // D575 (#803): the Billing role's look-up is the one page it opens beside the overview.
        if (!workspace.Ok || workspace.Value is { HomeOnly: true } && !(workspace.Value.Billing && path.StartsWithSegments("/billing")))
        {
            context.Response.StatusCode = workspace.Ok ? 403 : workspace.Status;
            context.Response.Headers.CacheControl = "no-store";
            await context.Response.WriteAsync("This page is not available to your role.");
            return;
        }
    }
    await next(context);
});
app.UseAntiforgery();
app.MapStaticAssets();
app.MapGet("/sign-in", async (bool? reauth, bool? elevate, string? securityAction, string? returnUrl, HttpContext context, Swoovr.Client.AdminClient admin, IConfiguration config) =>
{
    var properties = new AuthenticationProperties { RedirectUri = returnUrl is { } r && r.StartsWith('/') && !r.StartsWith("//") ? r : "/" };
    if (securityAction is not null)
    {
        if (context.User.Identity?.IsAuthenticated != true) return Results.Redirect("/sign-in");
        if (securityAction is not ("CONFIGURE_TOTP" or "CONFIGURE_RECOVERY_AUTHN_CODES")) return Results.BadRequest();
        if (securityAction == "CONFIGURE_RECOVERY_AUTHN_CODES" && !config.GetValue("Mfa:RecoveryCodesEnabled", false)) return Results.NotFound();
        properties.Items["security-action"] = securityAction;
        properties.Items["reauth"] = "1";
    }
    if (elevate == true)
    {
        if (context.User.Identity?.IsAuthenticated != true) return Results.Redirect("/sign-in");
        var challenge = await admin.BeginMfaElevationAsync(context.RequestAborted);
        if (!challenge.Ok || challenge.Value is null) return Results.Redirect("/access?mfa=denied");
        properties.Items["mfa-challenge"] = challenge.Value.Challenge;
        properties.Items["reauth"] = "1";
    }
    if (reauth == true) properties.Items["reauth"] = "1";
    return Results.Challenge(properties, [OpenIdConnectDefaults.AuthenticationScheme]);
}).AllowAnonymous();
// Sign out ends the Keycloak session as well as this app's cookie and server-side ticket, so the next sign-in always starts
// from the password (and code) again. Keycloak logout runs first so it can still read the id_token hint from the ticket.
app.MapPost("/sign-out", async (HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    if (context.User.Identity?.IsAuthenticated == true)
        return Results.SignOut(new AuthenticationProperties { RedirectUri = "/signed-out" },
            [OpenIdConnectDefaults.AuthenticationScheme, CookieAuthenticationDefaults.AuthenticationScheme]);
    await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Redirect("/signed-out");
}).AllowAnonymous();
app.MapGet("/signed-out", (HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    if (context.User.Identity?.IsAuthenticated == true) return Results.Redirect("/");
    // Q129 / D320: the product version on every admin page, including this one.
    return Results.Content($$"""
        <!doctype html>
        <html lang="en" data-scheme="standard" data-theme="light">
        <head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <meta name="robots" content="noindex, nofollow"><title>Signed out — Swoovr admin</title>
        <link rel="stylesheet" href="/themes.css"><link rel="stylesheet" href="/admin.css"></head>
        <body><main class="signed-out-page"><p class="admin-brand"><span class="wordmark">swoovr</span><small>Staff workspace</small></p>
        <h1>You're signed out.</h1><p>Your staff session has ended on this device.</p>
        <p><a class="ui-button-primary" href="/sign-in?reauth=true" data-enhance-nav="false" data-sign-in-again>Sign in again</a></p>
        <footer class="admin-version"><small data-app-version="{{Swoovr.Contracts.AppVersion.Current.ProductVersion}}">{{Swoovr.Contracts.AppVersion.Current.DisplayVersion}}</small></footer></main></body></html>
        """, "text/html");
}).AllowAnonymous();
// D189: the one-time evidence package, fetched server-side with the officer's token and handed over as a file.
app.MapGet("/holds/exports/{token}", async (string token, Swoovr.Client.AdminClient admin, CancellationToken cancellationToken) =>
{
    var (status, body) = await admin.DownloadExportAsync(token, cancellationToken);
    return body is null ? Results.Content($"<!doctype html><title>Export unavailable — Swoovr admin</title><p data-export-status=\"{status}\">This export link has expired, was already used, or isn't yours.</p><p><a href=\"/holds\">Legal holds</a></p>", "text/html", statusCode: status == 401 ? 401 : 404)
        : Results.File(body, "application/json", "swoovr-evidence.json");
}).RequireAuthorization();
// D195 (§13): the quarterly audit export, with no case content.
app.MapGet("/law-enforcement/audit-export", async (string? quarter, Swoovr.Client.AdminClient admin, CancellationToken cancellationToken) =>
{
    var (status, body) = await admin.LeAuditExportAsync(quarter ?? "", cancellationToken);
    return body is null ? Results.Content($"<!doctype html><title>Audit export unavailable — Swoovr admin</title><p data-audit-status=\"{status}\">That quarter isn't available to you.</p><p><a href=\"/law-enforcement/transparency\">Back</a></p>", "text/html", statusCode: status is 400 or 401 or 403 ? status : 404)
        : Results.File(body, "application/json", $"swoovr-le-audit-{quarter}.json");
}).RequireAuthorization();
// D203: a review image (and #41: a reported chat photo; PR 926 review, D556: a bot request photo on its own handoff link), only for signed-in staff and only through a link the API issued for a recorded purpose.
app.MapGet("/media/{token}", async (string token, HttpContext context, Swoovr.Client.AdminClient admin, CancellationToken cancellationToken) =>
{
    context.Response.Headers.CacheControl = "no-store";
    if (!System.Text.RegularExpressions.Regex.IsMatch(token, @"^[0-9a-f]{32}\.(review|case|member|inspection|appeal|verification|handoff)\.[0-9]{1,12}\.[A-Za-z0-9_-]{43}$")) return Results.NotFound();
    // D525: a voice clip comes back as audio/mp4 (with ranges, which audio players ask for); everything else stays image/jpeg.
    return await admin.MediaFileAsync("api/media/" + token, cancellationToken) is { } file ? Results.File(file.Data, file.ContentType, enableRangeProcessing: file.ContentType == "audio/mp4") : Results.NotFound();
}).RequireAuthorization();
// D532 (issue 828): a previewed Google place photo (thumb or large), only for signed-in staff, fetched server-side with the staff
// member's token. Never cached or stored; a photo that can't be loaded (expired, limited, Google failed) is a neutral tile.
app.MapGet("/places/google-photos/{token}", async (string token, string? size, HttpContext context, Swoovr.Client.AdminClient admin, CancellationToken cancellationToken) =>
{
    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers.XContentTypeOptions = "nosniff";
    if (!Swoovr.Admin.PlacePhotoText.ValidToken(token) || size is not ("thumb" or "large")) return Results.NotFound();
    (int Status, byte[]? Body, string? ContentType) answer;
    try { answer = await admin.GooglePlacePhotoAsync(token, size, cancellationToken); }
    catch (Exception error) when (error is HttpRequestException or IOException || error is OperationCanceledException && !cancellationToken.IsCancellationRequested) { answer = (504, null, null); }
    var (status, body, type) = answer;
    if (status is 401 or 403) return Results.StatusCode(status);
    return body is not null && type is "image/jpeg" or "image/png" or "image/webp" ? Results.File(body, type)
        : Results.Text(Swoovr.Admin.PlacePhotoText.UnavailableSvg, "image/svg+xml");
}).RequireAuthorization();
// A support request's plain-text attachment, fetched server-side with the staff member's token; the API rechecks access.
app.MapGet("/tickets/{id:long}/articles/{article:long}/attachments/{attachment:long}", async (long id, long article, long attachment, IHttpClientFactory clients, CancellationToken cancellationToken) =>
{
    var result = await Swoovr.Admin.AdminTransfers.Create(clients).TicketAttachmentAsync(id, article, attachment, cancellationToken);
    // Issue 220: the type the API derived from the checked file (members may now send photos, documents, video and audio).
    if (result.Ok) return Results.File(result.Value!.Data, result.Value.ContentType == "text/plain" ? "text/plain; charset=utf-8" : result.Value.ContentType, result.Value.Filename);
    // D336: a file the malware check didn't clear (or can't check now) says so, instead of a bare "not found".
    return result.Status is 409 or 503 ? Results.Text(Swoovr.Client.SupportTicketText.Problem(result.Status, result.Code), "text/plain; charset=utf-8", statusCode: result.Status) : Results.NotFound();
}).RequireAuthorization();
app.MapGet("/code-reports/{year:int}/export",async(int year,Swoovr.Client.AdminClient admin,CancellationToken token)=>
{
    var(status,body)=await admin.ModerationReportExportAsync(year,token);
    return body is null?Results.StatusCode(status):Results.File(body,"application/json",$"swoovr-code-report-{year}.json");
}).RequireAuthorization();
// D527 (#860): an open bot request's stamp (status, revision, message count; no text) for the page's light refresh
// (bot-conversations.js). The API applies the staff and conflict rules again.
app.MapGet("/bot-conversations/{id:guid}/stamp", async (Guid id, HttpContext context, Swoovr.Client.AdminClient admin, CancellationToken cancellationToken) =>
{
    context.Response.Headers.CacheControl = "no-store";
    var stamp = await admin.BotHandoffStampAsync(id, cancellationToken);
    return stamp.Ok ? Results.Json(stamp.Value) : Results.StatusCode(stamp.Status is 401 or 403 or 404 ? stamp.Status : 503);
}).RequireAuthorization();
app.MapRazorComponents<App>().RequireAuthorization();
app.Run();
