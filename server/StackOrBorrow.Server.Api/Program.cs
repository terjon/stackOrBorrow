/*
 * File: Program.cs
 * Purpose: Entry point and ASP.NET Core host configuration for the Stack Or Borrow Server API, SignalR hubs, and background services.
 * Structure:
 *   - EF Core (SQLite/PostgreSQL), ASP.NET Core Identity, JWT Bearer auth (including SignalR query-string tokens), and AdminOnly policy
 *   - CORS, MVC controllers, and SignalR hubs configured with shared GameJsonSerializer options
 *   - Observability sink/logger, game engine, RoomManagerService, TokenService, IdleRoomCleanupService, and database/role/admin seeding
 */
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using StackOrBorrow.Core.Engine;
using StackOrBorrow.Core.Serialization;
using StackOrBorrow.Server.Api.Data;
using StackOrBorrow.Server.Api.Data.Entities;
using StackOrBorrow.Server.Api.Hubs;
using StackOrBorrow.Server.Api.Observability;
using StackOrBorrow.Server.Api.Services;

var builder = WebApplication.CreateBuilder(args);

// Database configuration (SQLite or PostgreSQL switch)
var dbProvider = builder.Configuration["Database:Provider"] ?? "Sqlite";
builder.Services.AddDbContext<StackOrBorrowDbContext>(options =>
{
    if (dbProvider.Equals("Postgres", StringComparison.OrdinalIgnoreCase)
        || dbProvider.Equals("PostgreSQL", StringComparison.OrdinalIgnoreCase))
    {
        var connStr = builder.Configuration.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("ConnectionStrings:Postgres is missing.");
        options.UseNpgsql(connStr);
    }
    else
    {
        var connStr = builder.Configuration.GetConnectionString("Sqlite") ?? "Data Source=stackorborrow.db";
        options.UseSqlite(connStr);
    }
});

// ASP.NET Core Identity
builder.Services
    .AddIdentityCore<PlayerAccount>(options =>
    {
        options.Password.RequireDigit = true;
        options.Password.RequiredLength = 8;
        options.Password.RequireNonAlphanumeric = false;
        options.User.RequireUniqueEmail = false;
    })
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<StackOrBorrowDbContext>()
    .AddDefaultTokenProviders();

// JWT Bearer Authentication
var jwtIssuer = builder.Configuration["Jwt:Issuer"] ?? "StackOrBorrow.Server";
var jwtAudience = builder.Configuration["Jwt:Audience"] ?? "StackOrBorrow.Clients";
var jwtKey = builder.Configuration["Jwt:SigningKey"]
    ?? throw new InvalidOperationException("Jwt:SigningKey is not configured.");

builder.Services
    .AddAuthentication(options =>
    {
        options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
    })
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtIssuer,
            ValidAudience = jwtAudience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey))
        };

        // Allow SignalR clients to pass the JWT in the access_token query string
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var accessToken = context.Request.Query["access_token"];
                var path = context.HttpContext.Request.Path;
                if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs"))
                {
                    context.Token = accessToken;
                }

                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddAuthorizationBuilder()
    .AddPolicy("AdminOnly", policy => policy.RequireRole("Admin"));

// CORS
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        if (allowedOrigins.Length > 0)
        {
            policy.WithOrigins(allowedOrigins)
                .AllowAnyHeader()
                .AllowAnyMethod()
                .AllowCredentials();
        }
        else
        {
            policy.AllowAnyOrigin()
                .AllowAnyHeader()
                .AllowAnyMethod();
        }
    });
});

// Controllers with shared GameJsonSerializer options
builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.PropertyNamingPolicy = GameJsonSerializer.DefaultOptions.PropertyNamingPolicy;
        options.JsonSerializerOptions.PropertyNameCaseInsensitive = GameJsonSerializer.DefaultOptions.PropertyNameCaseInsensitive;
        options.JsonSerializerOptions.WriteIndented = GameJsonSerializer.DefaultOptions.WriteIndented;
        foreach (var converter in GameJsonSerializer.DefaultOptions.Converters)
        {
            options.JsonSerializerOptions.Converters.Add(converter);
        }
    });

// SignalR with shared GameJsonSerializer options
builder.Services.AddSignalR()
    .AddJsonProtocol(options =>
    {
        options.PayloadSerializerOptions.PropertyNamingPolicy = GameJsonSerializer.DefaultOptions.PropertyNamingPolicy;
        options.PayloadSerializerOptions.PropertyNameCaseInsensitive = GameJsonSerializer.DefaultOptions.PropertyNameCaseInsensitive;
        options.PayloadSerializerOptions.WriteIndented = GameJsonSerializer.DefaultOptions.WriteIndented;
        foreach (var converter in GameJsonSerializer.DefaultOptions.Converters)
        {
            options.PayloadSerializerOptions.Converters.Add(converter);
        }
    });

// SQLite-backed observability infrastructure
builder.Services.AddSingleton<ISqliteObservabilitySink, SqliteObservabilitySink>();
builder.Services.AddHostedService<SqliteObservabilityWriterService>();
builder.Services.AddSingleton<ILoggerProvider, SqliteLoggerProvider>();

// Core game engine & server services
builder.Services.AddSingleton<IStackOrBorrowEngine, StackOrBorrowEngine>();
builder.Services.AddSingleton<IRoomManagerService, RoomManagerService>();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddHostedService<IdleRoomCleanupService>();

var app = builder.Build();

// Ensure database & seed roles / optional dev admin
await InitializeDatabaseAsync(app);

app.UseCors();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapHub<LobbyHub>("/hubs/lobby");
app.MapHub<GameRoomHub>("/hubs/gameroom");
app.MapHub<AdminHub>("/hubs/admin");

app.Run();

static async Task InitializeDatabaseAsync(WebApplication app)
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<StackOrBorrowDbContext>();
    await db.Database.EnsureCreatedAsync();

    var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
    foreach (var role in new[] { "Admin", "Player", "Guest" })
    {
        if (!await roleManager.RoleExistsAsync(role))
        {
            await roleManager.CreateAsync(new IdentityRole(role));
        }
    }

    var seedSection = app.Configuration.GetSection("SeedAdmin");
    if (seedSection.GetValue<bool>("Enabled"))
    {
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<PlayerAccount>>();
        var username = seedSection["Username"] ?? "admin";
        if (await userManager.FindByNameAsync(username) is null)
        {
            var admin = new PlayerAccount
            {
                UserName = username,
                Email = seedSection["Email"] ?? "admin@stackorborrow.local",
                DisplayName = seedSection["DisplayName"] ?? "Server Admin",
                CreatedAtUtc = DateTimeOffset.UtcNow
            };

            var createResult = await userManager.CreateAsync(admin, seedSection["Password"] ?? "AdminPassword123!");
            if (createResult.Succeeded)
            {
                await userManager.AddToRolesAsync(admin, ["Admin", "Player"]);
            }
        }
    }
}
