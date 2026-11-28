using Horizon.Entities;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Horizon.Entities.Migrations.Games
{
    /// <inheritdoc />
    [DbContext(typeof(GameEntityContextDes))]
    [Migration("20261127090000_AddAlchemyRecipeKind")]
    public partial class AddAlchemyRecipeKind : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte>(
                name: "craft_kind",
                table: "Game_HunduShijie_NpcCraftRecipe",
                type: "tinyint",
                nullable: false,
                defaultValue: (byte)0,
                comment: "制作类别 0锻造 1炼丹");

            migrationBuilder.AddColumn<string>(
                name: "alchemy_metadata_json",
                table: "Game_HunduShijie_NpcCraftRecipe",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "",
                comment: "炼丹元数据 JSON");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "alchemy_metadata_json",
                table: "Game_HunduShijie_NpcCraftRecipe");

            migrationBuilder.DropColumn(
                name: "craft_kind",
                table: "Game_HunduShijie_NpcCraftRecipe");
        }
    }
}
