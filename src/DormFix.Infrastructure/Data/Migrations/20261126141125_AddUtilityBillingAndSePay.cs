using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DormFix.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddUtilityBillingAndSePay : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "payment_exceptions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReferenceCode = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    SePayTransactionId = table.Column<long>(type: "bigint", nullable: true),
                    Gateway = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    AccountNumber = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Content = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    ReceivedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    AssignedRole = table.Column<int>(type: "int", nullable: false),
                    ResolvedBy = table.Column<int>(type: "int", nullable: true),
                    ResolvedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ResolutionNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_payment_exceptions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_payment_exceptions_users_ResolvedBy",
                        column: x => x.ResolvedBy,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "payment_transactions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReferenceCode = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    SePayTransactionId = table.Column<long>(type: "bigint", nullable: false),
                    Gateway = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    AccountNumber = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Content = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    TransactionType = table.Column<int>(type: "int", nullable: false),
                    RelatedId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    TransactionDateUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_payment_transactions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "utility_meter_records",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RoomId = table.Column<int>(type: "int", nullable: false),
                    PeriodMonth = table.Column<int>(type: "int", nullable: false),
                    PeriodYear = table.Column<int>(type: "int", nullable: false),
                    ElectricOldIndex = table.Column<int>(type: "int", nullable: false),
                    ElectricNewIndex = table.Column<int>(type: "int", nullable: false),
                    WaterOldIndex = table.Column<int>(type: "int", nullable: false),
                    WaterNewIndex = table.Column<int>(type: "int", nullable: false),
                    ElectricMeterCode = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    WaterMeterCode = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    RecordedBy = table.Column<int>(type: "int", nullable: false),
                    RecordedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_utility_meter_records", x => x.Id);
                    table.ForeignKey(
                        name: "FK_utility_meter_records_rooms_RoomId",
                        column: x => x.RoomId,
                        principalTable: "rooms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_utility_meter_records_users_RecordedBy",
                        column: x => x.RecordedBy,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "utility_tariffs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PricingModel = table.Column<int>(type: "int", nullable: false),
                    TaxPolicy = table.Column<int>(type: "int", nullable: false),
                    VatRatePercent = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: false),
                    ElectricRate = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    WaterRate = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    TierScheduleJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    EffectiveFrom = table.Column<DateOnly>(type: "date", nullable: false),
                    EffectiveTo = table.Column<DateOnly>(type: "date", nullable: true),
                    IsApproved = table.Column<bool>(type: "bit", nullable: false),
                    ApprovalReference = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ApprovedBy = table.Column<int>(type: "int", nullable: true),
                    ApprovedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedBy = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_utility_tariffs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_utility_tariffs_users_ApprovedBy",
                        column: x => x.ApprovedBy,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "meter_reading_adjustments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UtilityMeterRecordId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PreviousElectricNewIndex = table.Column<int>(type: "int", nullable: true),
                    NewElectricIndex = table.Column<int>(type: "int", nullable: true),
                    PreviousWaterNewIndex = table.Column<int>(type: "int", nullable: true),
                    NewWaterIndex = table.Column<int>(type: "int", nullable: true),
                    PreviousElectricMeterCode = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    NewElectricMeterCode = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    PreviousWaterMeterCode = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    NewWaterMeterCode = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    AdjustedBy = table.Column<int>(type: "int", nullable: false),
                    AdjustedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_meter_reading_adjustments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_meter_reading_adjustments_users_AdjustedBy",
                        column: x => x.AdjustedBy,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_meter_reading_adjustments_utility_meter_records_UtilityMeterRecordId",
                        column: x => x.UtilityMeterRecordId,
                        principalTable: "utility_meter_records",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "room_utility_bills",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RoomId = table.Column<int>(type: "int", nullable: false),
                    UtilityMeterRecordId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PeriodMonth = table.Column<int>(type: "int", nullable: false),
                    PeriodYear = table.Column<int>(type: "int", nullable: false),
                    ElectricConsumption = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    WaterConsumption = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    ElectricAmount = table.Column<decimal>(type: "decimal(18,0)", precision: 18, scale: 0, nullable: false),
                    WaterAmount = table.Column<decimal>(type: "decimal(18,0)", precision: 18, scale: 0, nullable: false),
                    TotalAmount = table.Column<decimal>(type: "decimal(18,0)", precision: 18, scale: 0, nullable: false),
                    TariffBreakdownJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    SePayCode = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    DueDate = table.Column<DateOnly>(type: "date", nullable: false),
                    PaidAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    PaidByStudentMssv = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    PaidByStudentName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    PaymentTransactionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_room_utility_bills", x => x.Id);
                    table.ForeignKey(
                        name: "FK_room_utility_bills_payment_transactions_PaymentTransactionId",
                        column: x => x.PaymentTransactionId,
                        principalTable: "payment_transactions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_room_utility_bills_rooms_RoomId",
                        column: x => x.RoomId,
                        principalTable: "rooms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_room_utility_bills_utility_meter_records_UtilityMeterRecordId",
                        column: x => x.UtilityMeterRecordId,
                        principalTable: "utility_meter_records",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_meter_reading_adjustments_AdjustedBy",
                table: "meter_reading_adjustments",
                column: "AdjustedBy");

            migrationBuilder.CreateIndex(
                name: "IX_meter_reading_adjustments_UtilityMeterRecordId",
                table: "meter_reading_adjustments",
                column: "UtilityMeterRecordId");

            migrationBuilder.CreateIndex(
                name: "IX_payment_exceptions_AssignedRole_Status",
                table: "payment_exceptions",
                columns: new[] { "AssignedRole", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_payment_exceptions_ReferenceCode",
                table: "payment_exceptions",
                column: "ReferenceCode",
                unique: true,
                filter: "[ReferenceCode] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_payment_exceptions_ResolvedBy",
                table: "payment_exceptions",
                column: "ResolvedBy");

            migrationBuilder.CreateIndex(
                name: "IX_payment_exceptions_SePayTransactionId",
                table: "payment_exceptions",
                column: "SePayTransactionId",
                unique: true,
                filter: "[SePayTransactionId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_payment_transactions_ReferenceCode",
                table: "payment_transactions",
                column: "ReferenceCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_payment_transactions_SePayTransactionId",
                table: "payment_transactions",
                column: "SePayTransactionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_room_utility_bills_PaymentTransactionId",
                table: "room_utility_bills",
                column: "PaymentTransactionId");

            migrationBuilder.CreateIndex(
                name: "IX_room_utility_bills_RoomId_PeriodYear_PeriodMonth",
                table: "room_utility_bills",
                columns: new[] { "RoomId", "PeriodYear", "PeriodMonth" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_room_utility_bills_SePayCode_Status",
                table: "room_utility_bills",
                columns: new[] { "SePayCode", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_room_utility_bills_UtilityMeterRecordId",
                table: "room_utility_bills",
                column: "UtilityMeterRecordId");

            migrationBuilder.CreateIndex(
                name: "IX_utility_meter_records_RecordedBy",
                table: "utility_meter_records",
                column: "RecordedBy");

            migrationBuilder.CreateIndex(
                name: "IX_utility_meter_records_RoomId_PeriodYear_PeriodMonth",
                table: "utility_meter_records",
                columns: new[] { "RoomId", "PeriodYear", "PeriodMonth" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_utility_tariffs_ApprovedBy",
                table: "utility_tariffs",
                column: "ApprovedBy");

            migrationBuilder.CreateIndex(
                name: "IX_utility_tariffs_IsApproved_EffectiveFrom_EffectiveTo",
                table: "utility_tariffs",
                columns: new[] { "IsApproved", "EffectiveFrom", "EffectiveTo" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "meter_reading_adjustments");

            migrationBuilder.DropTable(
                name: "payment_exceptions");

            migrationBuilder.DropTable(
                name: "room_utility_bills");

            migrationBuilder.DropTable(
                name: "utility_tariffs");

            migrationBuilder.DropTable(
                name: "payment_transactions");

            migrationBuilder.DropTable(
                name: "utility_meter_records");
        }
    }
}
