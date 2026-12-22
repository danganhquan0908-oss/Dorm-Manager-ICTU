using System.Text;
using System.Security.Cryptography;
using DormFix.Api.Middlewares;
using DormFix.Api.Services;
using DormFix.Api.BackgroundServices;
using DormFix.Api.Testing;
using DormFix.Application.Interfaces;
using DormFix.Application.Services;
using DormFix.Application.Services.TriageRules;
using DormFix.Domain.Enums;
using DormFix.Domain.Interfaces;
using DormFix.Infrastructure.Data;
using DormFix.Infrastructure.Hubs;
using DormFix.Infrastructure.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);

var keysDirectory = Path.Combine(builder.Environment.ContentRootPath, ".aspnet-keys");
Directory.CreateDirectory(keysDirectory);
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(keysDirectory));

var rawDefaultConnection = builder.Configuration.GetConnectionString("DefaultConnection");
var databaseUrlEnv = builder.Configuration["DATABASE_URL"];
var configuredConnection = !string.IsNullOrWhiteSpace(databaseUrlEnv) ? databaseUrlEnv : rawDefaultConnection;
var configuredProvider = (builder.Configuration["DatabaseProvider"] ?? string.Empty).Trim();
var usePostgresDatabase =
    configuredProvider.Equals("PostgreSQL", StringComparison.OrdinalIgnoreCase)
    || configuredProvider.Equals("Postgres", StringComparison.OrdinalIgnoreCase)
    || configuredProvider.Equals("Npgsql", StringComparison.OrdinalIgnoreCase)
    || (!string.IsNullOrWhiteSpace(configuredConnection)
        && (configuredConnection.TrimStart().StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
            || configuredConnection.TrimStart().StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase)
            || configuredConnection.Contains("Host=", StringComparison.OrdinalIgnoreCase)));

var usePlaywrightDatabase = builder.Configuration.GetValue<bool>("DormFix:Testing:UseSqliteDatabase");
if (usePlaywrightDatabase)
{
    if (!builder.Environment.IsDevelopment())
        throw new InvalidOperationException("The Playwright SQLite database is only available in Development.");
    if (builder.Configuration.GetValue<bool>("StudentAccounts:Enabled"))
        throw new InvalidOperationException("The Playwright SQLite database must not read the configured student account database.");
    var testConnection = builder.Configuration.GetConnectionString("TestConnection");
    if (string.IsNullOrWhiteSpace(testConnection))
        throw new InvalidOperationException("Set ConnectionStrings__TestConnection for the isolated Playwright database.");
    builder.Services.AddDbContext<DormFixDbContext>(options => options.UseSqlite(testConnection));
}
else if (usePostgresDatabase)
{
    if (string.IsNullOrWhiteSpace(configuredConnection))
        throw new InvalidOperationException("Set DATABASE_URL or ConnectionStrings__DefaultConnection for PostgreSQL.");

    AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
    var npgsqlConnection = NormalizePostgresConnectionString(configuredConnection);
    builder.Services.AddDbContext<DormFixDbContext>(options => options.UseNpgsql(npgsqlConnection));
}
else
{
    if (string.IsNullOrWhiteSpace(configuredConnection))
        throw new InvalidOperationException("Set ConnectionStrings__DefaultConnection in environment configuration.");

    // The resident workflows require explicit serializable transactions. Do not enable
    // the default SQL Server retry strategy here: it rejects user-managed transactions.
    builder.Services.AddDbContext<DormFixDbContext>(options => options.UseSqlServer(configuredConnection));
}
builder.Services.AddScoped<IDormFixDbContext>(services => services.GetRequiredService<DormFixDbContext>());

if (builder.Configuration.GetValue<bool>("StudentAccounts:Enabled"))
{
    var configuredStudentDatabasePath = builder.Configuration["StudentAccounts:DatabasePath"] ?? "../../database/dormfix.db";
    var studentDatabasePath = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, configuredStudentDatabasePath));
    if (!File.Exists(studentDatabasePath))
        throw new FileNotFoundException("The configured student account database was not found.", studentDatabasePath);

    var studentDatabaseConnection = new SqliteConnectionStringBuilder
    {
        DataSource = studentDatabasePath,
        Mode = SqliteOpenMode.ReadWrite,
        Cache = SqliteCacheMode.Shared
    }.ToString();
    builder.Services.AddDbContext<StudentAccountsDbContext>(options => options.UseSqlite(studentDatabaseConnection));
    builder.Services.AddScoped<IStudentAccountStore, SqliteStudentAccountStore>();
}
else
{
    builder.Services.AddScoped<IStudentAccountStore, DisabledStudentAccountStore>();
}

