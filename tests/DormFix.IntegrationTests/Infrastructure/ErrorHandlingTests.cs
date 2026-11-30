using System.Net;
using System.Net.Http.Json;
using System.Text;
using DormFix.Api.Middlewares;
using DormFix.Api.Services;
using DormFix.Application.DTOs.Common;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DormFix.IntegrationTests.Infrastructure;

public sealed class ErrorHandlingTests
{
    [Fact]
    public async Task HomePage_ServesSpaIndexHtmlWithOk()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/");
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be("text/html");
        body.Should().Contain("Dorm Manager");
    }

    [Fact]
    public async Task UnknownBrowserRoute_Returns404BrandedHtmlErrorPageWithoutCodeLeak()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var client = factory.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/duong-dan-khong-ton-tai");
        request.Headers.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");

        var response = await client.SendAsync(request);
        var html = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.Should().Be("text/html");
        response.Headers.GetValues("X-Content-Type-Options").Should().Contain("nosniff");
        response.Headers.GetValues("X-Frame-Options").Should().Contain("DENY");
        html.Should().Contain("404");
        html.Should().Contain("DormFix KTX");
        html.Should().Contain("Về trang chủ");
        html.Should().Contain("Mã tra cứu");
        html.Should().NotContain("StackTrace");
        html.Should().NotContain("System.Exception");
    }

    [Fact]
    public async Task UnknownApiRoute_Returns404JsonApiResponseInsteadOfIndexHtml()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/khong-ton-tai");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json");
        var payload = await response.Content.ReadFromJsonAsync<ApiResponse>();
        payload.Should().NotBeNull();
        payload!.Success.Should().BeFalse();
        payload.Message.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task UnknownApiRoute_TopLevelBrowserNavigation_Returns404BrandedHtmlErrorPage()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var client = factory.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/khong-ton-tai");
        request.Headers.Accept.ParseAdd("text/html,application/xhtml+xml");
        request.Headers.Add("Sec-Fetch-Mode", "navigate");
        request.Headers.Add("Sec-Fetch-Dest", "document");

        var response = await client.SendAsync(request);
        var html = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.Should().Be("text/html");
        html.Should().Contain("404");
        html.Should().Contain("DormFix KTX");
    }

    [Fact]
    public async Task ProtectedEndpoint_AnonymousApiClient_Returns401Json_AndBrowserNavigation_Returns401Html()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var client = factory.CreateClient();

        // API client gets structured JSON 401
        var apiRes = await client.GetAsync("/api/auth/me");
        apiRes.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        apiRes.Content.Headers.ContentType?.MediaType.Should().Be("application/json");
        var apiBody = await apiRes.Content.ReadFromJsonAsync<ApiResponse>();
        apiBody.Should().NotBeNull();
        apiBody!.Success.Should().BeFalse();

        // Direct browser address-bar navigation gets branded HTML 401 error page
        using var navReq = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        navReq.Headers.Accept.ParseAdd("text/html,application/xhtml+xml");
        navReq.Headers.Add("Sec-Fetch-Mode", "navigate");
        navReq.Headers.Add("Sec-Fetch-Dest", "document");

        var navRes = await client.SendAsync(navReq);
        var navHtml = await navRes.Content.ReadAsStringAsync();
        navRes.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        navRes.Content.Headers.ContentType?.MediaType.Should().Be("text/html");
        navHtml.Should().Contain("401");
        navHtml.Should().Contain("Đi tới đăng nhập");
    }

    [Fact]
    public async Task WrongHttpMethodOnApiEndpoint_Returns405JsonApiResponse()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var client = factory.CreateClient();

        var response = await client.PostAsync("/api/health", new StringContent("{}", Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json");
        var payload = await response.Content.ReadFromJsonAsync<ApiResponse>();
        payload.Should().NotBeNull();
        payload!.Success.Should().BeFalse();
    }

    [Theory]
    [InlineData(400, HttpStatusCode.BadRequest)]
    [InlineData(401, HttpStatusCode.Unauthorized)]
    [InlineData(403, HttpStatusCode.Forbidden)]
    [InlineData(404, HttpStatusCode.NotFound)]
    [InlineData(429, HttpStatusCode.TooManyRequests)]
    [InlineData(500, HttpStatusCode.InternalServerError)]
    [InlineData(503, HttpStatusCode.ServiceUnavailable)]
    public async Task ErrorRoute_ReturnsMatchingStatusCodeAndBrandedHtmlPage(int requestedCode, HttpStatusCode expectedStatus)
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"/error/{requestedCode}");
        var html = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(expectedStatus);
        response.Content.Headers.ContentType?.MediaType.Should().Be("text/html");
        html.Should().Contain(requestedCode.ToString());
        html.Should().Contain("DormFix KTX");
        html.Should().Contain("Mã tra cứu");
    }

    [Fact]
    public async Task ErrorRoute_OutOfRangeCode_ClampsSafelyTo500()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/error/200");
        var html = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        html.Should().Contain("500");
    }

    [Fact]
    public async Task Middleware_UnhandledException_ForBrowser_Returns500HtmlAndNeverLeaksCodeOrExceptionMessage()
    {
        const string sensitiveSecret = "TOP_SECRET_SQL_CONN_AT_BillingService.cs:375";
        var middleware = new GlobalExceptionHandlerMiddleware(
            _ => throw new InvalidOperationException(sensitiveSecret),
            NullLogger<GlobalExceptionHandlerMiddleware>.Instance);

        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/portal";
        context.Request.Headers.Accept = "text/html,application/xhtml+xml";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        context.Response.ContentType.Should().StartWith("text/html");
        context.Response.Body.Position = 0;
        var html = await new StreamReader(context.Response.Body).ReadToEndAsync();
        html.Should().Contain("500");
        html.Should().Contain("Đã xảy ra lỗi hệ thống nội bộ");
        html.Should().NotContain(sensitiveSecret);
        html.Should().NotContain("InvalidOperationException");
        html.Should().NotContain("BillingService.cs");
    }

    [Fact]
    public async Task Middleware_UnhandledException_ForApi_Returns500JsonWithoutInternalDetails()
    {
        const string sensitiveSecret = "INTERNAL_DB_PASSWORD_LEAK";
        var middleware = new GlobalExceptionHandlerMiddleware(
            _ => throw new InvalidOperationException(sensitiveSecret),
            NullLogger<GlobalExceptionHandlerMiddleware>.Instance);

        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/api/utilities/bills";
        context.Request.Headers.Accept = "application/json";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        context.Response.ContentType.Should().StartWith("application/json");
        context.Response.Body.Position = 0;
        var json = await new StreamReader(context.Response.Body).ReadToEndAsync();
        json.Should().Contain("\"success\":false");
        json.Should().NotContain(sensitiveSecret);
        json.Should().NotContain("InvalidOperationException");
    }

    [Fact]
    public async Task Middleware_FrameworkPathUnauthorizedException_IsSanitized()
    {
        var middleware = new GlobalExceptionHandlerMiddleware(
            _ => throw new UnauthorizedAccessException(@"Access to the path 'C:\Windows\System32\secret.key' is denied."),
            NullLogger<GlobalExceptionHandlerMiddleware>.Instance);

        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/api/test";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        context.Response.Body.Position = 0;
        var json = await new StreamReader(context.Response.Body).ReadToEndAsync();
        json.Should().NotContain(@"C:\Windows");
        json.Should().NotContain("secret.key");
    }

    [Fact]
    public async Task Middleware_ClientAbortedRequest_Returns499WithoutThrowingOrReturning500()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var middleware = new GlobalExceptionHandlerMiddleware(
            ctx => throw new TaskCanceledException("Client disconnected", null, ctx.RequestAborted),
            NullLogger<GlobalExceptionHandlerMiddleware>.Instance);

        var context = new DefaultHttpContext { RequestAborted = cts.Token };
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/api/utilities/bills";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status499ClientClosedRequest);
        context.Response.Body.Length.Should().Be(0);
    }

    [Fact]
    public void ErrorPageRenderer_HtmlEncodesRequestPathAgainstXss()
    {
        var html = ErrorPageRenderer.RenderHtml(
            StatusCodes.Status404NotFound,
            safeDetailMessage: null,
            traceId: "trace-123",
            requestPath: "/<script>alert('xss')</script>");

        html.Should().NotContain("<script>alert('xss')</script>");
        html.Should().Contain("&lt;script&gt;alert(&#39;xss&#39;)&lt;/script&gt;");
    }
}
