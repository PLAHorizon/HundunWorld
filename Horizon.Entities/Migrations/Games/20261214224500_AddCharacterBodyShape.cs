using Horizon.Entities;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Horizon.Entities.Migrations.Games
{
    // 体型档位落库：男女各两档（0=甲 / 1=乙），此前只存在客户端本机 bodyshape.json。
    // 纯加列，默认 0（原行为=默认甲档），存量角色不受影响。
    [DbContext(typeof(GameEntityContextDes))]
    [Migration("20261214224500_AddCharacterBodyShape")]
    public partial class AddCharacterBodyShape : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "body_shape",
                table: "Game_HunduShijie_Character",
                type: "int",
                nullable: false,
                defaultValue: 0,
                comment: "体型档位（该性别内第几档，0=甲 1=乙）");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "body_shape",
                table: "Game_HunduShijie_Character");
        }
    }
}
