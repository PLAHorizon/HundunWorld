using Horizon.Entities;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Horizon.Entities.Migrations.Games
{
    // 这两个特性不能省：手写迁移若不带 [DbContext]/[Migration]，EF 既不会把它列入迁移清单，
    // database update 也会直接跳过，表现为“模型有列、数据库没列”。
    [DbContext(typeof(GameEntityContextDes))]
    [Migration("20261127130000_AddUserGameSettings")]
    public partial class AddUserGameSettings : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "game_settings",
                table: "Game_HunduShijie_User",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "[]",
                comment: "账号级游戏设置（JSON 字符串）");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "game_settings",
                table: "Game_HunduShijie_User");
        }
    }
}
