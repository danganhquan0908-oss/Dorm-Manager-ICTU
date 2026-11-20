using DormFix.Application.DTOs.Residents;
using DormFix.Application.Validators;
using FluentAssertions;
using Xunit;

namespace DormFix.UnitTests.Application.Residents;

public sealed class ResidentImportRowValidatorTests
{
    private readonly ResidentImportRowValidator _validator = new();

    [Fact]
    public void Validate_valid_row_accepts_supported_vietnamese_values_and_date_formats()
    {
        var issues = _validator.Validate(ValidRow());

        issues.Should().BeEmpty();
    }

    [Fact]
    public void Validate_invalid_row_returns_stable_field_error_codes()
    {
        var row = new ResidentImportRow
        {
            StudentCode = "",
            FullName = " ",
            Gender = "khác",
            DateOfBirth = "31/02/2002",
            Phone = "abc",
            Email = "not-an-email",
            StartDate = "yesterday",
            EndDate = "2025-01-01"
        };

        var issues = _validator.Validate(row);

        issues.Select(issue => issue.Code).Should().Contain(new[]
        {
            "INVALID_MSSV", "INVALID_FULL_NAME", "INVALID_GENDER", "INVALID_DATE_OF_BIRTH",
            "INVALID_PHONE", "INVALID_EMAIL", "INVALID_START_DATE"
        });
    }

    [Fact]
    public void NormalizeRoomNumber_removes_optional_p_prefix()
    {
        ResidentImportRowValidator.NormalizeRoomNumber(" P. 204 ").Should().Be("204");
    }

    private static ResidentImportRow ValidRow() => new()
    {
        RowNumber = 2,
        StudentCode = "20260001",
        FullName = "Nguyễn An",
        Gender = "Nữ",
        DateOfBirth = "2004-02-19",
        Phone = "+84 912 345 678",
        Email = "an@example.edu.vn",
        Nationality = "Việt Nam",
        BuildingCode = "A2",
        RoomNumber = "P. 204",
        StartDate = "19/08/2026"
    };
}
