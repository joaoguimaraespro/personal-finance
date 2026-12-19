using Host.Api.Data;
using Host.Api.Desktop;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Finance.Application;
using Finance.Application.Abstractions;
using Finance.Infrastructure;
using Host.Api.Auth;
using Host.Api.Infrastructure;
using Host.Api.Jobs;
using Host.Api.Notifications;
using Imports.Application;
using Investments.Application;
using Investments.Infrastructure;
using Integrations.Application;
using Integrations.Infrastructure;
using Exports.Application;
using Ai.Application;
using Ai.Infrastructure;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Reporting.Application;
using Scalar.AspNetCore;

// Container health probe for the chiseled image (no shell or curl inside).
if (args.Contains("--healthcheck"))
{
    using var probe = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
    var port = Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS") ?? "8080";
    try
    {
        var response = await probe.GetAsync($"http://127.0.0.1:{port}/health/live");
        return response.IsSuccessStatusCode ? 0 : 1;
    }
    catch (HttpRequestException)
    {
        return 1;
    }
}

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
var desktop = DesktopMode.From(config);
// The desktop app brings its own database: start it before anything needs the connection string.
// (Without Desktop:PostgresBin — tests — the configured connection string is used.)
var embeddedPostgres = desktop.Enabled && !string.IsNullOrWhiteSpace(config["Desktop:PostgresBin"])
    ? await DesktopHosting.PrepareAsync(builder)
    : null;
builder.Services.AddSingleton(desktop);
var connectionString = config.GetConnectionString("Finance")
                       ?? throw new InvalidOperationException("ConnectionStrings:Finance is required.");

builder.AddObservability();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();
builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddOpenApi();

// Data Protection keys encrypt auth cookies and account identifiers; they live on a dedicated, backed-up volume.
var keyPath = config["DataProtection:KeyPath"];
var dataProtection = builder.Services.AddDataProtection().SetApplicationName("personal-finance");
if (!string.IsNullOrWhiteSpace(keyPath))
{
    dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keyPath));
}

// ---- Modules
builder.Services.AddFinanceInfrastructure(connectionString);
builder.Services.AddFinanceApplication();
builder.Services.AddReporting();
builder.Services.AddImports();
builder.Services.AddInvestmentsInfrastructure(connectionString, builder.Configuration);
builder.Services.AddInvestmentsApplication();
builder.Services.AddIntegrationsInfrastructure(connectionString);
builder.Services.AddIntegrationsApplication();
builder.Services.AddExports();
builder.Services.AddAiInfrastructure(connectionString);
builder.Services.AddAi();

// ---- Identity (single owner, mandatory TOTP MFA)
builder.Services.AddDbContext<AuthDbContext>(o => o
    .UseNpgsql(connectionString, n => n.MigrationsHistoryTable("__ef_migrations", AuthDbContext.Schema))
    .UseSnakeCaseNamingConvention());
builder.Services
    .AddIdentity<AppUser, IdentityRole<Guid>>(o =>
    {
        // Length over composition rules (NIST SP 800-63B).
        o.Password.RequiredLength = 12;
        o.Password.RequireNonAlphanumeric = false;
        o.Password.RequireDigit = false;
        o.Password.RequireUppercase = false;
        o.Password.RequireLowercase = false;
        o.Lockout.MaxFailedAccessAttempts = 5;
        o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        o.User.RequireUniqueEmail = true;
        o.SignIn.RequireConfirmedAccount = false;
    })
    .AddEntityFrameworkStores<AuthDbContext>()
    .AddDefaultTokenProviders();

// Plain-HTTP local development and tests can't carry Secure cookies; everywhere else TLS is mandatory.
// The desktop app is plain HTTP on 127.0.0.1 too (the traffic never leaves the computer).
var secureCookies = !builder.Environment.IsEnvironment("Testing") && !builder.Environment.IsDevelopment() &&
                    !desktop.Enabled;

