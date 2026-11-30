using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DormFix.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddOperationalNotices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "operational_notices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Content = table.Column<string>(type: "nvarchar(max)", maxLength: 10000, nullable: false),
                    Priority = table.Column<int>(type: "int", nullable: false),
                    TargetScope = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    CreatedBy = table.Column<int>(type: "int", nullable: false),
                    Category = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    ExpectedEndAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    WaterRestoredAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    EditedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Version = table.Column<int>(type: "int", nullable: false, defaultValue: 1)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_operational_notices", x => x.Id);
                    table.CheckConstraint("CK_operational_notices_target_scope", "[TargetScope] IN (1, 2, 3)");
                    table.ForeignKey(
                        name: "FK_operational_notices_users_CreatedBy",
                        column: x => x.CreatedBy,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "notice_targets",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    OperationalNoticeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BuildingId = table.Column<int>(type: "int", nullable: true),
                    RoomId = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_notice_targets", x => x.Id);
                    table.CheckConstraint("CK_notice_targets_exclusive_target", "([BuildingId] IS NOT NULL AND [RoomId] IS NULL) OR ([BuildingId] IS NULL AND [RoomId] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_notice_targets_buildings_BuildingId",
                        column: x => x.BuildingId,
                        principalTable: "buildings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_notice_targets_operational_notices_OperationalNoticeId",
                        column: x => x.OperationalNoticeId,
                        principalTable: "operational_notices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_notice_targets_rooms_RoomId",
                        column: x => x.RoomId,
                        principalTable: "rooms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "notice_translations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OperationalNoticeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    NoticeVersion = table.Column<int>(type: "int", nullable: false),
                    Language = table.Column<string>(type: "nvarchar(5)", maxLength: 5, nullable: false),
                    TranslatedTitle = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    TranslatedContent = table.Column<string>(type: "nvarchar(max)", maxLength: 15000, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_notice_translations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_notice_translations_operational_notices_OperationalNoticeId",
                        column: x => x.OperationalNoticeId,
                        principalTable: "operational_notices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_notice_targets_BuildingId",
                table: "notice_targets",
                column: "BuildingId");

            migrationBuilder.CreateIndex(
                name: "IX_notice_targets_OperationalNoticeId_BuildingId",
                table: "notice_targets",
                columns: new[] { "OperationalNoticeId", "BuildingId" },
                unique: true,
                filter: "[BuildingId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_notice_targets_OperationalNoticeId_RoomId",
                table: "notice_targets",
                columns: new[] { "OperationalNoticeId", "RoomId" },
                unique: true,
                filter: "[RoomId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_notice_targets_RoomId",
                table: "notice_targets",
                column: "RoomId");

            migrationBuilder.CreateIndex(
                name: "IX_notice_translations_OperationalNoticeId_NoticeVersion_Language",
                table: "notice_translations",
                columns: new[] { "OperationalNoticeId", "NoticeVersion", "Language" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_operational_notices_Category_IsActive_ExpectedEndAt",
                table: "operational_notices",
                columns: new[] { "Category", "IsActive", "ExpectedEndAt" });

            migrationBuilder.CreateIndex(
                name: "IX_operational_notices_CreatedBy",
                table: "operational_notices",
                column: "CreatedBy");

            migrationBuilder.CreateIndex(
                name: "IX_operational_notices_IsActive_Priority_CreatedAt",
                table: "operational_notices",
                columns: new[] { "IsActive", "Priority", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "notice_targets");

            migrationBuilder.DropTable(
                name: "notice_translations");

            migrationBuilder.DropTable(
                name: "operational_notices");
        }
    }
}
