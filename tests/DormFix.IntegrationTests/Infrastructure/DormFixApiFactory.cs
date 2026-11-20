using System.Net.Http.Headers;
using System.Net.Http.Json;
using DormFix.Application.DTOs.Auth;
using DormFix.Application.DTOs.Common;
using DormFix.Application.Interfaces;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Infrastructure.Data;
using DormFix.Infrastructure.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Text;

namespace DormFix.IntegrationTests.Infrastructure;

public sealed class DormFixApiFactory : WebApplicationFactory<Program>
{
    public const string StudentCode = "20260001";
    public const string StudentPassword = "Student@12345";
    public const string WardenCode = "WARDEN01";
    public const string WardenPassword = "Warden@12345";

    private readonly string _connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = $"dormfix-test-{Guid.NewGuid():N}",
        Mode = SqliteOpenMode.Memory,
        Cache = SqliteCacheMode.Shared,
        DefaultTimeout = 30
    }.ToString();
    private readonly SqliteConnection _connection;
    private readonly string _attachmentsDirectory = Path.Combine(Path.GetTempPath(), $"dormfix-test-attachments-{Guid.NewGuid():N}");
    private readonly PasswordHasher _passwordHasher = new();
    public int StudentRoomId { get; private set; }

    public DormFixApiFactory()
    {
        _connection = new SqliteConnection(_connectionString);
        _connection.Open();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseContentRoot(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"..\..\..\..\..\src\DormFix.Api")));
        builder.UseEnvironment("Development");
        builder.UseSetting("Jwt:SecretKey", "integration-test-secret-key-with-at-least-32-bytes");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Database:InitializeOnStartup"] = "false",
                ["StudentAccounts:Enabled"] = "false",
                ["Security:CredentialIssuanceApproved"] = "true",
                ["Jwt:SecretKey"] = "integration-test-secret-key-with-at-least-32-bytes",
                ["Jwt:Issuer"] = "DormFixApi",
                ["Jwt:Audience"] = "DormFixClients",
                ["Email:SmtpHost"] = "smtp.test.invalid",
                ["Email:From"] = "noreply@example.test",
                ["Storage:IncidentAttachmentsPath"] = _attachmentsDirectory
            }));

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IHostedService>();
            services.RemoveAll<IDbContextOptionsConfiguration<DormFixDbContext>>();
            services.RemoveAll<DbContextOptions<DormFixDbContext>>();
            services.RemoveAll<DormFixDbContext>();
            services.AddDbContext<DormFixDbContext>(options => options.UseSqlite(_connectionString));
            services.RemoveAll<IDormFixDbContext>();
            services.AddScoped<IDormFixDbContext>(provider => provider.GetRequiredService<DormFixDbContext>());
            services.RemoveAll<IStudentAccountStore>();
            services.AddScoped<IStudentAccountStore, DisabledStudentAccountStore>();
            services.RemoveAll<IResidentCredentialEmailSender>();
            services.AddSingleton<NoOpCredentialEmailSender>();
            services.AddSingleton<IResidentCredentialEmailSender>(provider => provider.GetRequiredService<NoOpCredentialEmailSender>());
        });
    }

    public async Task InitializeDatabaseAsync()
    {
        using var client = CreateClient();
        using var scope = Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
        await context.Database.EnsureCreatedAsync();
        if (await context.Users.AnyAsync()) return;

        var buildings = Enumerable.Range(1, 11).Select(index => new Building
        {
            Code = $"A{index}",
            Name = $"Tòa A{index}",
            Area = index <= 6 ? BuildingArea.South : BuildingArea.North,
            DesignatedGender = index % 2 == 0 ? Gender.Female : Gender.Male,
            TotalRooms = 1,
            Capacity = 4,
            Rooms =
            [
                new Room
                {
                    RoomNumber = "101",
                    Floor = 1,
                    Capacity = 4,
                    CurrentOccupancy = 0
                }
            ]
        }).ToList();
        context.Buildings.AddRange(buildings);
        await context.SaveChangesAsync();
        StudentRoomId = buildings[0].Rooms.Single().Id;

        var student = new User
        {
            StudentCode = StudentCode,
            FullName = "Nguyễn An",
            Email = "student@example.test",
            Phone = "+84912345678",
            PasswordHash = _passwordHasher.HashPassword(StudentPassword),
            Role = UserRole.Student,
            Status = UserStatus.Active,
            MustChangePassword = false,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            Gender = Gender.Male,
            RoomId = StudentRoomId
        };
        var warden = new User
        {
            StudentCode = WardenCode,
            FullName = "Quản sinh kiểm thử",
            PasswordHash = _passwordHasher.HashPassword(WardenPassword),
            Role = UserRole.Warden,
            Status = UserStatus.Active,
            MustChangePassword = false,
            SecurityStamp = Guid.NewGuid().ToString("N")
        };
        context.Users.AddRange(student, warden);
        context.RoomAssignments.Add(new RoomAssignment
        {
            StudentMssv = StudentCode,
            RoomId = buildings[0].Rooms.Single().Id,
            StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Status = RoomAssignmentStatus.Active
        });
        context.EquipmentCategories.Add(new EquipmentCategory
        {
            Name = "Nước",
            DefaultPriority = PriorityLevel.High,
            IsActive = true
        });
        await context.SaveChangesAsync();
    }

    public async Task<HttpClient> CreateAuthenticatedClientAsync(string studentCode, string password)
    {
        var client = CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new { studentCode, password });
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<ApiResponse<LoginResponse>>();
        if (string.IsNullOrWhiteSpace(payload?.Data?.Token))
            throw new InvalidOperationException("Integration login did not return a bearer token.");
        var authenticationOptions = Services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get(JwtBearerDefaults.AuthenticationScheme);
        var resolvedSigningKey = authenticationOptions.TokenValidationParameters.IssuerSigningKey as SymmetricSecurityKey;
        var configuredSecret = Services.GetRequiredService<IConfiguration>()["Jwt:SecretKey"];
        if (resolvedSigningKey is null || configuredSecret is null
            || !resolvedSigningKey.Key.SequenceEqual(Encoding.UTF8.GetBytes(configuredSecret)))
            throw new InvalidOperationException("Integration JWT issuer and validator do not share the configured signing key.");
        var parsedToken = new JwtSecurityTokenHandler().ReadJwtToken(payload.Data.Token);
        if (!string.IsNullOrWhiteSpace(parsedToken.Header.Kid))
            throw new InvalidOperationException($"Integration JWT unexpectedly uses key identifier {parsedToken.Header.Kid}.");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", payload.Data.Token);
        var currentUser = await client.GetAsync("/api/auth/me");
        if (!currentUser.IsSuccessStatusCode)
            throw new InvalidOperationException($"Integration bearer validation failed: {(int)currentUser.StatusCode} {string.Join(';', currentUser.Headers.WwwAuthenticate)} {await currentUser.Content.ReadAsStringAsync()}");
        return client;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _connection.Dispose();
            if (Directory.Exists(_attachmentsDirectory))
            {
                try { Directory.Delete(_attachmentsDirectory, recursive: true); } catch { }
            }
        }
    }
}

internal sealed class NoOpCredentialEmailSender : IResidentCredentialEmailSender
{
    public bool IsConfigured => true;
    public string? LastTemporaryPassword { get; private set; }

    public Task SendInitialCredentialAsync(string email, string studentCode, string temporaryPassword, CancellationToken cancellationToken = default)
    {
        LastTemporaryPassword = temporaryPassword;
        return Task.CompletedTask;
    }
}
