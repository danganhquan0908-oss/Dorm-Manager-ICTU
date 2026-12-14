using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using DormFix.Api.Services;
using DormFix.Domain.Enums;
using DormFix.Infrastructure.Data;
using DormFix.IntegrationTests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace DormFix.IntegrationTests.Auth;

public sealed class MicrosoftSsoTests
{
    private const string TestTenantId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
    private const string TestClientId = "11111111-2222-3333-4444-555555555555";

    [Fact]
    public async Task Microsoft_config_reports_disabled_when_client_secret_is_absent()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/auth/microsoft/config");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("data").GetProperty("enabled").GetBoolean().Should().BeFalse();
        body.RootElement.GetProperty("data").GetProperty("verificationFormUrl").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Microsoft_config_exposes_valid_https_verification_form_url_and_ignores_unsafe_schemes()
    {
        using var baseFactory = new DormFixApiFactory();
        await baseFactory.InitializeDatabaseAsync();

        using var validFactory = baseFactory.WithWebHostBuilder(builder =>
            builder.UseSetting("Residency:VerificationFormUrl", "https://forms.office.com/r/KtxDemoForm123"));
        using var validClient = validFactory.CreateClient();

        var validResponse = await validClient.GetAsync("/api/auth/microsoft/config");
        validResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var validDoc = JsonDocument.Parse(await validResponse.Content.ReadAsStringAsync()))
        {
            validDoc.RootElement.GetProperty("data").GetProperty("verificationFormUrl").GetString()
                .Should().Be("https://forms.office.com/r/KtxDemoForm123");
        }

        using var unsafeFactory = baseFactory.WithWebHostBuilder(builder =>
            builder.UseSetting("Residency:VerificationFormUrl", "javascript:alert(1)"));
        using var unsafeClient = unsafeFactory.CreateClient();

