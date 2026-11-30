using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DormFix.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddMpsParkingWorkflows : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ExpiryReminderFailureCount",
                table: "parking_contracts",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "ExpiryReminderLastAttemptAt",
                table: "parking_contracts",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExpiryReminderLastError",
                table: "parking_contracts",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ExpiryReminderSentAt",
                table: "parking_contracts",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ExpiryReminderSentForEndDate",
                table: "parking_contracts",
                type: "date",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "parking_refunds",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ParkingContractId = table.Column<int>(type: "int", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    CardReturnedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RefundedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RefundedBy = table.Column<int>(type: "int", nullable: false),
                    CardReturnNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RefundNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_parking_refunds", x => x.Id);
                    table.ForeignKey(
                        name: "FK_parking_refunds_parking_contracts_ParkingContractId",
                        column: x => x.ParkingContractId,
                        principalTable: "parking_contracts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_parking_refunds_users_RefundedBy",
                        column: x => x.RefundedBy,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "parking_renewal_policies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MaxRenewalMonths = table.Column<int>(type: "int", nullable: false),
                    MonthEndRule = table.Column<int>(type: "int", nullable: false),
                    DefaultMonthlyFee = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    IsApproved = table.Column<bool>(type: "bit", nullable: false),
                    ApprovalReference = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ApprovedBy = table.Column<int>(type: "int", nullable: true),
                    ApprovedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UpdatedBy = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_parking_renewal_policies", x => x.Id);
                    table.ForeignKey(
                        name: "FK_parking_renewal_policies_users_ApprovedBy",
                        column: x => x.ApprovedBy,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "parking_renewal_requests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ParkingContractId = table.Column<int>(type: "int", nullable: false),
                    Months = table.Column<int>(type: "int", nullable: false),
                    ExpectedAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    SePayCode = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    PaidAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    PaymentTransactionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    PreviousEndDate = table.Column<DateOnly>(type: "date", nullable: true),
                    NewEndDate = table.Column<DateOnly>(type: "date", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_parking_renewal_requests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_parking_renewal_requests_parking_contracts_ParkingContractId",
                        column: x => x.ParkingContractId,
                        principalTable: "parking_contracts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_parking_renewal_requests_payment_transactions_PaymentTransactionId",
                        column: x => x.PaymentTransactionId,
                        principalTable: "payment_transactions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "vehicle_change_requests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VehicleId = table.Column<int>(type: "int", nullable: false),
                    StudentMssv = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    RequestType = table.Column<int>(type: "int", nullable: false),
                    PreviousLicensePlate = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    ProposedLicensePlate = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ProposedVehicleType = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    RegistrationImageUrl = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    StorageKey = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    MediaType = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    SubmittedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ReviewedBy = table.Column<int>(type: "int", nullable: true),
                    ReviewedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ReviewNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_vehicle_change_requests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_vehicle_change_requests_users_ReviewedBy",
                        column: x => x.ReviewedBy,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_vehicle_change_requests_vehicles_VehicleId",
                        column: x => x.VehicleId,
                        principalTable: "vehicles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_parking_contracts_Status_EndDate",
                table: "parking_contracts",
                columns: new[] { "Status", "EndDate" });

            migrationBuilder.CreateIndex(
                name: "IX_parking_refunds_ParkingContractId",
                table: "parking_refunds",
                column: "ParkingContractId");

            migrationBuilder.CreateIndex(
                name: "IX_parking_refunds_RefundedBy",
                table: "parking_refunds",
                column: "RefundedBy");

            migrationBuilder.CreateIndex(
                name: "IX_parking_renewal_policies_ApprovedBy",
                table: "parking_renewal_policies",
                column: "ApprovedBy");

            migrationBuilder.CreateIndex(
                name: "IX_parking_renewal_policies_IsApproved_UpdatedAt",
                table: "parking_renewal_policies",
                columns: new[] { "IsApproved", "UpdatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_parking_renewal_requests_ParkingContractId_Status",
                table: "parking_renewal_requests",
                columns: new[] { "ParkingContractId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_parking_renewal_requests_PaymentTransactionId",
                table: "parking_renewal_requests",
                column: "PaymentTransactionId");

            migrationBuilder.CreateIndex(
                name: "IX_parking_renewal_requests_SePayCode_Status",
                table: "parking_renewal_requests",
                columns: new[] { "SePayCode", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_vehicle_change_requests_ReviewedBy",
                table: "vehicle_change_requests",
                column: "ReviewedBy");

            migrationBuilder.CreateIndex(
                name: "IX_vehicle_change_requests_Status_SubmittedAt",
                table: "vehicle_change_requests",
                columns: new[] { "Status", "SubmittedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_vehicle_change_requests_StudentMssv",
                table: "vehicle_change_requests",
                column: "StudentMssv");

            migrationBuilder.CreateIndex(
                name: "IX_vehicle_change_requests_VehicleId_Status",
                table: "vehicle_change_requests",
                columns: new[] { "VehicleId", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "parking_refunds");

            migrationBuilder.DropTable(
                name: "parking_renewal_policies");

            migrationBuilder.DropTable(
                name: "parking_renewal_requests");

            migrationBuilder.DropTable(
                name: "vehicle_change_requests");

            migrationBuilder.DropIndex(
                name: "IX_parking_contracts_Status_EndDate",
                table: "parking_contracts");

            migrationBuilder.DropColumn(
                name: "ExpiryReminderFailureCount",
                table: "parking_contracts");

            migrationBuilder.DropColumn(
                name: "ExpiryReminderLastAttemptAt",
                table: "parking_contracts");

            migrationBuilder.DropColumn(
                name: "ExpiryReminderLastError",
                table: "parking_contracts");

            migrationBuilder.DropColumn(
                name: "ExpiryReminderSentAt",
                table: "parking_contracts");

            migrationBuilder.DropColumn(
                name: "ExpiryReminderSentForEndDate",
                table: "parking_contracts");
        }
    }
}
