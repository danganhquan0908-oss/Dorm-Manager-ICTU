using System.Net;
using System.Text.Json;
using DormFix.Application.DTOs.Common;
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
        }
        catch (Exception ex)
        {
            await HandleExceptionAsync(context, ex);
        }
    }

    private async Task HandleExceptionAsync(HttpContext context, Exception exception)
    {
        var response = context.Response;
        response.ContentType = "application/json";

        var apiResponse = new ApiResponse { Success = false };

        switch (exception)
        {
            case DormFixDomainException domainEx:
                response.StatusCode = (int)HttpStatusCode.BadRequest;
                apiResponse.Message = domainEx.Message;
                _logger.LogWarning("Domain rule violation: {Message}", domainEx.Message);
                break;

            case DbUpdateConcurrencyException concurrencyEx:
                response.StatusCode = (int)HttpStatusCode.Conflict;
                apiResponse.Message = "Dữ liệu đã bị thay đổi bởi người dùng khác. Vui lòng tải lại trang và thử lại.";
                _logger.LogWarning(concurrencyEx, "Concurrency collision detected.");
                break;

            case KeyNotFoundException notFoundEx:
                response.StatusCode = (int)HttpStatusCode.NotFound;
                apiResponse.Message = notFoundEx.Message;
                break;

            case UnauthorizedAccessException unauthEx:
                response.StatusCode = (int)HttpStatusCode.Unauthorized;
                apiResponse.Message = unauthEx.Message;
                break;

            default:
                response.StatusCode = (int)HttpStatusCode.InternalServerError;
                apiResponse.Message = "Đã xảy ra lỗi máy chủ nội bộ. Vui lòng liên hệ bộ phận hỗ trợ.";
                _logger.LogError(exception, "Unhandled server error occurred.");
                break;
        }

        var json = JsonSerializer.Serialize(apiResponse, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });

        await response.WriteAsync(json);
    }
}
