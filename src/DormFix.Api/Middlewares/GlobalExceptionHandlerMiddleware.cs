using System.Diagnostics;
using DormFix.Api.Services;
using DormFix.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace DormFix.Api.Middlewares;

public class GlobalExceptionHandlerMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<GlobalExceptionHandlerMiddleware> _logger;

    public GlobalExceptionHandlerMiddleware(RequestDelegate next, ILogger<GlobalExceptionHandlerMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);

            // Convert empty-body HTTP error statuses (404, 405, 401, 403, etc.) into a branded HTML
            // error page for browser navigations or a structured JSON ApiResponse for API clients.
            if (!context.Response.HasStarted
                && context.Response.StatusCode >= 400
                && context.Response.StatusCode < 600
                && context.Response.StatusCode != StatusCodes.Status499ClientClosedRequest
                && context.Response.ContentLength is null or 0
                && string.IsNullOrEmpty(context.Response.ContentType)
                && !context.Request.Path.StartsWithSegments("/hubs", StringComparison.OrdinalIgnoreCase))
            {
                var traceId = Activity.Current?.Id ?? context.TraceIdentifier;
                await ErrorPageRenderer.WriteErrorResponseAsync(
                    context,
                    context.Response.StatusCode,
                    safeMessage: null,
                    traceId: traceId);
            }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            _logger.LogDebug("Request {Method} {Path} was canceled by the client.", context.Request.Method, context.Request.Path);
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            }
        }
        catch (Exception ex)
        {
            await HandleExceptionAsync(context, ex);
        }
    }

    private async Task HandleExceptionAsync(HttpContext context, Exception exception)
    {
        var traceId = Activity.Current?.Id ?? context.TraceIdentifier;
        int statusCode;
        string safeMessage;

        switch (exception)
        {
            case DormFixDomainException domainEx:
                statusCode = StatusCodes.Status400BadRequest;
                safeMessage = domainEx.Message;
                _logger.LogWarning("Domain rule violation (TraceId: {TraceId}): {Message}", traceId, domainEx.Message);
                break;

            case BadHttpRequestException badReqEx:
                statusCode = badReqEx.StatusCode is >= 400 and < 500
                    ? badReqEx.StatusCode
                    : StatusCodes.Status400BadRequest;
                safeMessage = ErrorPageRenderer.GetDefaultApiMessage(statusCode);
                _logger.LogWarning(badReqEx, "Bad HTTP request {StatusCode} (TraceId: {TraceId}) on {Method} {Path}",
                    statusCode, traceId, context.Request.Method, context.Request.Path);
                break;

            case DbUpdateConcurrencyException concurrencyEx:
                statusCode = StatusCodes.Status409Conflict;
                safeMessage = "Dữ liệu đã bị thay đổi bởi người dùng khác. Vui lòng tải lại trang và thử lại.";
                _logger.LogWarning(concurrencyEx, "Concurrency collision detected (TraceId: {TraceId}).", traceId);
                break;

            case KeyNotFoundException notFoundEx:
                statusCode = StatusCodes.Status404NotFound;
                safeMessage = SanitizeKnownExceptionMessage(notFoundEx.Message, ErrorPageRenderer.GetDefaultApiMessage(statusCode));
                _logger.LogWarning("Resource not found (TraceId: {TraceId}): {Message}", traceId, notFoundEx.Message);
                break;

            case UnauthorizedAccessException unauthEx:
                statusCode = StatusCodes.Status401Unauthorized;
                safeMessage = SanitizeKnownExceptionMessage(unauthEx.Message, ErrorPageRenderer.GetDefaultApiMessage(statusCode));
                _logger.LogWarning("Unauthorized access (TraceId: {TraceId}): {Message}", traceId, unauthEx.Message);
                break;

            case TimeoutException timeoutEx:
                statusCode = StatusCodes.Status503ServiceUnavailable;
                safeMessage = ErrorPageRenderer.GetDefaultApiMessage(statusCode);
                _logger.LogError(timeoutEx, "Operation timed out (TraceId: {TraceId}) on {Method} {Path}",
                    traceId, context.Request.Method, context.Request.Path);
                break;

            default:
                statusCode = StatusCodes.Status500InternalServerError;
                safeMessage = ErrorPageRenderer.GetDefaultApiMessage(statusCode);
                _logger.LogError(exception, "Unhandled server error occurred (TraceId: {TraceId}) on {Method} {Path}",
                    traceId, context.Request.Method, context.Request.Path);
                break;
        }

        if (context.Response.HasStarted)
        {
            _logger.LogWarning("Response already started; cannot render error payload for TraceId {TraceId}.", traceId);
            return;
        }

        await ErrorPageRenderer.WriteErrorResponseAsync(context, statusCode, safeMessage, traceId);
    }

    /// <summary>
    /// Preserves clean application-authored messages while preventing accidental leakage of
    /// framework default messages or filesystem paths.
    /// </summary>
    private static string SanitizeKnownExceptionMessage(string? message, string fallback)
    {
        if (string.IsNullOrWhiteSpace(message))
            return fallback;

        if (message.Contains(":\\", StringComparison.Ordinal)
            || message.Contains("Access to the path", StringComparison.OrdinalIgnoreCase)
            || message.Contains("was not present in the dictionary", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Attempted to perform an unauthorized operation", StringComparison.OrdinalIgnoreCase)
            || message.Contains(".cs", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Exception", StringComparison.OrdinalIgnoreCase))
        {
            return fallback;
        }

        return message;
    }
}