builder.Services.AddSingleton<IPasswordHasher, PasswordHasher>();
builder.Services.AddScoped<ITokenService, TokenService>();
builder.Services.AddMemoryCache();
builder.Services.AddHttpClient(MicrosoftSsoService.HttpClientName, client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddHttpClient(PrivateNoticeTranslationProvider.HttpClientName, client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
});
builder.Services.AddHttpClient(CloudinaryMediaStorage.HttpClientName, client =>
{
    client.Timeout = TimeSpan.FromSeconds(90);
});
builder.Services.Configure<MicrosoftAuthOptions>(builder.Configuration.GetSection(MicrosoftAuthOptions.SectionName));
builder.Services.AddSingleton<IMicrosoftSsoService, MicrosoftSsoService>();
builder.Services.AddScoped<StudentAccountSynchronizer>();
builder.Services.AddSingleton(services =>
{
    var configuration = services.GetRequiredService<IConfiguration>();
    return new LoginAttemptTracker(
        configuration.GetValue("Security:LoginFailureThreshold", 5),
        configuration.GetValue("Security:LoginAttemptWindowMinutes", 15),
        configuration.GetValue("Security:LoginLockoutMinutes", 15));
});
builder.Services.AddScoped<IResidentWorkbookReader, ExcelService>();
builder.Services.AddScoped<IResidentCredentialEmailSender, EmailService>();
builder.Services.AddScoped<IParkingExpiryEmailSender, EmailService>();
builder.Services.AddScoped<ResidentCredentialService>();
builder.Services.AddScoped<ResidentImportService>(services => new ResidentImportService(
    services.GetRequiredService<IDormFixDbContext>(),
    services.GetRequiredService<IResidentWorkbookReader>(),
    services.GetRequiredService<ResidentCredentialService>(),
    services.GetRequiredService<IResidentCredentialEmailSender>(),
    services.GetRequiredService<IConfiguration>().GetValue<bool>("Security:CredentialIssuanceApproved")));
builder.Services.AddScoped<IncidentService>();
builder.Services.AddScoped<SosService>();
builder.Services.AddSingleton<ISePayService, SePayService>();
builder.Services.AddScoped<IUtilityWorkbookReader, UtilityWorkbookReader>();
builder.Services.AddScoped<BillingService>();
builder.Services.AddScoped<UtilityImportService>();
builder.Services.AddScoped<ParkingService>();
builder.Services.AddScoped<SePayWebhookService>();
builder.Services.AddSingleton<ITranslationService, PrivateNoticeTranslationProvider>();
builder.Services.AddScoped<NoticeService>();
builder.Services.AddScoped<NoticeTranslationService>();

builder.Services.AddTransient<ITriageRule, EmergencyKeywordRule>();
builder.Services.AddTransient<ITriageRule, CategoryMatrixRule>();
builder.Services.AddTransient<ITriageRule, DefaultFallbackRule>();
builder.Services.AddScoped<IAutoTriageEngine, AutoTriageEngine>();
builder.Services.AddSignalR(options => options.EnableDetailedErrors = builder.Environment.IsDevelopment());
builder.Services.AddSingleton<WardenConnectionRegistry>();
builder.Services.AddScoped<INotificationDispatcher, SignalRNotificationDispatcher>();
builder.Services.AddSingleton<CloudinaryMediaStorage>();
builder.Services.AddSingleton<IncidentAttachmentStorage>();
builder.Services.AddSingleton<ParkingEvidenceStorage>();
builder.Services.AddHostedService<IncidentAutoCloseWorker>();
builder.Services.AddHostedService<IncidentVideoRetentionWorker>();
builder.Services.AddHostedService<ParkingExpiryReminderWorker>();

