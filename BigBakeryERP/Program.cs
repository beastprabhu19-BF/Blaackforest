using System.Text;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using BigBakeryERP.Api.Data;
using BigBakeryERP.Api.Services;
using BigBakeryERP.Services;
using BigBakeryERP.Api.Middleware;
using Polly;
using StackExchange.Redis;
using BigBakeryERP.Api.Policies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Distributed;
using RedLockNet;
using RedLockNet.SERedis;
using RedLockNet.SERedis.Configuration;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

// Configuration
builder.Configuration.AddJsonFile("appsettings.json", optional: false, reloadOnChange: true);

// Add services to the container
builder.Services.AddRazorPages();
// THE FIX: Moved the AutoValidateAntiforgeryTokenAttribute to be a global MVC filter.
builder.Services.AddControllersWithViews(options =>
{
    // Automatically validate anti-forgery tokens on all POST requests for security
    options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
});
builder.Services.AddControllers();
builder.Services.AddHttpClient();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<BigBakeryERP.Services.IPermissionService, BigBakeryERP.Services.PermissionService>();
builder.Services.AddScoped<BigBakeryERP.Services.ICompanyService, BigBakeryERP.Services.CompanyService>();

// ERP HARDENED BACKEND SERVICES (ADO.NET)
builder.Services.AddScoped<BigBakeryERP.Services.ERP.AuditService>();
builder.Services.AddScoped<BigBakeryERP.Services.ERP.PermissionService>();
builder.Services.AddScoped<BigBakeryERP.Services.ERP.DemandService>();
builder.Services.AddScoped<BigBakeryERP.Services.ERP.StockService>();
builder.Services.AddScoped<BigBakeryERP.Services.ERP.ReturnService>();
builder.Services.AddScoped<BigBakeryERP.Services.ERP.DayClosingService>();
builder.Services.AddScoped<BigBakeryERP.Services.ERP.OcpPlanningService>(); // Stage 3 – OCP Planning

builder.Services.AddSession();

builder.Services.Configure<FormOptions>(options =>
{
    // Ensure the request body size is large enough (default is ~30MB)
    options.ValueCountLimit = 10000;
    options.MultipartBodyLengthLimit = 100 * 1024 * 1024; // 100 MB, just in case
});

// --- In Program.cs ---

// CHANGE THIS LINE: Set the default to JwtBearer
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    // REMOVE .AddCookie(...) ENTIRELY, or keep it if you need it for other things. For now, let's focus on JWT.
    .AddJwtBearer(options =>
    {
        // Your existing TokenValidationParameters are fine.
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(builder.Configuration["Jwt:Key"]!)),
            ValidateIssuer = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"],
            ValidateAudience = false,
            ClockSkew = TimeSpan.Zero,
            RoleClaimType = ClaimTypes.Role,
            NameClaimType = ClaimTypes.Name
        };

        // --- THIS IS THE FIX ---
        // Tell the service how to find the token and what to do if it fails.
        options.Events = new JwtBearerEvents
        {
            // First, tell it to read the token from your cookie
            OnMessageReceived = context =>
            {
                context.Token = context.Request.Cookies["X-Access-Token"];
                return Task.CompletedTask;
            },
            // Next, if authentication fails, redirect to the login page
            // instead of just returning a 401 Unauthorized error.
            OnChallenge = context =>
            {
                context.HandleResponse(); // Prevents the default 401 response
                context.Response.Redirect("/CompanyLogin");
                return Task.CompletedTask;
            }
        };
    });

// ... rest of your Program.cs
// Your existing services (Redis, Tenant, DbContext, etc.)
// Make Redis connection optional with graceful fallback
// Redis / Distributed Cache Configuration
var redisConnectionString = builder.Configuration["Redis:ConnectionString"];
bool useInMemory = string.IsNullOrEmpty(redisConnectionString) || redisConnectionString.Equals("InMemory", StringComparison.OrdinalIgnoreCase);

