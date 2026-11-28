using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Horizon.Entities.Migrations.BasicEntity
{
    /// <inheritdoc />
    public partial class AddPassportGmFlags : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Basic_Sys_Organization_Basic_Sys_Organization_ParentId",
                table: "Basic_Sys_Organization");

            migrationBuilder.DropForeignKey(
                name: "FK_Basic_Sys_OrganizationCategory_Basic_Sys_OrganizationCategory_ParentId",
                table: "Basic_Sys_OrganizationCategory");

            migrationBuilder.DropForeignKey(
                name: "FK_Basic_Sys_Region_Basic_Sys_Region_ParentId",
                table: "Basic_Sys_Region");

            migrationBuilder.AddColumn<int>(
                name: "GmLevel",
                table: "Basic_Sys_Passport",
                type: "int",
                nullable: false,
                defaultValue: 0,
                comment: "GM等级");

            migrationBuilder.AddColumn<DateTime>(
                name: "GmRevokedAt",
                table: "Basic_Sys_Passport",
                type: "datetime2",
                nullable: true,
                comment: "GM权限熔断时刻UTC");

            migrationBuilder.AddColumn<string>(
                name: "GmRevokedReason",
                table: "Basic_Sys_Passport",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "",
                comment: "GM权限撤销原因");

            migrationBuilder.AddColumn<bool>(
                name: "IsGm",
                table: "Basic_Sys_Passport",
                type: "bit",
                nullable: false,
                defaultValue: false,
                comment: "游戏内GM指令权限标记");

            migrationBuilder.AddForeignKey(
                name: "FK_Basic_Sys_Organization_Basic_Sys_Organization_ParentId",
                table: "Basic_Sys_Organization",
                column: "ParentId",
                principalTable: "Basic_Sys_Organization",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_Basic_Sys_OrganizationCategory_Basic_Sys_OrganizationCategory_ParentId",
                table: "Basic_Sys_OrganizationCategory",
                column: "ParentId",
                principalTable: "Basic_Sys_OrganizationCategory",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_Basic_Sys_Region_Basic_Sys_Region_ParentId",
                table: "Basic_Sys_Region",
                column: "ParentId",
                principalTable: "Basic_Sys_Region",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Basic_Sys_Organization_Basic_Sys_Organization_ParentId",
                table: "Basic_Sys_Organization");

            migrationBuilder.DropForeignKey(
                name: "FK_Basic_Sys_OrganizationCategory_Basic_Sys_OrganizationCategory_ParentId",
                table: "Basic_Sys_OrganizationCategory");

            migrationBuilder.DropForeignKey(
                name: "FK_Basic_Sys_Region_Basic_Sys_Region_ParentId",
                table: "Basic_Sys_Region");

            migrationBuilder.DropColumn(
                name: "GmLevel",
                table: "Basic_Sys_Passport");

            migrationBuilder.DropColumn(
                name: "GmRevokedAt",
                table: "Basic_Sys_Passport");

            migrationBuilder.DropColumn(
                name: "GmRevokedReason",
                table: "Basic_Sys_Passport");

            migrationBuilder.DropColumn(
                name: "IsGm",
                table: "Basic_Sys_Passport");

            migrationBuilder.AddForeignKey(
                name: "FK_Basic_Sys_Organization_Basic_Sys_Organization_ParentId",
                table: "Basic_Sys_Organization",
                column: "ParentId",
                principalTable: "Basic_Sys_Organization",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Basic_Sys_OrganizationCategory_Basic_Sys_OrganizationCategory_ParentId",
                table: "Basic_Sys_OrganizationCategory",
                column: "ParentId",
                principalTable: "Basic_Sys_OrganizationCategory",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Basic_Sys_Region_Basic_Sys_Region_ParentId",
                table: "Basic_Sys_Region",
                column: "ParentId",
                principalTable: "Basic_Sys_Region",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