var jwtSecret = builder.Configuration["Jwt:SecretKey"];
if (string.IsNullOrWhiteSpace(jwtSecret) || Encoding.UTF8.GetByteCount(jwtSecret) < 32)
{
    if (!builder.Environment.IsDevelopment())
        throw new InvalidOperationException("Set Jwt__SecretKey to an environment-provided value of at least 32 bytes.");

    jwtSecret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
    builder.Configuration["Jwt:SecretKey"] = jwtSecret;
}
var jwtIssuer = builder.Configuration["Jwt:Issuer"] ?? "DormFixApi";
var jwtAudience = builder.Configuration["Jwt:Audience"] ?? "DormFixClients";

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
    options.SaveToken = true;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidIssuer = jwtIssuer,
        ValidateAudience = true,
        ValidAudience = jwtAudience,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret)),
        ClockSkew = TimeSpan.FromMinutes(1)
    };
    options.Events = new JwtBearerEvents
    {
        OnMessageReceived = context =>
        {
            var accessToken = context.Request.Query["access_token"];
            if (!string.IsNullOrEmpty(accessToken) && context.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                context.Token = accessToken;
            return Task.CompletedTask;
        }
    };
});

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("SuperAdminOnly", policy => policy.RequireRole(UserRole.SuperAdmin.ToString()));
    options.AddPolicy("WardenOrSuperAdmin", policy => policy.RequireRole(UserRole.Warden.ToString(), UserRole.SuperAdmin.ToString()));
    options.AddPolicy("ParkingStaffOrSuperAdmin", policy => policy.RequireRole(UserRole.ParkingStaff.ToString(), UserRole.SuperAdmin.ToString()));
    options.AddPolicy("StudentOnly", policy => policy.RequireRole(UserRole.Student.ToString()));
});

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor
        | ForwardedHeaders.XForwardedProto
        | ForwardedHeaders.XForwardedHost;
    options.ForwardLimit = null;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options => options.AddPolicy("ClientOrigins", policy =>
{
    if (allowedOrigins.Length > 0) policy.WithOrigins(allowedOrigins);
    else policy.WithOrigins("http://localhost:5000", "http://localhost:5173", "https://localhost", "capacitor://localhost");
    policy.AllowAnyHeader().AllowAnyMethod().AllowCredentials();
}));

builder.Services.AddControllers().AddJsonOptions(options =>
{
    options.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
    options.JsonSerializerOptions.ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles;
});

var app = builder.Build();
app.UseMiddleware<GlobalExceptionHandlerMiddleware>();
app.UseForwardedHeaders();
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}
app.UseRouting();
app.UseCors("ClientOrigins");
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseMiddleware<SecurityStampValidationMiddleware>();
app.UseAuthorization();

app.MapControllers();
app.MapHub<IncidentHub>("/hubs/dorm").RequireAuthorization();
app.MapHub<IncidentHub>("/hubs/incidents").RequireAuthorization();
app.MapGet("/api/health", () => Results.Ok(new
{
    System = "Dorm Manager KTX API",
    Version = "3.0.0",
    Status = "Healthy",
    Environment = app.Environment.EnvironmentName,
    Timestamp = DateTime.UtcNow
}));
app.MapMethods("/error/{statusCode:int?}", ["GET", "HEAD"], async (HttpContext context, int? statusCode) =>
{
    var code = statusCode is >= 400 and < 600
        ? statusCode.Value
        : StatusCodes.Status500InternalServerError;
    var traceId = System.Diagnostics.Activity.Current?.Id ?? context.TraceIdentifier;
    await ErrorPageRenderer.WriteErrorResponseAsync(context, code, safeMessage: null, traceId: traceId, forceHtml: true);
});

