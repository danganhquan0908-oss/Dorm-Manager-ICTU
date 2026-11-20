using System.Net;
using System.Net.Mail;
using DormFix.Application.Interfaces;
using Microsoft.Extensions.Configuration;

namespace DormFix.Infrastructure.Services;

public sealed class EmailService : IResidentCredentialEmailSender
{
    private readonly string? _host;
    private readonly int _port;
    private readonly string? _userName;
    private readonly string? _password;
    private readonly string? _from;
    private readonly bool _enableSsl;

    public EmailService(IConfiguration configuration)
    {
        var section = configuration.GetSection("Email");
        _host = section["SmtpHost"];
        _port = int.TryParse(section["SmtpPort"], out var port) ? port : 587;
        _userName = section["UserName"];
        _password = section["Password"];
        _from = section["From"];
        _enableSsl = !bool.TryParse(section["EnableSsl"], out var enableSsl) || enableSsl;
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_host) && !string.IsNullOrWhiteSpace(_from);

    public async Task SendInitialCredentialAsync(string email, string studentCode, string temporaryPassword, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured) throw new InvalidOperationException("Email chưa được cấu hình.");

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
}
