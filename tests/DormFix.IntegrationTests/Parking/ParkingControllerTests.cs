using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using DormFix.Application.DTOs.Common;
using DormFix.Application.DTOs.Parking;
using DormFix.Application.DTOs.Residents;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Infrastructure.Data;
using DormFix.Infrastructure.Services;
using DormFix.IntegrationTests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DormFix.IntegrationTests.Parking;

public sealed class ParkingControllerTests
{
    private static readonly byte[] ValidJpegBytes = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01];

    private static async Task<(string ParkingCode, string ParkingPass, string OtherStudentCode, string OtherStudentPass)> SeedExtraAccountsAsync(DormFixApiFactory factory)
    {
        const string parkingCode = "PARKSTAFF01";
        var parkingPass = DormFixApiFactory.CreateEphemeralPassword();
        const string otherStudentCode = "20260002";
        var otherStudentPass = DormFixApiFactory.CreateEphemeralPassword();

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
        var hasher = new PasswordHasher();

        db.Users.Add(new User
        {
            StudentCode = parkingCode,
            FullName = "Nguyễn Bình - Nhà xe",
            PasswordHash = hasher.HashPassword(parkingPass),
            Role = UserRole.ParkingStaff,
            Status = UserStatus.Active,
            MustChangePassword = false,
            SecurityStamp = Guid.NewGuid().ToString("N")
        });

        var otherStudent = new User
        {
            StudentCode = otherStudentCode,
            FullName = "Trần Minh",
            Email = "student2@example.test",
            Phone = "+84912340002",
            PasswordHash = hasher.HashPassword(otherStudentPass),
            Role = UserRole.Student,
            Status = UserStatus.Active,
            MustChangePassword = false,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            Gender = Gender.Male,
            RoomId = factory.StudentRoomId
        };
        db.Users.Add(otherStudent);
        db.RoomAssignments.Add(new RoomAssignment
        {
            StudentMssv = otherStudentCode,
            RoomId = factory.StudentRoomId,
            StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Status = RoomAssignmentStatus.Active
        });

        await db.SaveChangesAsync();
        return (parkingCode, parkingPass, otherStudentCode, otherStudentPass);
    }

    [Fact]
    public async Task Student_registers_vehicle_and_changes_plate_with_evidence_while_role_isolation_and_ownership_are_enforced()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        var (parkingCode, parkingPass, otherStudentCode, otherStudentPass) = await SeedExtraAccountsAsync(factory);

        using var student = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.StudentCode, DormFixApiFactory.StudentPassword);
        using var otherStudent = await factory.CreateAuthenticatedClientAsync(otherStudentCode, otherStudentPass);
        using var parkingStaff = await factory.CreateAuthenticatedClientAsync(parkingCode, parkingPass);
        using var warden = await factory.CreateAuthenticatedClientAsync(DormFixApiFactory.WardenCode, DormFixApiFactory.WardenPassword);

        // Role isolation: Warden must NOT access ParkingStaff lookup or change-request review endpoints
        (await warden.GetAsync("/api/parking/lookup?plate=29M1")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await warden.GetAsync("/api/parking/change-requests")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Role isolation: ParkingStaff must NOT access Warden utility or resident endpoints
        (await parkingStaff.GetAsync("/api/utilities/bills")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await parkingStaff.GetAsync("/api/residents/buildings")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 1. Student registers vehicle with real JPEG cà-vẹt photo
        using var registerForm = new MultipartFormDataContent();
        registerForm.Add(new StringContent("29M1-111.11"), "licensePlate");
        registerForm.Add(new StringContent("Honda Wave Alpha"), "vehicleType");
        var imageContent = new ByteArrayContent(ValidJpegBytes);
        imageContent.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        registerForm.Add(imageContent, "registrationPhoto", "cavet.jpg");

        var regResp = await student.PostAsync("/api/parking/vehicles/register", registerForm);
        regResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var regPayload = await regResp.Content.ReadFromJsonAsync<ApiResponse<VehicleChangeRequestDto>>();
        var regRequest = regPayload!.Data!;
        regRequest.ProposedLicensePlate.Should().Be("29M111111");
        regRequest.Status.Should().Be(VehicleChangeRequestStatus.Pending);

        // Evidence access check: owner & ParkingStaff allowed; other student & Warden forbidden!
        (await student.GetAsync(regRequest.RegistrationImageUrl)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await parkingStaff.GetAsync(regRequest.RegistrationImageUrl)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await otherStudent.GetAsync(regRequest.RegistrationImageUrl)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await warden.GetAsync(regRequest.RegistrationImageUrl)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 2. ParkingStaff approves registration and opens monthly contract
        var approveRegResp = await parkingStaff.PostAsJsonAsync($"/api/parking/change-requests/{regRequest.Id}/review", new ReviewVehicleChangeRequest
        {
            Approve = true,
            ReviewNote = "Đã kiểm tra giấy tờ đăng ký xe",
            InitialMonthlyFee = 80000m,
            InitialEndDate = DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(1)
        });
        approveRegResp.StatusCode.Should().Be(HttpStatusCode.OK);

        // 3. Another student cannot submit plate change on Student 1's vehicle
        using var hijackedForm = new MultipartFormDataContent();
        hijackedForm.Add(new StringContent("29M1-999.99"), "proposedLicensePlate");
        var hijackImg = new ByteArrayContent(ValidJpegBytes);
        hijackImg.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        hijackedForm.Add(hijackImg, "registrationPhoto", "fake.jpg");
        var hijackResp = await otherStudent.PostAsync($"/api/parking/vehicles/{regRequest.VehicleId}/change-requests", hijackedForm);
        hijackResp.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 4. Owner submits plate change 29M1-111.11 -> 29M1-888.88
        using var changeForm = new MultipartFormDataContent();
        changeForm.Add(new StringContent("29M1-888.88"), "proposedLicensePlate");
        changeForm.Add(new StringContent("Honda Vision"), "proposedVehicleType");
        var changeImg = new ByteArrayContent(ValidJpegBytes);
        changeImg.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        changeForm.Add(changeImg, "registrationPhoto", "cavet-new.jpg");

        var changeResp = await student.PostAsync($"/api/parking/vehicles/{regRequest.VehicleId}/change-requests", changeForm);
        changeResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var changeReq = (await changeResp.Content.ReadFromJsonAsync<ApiResponse<VehicleChangeRequestDto>>())!.Data!;
        changeReq.ProposedLicensePlate.Should().Be("29M188888");

        // ParkingStaff approves change request
        var approveChange = await parkingStaff.PostAsJsonAsync($"/api/parking/change-requests/{changeReq.Id}/review", new ReviewVehicleChangeRequest
        {
            Approve = true,
            ReviewNote = "Hợp lệ"
        });
        approveChange.StatusCode.Should().Be(HttpStatusCode.OK);

        // 5. ParkingStaff looks up by formatted plate "29m1-888.88" and receives role-safe resident info
        var lookupResp = await parkingStaff.GetAsync("/api/parking/lookup?plate=29m1-888.88");
        lookupResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var matches = (await lookupResp.Content.ReadFromJsonAsync<ApiResponse<List<VehicleLookupDto>>>())!.Data!;
        matches.Should().ContainSingle();
        matches[0].LicensePlate.Should().Be("29M188888");
        matches[0].StudentMssv.Should().Be(DormFixApiFactory.StudentCode);
        matches[0].BuildingCode.Should().Be("A1");
        matches[0].RoomNumber.Should().Be("101");
        matches[0].ActiveContract.Should().NotBeNull();
        matches[0].ActiveContract!.SePayCode.Should().Be("MPS 29M188888");

        // 6. Warden checks out student -> contract enters CheckoutPendingRefund -> ParkingStaff reconciles card & cash refund
        var checkoutResp = await warden.PostAsJsonAsync("/api/residents/checkout", new CheckoutResidentRequest
        {
            StudentCode = DormFixApiFactory.StudentCode,
            InspectionNote = "Bàn giao phòng đầy đủ"
        });
        checkoutResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var contractId = matches[0].ActiveContract!.ContractId;
        var cardReturnResp = await parkingStaff.PostAsJsonAsync($"/api/parking/contracts/{contractId}/card-chip-return", new CardChipReturnRequest
        {
            Returned = true,
            Note = "Đã thu hồi thẻ nhựa"
        });
        cardReturnResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var cashRefundResp = await parkingStaff.PostAsJsonAsync($"/api/parking/contracts/{contractId}/cash-refund", new CashRefundRequest
        {
            Amount = 50000m,
            Note = "Hoàn tiền cọc trực tiếp tại quầy"
        });
        cashRefundResp.StatusCode.Should().Be(HttpStatusCode.OK);

        using var verifyScope = factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<DormFixDbContext>();
        (await verifyDb.ParkingRefunds.CountAsync(r => r.ParkingContractId == contractId)).Should().Be(1);
    }
}
