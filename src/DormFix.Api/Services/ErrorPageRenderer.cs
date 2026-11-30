using System.Text;
using System.Text.Json;
using DormFix.Application.DTOs.Common;

namespace DormFix.Api.Services;

/// <summary>
/// Renders branded DormFix KTX HTML error pages for browser navigations and clean JSON
/// <see cref="ApiResponse"/> payloads for API clients without ever exposing source code or stack traces.
/// </summary>
public static class ErrorPageRenderer
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly TimeZoneInfo VietnamTimeZone = ResolveVietnamTimeZone();

    public sealed record ErrorDescriptor(
        int StatusCode,
        string BadgeLabel,
        string Title,
        string Description,
        string Guidance,
        string AccentTone,
        string PrimaryActionText,
        string PrimaryActionHref);

    public static ErrorDescriptor GetDescriptor(int statusCode) => statusCode switch
    {
        StatusCodes.Status400BadRequest => new(
            400,
            "Yêu cầu không hợp lệ",
            "Yêu cầu gửi lên không đúng định dạng",
            "Dữ liệu hoặc tham số truy cập không hợp lệ nên hệ thống không thể xử lý.",
            "Vui lòng kiểm tra lại đường dẫn hoặc thông tin vừa nhập rồi thử lại.",
            "amber",
            "Về trang chủ",
            "/"),

        StatusCodes.Status401Unauthorized => new(
            401,
            "Cần xác thực",
            "Bạn cần đăng nhập để tiếp tục",
            "Phiên làm việc đã hết hạn hoặc tài khoản chưa được xác thực trên hệ thống KTX.",
            "Vui lòng quay về trang chủ và đăng nhập lại bằng tài khoản sinh viên hoặc quản sinh.",
            "amber",
            "Đi tới đăng nhập",
            "/"),

        StatusCodes.Status403Forbidden => new(
            403,
            "Không có quyền truy cập",
            "Tài khoản không được phép xem trang này",
            "Tài nguyên hoặc chức năng bạn yêu cầu chỉ dành cho vai trò được phân quyền trong KTX.",
            "Nếu bạn cho rằng đây là nhầm lẫn, vui lòng liên hệ Ban Quản lý Ký túc xá kèm mã tra cứu bên dưới.",
            "crimson",
            "Về trang chủ",
            "/"),

        StatusCodes.Status404NotFound => new(
            404,
            "Không tìm thấy",
            "Trang hoặc tài nguyên không tồn tại",
            "Đường dẫn bạn truy cập không có trên hệ thống DormFix KTX hoặc đã được di chuyển.",
            "Hãy kiểm tra lại địa chỉ URL hoặc quay về trang chủ để tiếp tục sử dụng dịch vụ KTX.",
            "cobalt",
            "Về trang chủ",
            "/"),

        StatusCodes.Status405MethodNotAllowed => new(
            405,
            "Phương thức không hợp lệ",
            "Phương thức truy cập không được hỗ trợ",
            "Yêu cầu sử dụng phương thức HTTP không phù hợp cho đường dẫn này.",
            "Vui lòng thao tác lại trực tiếp trên giao diện ứng dụng DormFix KTX.",
            "cobalt",
            "Về trang chủ",
            "/"),

        StatusCodes.Status409Conflict => new(
            409,
            "Xung đột dữ liệu",
            "Dữ liệu vừa được cập nhật ở nơi khác",
            "Trạng thái bản ghi đã thay đổi trước khi thao tác của bạn hoàn tất.",
            "Vui lòng tải lại trang để đồng bộ dữ liệu mới nhất rồi thử lại.",
            "amber",
            "Về trang chủ",
            "/"),

        StatusCodes.Status413PayloadTooLarge => new(
            413,
            "Vượt giới hạn dung lượng",
            "Tệp hoặc dữ liệu tải lên quá lớn",
            "Dung lượng dữ liệu gửi lên vượt quá giới hạn an toàn của máy chủ.",
            "Vui lòng nén nhỏ tệp hoặc chia nhỏ dữ liệu trước khi tải lại.",
            "amber",
            "Về trang chủ",
            "/"),

        StatusCodes.Status415UnsupportedMediaType => new(
            415,
            "Định dạng không hỗ trợ",
            "Định dạng dữ liệu không được hỗ trợ",
            "Máy chủ không hỗ trợ kiểu tệp hoặc định dạng nội dung của yêu cầu này.",
            "Vui lòng sử dụng đúng định dạng tệp theo hướng dẫn trên hệ thống.",
            "amber",
            "Về trang chủ",
            "/"),

        StatusCodes.Status429TooManyRequests => new(
            429,
            "Giới hạn truy cập",
            "Quá nhiều yêu cầu trong thời gian ngắn",
            "Hệ thống tạm thời giới hạn truy cập để đảm bảo ổn định và an toàn cho toàn bộ cư dân KTX.",
            "Vui lòng chờ ít phút rồi tải lại trang.",
            "amber",
            "Về trang chủ",
            "/"),

        StatusCodes.Status502BadGateway or StatusCodes.Status503ServiceUnavailable or StatusCodes.Status504GatewayTimeout => new(
            statusCode,
            "Tạm thời gián đoạn",
            "Hệ thống đang tạm bảo trì hoặc quá tải",
            "Máy chủ hoặc dịch vụ lưu trữ tạm thời chưa thể phản hồi yêu cầu của bạn.",
            "Vui lòng thử tải lại sau giây lát. Nếu tình trạng kéo dài, hãy báo Ban Quản lý KTX kèm mã tra cứu.",
            "crimson",
            "Về trang chủ",
            "/"),

        >= 500 => new(
            statusCode,
            "Sự cố máy chủ",
            "Đã xảy ra lỗi hệ thống nội bộ",
            "Máy chủ gặp sự cố ngoài ý muốn trong quá trình xử lý yêu cầu của bạn.",
            "Sự cố đã được tự động ghi nhận vào nhật ký hệ thống. Vui lòng thử lại sau hoặc gửi mã tra cứu cho bộ phận kỹ thuật.",
            "crimson",
            "Về trang chủ",
            "/"),

        _ => new(
            statusCode is >= 400 and < 600 ? statusCode : StatusCodes.Status500InternalServerError,
            "Thông báo lỗi",
            "Không thể hoàn tất yêu cầu",
            "Hệ thống không thể xử lý yêu cầu hiện tại.",
            "Vui lòng quay về trang chủ hoặc thử lại sau giây lát.",
            "cobalt",
            "Về trang chủ",
            "/")
    };

    public static string GetDefaultApiMessage(int statusCode) => statusCode switch
    {
        StatusCodes.Status400BadRequest => "Yêu cầu không hợp lệ.",
        StatusCodes.Status401Unauthorized => "Bạn cần đăng nhập để thực hiện thao tác này.",
        StatusCodes.Status403Forbidden => "Bạn không có quyền truy cập tài nguyên này.",
        StatusCodes.Status404NotFound => "Không tìm thấy đường dẫn hoặc tài nguyên yêu cầu.",
        StatusCodes.Status405MethodNotAllowed => "Phương thức HTTP không được hỗ trợ cho đường dẫn này.",
        StatusCodes.Status409Conflict => "Dữ liệu đã bị thay đổi bởi người dùng khác. Vui lòng tải lại và thử lại.",
        StatusCodes.Status413PayloadTooLarge => "Dữ liệu hoặc tệp tải lên vượt quá dung lượng cho phép.",
        StatusCodes.Status415UnsupportedMediaType => "Định dạng dữ liệu không được hỗ trợ.",
        StatusCodes.Status429TooManyRequests => "Quá nhiều yêu cầu trong thời gian ngắn. Vui lòng thử lại sau.",
        StatusCodes.Status503ServiceUnavailable => "Hệ thống tạm thời gián đoạn. Vui lòng thử lại sau giây lát.",
        _ => "Đã xảy ra lỗi máy chủ nội bộ. Vui lòng thử lại sau hoặc liên hệ bộ phận hỗ trợ."
    };

    public static bool PrefersHtmlErrorPage(HttpContext context)
    {
        var request = context.Request;
        var path = request.Path;

        if (path.StartsWithSegments("/hubs", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method))
            return false;

        if (path.StartsWithSegments("/error", StringComparison.OrdinalIgnoreCase))
            return true;

        if (request.Headers.ContainsKey("Authorization"))
            return false;

        if (string.Equals(request.Headers["X-Requested-With"], "XMLHttpRequest", StringComparison.OrdinalIgnoreCase))
            return false;

        var accept = request.Headers.Accept.ToString();
        var acceptsHtml = accept.Contains("text/html", StringComparison.OrdinalIgnoreCase)
            || accept.Contains("application/xhtml+xml", StringComparison.OrdinalIgnoreCase);

        if (!acceptsHtml)
            return false;

        // If the client explicitly prioritizes JSON ahead of HTML, keep JSON.
        var jsonIndex = accept.IndexOf("application/json", StringComparison.OrdinalIgnoreCase);
        var htmlIndex = accept.IndexOf("text/html", StringComparison.OrdinalIgnoreCase);
        if (jsonIndex >= 0 && (htmlIndex < 0 || jsonIndex < htmlIndex))
            return false;

        // For /api/* endpoints, only render HTML on genuine top-level browser address-bar navigation.
        if (path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            var fetchMode = request.Headers["Sec-Fetch-Mode"].ToString();
            var fetchDest = request.Headers["Sec-Fetch-Dest"].ToString();
            return string.Equals(fetchMode, "navigate", StringComparison.OrdinalIgnoreCase)
                && string.Equals(fetchDest, "document", StringComparison.OrdinalIgnoreCase);
        }

        return true;
    }

    public static async Task WriteErrorResponseAsync(
        HttpContext context,
        int statusCode,
        string? safeMessage,
        string traceId,
        bool forceHtml = false)
    {
        if (context.Response.HasStarted)
            return;

        var normalizedStatus = statusCode is >= 400 and < 600
            ? statusCode
            : StatusCodes.Status500InternalServerError;

        var response = context.Response;
        response.StatusCode = normalizedStatus;
        response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
        response.Headers["Pragma"] = "no-cache";
        response.Headers["X-Content-Type-Options"] = "nosniff";

        var useHtml = forceHtml || PrefersHtmlErrorPage(context);
        if (useHtml)
        {
            response.Headers["X-Frame-Options"] = "DENY";
            response.Headers["Referrer-Policy"] = "no-referrer";
            response.ContentType = "text/html; charset=utf-8";

            if (HttpMethods.IsHead(context.Request.Method))
                return;

            var html = RenderHtml(normalizedStatus, safeMessage, traceId, context.Request.Path.Value);
            await response.WriteAsync(html, Encoding.UTF8, context.RequestAborted);
            return;
        }

        response.ContentType = "application/json; charset=utf-8";
        if (HttpMethods.IsHead(context.Request.Method))
            return;

        var apiResponse = new ApiResponse
        {
            Success = false,
            Message = string.IsNullOrWhiteSpace(safeMessage)
                ? GetDefaultApiMessage(normalizedStatus)
                : safeMessage
        };
        var json = JsonSerializer.Serialize(apiResponse, JsonOptions);
        await response.WriteAsync(json, Encoding.UTF8, context.RequestAborted);
    }

    public static string RenderHtml(int statusCode, string? safeDetailMessage, string traceId, string? requestPath)
    {
        var descriptor = GetDescriptor(statusCode);
        var encodedTitle = HtmlEncode(descriptor.Title);
        var encodedBadge = HtmlEncode(descriptor.BadgeLabel);
        var encodedDescription = HtmlEncode(descriptor.Description);
        var encodedGuidance = HtmlEncode(descriptor.Guidance);
        var encodedPrimaryText = HtmlEncode(descriptor.PrimaryActionText);
        var encodedPrimaryHref = HtmlEncode(descriptor.PrimaryActionHref);
        var encodedTraceId = HtmlEncode(string.IsNullOrWhiteSpace(traceId) ? "N/A" : traceId);
        var timestamp = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, VietnamTimeZone)
            .ToString("HH:mm:ss dd/MM/yyyy");
        var encodedTimestamp = HtmlEncode(timestamp);

        var detailBlock = string.Empty;
        var defaultApiMessage = GetDefaultApiMessage(descriptor.StatusCode);
        if (!string.IsNullOrWhiteSpace(safeDetailMessage)
            && !string.Equals(safeDetailMessage.Trim(), descriptor.Description.Trim(), StringComparison.OrdinalIgnoreCase)
            && !string.Equals(safeDetailMessage.Trim(), defaultApiMessage.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            detailBlock = $"""
                <div class="df-err-note" role="note">
                  <span class="df-err-note-label">Chi tiết:</span>
                  <span>{HtmlEncode(safeDetailMessage.Trim())}</span>
                </div>
            """;
        }

        var pathBlock = string.Empty;
        if (!string.IsNullOrWhiteSpace(requestPath)
            && !requestPath.StartsWith("/error", StringComparison.OrdinalIgnoreCase))
        {
            var displayPath = requestPath.Length > 120 ? requestPath[..120] + "…" : requestPath;
            pathBlock = $"""
                <div class="df-err-meta-row">
                  <span class="df-err-meta-key">Đường dẫn</span>
                  <code class="df-err-code">{HtmlEncode(displayPath)}</code>
                </div>
            """;
        }

        var iconSvg = GetIconSvg(descriptor.StatusCode);

        return $$"""
<!DOCTYPE html>
<html lang="vi" data-theme="light">
<head>
  <meta charset="UTF-8">
  <meta name="viewport" content="width=device-width, initial-scale=1.0">
  <meta name="robots" content="noindex, nofollow">
  <title>{{descriptor.StatusCode}} · {{encodedTitle}} | DormFix KTX</title>
  <script>
    (function () {
      try {
        var saved = localStorage.getItem('dormfix_theme');
        var theme = saved === 'dark' || saved === 'light'
          ? saved
          : (window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light');
        document.documentElement.setAttribute('data-theme', theme);
      } catch (_) {}
    })();
  </script>
  <style>
    :root, html[data-theme="light"] {
      --df-bg: #EDF2F8;
      --df-bg-wash: radial-gradient(920px 440px at 14% -8%, rgba(0, 102, 204, 0.13), transparent 70%),
                    radial-gradient(640px 360px at 92% 6%, rgba(14, 138, 95, 0.08), transparent 65%);
      --df-bg-grid: rgba(0, 102, 204, 0.045);
      --df-glass: rgba(255, 255, 255, 0.86);
      --df-glass-border: rgba(255, 255, 255, 0.90);
      --df-surface-subtle: #F4F7FB;
      --df-border: rgba(14, 26, 43, 0.10);
      --df-border-strong: rgba(14, 26, 43, 0.18);
      --df-ink: #0E1A2B;
      --df-ink-2: #41526A;
      --df-ink-3: #65768E;
      --df-cobalt: #0066CC;
      --df-cobalt-hover: #0052A3;
      --df-cobalt-soft: rgba(0, 102, 204, 0.10);
      --df-cobalt-border: rgba(0, 102, 204, 0.28);
      --df-crimson: #D92D20;
      --df-crimson-soft: rgba(217, 45, 32, 0.10);
      --df-crimson-border: rgba(217, 45, 32, 0.28);
      --df-crimson-text: #B42318;
      --df-amber: #C27803;
      --df-amber-soft: rgba(194, 120, 3, 0.11);
      --df-amber-border: rgba(194, 120, 3, 0.30);
      --df-amber-text: #8F5400;
      --df-shadow: 0 22px 54px rgba(14, 26, 43, 0.12), 0 2px 6px rgba(14, 26, 43, 0.05);
      --df-font: 'Segoe UI Variable Text', 'Segoe UI', -apple-system, BlinkMacSystemFont, system-ui, sans-serif;
      --df-font-code: 'Cascadia Mono', 'Consolas', ui-monospace, monospace;
    }

    html[data-theme="dark"] {
      --df-bg: #08101C;
      --df-bg-wash: radial-gradient(920px 440px at 14% -8%, rgba(10, 132, 255, 0.18), transparent 70%),
                    radial-gradient(640px 360px at 90% 6%, rgba(48, 209, 88, 0.09), transparent 65%);
      --df-bg-grid: rgba(10, 132, 255, 0.06);
      --df-glass: rgba(17, 28, 46, 0.86);
      --df-glass-border: rgba(218, 232, 252, 0.12);
      --df-surface-subtle: #162338;
      --df-border: rgba(218, 232, 252, 0.11);
      --df-border-strong: rgba(218, 232, 252, 0.20);
      --df-ink: #F0F5FC;
      --df-ink-2: #A6B6CE;
      --df-ink-3: #7A8EA8;
      --df-cobalt: #0A84FF;
      --df-cobalt-hover: #389BFF;
      --df-cobalt-soft: rgba(10, 132, 255, 0.18);
      --df-cobalt-border: rgba(10, 132, 255, 0.38);
      --df-crimson: #FF453A;
      --df-crimson-soft: rgba(255, 69, 58, 0.16);
      --df-crimson-border: rgba(255, 69, 58, 0.38);
      --df-crimson-text: #FF8A80;
      --df-amber: #FF9F0A;
      --df-amber-soft: rgba(255, 159, 10, 0.16);
      --df-amber-border: rgba(255, 159, 10, 0.36);
      --df-amber-text: #FFD166;
      --df-shadow: 0 24px 60px rgba(0, 0, 0, 0.45), 0 2px 8px rgba(0, 0, 0, 0.28);
    }

    * { box-sizing: border-box; margin: 0; padding: 0; }

    body {
      min-height: 100vh;
      display: flex;
      align-items: center;
      justify-content: center;
      padding: 24px 16px;
      font-family: var(--df-font);
      color: var(--df-ink);
      background-color: var(--df-bg);
      background-image:
        var(--df-bg-wash),
        linear-gradient(to right, var(--df-bg-grid) 1px, transparent 1px),
        linear-gradient(to bottom, var(--df-bg-grid) 1px, transparent 1px);
      background-size: 100% 100%, 36px 36px, 36px 36px;
      -webkit-font-smoothing: antialiased;
    }

    .df-err-shell {
      width: 100%;
      max-width: 560px;
      background: var(--df-glass);
      border: 1px solid var(--df-glass-border);
      border-radius: 24px;
      box-shadow: var(--df-shadow);
      backdrop-filter: blur(22px) saturate(140%);
      -webkit-backdrop-filter: blur(22px) saturate(140%);
      padding: 32px;
      position: relative;
      overflow: hidden;
    }

    .df-err-brand {
      display: inline-flex;
      align-items: center;
      gap: 8px;
      font-size: 13px;
      font-weight: 700;
      color: var(--df-ink-2);
      letter-spacing: -0.01em;
      margin-bottom: 24px;
    }

    .df-err-brand-dot {
      width: 10px;
      height: 10px;
      border-radius: 999px;
      background: var(--df-cobalt);
      box-shadow: 0 0 0 4px var(--df-cobalt-soft);
    }

    .df-err-hero {
      display: flex;
      align-items: center;
      gap: 18px;
      margin-bottom: 18px;
    }

    .df-err-icon {
      width: 60px;
      height: 60px;
      border-radius: 18px;
      display: flex;
      align-items: center;
      justify-content: center;
      flex-shrink: 0;
      border: 1px solid transparent;
    }

    .tone-cobalt .df-err-icon {
      background: var(--df-cobalt-soft);
      border-color: var(--df-cobalt-border);
      color: var(--df-cobalt);
    }
    .tone-amber .df-err-icon {
      background: var(--df-amber-soft);
      border-color: var(--df-amber-border);
      color: var(--df-amber-text);
    }
    .tone-crimson .df-err-icon {
      background: var(--df-crimson-soft);
      border-color: var(--df-crimson-border);
      color: var(--df-crimson-text);
    }

    .df-err-status-row {
      display: flex;
      align-items: center;
      flex-wrap: wrap;
      gap: 10px;
      margin-bottom: 4px;
    }

    .df-err-code-num {
      font-size: 32px;
      font-weight: 800;
      line-height: 1;
      letter-spacing: -0.03em;
      font-variant-numeric: tabular-nums;
    }

    .tone-cobalt .df-err-code-num { color: var(--df-cobalt); }
    .tone-amber .df-err-code-num { color: var(--df-amber-text); }
    .tone-crimson .df-err-code-num { color: var(--df-crimson-text); }

    .df-err-pill {
      display: inline-flex;
      align-items: center;
      padding: 4px 10px;
      border-radius: 999px;
      font-size: 12px;
      font-weight: 700;
      border: 1px solid transparent;
    }

    .tone-cobalt .df-err-pill {
      background: var(--df-cobalt-soft);
      border-color: var(--df-cobalt-border);
      color: var(--df-cobalt);
    }
    .tone-amber .df-err-pill {
      background: var(--df-amber-soft);
      border-color: var(--df-amber-border);
      color: var(--df-amber-text);
    }
    .tone-crimson .df-err-pill {
      background: var(--df-crimson-soft);
      border-color: var(--df-crimson-border);
      color: var(--df-crimson-text);
    }

    h1 {
      font-size: 21px;
      font-weight: 750;
      line-height: 1.3;
      letter-spacing: -0.02em;
      color: var(--df-ink);
    }

    .df-err-desc {
      margin-top: 10px;
      font-size: 15px;
      line-height: 1.55;
      color: var(--df-ink-2);
    }

    .df-err-guide {
      margin-top: 8px;
      font-size: 14px;
      line-height: 1.55;
      color: var(--df-ink-3);
    }

    .df-err-note {
      margin-top: 16px;
      padding: 12px 14px;
      border-radius: 12px;
      background: var(--df-surface-subtle);
      border: 1px solid var(--df-border);
      font-size: 13.5px;
      line-height: 1.5;
      color: var(--df-ink-2);
    }

    .df-err-note-label {
      font-weight: 700;
      color: var(--df-ink);
      margin-right: 6px;
    }

    .df-err-actions {
      display: flex;
      flex-wrap: wrap;
      gap: 10px;
      margin-top: 24px;
    }

    .df-btn {
      display: inline-flex;
      align-items: center;
      justify-content: center;
      gap: 8px;
      min-height: 42px;
      padding: 10px 18px;
      border-radius: 12px;
      font-size: 14px;
      font-weight: 650;
      font-family: inherit;
      text-decoration: none;
      cursor: pointer;
      transition: transform 0.12s ease, background-color 0.15s ease, border-color 0.15s ease;
      border: 1px solid transparent;
    }

    .df-btn:active { transform: translateY(1px); }

    .df-btn-primary {
      background: var(--df-cobalt);
      color: #FFFFFF;
    }
    .df-btn-primary:hover { background: var(--df-cobalt-hover); }

    .df-btn-secondary {
      background: var(--df-surface-subtle);
      color: var(--df-ink);
      border-color: var(--df-border-strong);
    }
    .df-btn-secondary:hover {
      border-color: var(--df-cobalt-border);
      color: var(--df-cobalt);
    }

    .df-err-meta {
      margin-top: 24px;
      padding-top: 18px;
      border-top: 1px solid var(--df-border);
      display: flex;
      flex-direction: column;
      gap: 8px;
      font-size: 12.5px;
      color: var(--df-ink-3);
    }

    .df-err-meta-row {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 12px;
      flex-wrap: wrap;
    }

    .df-err-meta-key {
      font-weight: 600;
      color: var(--df-ink-2);
    }

    .df-err-trace-wrap {
      display: inline-flex;
      align-items: center;
      gap: 8px;
    }

    .df-err-code {
      font-family: var(--df-font-code);
      font-size: 12px;
      padding: 3px 8px;
      border-radius: 7px;
      background: var(--df-surface-subtle);
      border: 1px solid var(--df-border);
      color: var(--df-ink);
      word-break: break-all;
    }

    .df-copy-btn {
      font-family: inherit;
      font-size: 11.5px;
      font-weight: 600;
      padding: 3px 8px;
      border-radius: 7px;
      border: 1px solid var(--df-border-strong);
      background: transparent;
      color: var(--df-ink-2);
      cursor: pointer;
    }
    .df-copy-btn:hover {
      color: var(--df-cobalt);
      border-color: var(--df-cobalt-border);
    }

    @media (max-width: 520px) {
      .df-err-shell { padding: 24px 20px; border-radius: 20px; }
      .df-err-hero { flex-direction: column; align-items: flex-start; gap: 14px; }
      .df-btn { width: 100%; }
    }
  </style>
</head>
<body>
  <main class="df-err-shell tone-{{descriptor.AccentTone}}" role="main" aria-labelledby="errorHeading">
    <div class="df-err-brand">
      <span class="df-err-brand-dot" aria-hidden="true"></span>
      <span>DormFix KTX · Hệ thống quản lý ký túc xá</span>
    </div>

    <div class="df-err-hero">
      <div class="df-err-icon" aria-hidden="true">{{iconSvg}}</div>
      <div>
        <div class="df-err-status-row">
          <span class="df-err-code-num">{{descriptor.StatusCode}}</span>
          <span class="df-err-pill">{{encodedBadge}}</span>
        </div>
        <h1 id="errorHeading">{{encodedTitle}}</h1>
      </div>
    </div>

    <p class="df-err-desc">{{encodedDescription}}</p>
    <p class="df-err-guide">{{encodedGuidance}}</p>
    {{detailBlock}}

    <div class="df-err-actions">
      <a class="df-btn df-btn-primary" href="{{encodedPrimaryHref}}">{{encodedPrimaryText}}</a>
      <button type="button" class="df-btn df-btn-secondary" onclick="window.location.reload()">Thử tải lại</button>
      <button type="button" class="df-btn df-btn-secondary" id="btnGoBack" style="display:none" onclick="window.history.back()">Quay lại</button>
    </div>

    <footer class="df-err-meta">
      {{pathBlock}}
      <div class="df-err-meta-row">
        <span class="df-err-meta-key">Mã tra cứu</span>
        <span class="df-err-trace-wrap">
          <code class="df-err-code" id="traceCode">{{encodedTraceId}}</code>
          <button type="button" class="df-copy-btn" id="btnCopyTrace">Sao chép</button>
        </span>
      </div>
      <div class="df-err-meta-row">
        <span class="df-err-meta-key">Thời gian (GMT+7)</span>
        <span>{{encodedTimestamp}}</span>
      </div>
    </footer>
  </main>

  <script>
    (function () {
      var backBtn = document.getElementById('btnGoBack');
      if (backBtn && window.history && window.history.length > 1) {
        backBtn.style.display = 'inline-flex';
      }
      var copyBtn = document.getElementById('btnCopyTrace');
      var traceEl = document.getElementById('traceCode');
      if (copyBtn && traceEl) {
        copyBtn.addEventListener('click', function () {
          var text = traceEl.textContent || '';
          if (!navigator.clipboard || !text) return;
          navigator.clipboard.writeText(text).then(function () {
            copyBtn.textContent = 'Đã chép';
            setTimeout(function () { copyBtn.textContent = 'Sao chép'; }, 1800);
          }).catch(function () {});
        });
      }
    })();
  </script>
</body>
</html>
""";
    }

    private static string GetIconSvg(int statusCode) => statusCode switch
    {
        StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden =>
            """<svg width="28" height="28" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="11" width="18" height="11" rx="2" ry="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>""",

        StatusCodes.Status404NotFound =>
            """<svg width="28" height="28" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/><line x1="8" y1="11" x2="14" y2="11"/></svg>""",

        StatusCodes.Status429TooManyRequests =>
            """<svg width="28" height="28" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="10"/><polyline points="12 6 12 12 16 14"/></svg>""",

        >= 500 =>
            """<svg width="28" height="28" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M10.29 3.86 1.82 18a2 2 0 0 0 1.71 3h16.94a2 2 0 0 0 1.71-3L13.71 3.86a2 2 0 0 0-3.42 0z"/><line x1="12" y1="9" x2="12" y2="13"/><line x1="12" y1="17" x2="12.01" y2="17"/></svg>""",

        _ =>
            """<svg width="28" height="28" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="10"/><line x1="12" y1="8" x2="12" y2="12"/><line x1="12" y1="16" x2="12.01" y2="16"/></svg>"""
    };

    private static string HtmlEncode(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\'': sb.Append("&#39;"); break;
                default: sb.Append(ch); break;
            }
        }
        return sb.ToString();
    }

    private static TimeZoneInfo ResolveVietnamTimeZone()
    {
        foreach (var id in new[] { "SE Asia Standard Time", "Asia/Ho_Chi_Minh" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch { /* Try next platform timezone ID */ }
        }
        return TimeZoneInfo.CreateCustomTimeZone("GMT+7", TimeSpan.FromHours(7), "GMT+7", "GMT+7");
    }
}
