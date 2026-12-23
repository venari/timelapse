using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using timelapse.infrastructure;
using Microsoft.AspNetCore.Identity;
using timelapse.api.Areas.Identity.Data;
using timelapse.Services;
using Microsoft.OpenApi.Models;
using timelapse.api.Data;
using Serilog;
using Serilog.Sinks.Grafana.Loki;
using Microsoft.AspNetCore.DataProtection;

var builder = WebApplication.CreateBuilder(args);

// Logging: Serilog, to the console (Azure log stream) and - when Grafana:Loki:Password is set -
// to Grafana Cloud Loki. Levels come from the "Serilog" section of appsettings.json.
// The password is a Grafana Cloud access-policy token: dotnet user-secrets locally, an App
// Service setting (Grafana__Loki__Password) in Azure. Without it, logs go to the console only.
builder.Host.UseSerilog((ctx, cfg) =>
{
    cfg.ReadFrom.Configuration(ctx.Configuration).Enrich.FromLogContext();

    var loki = ctx.Configuration.GetSection("Grafana:Loki");
    var password = loki["Password"];
    if (!string.IsNullOrWhiteSpace(password))
    {
        // Sink failures (a wrong token gives 401) are otherwise silent; this puts them in the log stream.
        Serilog.Debugging.SelfLog.Enable(msg => Console.Error.WriteLine($"Serilog: {msg}"));
        cfg.WriteTo.GrafanaLoki(
            loki["Uri"]!,
            labels: new[]
            {
                new LokiLabel { Key = "app", Value = loki["App"] ?? "timelapse-api" },
                new LokiLabel { Key = "environment", Value = GrafanaEnvironment(ctx.Configuration, ctx.HostingEnvironment) },
            },
            propertiesAsLabels: new[] { "app", "environment" },
            credentials: new LokiCredentials { Login = loki["Login"]!, Password = password },
            // Trace ids line up with Faro's front-end traces (it sends traceparent on API calls).
            traceIdMode: LokiFieldDestination.StructuredMetadata,
            spanIdMode: LokiFieldDestination.StructuredMetadata);
    }
});

// Add services to the container.

// Data Protection keys encrypt sign-in cookies, Identity tokens (password reset, email
// confirmation) and the feed and storage credentials saved in the database. They're kept in the
// storage account, not on this machine, so every instance using the same storage account - the
// deployed app and a developer's local API pointed at the same database - can read what the
// others saved. A fixed application name, because the default is the install folder, which
// differs between machines. Each environment has its own storage account, so its own keys.
var dataProtection = builder.Services.AddDataProtection()
    .SetApplicationName(builder.Configuration["DataProtection:ApplicationName"] ?? "timelapse");
var keysConnection = builder.Configuration["DataProtection:ConnectionString"] ?? builder.Configuration["STORAGE_CONNECTION_STRING"];
if (builder.Configuration.GetValue("DataProtection:KeysInStorage", true) && !string.IsNullOrEmpty(keysConnection))
{
    var keysContainer = new Azure.Storage.Blobs.BlobContainerClient(keysConnection, builder.Configuration["DataProtection:Container"] ?? "dataprotection");
    try
    {
        keysContainer.CreateIfNotExists();
    }
    catch (Exception ex)
    {
        // Not fatal here: Data Protection reports it when it first needs the keys. No fallback
        // to local keys - that would quietly bring back the mismatch this exists to avoid.
        // (Serilog isn't set up yet this early; App Service's log stream shows stderr.)
        Console.Error.WriteLine($"Couldn't create the Data Protection keys container '{keysContainer.Name}': {ex.Message}");
    }
    dataProtection.PersistKeysToAzureBlobStorage(keysContainer.GetBlobClient("keys.xml"));
}

// Identity without its built-in UI - sign-in, password reset and account settings are React
// pages backed by AuthController and AccountController. (AddDefaultIdentity would bring the
// stock Razor pages back, including an open Register page; accounts are only created by
// accepting a team invitation.)
builder.Services.AddIdentity<AppUser, IdentityRole>(options =>
{
    options.SignIn.RequireConfirmedAccount = true;
    // The database's Identity key columns are varchar(128) - what AddDefaultIdentity set. Keep it
    // so the model matches (without it, migrations try to widen them to text).
    options.Stores.MaxLengthForKeys = 128;
})
    .AddEntityFrameworkStores<AppDbContext>()
    .AddDefaultTokenProviders();

