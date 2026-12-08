using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using timelapse.infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using timelapse.api.Areas.Identity.Data;
using timelapse.Services;
using Microsoft.OpenApi.Models;
using timelapse.api.Data;
using Serilog;
using Serilog.Sinks.Grafana.Loki;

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
builder.Services.AddRazorPages();

builder.Services.AddDefaultIdentity<AppUser>(options =>
{
    options.SignIn.RequireConfirmedAccount = true;
})
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<AppDbContext>();

// SameSite=None (with Secure, since the app already forces HTTPS via UseHttpsRedirection)
// so the auth cookie still flows to the API from the Vite dev server, which - because it's
// served over plain http while the API is https - counts as cross-site under browsers'
// schemeful-same-site rules and wouldn't otherwise receive a Lax/Strict cookie at all. Safe
// for the existing same-site Razor Pages flows too: None is a strict superset of Lax.
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.SameSite = SameSiteMode.None;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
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
builder.Services.AddScoped<timelapse.api.Services.FirmwareService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<timelapse.api.Services.AccessService>();

builder.Services.AddTransient<IEmailSender, EmailSender>();
builder.Services.Configure<AuthMessageSenderOptions>(builder.Configuration);

// Configure CORS for React front-end
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowReactApp",
        policy =>
        {
            policy.WithOrigins("http://localhost:5173", "http://localhost:3000") // Vite default port is 5173
                  .AllowAnyHeader()
                  .AllowAnyMethod()
                  .AllowCredentials();
        });
});

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();
// AddDefaultIdentity ships built-in versions of these pages, and deleting our scaffolded copies
// just brings the built-in ones back - including an open, anonymous Register page. Accounts are
// only created by accepting a team invitation (TeamMembersController), and there are no external
// login providers, so refuse them outright.
string[] disabledIdentityPages = {
    "/Identity/Account/Register",
    "/Identity/Account/RegisterConfirmation",
    "/Identity/Account/ExternalLogin",
    "/Identity/Account/Manage/ExternalLogins",
};
app.Use(async (context, next) => {
    if (disabledIdentityPages.Any(p => context.Request.Path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase))) {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    await next();
});

app.UseStaticFiles();

// One log line per request (method, path, status, time taken), after static files so the
// JS/CSS bundle doesn't flood it. Replaces ASP.NET's own chattier request logging.
app.UseSerilogRequestLogging(options =>
{
    options.EnrichDiagnosticContext = (diag, http) =>
        diag.Set("UserName", http.User.Identity?.Name ?? "anonymous");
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
app.UseAuthorization();

app.MapRazorPages();

// The React app (timelapse.web) is the UI. The only Razor Pages left are the Identity
// account pages (Areas/Identity) and the error page.
app.MapGet("/", () => Results.Redirect("/dashboard"));

app.MapFallbackToFile("/dashboard", "dist/index.html");
app.MapFallbackToFile("/dashboard/{*path}", "dist/index.html");
app.MapFallbackToFile("/device/{*path}", "dist/index.html");
app.MapFallbackToFile("/site/{*path}", "dist/index.html");
app.MapFallbackToFile("/cameras", "dist/index.html");
app.MapFallbackToFile("/teams", "dist/index.html");
app.MapFallbackToFile("/team/{*path}", "dist/index.html");
app.MapFallbackToFile("/invite/{*path}", "dist/index.html");
app.MapFallbackToFile("/image-view/{*path}", "dist/index.html");
app.MapFallbackToFile("/telemetry/{*path}", "dist/index.html");
app.MapFallbackToFile("/logs/{*path}", "dist/index.html");
app.MapFallbackToFile("/login", "dist/index.html");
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
    // endpoints.MapRazorPages();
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