if (useInMemory)
{
    Console.WriteLine("Redis not configured or set to InMemory. Using DistributedMemoryCache.");
    builder.Services.AddDistributedMemoryCache();

    // Mock IConnectionMultiplexer if needed by other services, or handle null injection
    // Since RedisCacheService relies on IDistributedCache, it's fine.
    // However, if anything injects IConnectionMultiplexer directly, we should provide a dummy or check usage.
    // Based on review, only RedLock might need it. If RedLock is used, we need to disable it or mock it.
    // For now, let's just not register IConnectionMultiplexer if in memory, and rely on null checks in code.
}
else
{
    Console.WriteLine($"Configuring Redis with: {redisConnectionString}");
    try
    {
        // Register ConnectionMultiplexer for direct usage (e.g. RedLock)
        builder.Services.AddSingleton<IConnectionMultiplexer>(sp =>
        {
            var options = ConfigurationOptions.Parse(redisConnectionString);
            options.AbortOnConnectFail = false;
            options.ConnectTimeout = 5000;
            return ConnectionMultiplexer.Connect(options);
        });

        builder.Services.AddStackExchangeRedisCache(options =>
        {
            options.Configuration = redisConnectionString;
            options.InstanceName = "BigBakeryERP_";
        });
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Failed to configure Redis: {ex.Message}. Falling back to Memory Cache.");
        builder.Services.AddDistributedMemoryCache();
    }
}
builder.Services.AddSingleton<RedisCacheService>();
builder.Services.AddScoped<ITenantAccessor, HttpContextTenantAccessor>();
builder.Services.AddScoped<TenantProvisioningService>();


builder.Services.AddSingleton<IAsyncPolicy<IActionResult>>(sp =>
{
    var cache = sp.GetRequiredService<IDistributedCache>();
    var logger = sp.GetRequiredService<ILogger<Program>>();
    return IdempotencyPolicy.Create(cache, logger);
});

builder.Services.AddDbContext<MainDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("MainDb"))
           .EnableDetailedErrors());

builder.Services.AddSingleton<ActiveTokenManager>();
builder.Services.AddSingleton<IEmailService, EmailService>();

var app = builder.Build();

// Ensure DB
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<MainDbContext>();
    db.Database.EnsureCreated();

    // Stage 3 – OCP Planning Schema Init
    var ocpService = scope.ServiceProvider.GetRequiredService<BigBakeryERP.Services.ERP.OcpPlanningService>();
    await ocpService.InitializeSchemaAsync();
}

// Auto-register Razor Pages as Screens
try
{
    RegisterRazorPagesAsScreens(app.Services, builder.Configuration);
    Console.WriteLine("✓ Razor Pages auto-registration completed successfully.");
}
catch (Exception ex)
{
    Console.WriteLine($"⚠ Warning: Failed to register screens: {ex.Message}");
    // Don't crash the app if screen registration fails
}

void RegisterRazorPagesAsScreens(IServiceProvider serviceProvider, IConfiguration configuration)
{
    using var scope = serviceProvider.CreateScope();
    var actionDescriptors = scope.ServiceProvider
        .GetRequiredService<IActionDescriptorCollectionProvider>();

    var connectionString = configuration.GetConnectionString("MainDb");

    using var con = new NpgsqlConnection(connectionString);
    con.Open();

    int registeredCount = 0;
    int skippedCount = 0;

    foreach (var descriptor in actionDescriptors.ActionDescriptors.Items)
    {
        if (descriptor is PageActionDescriptor pageDescriptor)
        {
            string urlPath = pageDescriptor.ViewEnginePath;

            // Skip shared pages, partials, and special pages
            if (urlPath.Contains("/_") ||
                urlPath.Contains("/Shared") ||
                urlPath.Equals("/Error", StringComparison.OrdinalIgnoreCase) ||
                urlPath.Equals("/Logout", StringComparison.OrdinalIgnoreCase))
            {
                skippedCount++;
                continue;
            }

            string screenName = Path.GetFileNameWithoutExtension(urlPath);
            string screenCode = screenName.ToUpper().Replace(" ", "_");

            try
            {
                using var cmd = new NpgsqlCommand(@"
                    INSERT INTO tblScreen (ScreenName, ScreenCode, UrlPath, IsActive)
                    SELECT @ScreenName, @ScreenCode, @UrlPath, TRUE
                    WHERE NOT EXISTS (
                        SELECT 1 FROM tblScreen WHERE UrlPath = @UrlPath
                    )", con);

                cmd.Parameters.AddWithValue("@ScreenName", screenName);
                cmd.Parameters.AddWithValue("@ScreenCode", screenCode);
                cmd.Parameters.AddWithValue("@UrlPath", urlPath);

                int rowsAffected = cmd.ExecuteNonQuery();
                if (rowsAffected > 0)
                {
                    registeredCount++;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  Error registering {urlPath}: {ex.Message}");
            }
        }
    }

    Console.WriteLine($"  Registered: {registeredCount} new screens, Skipped: {skippedCount} pages");
}

// Middleware pipeline
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRouting();
app.UseSession();

// Use Authentication and Authorization
app.UseAuthentication();
app.UseMiddleware<TenantResolverMiddleware>();
app.UseMiddleware<ReportRoleTransformationMiddleware>();
app.UseAuthorization();

// Add conventional MVC routing
app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.MapControllers();
app.MapRazorPages();

app.Run();