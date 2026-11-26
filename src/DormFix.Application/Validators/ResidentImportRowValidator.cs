using System.Globalization;
using System.Net.Mail;
using System.Text.RegularExpressions;
using DormFix.Application.DTOs.Residents;
using DormFix.Domain.Enums;

namespace DormFix.Application.Validators;

/// <summary>Validates workbook fields and the date formats accepted by the residency import.</summary>
public sealed class ResidentImportRowValidator
{
    private static readonly string[] AcceptedDateFormats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "MM/dd/yyyy"];
    private static readonly Regex StudentCodePattern = new("^[A-Za-z0-9]{1,20}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex PhonePattern = new(@"^\+?[0-9\s().-]{7,50}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public IReadOnlyList<(string Code, string Message)> Validate(ResidentImportRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var issues = new List<(string Code, string Message)>();
        var code = row.StudentCode.Trim();
        if (!StudentCodePattern.IsMatch(code)) issues.Add(("INVALID_MSSV", "MSSV phải gồm 1–20 ký tự chữ hoặc số, không có khoảng trắng."));
        if (string.IsNullOrWhiteSpace(row.FullName) || row.FullName.Trim().Length > 200) issues.Add(("INVALID_FULL_NAME", "Họ tên là bắt buộc và tối đa 200 ký tự."));
        if (!ParseGender(row.Gender).HasValue) issues.Add(("INVALID_GENDER", "Giới tính phải là Nam hoặc Nữ."));
        var birthDate = ParseDate(row.DateOfBirth);
        if (!birthDate.HasValue || birthDate.Value > DateOnly.FromDateTime(DateTime.UtcNow)) issues.Add(("INVALID_DATE_OF_BIRTH", "Ngày sinh không hợp lệ."));
        if (!PhonePattern.IsMatch(row.Phone.Trim())) issues.Add(("INVALID_PHONE", "Số điện thoại không hợp lệ."));
        if (!IsEmail(row.Email)) issues.Add(("INVALID_EMAIL", "Email không hợp lệ."));
        if (!string.IsNullOrWhiteSpace(row.Nationality) && row.Nationality.Trim().Length > 50) issues.Add(("INVALID_NATIONALITY", "Quốc tịch tối đa 50 ký tự."));
        var startDate = ParseDate(row.StartDate);
        if (!string.IsNullOrWhiteSpace(row.StartDate) && !startDate.HasValue) issues.Add(("INVALID_START_DATE", "Ngày bắt đầu cư trú không hợp lệ."));
        var endDate = ParseDate(row.EndDate);
        if (!string.IsNullOrWhiteSpace(row.EndDate) && !endDate.HasValue) issues.Add(("INVALID_END_DATE", "Ngày kết thúc cư trú không hợp lệ."));
        var effectiveStartDate = startDate ?? DateOnly.FromDateTime(DateTime.UtcNow);
        if (endDate.HasValue && endDate < effectiveStartDate) issues.Add(("INVALID_RESIDENCY_RANGE", "Ngày kết thúc phải sau hoặc bằng ngày bắt đầu."));
        return issues;
    }

    public static Gender? ParseGender(string value) => value.Trim().ToLowerInvariant() switch
    {
        "1" or "nam" or "male" or "m" => Gender.Male,
        "2" or "nữ" or "nu" or "female" or "f" => Gender.Female,
        _ => null
    };

    public static DateOnly? ParseDate(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (double.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var excelSerial)
            && excelSerial > 0 && excelSerial < 100000)
        {
            try { return DateOnly.FromDateTime(DateTime.FromOADate(excelSerial)); }
            catch (ArgumentException) { return null; }
        }
        return DateOnly.TryParseExact(value.Trim(), AcceptedDateFormats, CultureInfo.GetCultureInfo("vi-VN"), DateTimeStyles.None, out var parsed)
            ? parsed
            : null;
    }

    public static string NormalizeRoomNumber(string value) => Regex.Replace(value.Trim(), @"^(p\.?\s*)", string.Empty, RegexOptions.IgnoreCase).Trim();

    private static bool IsEmail(string value)
    {
        try { return !string.IsNullOrWhiteSpace(value) && new MailAddress(value.Trim()).Address == value.Trim(); }
        catch (FormatException) { return false; }
    }
}