// SameSite=None (with Secure, since the app already forces HTTPS via UseHttpsRedirection)
// so the auth cookie still flows to the API from the Vite dev server, which - because it's
// served over plain http while the API is https - counts as cross-site under browsers'
// schemeful-same-site rules and wouldn't otherwise receive a Lax/Strict cookie at all.
// Non-API requests that need a sign-in go to the React login page.
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.SameSite = SameSiteMode.None;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.LoginPath = "/login";
    options.AccessDeniedPath = "/dashboard";
    options.ReturnUrlParameter = "returnUrl";
    // API calls get a plain 401/403 instead of a redirect to the Identity login/access-denied
    // page - the React app's axios interceptor sends the user to its own login on 401.
    options.Events.OnRedirectToLogin = context =>
    {
        if (context.Request.Path.StartsWithSegments("/api"))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        }
        context.Response.Redirect(context.RedirectUri);
        return Task.CompletedTask;
    };
    options.Events.OnRedirectToAccessDenied = context =>
    {
        if (context.Request.Path.StartsWithSegments("/api"))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }
        context.Response.Redirect(context.RedirectUri);
        return Task.CompletedTask;
    };
});


builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Description = "JWT Authorization header using the Bearer scheme. Example: \"Authorization: Bearer {token}\"",
        Name = "api-key",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.ApiKey
    });

    c.AddSecurityRequirement(new OpenApiSecurityRequirement()
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            new string[] {}
        }
    });

});

builder.Services.AddControllers()
    .AddJsonOptions(options =>{
    options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    options.JsonSerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles;
});

// builder.Services.AddEnvironmentVariables();
// builder.AddEnvironmentVariables();

builder.Services.AddDbContext<AppDbContext>();
builder.Services.AddScoped<timelapse.api.Services.DeviceUpdateService>();
// FirmwareService caches in memory. (AddRazorPages used to register this as a side effect.)
builder.Services.AddMemoryCache();
builder.Services.AddScoped<timelapse.api.Services.FirmwareService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<timelapse.api.Services.AccessService>();
// GET /healthz - see DatabaseHealthCheck.
builder.Services.AddHealthChecks()
    .AddCheck<timelapse.api.Services.DatabaseHealthCheck>("database");
// Emails to event subscribers, sent in the background after an event is created.
builder.Services.AddSingleton<timelapse.api.Services.EventNotificationQueue>();
builder.Services.AddScoped<timelapse.api.Services.EventNotificationService>();
builder.Services.AddHostedService<timelapse.api.Services.EventNotificationWorker>();
// External imagery feeds: photos fetched from elsewhere on a schedule (see ExternalFeed). To add
// a kind of source, implement IImagerySource and register it here - see ImagerySource.cs.
builder.Services.AddSingleton<timelapse.api.ExternalImagery.SafeHttp>();
builder.Services.AddSingleton<timelapse.api.ExternalImagery.HttpImagerySource>();
builder.Services.AddSingleton<timelapse.api.ExternalImagery.IImagerySource>(sp => sp.GetRequiredService<timelapse.api.ExternalImagery.HttpImagerySource>());
builder.Services.AddSingleton<timelapse.api.ExternalImagery.WebPageImagerySource>();
builder.Services.AddSingleton<timelapse.api.ExternalImagery.IImagerySource>(sp => sp.GetRequiredService<timelapse.api.ExternalImagery.WebPageImagerySource>());
builder.Services.AddSingleton<timelapse.api.ExternalImagery.ImagerySourceRegistry>();
builder.Services.AddSingleton<timelapse.api.ExternalImagery.FeedSecretProtector>();
// Teams' own photo storage (see StorageLocation). Add a provider here to offer it.
builder.Services.AddSingleton<timelapse.api.Storage.IStorageProvider, timelapse.api.Storage.S3StorageProvider>();
builder.Services.AddSingleton<timelapse.api.Storage.IStorageProvider, timelapse.api.Storage.AzureBlobStorageProvider>();
builder.Services.AddSingleton<timelapse.api.Storage.StorageProviderRegistry>();
builder.Services.AddSingleton<timelapse.api.Storage.StorageSecretProtector>();
builder.Services.AddSingleton<timelapse.api.Storage.ImageStorage>();
// Reads dates and times burnt into feed photos (in-process OCR; loads its model on first use).
builder.Services.AddSingleton<timelapse.api.ExternalImagery.OverlayTextReader>();
builder.Services.AddScoped<timelapse.api.ExternalImagery.ExternalFeedPoller>();
builder.Services.AddHostedService<timelapse.api.ExternalImagery.ExternalFeedWorker>();

