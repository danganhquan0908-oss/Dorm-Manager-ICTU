using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DormFix.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddParkingCheckoutReconciliation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CardChipReturnNote",
                table: "parking_contracts",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "CardChipReturned",
                table: "parking_contracts",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CardChipReturnedAt",
                table: "parking_contracts",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CardChipReturnedBy",
                table: "parking_contracts",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "RefundAmount",
                table: "parking_contracts",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RefundNote",
                table: "parking_contracts",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RefundedAt",
                table: "parking_contracts",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RefundedBy",
                table: "parking_contracts",
                type: "int",
                nullable: true);

            migrationBuilder.AlterColumn<byte[]>(
                name: "RowVersion",
                table: "incident_reports",
                type: "varbinary(16)",
                maxLength: 16,
                nullable: false,
                oldClrType: typeof(byte[]),
                oldType: "varbinary(max)");

            migrationBuilder.CreateIndex(
                name: "IX_parking_contracts_CardChipReturnedBy",
                table: "parking_contracts",
                column: "CardChipReturnedBy");

            migrationBuilder.CreateIndex(
                name: "IX_parking_contracts_RefundedBy",
                table: "parking_contracts",
                column: "RefundedBy");

            migrationBuilder.AddForeignKey(
                name: "FK_parking_contracts_users_CardChipReturnedBy",
                table: "parking_contracts",
                column: "CardChipReturnedBy",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_parking_contracts_users_RefundedBy",
                table: "parking_contracts",
                column: "RefundedBy",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_parking_contracts_users_CardChipReturnedBy",
                table: "parking_contracts");

            migrationBuilder.DropForeignKey(
                name: "FK_parking_contracts_users_RefundedBy",
                table: "parking_contracts");

            migrationBuilder.DropIndex(
                name: "IX_parking_contracts_CardChipReturnedBy",
                table: "parking_contracts");

            migrationBuilder.DropIndex(
                name: "IX_parking_contracts_RefundedBy",
                table: "parking_contracts");

            migrationBuilder.DropColumn(
                name: "CardChipReturnNote",
                table: "parking_contracts");

            migrationBuilder.DropColumn(
                name: "CardChipReturned",
                table: "parking_contracts");

            migrationBuilder.DropColumn(
                name: "CardChipReturnedAt",
                table: "parking_contracts");

            migrationBuilder.DropColumn(
                name: "CardChipReturnedBy",
                table: "parking_contracts");

            migrationBuilder.DropColumn(
                name: "RefundAmount",
                table: "parking_contracts");

            migrationBuilder.DropColumn(
                name: "RefundNote",
                table: "parking_contracts");

            migrationBuilder.DropColumn(
                name: "RefundedAt",
                table: "parking_contracts");

            migrationBuilder.DropColumn(
                name: "RefundedBy",
                table: "parking_contracts");

            migrationBuilder.AlterColumn<byte[]>(
                name: "RowVersion",
                table: "incident_reports",
                type: "varbinary(max)",
                nullable: false,
                oldClrType: typeof(byte[]),
                oldType: "varbinary(16)",
                oldMaxLength: 16);
        }
    }
}
