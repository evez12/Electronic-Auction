using System.Text;
using System.Threading.RateLimiting;
using AuctionApi.Data;
using AuctionApi.Domain;
using AuctionApi.Infrastructure;
using AuctionApi.Security;
using AuctionApi.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// ---------- Logging (console + rolling file, never logs passwords or tokens) ----------
builder.Host.UseSerilog((ctx, logger) => logger
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft.AspNetCore", Serilog.Events.LogEventLevel.Warning)
    .MinimumLevel.Override("Microsoft.EntityFrameworkCore", Serilog.Events.LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .WriteTo.File(
        Path.Combine(ctx.HostingEnvironment.ContentRootPath, "logs", "auction-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 14,
        shared: true));

builder.WebHost.ConfigureKestrel(o =>
{
    o.AddServerHeader = false;                    // do not advertise the server software
    o.Limits.MaxRequestBodySize = 64 * 1024;      // small bodies only
});

// ---------- Database (SQLite + EF Core, parameterized queries only) ----------
builder.Services.AddDbContext<AuctionDbContext>((sp, options) =>
    options.UseSqlite(DatabaseConfig.BuildConnectionString(
        sp.GetRequiredService<IConfiguration>(),
        sp.GetRequiredService<IHostEnvironment>())));

// ---------- Application services ----------
builder.Services.AddSingleton<IPasswordHasher<AppUser>, PasswordHasher<AppUser>>();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddSingleton<IntegrityService>();
builder.Services.AddScoped<AuctionService>();
builder.Services.AddScoped<BiddingService>();
builder.Services.AddHostedService<AuctionClosingService>();

// ---------- Authentication: JWT bearer (settings are read lazily so secrets come from user-secrets / env) ----------
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IConfiguration>((options, cfg) =>
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(cfg["Jwt:Key"]!)),
            ValidateIssuer = true,
            ValidIssuer = cfg["Jwt:Issuer"],
            ValidateAudience = true,
            ValidAudience = cfg["Jwt:Audience"],
            ValidateLifetime = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ValidAlgorithms = new[] { SecurityAlgorithms.HmacSha256 },
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = "name",
            RoleClaimType = "role"
        };
        options.Events = new JwtBearerEvents
        {
            OnAuthenticationFailed = context =>
            {
                var log = context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Auth");
                log.LogWarning("JWT validation failed: {Reason}", context.Exception.GetType().Name);
                return Task.CompletedTask;
            }
        };
    });

// ---------- Authorization: role policy + resource-based policy ----------
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(Policies.AdminOnly, p => p.RequireRole(Roles.Admin));
    options.AddPolicy(Policies.AuctionOwnerOrAdmin, p => p.AddRequirements(new AuctionOwnerOrAdminRequirement()));
});
builder.Services.AddSingleton<IAuthorizationHandler, AuctionOwnerOrAdminHandler>();

// ---------- Rate limiting (fixed window; limits come from configuration) ----------
builder.Services.AddRateLimiter(_ => { });
builder.Services.AddOptions<RateLimiterOptions>().Configure<IConfiguration>((options, cfg) =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, token) =>
    {
        var http = context.HttpContext;
        var log = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("RateLimiting");
        log.LogWarning("Rate limit exceeded: {Path} from {Ip}", http.Request.Path.Value, http.Connection.RemoteIpAddress?.ToString());

        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            http.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString();
        }

        http.Response.ContentType = "application/problem+json";
        await http.Response.WriteAsync("{\"title\":\"Too many requests. Please slow down.\",\"status\":429}", token);
    };

    options.AddPolicy("auth", http => RateLimitPartition.GetFixedWindowLimiter(
        ClientIp(http),
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = cfg.GetValue("RateLimiting:Auth:PermitLimit", 5),
            Window = TimeSpan.FromSeconds(cfg.GetValue("RateLimiting:Auth:WindowSeconds", 60)),
            QueueLimit = 0
        }));

    options.AddPolicy("bids", http => RateLimitPartition.GetFixedWindowLimiter(
        http.User.FindFirst("sub")?.Value ?? ClientIp(http),
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = cfg.GetValue("RateLimiting:Bids:PermitLimit", 10),
            Window = TimeSpan.FromSeconds(cfg.GetValue("RateLimiting:Bids:WindowSeconds", 10)),
            QueueLimit = 0
        }));

    static string ClientIp(HttpContext http) => http.Connection.RemoteIpAddress?.ToString() ?? "unknown";
});

// ---------- MVC + Swagger ----------
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Secure Electronic Auction API",
        Version = "v1",
        Description = "Auction API with JWT, server-side bid validation, tamper-evident bid history, rate limiting " +
                      "and resource-based authorization. Controllers named 'Vulnerable' are an intentional security lab."
    });
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Paste the access token returned by POST /api/auth/login."
    });
    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" } },
            Array.Empty<string>()
        }
    });

    var xml = Path.Combine(AppContext.BaseDirectory, "AuctionApi.xml");
    if (File.Exists(xml)) options.IncludeXmlComments(xml);
});

var app = builder.Build();

// ---------- Secrets must exist (fail fast, never fall back to a default key) ----------
StartupChecks.RequireSecret(app.Configuration, "Jwt:Key", 32);
StartupChecks.RequireSecret(app.Configuration, "Integrity:Key", 32);

// ---------- Create database + optional admin seed ----------
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AuctionDbContext>();
    await db.Database.EnsureCreatedAsync();
    await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");

    var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<AppUser>>();
    await DbSeeder.SeedAdminAsync(db, hasher, app.Configuration, app.Logger);
}

// ---------- HTTP pipeline ----------
app.Use(async (ctx, next) =>
{
    var headers = ctx.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["X-Frame-Options"] = "DENY";
    headers["Referrer-Policy"] = "no-referrer";
    if (ctx.Request.Path.StartsWithSegments("/api"))
    {
        headers["Cache-Control"] = "no-store";
    }
    if (!ctx.Request.Path.StartsWithSegments("/swagger"))
    {
        headers["Content-Security-Policy"] =
            "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'";
    }
    await next();
});

app.UseMiddleware<ExceptionHandlingMiddleware>();
app.UseSerilogRequestLogging();

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}
app.UseHttpsRedirection();

app.UseDefaultFiles();
app.UseStaticFiles();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.MapControllers();

app.Run();

/// <summary>Required so the integration test project can start the API in memory.</summary>
public partial class Program { }

public static class DbSeeder
{
    public static async Task SeedAdminAsync(AuctionDbContext db, IPasswordHasher<AppUser> hasher, IConfiguration cfg, Microsoft.Extensions.Logging.ILogger log)
    {
        var password = cfg["Seed:AdminPassword"];
        if (string.IsNullOrWhiteSpace(password))
        {
            log.LogInformation("Seed:AdminPassword is not set; no administrator was created.");
            return;
        }

        var username = cfg["Seed:AdminUsername"] ?? "admin";
        if (await db.Users.AnyAsync(u => u.Username == username)) return;

        var admin = new AppUser { Username = username, Email = $"{username}@auction.local", Role = Roles.Admin };
        admin.PasswordHash = hasher.HashPassword(admin, password);
        db.Users.Add(admin);
        await db.SaveChangesAsync();
        log.LogInformation("Administrator account '{Username}' created.", username);
    }
}
