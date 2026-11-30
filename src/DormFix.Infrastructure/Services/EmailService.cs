using System.Net;
using System.Net.Mail;
using DormFix.Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DormFix.Infrastructure.Services;

public sealed class EmailService : IResidentCredentialEmailSender, IParkingExpiryEmailSender
{
    private readonly string? _host;
    private readonly int _port;
    private readonly string? _userName;
    private readonly string? _password;
    private readonly string? _from;
    private readonly bool _enableSsl;
    private readonly bool _logOnlyMode;
    private readonly ILogger<EmailService>? _logger;

    public EmailService(IConfiguration configuration, ILogger<EmailService>? logger = null)
    {
        _logger = logger;
        var section = configuration.GetSection("Email");
        _host = section["SmtpHost"];
        _port = int.TryParse(section["SmtpPort"], out var port) ? port : 587;
        _userName = section["UserName"];
        _password = section["Password"];
        _from = section["From"];
        _enableSsl = !bool.TryParse(section["EnableSsl"], out var enableSsl) || enableSsl;
        _logOnlyMode = bool.TryParse(section["LogOnlyMode"], out var logOnly) && logOnly;
    }

    public bool IsConfigured => _logOnlyMode || (!string.IsNullOrWhiteSpace(_host) && !string.IsNullOrWhiteSpace(_from));

    public async Task SendInitialCredentialAsync(string email, string studentCode, string temporaryPassword, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured) throw new InvalidOperationException("Email chưa được cấu hình.");

        if (_logOnlyMode)
        {
            _logger?.LogInformation("Development LogOnlyMode email: issued initial credential for MSSV {StudentCode} -> {Email}.", studentCode, email);
            return;
        }

        using var message = new MailMessage(_from!, email)
        {
            Subject = "Thông tin đăng nhập DormFix",
            Body = $"MSSV: {studentCode}\r\nMật khẩu khởi tạo: {temporaryPassword}\r\nBạn sẽ được yêu cầu đổi mật khẩu ở lần đăng nhập đầu tiên.",
            IsBodyHtml = false
        };
        using var client = new SmtpClient(_host!, _port)
        {
            EnableSsl = _enableSsl,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            UseDefaultCredentials = string.IsNullOrWhiteSpace(_userName),
            Credentials = string.IsNullOrWhiteSpace(_userName) ? CredentialCache.DefaultNetworkCredentials : new NetworkCredential(_userName, _password)
        };
        await client.SendMailAsync(message, cancellationToken);
    }

    public async Task SendParkingExpiryReminderAsync(
        string email,
        string studentCode,
        string fullName,
        string licensePlate,
        DateOnly endDate,
        decimal monthlyFee,
        string sePayMemo,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured) throw new InvalidOperationException("Email chưa được cấu hình.");

        if (_logOnlyMode)
        {
            _logger?.LogInformation(
                "Development LogOnlyMode email: sent 3-day parking expiry reminder for plate {LicensePlate} (EndDate: {EndDate}) to {Email}.",
                licensePlate,
                endDate.ToString("yyyy-MM-dd"),
                email);
            return;
        }

        using var message = new MailMessage(_from!, email)
        {
            Subject = $"[DormFix MPS] Nhắc gia hạn thẻ gửi xe tháng {licensePlate} (hết hạn {endDate:dd/MM/yyyy})",
            Body =
                $"Xin chào {fullName} (MSSV: {studentCode}),\r\n\r\n" +
                $"Hợp đồng gửi xe tháng cho biển số {licensePlate} sẽ hết hạn sau 3 ngày nữa vào ngày {endDate:dd/MM/yyyy}.\r\n" +
                $"Mức phí hiện hành: {monthlyFee:N0} đ/tháng.\r\n" +
                $"Vui lòng mở ứng dụng DormFix PWA -> mục Thẻ xe, chọn số tháng muốn gia hạn và thanh toán qua mã VietQR SePay của Nhà xe (cú pháp: {sePayMemo}).\r\n\r\n" +
                "Lưu ý: Dòng tiền Nhà xe MPS tách biệt hoàn toàn với tài khoản điện nước KTX. Hệ thống không tự động thu tiền.\r\n" +
                "Trân trọng,\r\nBan Quản lý Nhà xe KTX (MPS)",
            IsBodyHtml = false
        };
        using var client = new SmtpClient(_host!, _port)
        {
            EnableSsl = _enableSsl,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            UseDefaultCredentials = string.IsNullOrWhiteSpace(_userName),
            Credentials = string.IsNullOrWhiteSpace(_userName) ? CredentialCache.DefaultNetworkCredentials : new NetworkCredential(_userName, _password)
        };
        await client.SendMailAsync(message, cancellationToken);
    }
}