// TLS terminates at the reverse proxy. Only trust X-Forwarded-* from the proxy's network, never from clients.
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
    foreach (var cidr in config.GetSection("ReverseProxy:KnownNetworks").Get<string[]>() ?? [])
    {
        o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(cidr));
    }
});
builder.Services.ConfigureApplicationCookie(o =>
{
    o.Cookie.Name = secureCookies ? "__Host-pf-session" : "pf-session";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = secureCookies ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
    o.ExpireTimeSpan = TimeSpan.FromHours(12);
    o.SlidingExpiration = true;
    // An API never redirects to a login page.
    o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
    // Checking how long the session has left must not itself extend it, or an idle open tab would never time out.
    o.Events.OnCheckSlidingExpiration = ctx =>
    {
        if (ctx.Request.Path.Equals("/api/auth" + AuthEndpoints.SessionPath, StringComparison.OrdinalIgnoreCase))
        {
            ctx.ShouldRenew = false;
        }

        return Task.CompletedTask;
    };
});
builder.Services.Configure<CookieAuthenticationOptions>(IdentityConstants.TwoFactorUserIdScheme, o =>
{
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = secureCookies ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
});
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(AuthEndpoints.MfaPolicy, p =>
    {
        // Desktop: two-factor is optional (the owner may turn it on); a server always requires it.
        p.RequireAuthenticatedUser();
        if (!desktop.Enabled)
        {
            p.RequireClaim("amr", "mfa");
        }
    });
builder.Services.AddAntiforgery(o =>
{
    o.HeaderName = "X-XSRF-TOKEN";
    o.Cookie.Name = secureCookies ? "__Host-pf-af" : "pf-af";
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = secureCookies ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
});

// ---- Rate limiting
var loginPermits = config.GetValue("RateLimits:LoginPerMinute", 10);
var globalPermits = config.GetValue("RateLimits:GlobalPerMinute", 600);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(AuthEndpoints.LoginRateLimit, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = loginPermits, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy("assistant", ctx => RateLimitPartition.GetFixedWindowLimiter("assistant",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) }));
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = globalPermits, Window = TimeSpan.FromMinutes(1) }));
});

builder.Services.AddHealthChecks().AddNpgSql(connectionString, name: "postgres", tags: ["ready"]);
builder.Services.AddHostedService<RecurringProposalJob>();
builder.Services.AddHostedService<InterestAccrualJob>();
builder.Services.AddHostedService<DailySnapshotJob>();
builder.Services.AddHostedService<IntradayPriceJob>();
builder.Services.AddHostedService<HistoryRebuildJob>();
builder.Services.AddHostedService<BrokerSyncService>();
builder.Services.AddHostedService<BankSyncService>();
builder.Services.AddHostedService<AiRecycleBinPurgeJob>();
builder.Services.Configure<HostOptions>(o =>
    o.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.Ignore);

var app = builder.Build();
if (embeddedPostgres is not null)
{
    app.Lifetime.ApplicationStopped.Register(embeddedPostgres.Stop);
}

if (args.Contains("--migrate"))
{
    await Database.MigrateAsync(app.Services);
    return 0;
}

if (app.Environment.IsDevelopment() || config.GetValue<bool>("Database:MigrateOnStartup"))
{
    await Database.MigrateAsync(app.Services);
}

app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseSecurityHeaders();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<AntiforgeryMiddleware>();

if (desktop.Enabled)
{
    app.UseDesktopWebApp();
    app.MapDesktopShutdown();
}

app.MapHealthChecks("/health/live", new() { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new() { Predicate = c => c.Tags.Contains("ready") });

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference();
}

var api = app.MapGroup("/api");
api.MapAuth();
api.MapAiGateway();

var owner = api.MapGroup("").RequireAuthorization(AuthEndpoints.MfaPolicy);
owner.MapFinanceEndpoints();
owner.MapReports();
owner.MapImports();
owner.MapInvestments();
owner.MapIntegrations();
owner.MapExports();
owner.MapAiManagement();
owner.MapNotifications();
owner.MapDataReset();

await app.RunAsync();
return 0;

public partial class Program;
