using Horizon.Entities;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System;

#nullable disable

namespace Horizon.Entities.Migrations.Games
{
    [DbContext(typeof(GameEntityContextDes))]
    [Migration("20261127120000_AddMountCatalogAndRoster")]
    public partial class AddMountCatalogAndRoster : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Game_HunduShijie_MountTemplate",
                columns: table => new
                {
                    template_id = table.Column<int>(type: "int", nullable: false),
                    name = table.Column<string>(type: "nvarchar(64)", nullable: false),
                    grade = table.Column<string>(type: "nvarchar(32)", nullable: false),
                    category = table.Column<string>(type: "nvarchar(32)", nullable: false),
                    level = table.Column<int>(type: "int", nullable: false),
                    max_level = table.Column<int>(type: "int", nullable: false),
                    speed_bonus_bps = table.Column<int>(type: "int", nullable: false),
                    health_bonus_bps = table.Column<int>(type: "int", nullable: false),
                    evasion_bonus = table.Column<int>(type: "int", nullable: false),
                    can_fly = table.Column<bool>(type: "bit", nullable: false),
                    starter_grant = table.Column<bool>(type: "bit", nullable: false),
                    sort_order = table.Column<int>(type: "int", nullable: false),
                    model_key = table.Column<string>(type: "nvarchar(64)", nullable: false),
                    lore = table.Column<string>(type: "nvarchar(512)", nullable: false),
                    acquisition = table.Column<string>(type: "nvarchar(256)", nullable: false),
                    skill_name = table.Column<string>(type: "nvarchar(64)", nullable: false),
                    skill_description = table.Column<string>(type: "nvarchar(512)", nullable: false),
                    appearances_json = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    enabled = table.Column<bool>(type: "bit", nullable: false),
                    IsValid = table.Column<bool>(type: "bit", nullable: false),
                    GameId = table.Column<int>(type: "int", nullable: false),
                    AreaId = table.Column<int>(type: "int", nullable: false),
                    ServerId = table.Column<int>(type: "int", nullable: false),
                    GameUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table => table.PrimaryKey("PK_Game_HunduShijie_MountTemplate", x => x.template_id));

            migrationBuilder.CreateTable(
                name: "Game_HunduShijie_MountRoster",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false),
                    owner_character_id = table.Column<long>(type: "bigint", nullable: false),
                    owned_template_ids_csv = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    active_template_id = table.Column<int>(type: "int", nullable: false),
                    selected_appearances_json = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    revision = table.Column<int>(type: "int", nullable: false),
                    IsValid = table.Column<bool>(type: "bit", nullable: false),
                    GameId = table.Column<int>(type: "int", nullable: false),
                    AreaId = table.Column<int>(type: "int", nullable: false),
                    ServerId = table.Column<int>(type: "int", nullable: false),
                    GameUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                },
                constraints: table => table.PrimaryKey("PK_Game_HunduShijie_MountRoster", x => x.id));

            migrationBuilder.Sql(
                "CREATE UNIQUE INDEX [IX_Game_HunduShijie_MountRoster_owner_character_id] " +
                "ON [Game_HunduShijie_MountRoster] ([owner_character_id]);");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "Game_HunduShijie_MountRoster");
            migrationBuilder.DropTable(name: "Game_HunduShijie_MountTemplate");
        }
    }
}