builder.Services.AddTransient<IEmailSender, EmailSender>();
builder.Services.Configure<AuthMessageSenderOptions>(builder.Configuration);
// Email branding (logo, colour, names) - the "Email" section; defaults in EmailBrandOptions.
BrandedEmail.Brand = builder.Configuration.GetSection("Email").Get<EmailBrandOptions>() ?? new EmailBrandOptions();

// Configure CORS for React front-end
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowReactApp",
        policy =>
        {
            policy.WithOrigins("http://localhost:5173", "http://localhost:3000") // Vite default port is 5173
                  .AllowAnyHeader()
                  .AllowAnyMethod()
                  .AllowCredentials()
                  // Read by the web app's version footer (dev, where the API is another origin).
                  .WithExposedHeaders("X-App-Version");
        });
});

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    // No error page to show any more: API callers get JSON, anything else a bare message. The
    // middleware has already logged the exception (with this request's trace id); the trace id
    // goes back to the caller too, so a reported failure can be found in Grafana.
    app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
    {
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        var traceId = System.Diagnostics.Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
        if (context.Request.Path.StartsWithSegments("/api"))
            await context.Response.WriteAsJsonAsync(new { error = "Something went wrong on the server. Please try again.", traceId });
        else
            await context.Response.WriteAsync($"Something went wrong on the server. Please try again. (Trace id {traceId})");
    }));
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();

app.UseStaticFiles();

// One log line per request (method, path, status, time taken), after static files so the
// JS/CSS bundle doesn't flood it. Replaces ASP.NET's own chattier request logging.
app.UseSerilogRequestLogging(options =>
{
    options.EnrichDiagnosticContext = (diag, http) =>
        diag.Set("UserName", http.User.Identity?.Name ?? "anonymous");
    // Health probes (App Service pings /healthz every minute) stay out of the log unless they fail.
    options.GetLevel = (http, elapsed, ex) =>
        ex != null || http.Response.StatusCode >= 500 ? Serilog.Events.LogEventLevel.Error
        : http.Request.Path.StartsWithSegments("/healthz") ? Serilog.Events.LogEventLevel.Verbose
        : Serilog.Events.LogEventLevel.Information;
});

app.UseCors("AllowReactApp");

app.UseRouting();
app.UseAuthentication();
// Tag every log event in the request with the signed-in user, so Grafana can filter by user.
app.Use(async (ctx, next) =>
{
    using (Serilog.Context.LogContext.PushProperty("UserName", ctx.User.Identity?.Name ?? "anonymous"))
        await next(ctx);
});
// The git commit this build came from (the deploy workflow publishes with SourceRevisionId; a
// local build gets it from the SDK). Sent as X-App-Version: on /healthz, so the workflow can wait
// for the version it just deployed rather than taking the old one - which keeps answering for a
// minute or two - as success; and on signed-in users' responses, for the web app's version footer
// (see timelapse.web lib/version.ts). Not on the boards' (anonymous) ones: bytes cost on cellular.
var appVersion = typeof(Program).Assembly
    .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
    .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
    .FirstOrDefault()?.InformationalVersion is string informational && informational.Contains('+')
        ? informational[(informational.IndexOf('+') + 1)..]
        : "unknown";