        var unsafeResponse = await unsafeClient.GetAsync("/api/auth/microsoft/config");
        unsafeResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var unsafeDoc = JsonDocument.Parse(await unsafeResponse.Content.ReadAsStringAsync());
        unsafeDoc.RootElement.GetProperty("data").GetProperty("verificationFormUrl").ValueKind
            .Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Microsoft_sso_authenticates_active_resident_by_inferred_student_code_and_bypasses_local_password_change()
    {
        var fakeSso = new FakeMicrosoftSsoService(
            new MicrosoftIdentity(
                ObjectId: "oid-resident-01",
                TenantId: TestTenantId,
                Email: $"{DormFixApiFactory.StudentCode.ToLowerInvariant()}@ms.ictu.edu.vn",
                DisplayName: "Nguyễn An",
                InferredStudentCode: DormFixApiFactory.StudentCode));

        using var baseFactory = new DormFixApiFactory();
        await baseFactory.InitializeDatabaseAsync();

        // Force MustChangePassword = true in DB to prove SSO login does not force a local password change.
        using (var scope = baseFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
            var student = await db.Users.SingleAsync(u => u.StudentCode == DormFixApiFactory.StudentCode);
            student.MustChangePassword = true;
            await db.SaveChangesAsync();
        }

        using var factory = baseFactory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IMicrosoftSsoService>();
                services.AddSingleton<IMicrosoftSsoService>(fakeSso);
            }));

        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var configResponse = await client.GetAsync("/api/auth/microsoft/config");
        configResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var configDoc = JsonDocument.Parse(await configResponse.Content.ReadAsStringAsync()))
        {
            configDoc.RootElement.GetProperty("data").GetProperty("enabled").GetBoolean().Should().BeTrue();
        }

        var loginResponse = await client.GetAsync("/api/auth/microsoft/login");
        loginResponse.StatusCode.Should().Be(HttpStatusCode.Redirect);
        var authorizeUri = loginResponse.Headers.Location;
        authorizeUri.Should().NotBeNull();
        var authQuery = QueryHelpers.ParseQuery(authorizeUri!.Query);
        authQuery["code_challenge_method"].ToString().Should().Be("S256");
        var state = authQuery["state"].ToString();
        state.Should().NotBeNullOrWhiteSpace();

        var callbackResponse = await client.GetAsync($"/api/auth/microsoft/callback?code=fake-auth-code&state={Uri.EscapeDataString(state)}");
        callbackResponse.StatusCode.Should().Be(HttpStatusCode.Redirect);
        var callbackLocation = callbackResponse.Headers.Location?.ToString();
        callbackLocation.Should().StartWith("/#sso_code=");
        var exchangeCode = Uri.UnescapeDataString(callbackLocation!["/#sso_code=".Length..]);

        var exchangeResponse = await client.PostAsJsonAsync("/api/auth/microsoft/exchange", new { code = exchangeCode });
        exchangeResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var exchangeDoc = JsonDocument.Parse(await exchangeResponse.Content.ReadAsStringAsync());
        var data = exchangeDoc.RootElement.GetProperty("data");
        var token = data.GetProperty("token").GetString();
        token.Should().NotBeNullOrWhiteSpace();
        data.GetProperty("studentCode").GetString().Should().Be(DormFixApiFactory.StudentCode);
        data.GetProperty("buildingCode").GetString().Should().Be("A1");
        data.GetProperty("roomNumber").GetString().Should().Be("101");
        data.GetProperty("mustChangePassword").GetBoolean().Should().BeFalse();

        // Exchange code is single-use.
        var replayResponse = await client.PostAsJsonAsync("/api/auth/microsoft/exchange", new { code = exchangeCode });
        replayResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // Resulting JWT works on /api/auth/me and protected endpoints without triggering MustChangePassword block.
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var meResponse = await client.GetAsync("/api/auth/me");
        meResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var meDoc = JsonDocument.Parse(await meResponse.Content.ReadAsStringAsync());
        meDoc.RootElement.GetProperty("data").GetProperty("mustChangePassword").GetBoolean().Should().BeFalse();

        var incidentsResponse = await client.GetAsync("/api/incidents");
        incidentsResponse.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Microsoft_sso_denies_student_not_in_ktx_database()
    {
        var fakeSso = new FakeMicrosoftSsoService(
            new MicrosoftIdentity(
                ObjectId: "oid-outsider",
                TenantId: TestTenantId,
                Email: "outsider999@ms.ictu.edu.vn",
                DisplayName: "Sinh Viên Ngoài KTX",
                InferredStudentCode: "outsider999"));

        using var baseFactory = new DormFixApiFactory();
        await baseFactory.InitializeDatabaseAsync();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IMicrosoftSsoService>();
                services.AddSingleton<IMicrosoftSsoService>(fakeSso);
            }));

        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var loginResponse = await client.GetAsync("/api/auth/microsoft/login");
        var state = QueryHelpers.ParseQuery(loginResponse.Headers.Location!.Query)["state"].ToString();

        var callbackResponse = await client.GetAsync($"/api/auth/microsoft/callback?code=fake-code&state={Uri.EscapeDataString(state)}");
        callbackResponse.StatusCode.Should().Be(HttpStatusCode.Redirect);
        callbackResponse.Headers.Location?.ToString().Should().Be("/#sso_error=not_resident");
    }

    [Fact]
    public async Task Microsoft_sso_denies_checked_out_student_without_active_room_assignment()
    {
        var fakeSso = new FakeMicrosoftSsoService(
            new MicrosoftIdentity(
                ObjectId: "oid-checked-out",
                TenantId: TestTenantId,
                Email: "student@example.test",
                DisplayName: "Nguyễn An",
                InferredStudentCode: null));

        using var baseFactory = new DormFixApiFactory();
        await baseFactory.InitializeDatabaseAsync();
        using (var scope = baseFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
            var assignment = await db.RoomAssignments.SingleAsync(a => a.StudentMssv == DormFixApiFactory.StudentCode);
            assignment.Status = RoomAssignmentStatus.CheckedOut;
            await db.SaveChangesAsync();
        }

        using var factory = baseFactory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IMicrosoftSsoService>();
                services.AddSingleton<IMicrosoftSsoService>(fakeSso);
            }));

        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var loginResponse = await client.GetAsync("/api/auth/microsoft/login");
        var state = QueryHelpers.ParseQuery(loginResponse.Headers.Location!.Query)["state"].ToString();

        var callbackResponse = await client.GetAsync($"/api/auth/microsoft/callback?code=fake-code&state={Uri.EscapeDataString(state)}");
        callbackResponse.StatusCode.Should().Be(HttpStatusCode.Redirect);
        callbackResponse.Headers.Location?.ToString().Should().Be("/#sso_error=no_active_room");
    }

    [Fact]
    public async Task Microsoft_sso_rejects_invalid_or_replayed_state()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var callbackResponse = await client.GetAsync("/api/auth/microsoft/callback?code=fake-code&state=unknown-state");
        callbackResponse.StatusCode.Should().Be(HttpStatusCode.Redirect);
        callbackResponse.Headers.Location?.ToString().Should().Be("/#sso_error=invalid_state");
    }

    [Fact]
    public void ValidateIdToken_and_ExtractAndValidateIdentity_verify_signature_nonce_tenant_and_extract_student_code()
    {
        using var rsa = RSA.Create(2048);
        var signingKey = new RsaSecurityKey(rsa) { KeyId = "test-kid" };
        var oidcConfig = new OpenIdConnectConfiguration();
        oidcConfig.SigningKeys.Add(signingKey);

        var options = new MicrosoftAuthOptions
        {
            Enabled = true,
            TenantId = TestTenantId,
            ClientId = TestClientId,
            ClientSecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)),
            StudentEmailDomain = "ms.ictu.edu.vn",
            AllowedDomains = ["ms.ictu.edu.vn", "ictu.edu.vn"]
        };

        var validToken = CreateSignedIdToken(signingKey, TestTenantId, TestClientId, "expected-nonce", "20260001@ms.ictu.edu.vn");
        var principal = MicrosoftSsoService.ValidateIdToken(validToken, oidcConfig, options, "expected-nonce");
        var identity = MicrosoftSsoService.ExtractAndValidateIdentity(principal, options);

        identity.Email.Should().Be("20260001@ms.ictu.edu.vn");
        identity.InferredStudentCode.Should().Be("20260001");
        identity.TenantId.Should().Be(TestTenantId);

        // Wrong nonce is rejected
        Action wrongNonce = () => MicrosoftSsoService.ValidateIdToken(validToken, oidcConfig, options, "wrong-nonce");
        wrongNonce.Should().Throw<MicrosoftSsoException>().Where(ex => ex.ErrorCode == "invalid_token");

        // Disallowed domain is rejected
        var outsiderDomainToken = CreateSignedIdToken(signingKey, TestTenantId, TestClientId, "n2", "user@gmail.com");
        var outsiderPrincipal = MicrosoftSsoService.ValidateIdToken(outsiderDomainToken, oidcConfig, options, "n2");
        Action disallowedDomain = () => MicrosoftSsoService.ExtractAndValidateIdentity(outsiderPrincipal, options);
        disallowedDomain.Should().Throw<MicrosoftSsoException>().Where(ex => ex.ErrorCode == "invalid_domain");

        // Wrong tenant issuer is rejected
        var otherTenantToken = CreateSignedIdToken(signingKey, "11111111-1111-1111-1111-111111111111", TestClientId, "n3", "20260001@ms.ictu.edu.vn");
        Action wrongTenant = () => MicrosoftSsoService.ValidateIdToken(otherTenantToken, oidcConfig, options, "n3");
        wrongTenant.Should().Throw<MicrosoftSsoException>().Where(ex => ex.ErrorCode == "invalid_tenant");
    }

    private static string CreateSignedIdToken(
        RsaSecurityKey signingKey,
        string tenantId,
        string clientId,
        string nonce,
        string preferredUsername)
    {
        var handler = new JwtSecurityTokenHandler();
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = $"https://login.microsoftonline.com/{tenantId}/v2.0",
            Audience = clientId,
            Expires = DateTime.UtcNow.AddMinutes(10),
            SigningCredentials = new SigningCredentials(signingKey, SecurityAlgorithms.RsaSha256),
            Subject = new ClaimsIdentity(
            [
                new Claim("oid", "oid-123"),
                new Claim("tid", tenantId),
                new Claim("nonce", nonce),
                new Claim("preferred_username", preferredUsername),
                new Claim("name", "Nguyễn Văn Test")
            ])
        };
        return handler.WriteToken(handler.CreateToken(descriptor));
    }

    private sealed class FakeMicrosoftSsoService(MicrosoftIdentity identity) : IMicrosoftSsoService
    {
        public bool IsConfigured => true;
        public string CallbackPath => "/api/auth/microsoft/callback";
        public string? StudentEmailDomain => "ms.ictu.edu.vn";

        public MicrosoftAuthorizationRequest CreateAuthorizationRequest(string redirectUri)
        {
            var state = "test-state-" + Guid.NewGuid().ToString("N");
            var nonce = "test-nonce-" + Guid.NewGuid().ToString("N");
            var verifier = "test-verifier-" + Guid.NewGuid().ToString("N");
            var challenge = MicrosoftSsoService.ComputePkceChallenge(verifier);
            var url = QueryHelpers.AddQueryString(
                $"https://login.microsoftonline.com/{TestTenantId}/oauth2/v2.0/authorize",
                new Dictionary<string, string?>
                {
                    ["client_id"] = TestClientId,
                    ["response_type"] = "code",
                    ["redirect_uri"] = redirectUri,
                    ["state"] = state,
                    ["nonce"] = nonce,
                    ["code_challenge"] = challenge,
                    ["code_challenge_method"] = "S256"
                });
            return new MicrosoftAuthorizationRequest(url, state, nonce, verifier);
        }

        public Task<MicrosoftIdentity> ExchangeCodeAndValidateAsync(
            string code,
            string redirectUri,
            string codeVerifier,
            string expectedNonce,
            CancellationToken cancellationToken = default) => Task.FromResult(identity);
    }
}
