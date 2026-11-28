using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Horizon.Entities.Migrations.Games
{
    /// <inheritdoc />
    public partial class AddGmCommandAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Game_HunduShijie_GmCommandAudit",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false, comment: "记录ID")
                        .Annotation("SqlServer:Identity", "1, 1"),
                    operation_id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, comment: "操作ID"),
                    passport_id = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false, comment: "通行证ID"),
                    character_id = table.Column<long>(type: "bigint", nullable: false, comment: "发起角色ID"),
                    command = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, comment: "指令名"),
                    arguments = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false, comment: "指令参数JSON"),
                    result = table.Column<int>(type: "int", nullable: false, comment: "结果 1成功 2鉴权拒绝 3安全策略吞没 4执行失败"),
                    risk_level = table.Column<int>(type: "int", nullable: false, comment: "风险等级 0无 1可疑 2危险"),
                    detail = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false, comment: "说明"),
                    ip_address = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, comment: "客户端IP"),
                    create_time = table.Column<DateTime>(type: "datetime2", nullable: false, comment: "执行时刻UTC"),
                    IsValid = table.Column<bool>(type: "bit", nullable: false),
                    GameId = table.Column<int>(type: "int", nullable: false),
                    AreaId = table.Column<int>(type: "int", nullable: false),
                    ServerId = table.Column<int>(type: "int", nullable: false),
                    GameUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Game_HunduShijie_GmCommandAudit", x => x.id);
                },
                comment: "GM指令执行审计表");

            migrationBuilder.CreateTable(
                name: "Game_HunduShijie_GmSecurityViolation",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false, comment: "记录ID")
                        .Annotation("SqlServer:Identity", "1, 1"),
                    passport_id = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false, comment: "通行证ID"),
                    character_id = table.Column<long>(type: "bigint", nullable: false, comment: "发起角色ID"),
                    violation_type = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, comment: "违规类型"),
                    command = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, comment: "尝试的指令名"),
                    key_info = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false, comment: "关键信息"),
                    triggered_revoke = table.Column<bool>(type: "bit", nullable: false, comment: "是否触发熔断"),
                    create_time = table.Column<DateTime>(type: "datetime2", nullable: false, comment: "违规时刻UTC"),
                    IsValid = table.Column<bool>(type: "bit", nullable: false),
                    GameId = table.Column<int>(type: "int", nullable: false),
                    AreaId = table.Column<int>(type: "int", nullable: false),
                    ServerId = table.Column<int>(type: "int", nullable: false),
                    GameUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Game_HunduShijie_GmSecurityViolation", x => x.id);
                },
                comment: "GM安全策略违规记录表");

            migrationBuilder.CreateIndex(
                name: "IX_GmCommandAudit_OperationId",
                table: "Game_HunduShijie_GmCommandAudit",
                column: "operation_id");

            migrationBuilder.CreateIndex(
                name: "IX_GmCommandAudit_Passport_Time",
                table: "Game_HunduShijie_GmCommandAudit",
                columns: new[] { "passport_id", "create_time" });

            migrationBuilder.CreateIndex(
                name: "IX_GmCommandAudit_Time",
                table: "Game_HunduShijie_GmCommandAudit",
                column: "create_time");

            migrationBuilder.CreateIndex(
                name: "IX_GmViolation_Passport_Time",
                table: "Game_HunduShijie_GmSecurityViolation",
                columns: new[] { "passport_id", "create_time" });

            migrationBuilder.CreateIndex(
                name: "IX_GmViolation_Time",
                table: "Game_HunduShijie_GmSecurityViolation",
                column: "create_time");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Game_HunduShijie_GmCommandAudit");

            migrationBuilder.DropTable(
                name: "Game_HunduShijie_GmSecurityViolation");
        }
    }
}
