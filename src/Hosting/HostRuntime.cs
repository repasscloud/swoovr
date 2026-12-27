using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Components;
using System.Security.Cryptography;
using System.Text;
namespace Swoovr.Hosting;

/// <summary>Server-only common composition; no UI-to-API/Infrastructure project reference.</summary>
public static class HostRuntime
{
    public const string ImportMapIntegrityKey = "swoovr.import-map-integrity";
    public static void Configure(WebApplicationBuilder builder,HostKind host,bool serving=true)
    {
        var values=builder.Configuration.AsEnumerable().ToDictionary(p=>p.Key,p=>p.Value,StringComparer.OrdinalIgnoreCase);
        var errors=HostingPolicy.Validate(host,builder.Environment.EnvironmentName,values,serving);
        if(errors.Count>0)throw new InvalidOperationException("Hosted configuration rejected: "+string.Join(", ",errors));
        if(!serving)return;
        if(!builder.Environment.IsDevelopment())builder.Services.Configure<ForwardedHeadersOptions>(options=>
        {
            options.ForwardedHeaders=ForwardedHeaders.XForwardedFor|ForwardedHeaders.XForwardedProto;
            options.ForwardLimit=3;
            options.KnownProxies.Clear();options.KnownIPNetworks.Clear();
            foreach(var network in builder.Configuration["Hosting:TrustedProxyNetworks"]!.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
        });
        builder.Services.AddHttpClient("swoovr-readiness",http=>http.Timeout=TimeSpan.FromSeconds(3))
            .ConfigurePrimaryHttpMessageHandler(()=>new SocketsHttpHandler{AllowAutoRedirect=false}).RemoveAllLoggers();
    }
    public const string CheckoutPath="/account/membership/checkout";
    public static void Use(WebApplication app,HostKind host)
    {
        if(!app.Environment.IsDevelopment())app.UseForwardedHeaders();
        var connect="'self'";
        if(app.Environment.IsDevelopment())connect+=" ws: wss:";
        else if(Uri.TryCreate(app.Configuration["Hosting:PublicOrigin"],UriKind.Absolute,out var origin))connect+=" wss://"+origin.Authority;
        var forms="'self'";
        if(Uri.TryCreate(app.Configuration["Keycloak:Authority"],UriKind.Absolute,out var authority))forms+=" "+authority.GetLeftPart(UriPartial.Authority);
        var csp=host==HostKind.Api?"default-src 'none'; frame-ancestors 'none'; base-uri 'none'":
            "default-src 'self'; base-uri 'self'; object-src 'none'; frame-ancestors 'none'; form-action "+forms+"; script-src 'self'"+(host==HostKind.Web?" 'wasm-unsafe-eval'":"")+"; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; font-src 'self'; worker-src 'self' blob:; connect-src "+connect;
        app.Use(async(context,next)=>
        {
            if(!app.Environment.IsDevelopment())context.Items["swoovr.forwarded-address-processed"]=true;
            var responsePolicy=csp;
            if(host==HostKind.Web&&context.GetEndpoint()?.Metadata.GetMetadata<ImportMapDefinition>() is { } importMap)
            {
                // ImportMap renders this exact metadata JSON. Keep the hash tied to the asset collection,
                // including across enhanced navigations; do not authorize unrelated inline scripts.
                var integrity="sha256-"+Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(importMap.ToString().ReplaceLineEndings("\n"))));
                context.Items[ImportMapIntegrityKey]=integrity;
                responsePolicy=csp.Replace("script-src 'self'","script-src 'self' '"+integrity+"'",StringComparison.Ordinal);
            }
            // Issue 184 (D318): only a host with a configured GA4 ID (swoovr.app) may load Google Analytics, and only
            // after consent (privacy-choices.js). No other host's policy changes.
            if(host==HostKind.Web&&app.Configuration[$"Analytics:GoogleMeasurementIds:{context.Request.Host.Host}"] is {Length:>0})
                responsePolicy=responsePolicy
                    .Replace("script-src 'self'","script-src 'self' https://www.googletagmanager.com",StringComparison.Ordinal)
                    .Replace("img-src 'self'","img-src 'self' https://*.google-analytics.com https://www.googletagmanager.com",StringComparison.Ordinal)
                    .Replace("connect-src 'self'","connect-src 'self' https://*.google-analytics.com https://*.analytics.google.com https://www.googletagmanager.com",StringComparison.Ordinal);
            // D572 (issue 792): the checkout page alone may show Stripe's form, and only while payments are on.
            if(host==HostKind.Web&&context.Request.Path.Equals(CheckoutPath,StringComparison.OrdinalIgnoreCase)&&app.Configuration.GetValue("Billing:Enabled",false))
                responsePolicy=responsePolicy
                    .Replace("script-src 'self'","script-src 'self' https://js.stripe.com https://*.js.stripe.com https://checkout.stripe.com",StringComparison.Ordinal)
                    .Replace("img-src 'self'","img-src 'self' https://*.stripe.com",StringComparison.Ordinal)
                    .Replace("connect-src 'self'","connect-src 'self' https://api.stripe.com https://checkout.stripe.com",StringComparison.Ordinal)
                    +"; frame-src https://js.stripe.com https://*.js.stripe.com https://checkout.stripe.com https://hooks.stripe.com";
            context.Response.Headers.ContentSecurityPolicy=responsePolicy;
            context.Response.Headers.XContentTypeOptions="nosniff";
            context.Response.Headers["Referrer-Policy"]="strict-origin-when-cross-origin";
            // Issue 334: Cloudflare's Email Address Obfuscation rewrote addresses in our pages to "[email protected]"
            // links (account search results, examples, contact details), which also need its injected script that our
            // CSP refuses. `no-transform` tells Cloudflare not to rewrite the page; only HTML pages carry it.
            if(host!=HostKind.Api)context.Response.OnStarting(()=>{NoTransform(context.Response);return Task.CompletedTask;});
            await next(context);
        });
    }
    /// <summary>Adds `no-transform` to an HTML response's Cache-Control, keeping any directives the page already set.</summary>
    public static void NoTransform(HttpResponse response)
    {
        if(response.ContentType?.StartsWith("text/html",StringComparison.OrdinalIgnoreCase)!=true)return;
        var current=response.Headers.CacheControl.ToString();
        if(current.Contains("no-transform",StringComparison.OrdinalIgnoreCase))return;
        response.Headers.CacheControl=current.Length==0?"no-transform":current+", no-transform";
    }
    public static void MapPortalHealth(WebApplication app)
    {
        app.MapGet("/health/live",()=>Results.Ok(new{status="ok"}));
        app.MapGet("/health/ready",async(HttpContext context,IHttpClientFactory clients)=>
        {
            var ready=false;context.Response.Headers.CacheControl="no-store";
            if(!string.IsNullOrWhiteSpace(app.Configuration["Keycloak:ClientSecret"])&&Uri.TryCreate(app.Configuration["Api:BaseUrl"],UriKind.Absolute,out var api))
            {
                try{using var response=await clients.CreateClient("swoovr-readiness").GetAsync(new Uri(api,"health/ready"),HttpCompletionOption.ResponseHeadersRead,context.RequestAborted);ready=response.StatusCode==System.Net.HttpStatusCode.OK;}
                catch(Exception error)when(error is HttpRequestException or TaskCanceledException){}
            }
            return Results.Json(new{status=ready?"ready":"not-ready"},statusCode:ready?200:503);
        });
    }
}
