using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using DormFix.Application.DTOs.Auth;
using DormFix.Application.DTOs.Common;
using DormFix.Application.DTOs.Residents;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Infrastructure.Data;
using DormFix.IntegrationTests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DormFix.IntegrationTests.Residents;

public sealed class ResidentsControllerTests
{
    private const string SpreadsheetNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    [Fact]
    public async Task Warden_can_preview_and_commit_a_valid_roster_and_student_must_change_initial_password()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var warden = await factory.CreateAuthenticatedClientAsync(
            DormFixApiFactory.WardenCode,
            DormFixApiFactory.WardenPassword);
        var workbook = CreateWorkbook();

        using (var previewForm = CreateWorkbookForm(workbook))
        {
            var previewResponse = await warden.PostAsync("/api/residents/import-preview", previewForm);
            previewResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            using var preview = JsonDocument.Parse(await previewResponse.Content.ReadAsStringAsync());
            preview.RootElement.GetProperty("data").GetProperty("canCommit").GetBoolean().Should().BeTrue();
        }

        using (var commitForm = CreateWorkbookForm(workbook))
        {
            var commitResponse = await warden.PostAsync("/api/residents/import-commit", commitForm);
            commitResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
        var emailSender = factory.Services.GetRequiredService<NoOpCredentialEmailSender>();
        var imported = await context.Users.SingleAsync(user => user.StudentCode == "20260002");
        imported.MustChangePassword.Should().BeTrue();
        emailSender.LastTemporaryPassword.Should().NotBeNullOrWhiteSpace();
        (await context.RoomAssignments.SingleAsync(item => item.StudentMssv == imported.StudentCode))
            .RoomId.Should().NotBe(factory.StudentRoomId);

        using var student = factory.CreateClient();
        var login = await student.PostAsJsonAsync("/api/auth/login", new
        {
            studentCode = "20260002",
            password = emailSender.LastTemporaryPassword
        });
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        var loginBody = await login.Content.ReadFromJsonAsync<ApiResponse<LoginResponse>>();
        loginBody!.Data!.MustChangePassword.Should().BeTrue();
        student.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", loginBody.Data.Token);
        (await student.GetAsync("/api/incidents")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var newPassword = DormFixApiFactory.CreateEphemeralPassword();
        var changePassword = await student.PostAsJsonAsync("/api/auth/change-password", new
        {
            currentPassword = emailSender.LastTemporaryPassword,
            newPassword
        });
        changePassword.StatusCode.Should().Be(HttpStatusCode.OK);
        var changedBody = await changePassword.Content.ReadFromJsonAsync<ApiResponse<LoginResponse>>();
        changedBody!.Data!.MustChangePassword.Should().BeFalse();
        student.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", changedBody.Data.Token);
        (await student.GetAsync("/api/incidents")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Warden_transfer_rejects_a_full_room_and_checkout_revokes_the_student_session()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var student = await factory.CreateAuthenticatedClientAsync(
            DormFixApiFactory.StudentCode,
            DormFixApiFactory.StudentPassword);
        using var warden = await factory.CreateAuthenticatedClientAsync(
            DormFixApiFactory.WardenCode,
            DormFixApiFactory.WardenPassword);
        int targetRoomId;
        using (var scope = factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
            targetRoomId = await context.Rooms.Where(room => room.Building!.Code == "A3")
                .Select(room => room.Id).SingleAsync();
            for (var index = 0; index < 4; index++)
            {
                var resident = new User
                {
                    StudentCode = $"FULLROOM{index}",
                    FullName = $"Cư dân phòng đích {index}",
                    PasswordHash = "test-only-hash",
                    Role = UserRole.Student,
                    Status = UserStatus.Active,
                    Gender = Gender.Male,
                    SecurityStamp = Guid.NewGuid().ToString("N"),
                    RoomId = targetRoomId
                };
                context.Users.Add(resident);
                context.RoomAssignments.Add(new RoomAssignment
                {
                    StudentMssv = resident.StudentCode,
                    RoomId = targetRoomId,
                    StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
                    Status = RoomAssignmentStatus.Active
                });
            }
            await context.SaveChangesAsync();
        }

        var transfer = await warden.PostAsJsonAsync("/api/residents/transfer", new
        {
            studentCode = DormFixApiFactory.StudentCode,
            targetRoomId,
            reason = "Kiểm tra chặn vượt sức chứa"
        });
        transfer.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using (var scope = factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
            var active = await context.RoomAssignments.SingleAsync(item => item.StudentMssv == DormFixApiFactory.StudentCode
                && item.Status == RoomAssignmentStatus.Active);
            active.RoomId.Should().Be(factory.StudentRoomId);
        }

        var checkout = await warden.PostAsJsonAsync("/api/residents/checkout", new
        {
            studentCode = DormFixApiFactory.StudentCode,
            checkoutDate = DateOnly.FromDateTime(DateTime.UtcNow),
            inspectionNote = "Đã kiểm tra phòng"
        });
        checkout.StatusCode.Should().Be(HttpStatusCode.OK);
        (await student.GetAsync("/api/auth/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Warden_can_get_buildings_list()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var warden = await factory.CreateAuthenticatedClientAsync(
            DormFixApiFactory.WardenCode,
            DormFixApiFactory.WardenPassword);

        var response = await warden.GetAsync("/api/residents/buildings");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<IReadOnlyList<BuildingSummaryDto>>>();
        body.Should().NotBeNull();
        body!.Data.Should().HaveCount(11);
    }

    [Fact]
    public async Task Warden_can_search_residents_by_name_or_room()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var warden = await factory.CreateAuthenticatedClientAsync(
            DormFixApiFactory.WardenCode,
            DormFixApiFactory.WardenPassword);

        var searchResponse = await warden.GetAsync($"/api/residents/search?query={DormFixApiFactory.StudentCode}");
        searchResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var searchBody = await searchResponse.Content.ReadFromJsonAsync<ApiResponse<IReadOnlyList<ResidentSearchResultDto>>>();
        searchBody.Should().NotBeNull();
        searchBody!.Data.Should().ContainSingle(r => r.StudentCode == DormFixApiFactory.StudentCode);
    }

    [Fact]
    public async Task Warden_can_download_sample_template()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var warden = await factory.CreateAuthenticatedClientAsync(
            DormFixApiFactory.WardenCode,
            DormFixApiFactory.WardenPassword);

        var templateResponse = await warden.GetAsync("/api/residents/template");
        templateResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        templateResponse.Content.Headers.ContentType?.MediaType.Should().Be("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        var bytes = await templateResponse.Content.ReadAsByteArrayAsync();
        bytes.Should().NotBeNullOrEmpty();
    }

    private static MultipartFormDataContent CreateWorkbookForm(byte[] bytes)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        form.Add(file, "workbook", "residents.xlsx");
        return form;
    }

    private static byte[] CreateWorkbook()
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(archive, "xl/workbook.xml",
                "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Residents\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
            WriteEntry(archive, "xl/_rels/workbook.xml.rels",
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\"/></Relationships>");

            var headers = new[] { "MSSV", "HoVaTen", "GioiTinh", "NgaySinh", "SoDienThoai", "Email", "QuocTich", "ToaNha", "SoPhong", "NgayVao", "NgayKetThuc" };
            var values = new[] { "20260002", "Trần Bình", "Nữ", "2004-05-17", "+84912345679", "binh@example.test", "Việt Nam", "A2", "101", "2026-08-20", "" };
            var sheetNs = XNamespace.Get(SpreadsheetNs);
            var sheetData = new XElement(sheetNs + "sheetData");
            sheetData.Add(CreateRow(sheetNs, 1, headers));
            sheetData.Add(CreateRow(sheetNs, 2, values));
            var document = new XDocument(new XElement(sheetNs + "worksheet", sheetData));
            WriteEntry(archive, "xl/worksheets/sheet1.xml", document.ToString(SaveOptions.DisableFormatting));
        }

        return memory.ToArray();
    }

    private static XElement CreateRow(XNamespace spreadsheetNs, int rowNumber, IReadOnlyList<string> cells)
    {
        var row = new XElement(spreadsheetNs + "row", new XAttribute("r", rowNumber));
        for (var column = 0; column < cells.Count; column++)
        {
            if (string.IsNullOrEmpty(cells[column])) continue;
            row.Add(new XElement(spreadsheetNs + "c",
                new XAttribute("r", $"{ColumnName(column + 1)}{rowNumber}"),
                new XAttribute("t", "inlineStr"),
                new XElement(spreadsheetNs + "is", new XElement(spreadsheetNs + "t", cells[column]))));
        }
        return row;
    }

    private static string ColumnName(int index)
    {
        var name = new StringBuilder();
        while (index > 0)
        {
            index--;
            name.Insert(0, (char)('A' + index % 26));
            index /= 26;
        }
        return name.ToString();
    }

    private static void WriteEntry(ZipArchive archive, string path, string content)
    {
        var entry = archive.CreateEntry(path);
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write(content);
    }
}