app.Use(async (ctx, next) =>
{
    ctx.Response.OnStarting(() =>
    {
        if (ctx.User.Identity?.IsAuthenticated == true) ctx.Response.Headers["X-App-Version"] = appVersion;
        return Task.CompletedTask;
    });
    await next(ctx);
});
app.UseAuthorization();

// The React app (timelapse.web) is the whole UI.
app.MapGet("/", () => Results.Redirect("/dashboard"));

// 200 "Healthy" once the database answers, else 503 "Unhealthy" - see DatabaseHealthCheck.
app.MapHealthChecks("/healthz", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    ResponseWriter = async (http, report) =>
    {
        http.Response.Headers["X-App-Version"] = appVersion;
        http.Response.ContentType = "text/plain";
        await http.Response.WriteAsync(report.Status.ToString());
    },
}).AllowAnonymous();

// The old Identity (Razor) account pages. Links to them are still in people's inboxes and
// bookmarks, so send them to the React equivalents, keeping the query string - the tokens use
// the same encoding.
app.MapGet("/Identity/Account/{*page}", (string? page, HttpRequest request) =>
{
    var target = (page ?? "").Split('/')[0].ToLowerInvariant() switch
    {
        "forgotpassword" => "/forgot-password",
        "resetpassword" => "/reset-password",
        "confirmemail" or "resendemailconfirmation" => "/confirm-email",
        "confirmemailchange" => "/confirm-email-change",
        "manage" => "/account",
        _ => "/login",
    };
    return Results.Redirect(target + request.QueryString);
});

app.MapFallbackToFile("/dashboard", "dist/index.html");
app.MapFallbackToFile("/dashboard/{*path}", "dist/index.html");
app.MapFallbackToFile("/device/{*path}", "dist/index.html");
app.MapFallbackToFile("/site/{*path}", "dist/index.html");
app.MapFallbackToFile("/cameras", "dist/index.html");
app.MapFallbackToFile("/cameras/{*path}", "dist/index.html");
app.MapFallbackToFile("/teams", "dist/index.html");
app.MapFallbackToFile("/team/{*path}", "dist/index.html");
app.MapFallbackToFile("/invite/{*path}", "dist/index.html");
app.MapFallbackToFile("/image-view/{*path}", "dist/index.html");
app.MapFallbackToFile("/telemetry/{*path}", "dist/index.html");
app.MapFallbackToFile("/logs/{*path}", "dist/index.html");
app.MapFallbackToFile("/login", "dist/index.html");
app.MapFallbackToFile("/forgot-password", "dist/index.html");
app.MapFallbackToFile("/reset-password", "dist/index.html");
app.MapFallbackToFile("/confirm-email", "dist/index.html");
app.MapFallbackToFile("/confirm-email-change", "dist/index.html");
app.MapFallbackToFile("/account", "dist/index.html");
// Public installer helper - copies phone GPS coords for the camera setup-AP page.
app.MapFallbackToFile("/locate", "dist/index.html");
app.MapFallbackToFile("/event", "dist/index.html");
app.MapFallbackToFile("/event/{*path}", "dist/index.html");
app.MapFallbackToFile("/firmware-updates", "dist/index.html");

app.MapSwagger();
app.UseSwaggerUI();

app.UseEndpoints(endpoints =>
{
    endpoints.MapControllers();
});

try
{
    using (var scope = app.Services.CreateScope())
    {
        var services = scope.ServiceProvider;
        var context = services.GetRequiredService<AppDbContext>();    
        var userManager = services.GetRequiredService<UserManager<AppUser>>();
        var roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();
        DbInitializer.Initialize(context, userManager, roleManager, builder.Configuration);
    }
}
catch (Exception ex)
{
    var logger = app.Services.GetRequiredService<ILogger<Program>>();
    logger.LogError(ex, "An error occurred while seeding the database.");
}


app.Run();

// The environment label in Grafana (Loki and Faro): Grafana:Environment, else the ASP.NET one.
static string GrafanaEnvironment(IConfiguration config, IHostEnvironment env) =>
    config["Grafana:Environment"] is { Length: > 0 } name ? name : env.EnvironmentName;