if (builder.Configuration.GetValue("Database:InitializeOnStartup", true))
{
    using (var scope = app.Services.CreateScope())
    {
        var services = scope.ServiceProvider;
        var logger = services.GetRequiredService<ILogger<Program>>();
        try
        {
            var context = services.GetRequiredService<DormFixDbContext>();
            var passwordHasher = services.GetRequiredService<IPasswordHasher>();
            if (usePlaywrightDatabase)
            {
                logger.LogInformation("Creating the isolated Playwright SQLite schema.");
                await context.Database.EnsureCreatedAsync();
            }
            else if (usePostgresDatabase)
            {
                logger.LogInformation("Ensuring PostgreSQL database schema exists.");
                var created = await context.Database.EnsureCreatedAsync();
                if (!created && !await PostgresRequiredTablesExistAsync(context))
                {
                    logger.LogWarning("Detected incomplete PostgreSQL schema from an earlier interrupted initialization; recreating public schema cleanly.");
                    await context.Database.ExecuteSqlRawAsync("DROP SCHEMA public CASCADE; CREATE SCHEMA public;");
                    await context.Database.EnsureCreatedAsync();
                }
            }
            else
            {
                logger.LogInformation("Applying SQL Server migrations.");
                await context.Database.MigrateAsync();
            }
            await DbInitializer.SeedAsync(context, passwordHasher, builder.Configuration, logger);

            if (usePlaywrightDatabase)
            {
                await PlaywrightTestDataSeeder.SeedAsync(context, passwordHasher);
            }
            else
            {
                var publishedTopologyPath = Path.Combine(AppContext.BaseDirectory, "Data", "Seed", "residency-topology.json");
                var devTopologyPath = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", "DormFix.Infrastructure", "Data", "Seed", "residency-topology.json"));
                var topologyPath = builder.Configuration["Residency:TopologyPath"]
                    ?? (File.Exists(publishedTopologyPath) ? publishedTopologyPath : devTopologyPath);
                await ResidencyTopologySeeder.SeedAsync(context, topologyPath, logger);
            }
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Database migrations or initialization failed. API endpoints that require storage will be unavailable.");
        }
    }
}
else
{
    app.Logger.LogInformation("Skipping SQL Server migrations because Database:InitializeOnStartup is disabled.");
}

app.Run();

static string NormalizePostgresConnectionString(string raw)
{
    var trimmed = raw.Trim();
    if (!trimmed.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
        && !trimmed.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
    {
        return trimmed;
    }

    var uri = new Uri(trimmed);
    var userInfoParts = uri.UserInfo.Split(':', 2);
    var username = userInfoParts.Length > 0 ? Uri.UnescapeDataString(userInfoParts[0]) : string.Empty;
    var password = userInfoParts.Length > 1 ? Uri.UnescapeDataString(userInfoParts[1]) : string.Empty;

    var csb = new Npgsql.NpgsqlConnectionStringBuilder
    {
        Host = uri.Host,
        Port = uri.Port > 0 ? uri.Port : 5432,
        Database = uri.AbsolutePath.TrimStart('/'),
        Username = username,
        Password = password,
        SslMode = Npgsql.SslMode.Require
    };

    if (!string.IsNullOrWhiteSpace(uri.Query))
    {
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            var key = Uri.UnescapeDataString(kv[0]).Trim().ToLowerInvariant();
            var val = kv.Length > 1 ? Uri.UnescapeDataString(kv[1]).Trim() : string.Empty;
            if (key == "sslmode" && Enum.TryParse<Npgsql.SslMode>(val.Replace("-", ""), true, out var sslMode))
                csb.SslMode = sslMode;
            else if (key == "channel_binding" && Enum.TryParse<Npgsql.ChannelBinding>(val, true, out var cb))
                csb.ChannelBinding = cb;
        }
    }

    return csb.ConnectionString;
}

static async Task<bool> PostgresRequiredTablesExistAsync(DormFixDbContext context)
{
    var requiredTables = new[] { "operational_notices", "notice_targets", "room_utility_bills", "vehicles" };
    var connection = context.Database.GetDbConnection();
    var shouldClose = connection.State != System.Data.ConnectionState.Open;
    if (shouldClose)
        await connection.OpenAsync();

    try
    {
        foreach (var tableName in requiredTables)
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT to_regclass(@tableName)::text;";
            var param = cmd.CreateParameter();
            param.ParameterName = "@tableName";
            param.Value = $"public.{tableName}";
            cmd.Parameters.Add(param);
            var scalar = await cmd.ExecuteScalarAsync();
            if (scalar is null || scalar is DBNull || string.IsNullOrWhiteSpace(scalar.ToString()))
                return false;
        }
        return true;
    }
    finally
    {
        if (shouldClose)
            await connection.CloseAsync();
    }
}

public partial class Program;
