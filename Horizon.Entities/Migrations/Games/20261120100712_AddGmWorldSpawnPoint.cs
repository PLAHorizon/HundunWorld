using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Horizon.Entities.Migrations.Games
{
    /// <inheritdoc />
    public partial class AddGmWorldSpawnPoint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Game_HunduShijie_GmWorldSpawnPoint",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false, comment: "记录ID")
                        .Annotation("SqlServer:Identity", "1, 1"),
                    spawn_point_id = table.Column<int>(type: "int", nullable: false, comment: "运行期刷怪点ID(负)"),
                    shard_id = table.Column<long>(type: "bigint", nullable: false, comment: "所属分片ID"),
                    kind = table.Column<int>(type: "int", nullable: false, comment: "类别1怪物2NPC"),
                    template_id = table.Column<int>(type: "int", nullable: false, comment: "模板ID"),
                    level = table.Column<int>(type: "int", nullable: false, comment: "等级覆盖0为模板基准"),
                    max_alive = table.Column<int>(type: "int", nullable: false, comment: "最大存活数量"),
                    wander_radius_m = table.Column<double>(type: "float", nullable: false, comment: "活动半径米"),
                    x = table.Column<double>(type: "float", nullable: false),
                    y = table.Column<double>(type: "float", nullable: false),
                    z = table.Column<double>(type: "float", nullable: false),
                    owner_character_id = table.Column<long>(type: "bigint", nullable: false, comment: "创建者角色ID"),
                    enabled = table.Column<bool>(type: "bit", nullable: false, comment: "是否启用"),
                    create_time = table.Column<DateTime>(type: "datetime2", nullable: false, comment: "创建时刻UTC"),
                    IsValid = table.Column<bool>(type: "bit", nullable: false),
                    GameId = table.Column<int>(type: "int", nullable: false),
                    AreaId = table.Column<int>(type: "int", nullable: false),
                    ServerId = table.Column<int>(type: "int", nullable: false),
                    GameUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Game_HunduShijie_GmWorldSpawnPoint", x => x.id);
                },
                comment: "GM常驻刷怪点覆盖层");

            migrationBuilder.CreateIndex(
                name: "IX_GmWorldSpawnPoint_ShardId",
                table: "Game_HunduShijie_GmWorldSpawnPoint",
                column: "shard_id");

            migrationBuilder.CreateIndex(
                name: "IX_GmWorldSpawnPoint_SpawnPointId",
                table: "Game_HunduShijie_GmWorldSpawnPoint",
                column: "spawn_point_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Game_HunduShijie_GmWorldSpawnPoint");
        }
    }
}
