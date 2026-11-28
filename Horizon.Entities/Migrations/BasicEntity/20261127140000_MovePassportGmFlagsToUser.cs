using System;
using Horizon.Entities;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Horizon.Entities.Migrations.BasicEntity
{
    // 手写迁移必须带 [DbContext]/[Migration]，否则 EF 既不会把它列入迁移清单，
    // database update 也会直接跳过，表现为"模型有列、数据库没列"。
    /// <summary>
    /// 把游戏内 GM 标记从通行证表搬到通用用户表。
    /// <para>
    /// 设计口径：<c>Basic_Sys_Passport</c> 只做认证凭据，不再承载游戏业务字段。
    /// GM 授权/等级/熔断留痕随 <see cref="Horizon.Model.UserModel{T}"/> 落到 <c>Basic_Sys_User</c>。
    /// 身份主体仍是通行证——按 PassportId 关联，授予/撤销时同步该通行证下的全部用户行。
    /// </para>
    /// </summary>
    [DbContext(typeof(BasicEntityContextDes))]
    [Migration("20261127140000_MovePassportGmFlagsToUser")]
    public partial class MovePassportGmFlagsToUser : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "GmLevel",
                table: "Basic_Sys_User",
                type: "int",
                nullable: false,
                defaultValue: 0,
                comment: "GM等级");

            migrationBuilder.AddColumn<DateTime>(
                name: "GmRevokedAt",
                table: "Basic_Sys_User",
                type: "datetime2",
                nullable: true,
                comment: "GM权限熔断时刻UTC");

            migrationBuilder.AddColumn<string>(
                name: "GmRevokedReason",
                table: "Basic_Sys_User",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "",
                comment: "GM权限撤销原因");

            migrationBuilder.AddColumn<bool>(
                name: "IsGm",
                table: "Basic_Sys_User",
                type: "bit",
                nullable: false,
                defaultValue: false,
                comment: "游戏内GM指令权限标记");

            // 数据搬迁：同一通行证下的所有用户行都继承该通行证的 GM 状态（通行证主体口径）。
            // 源列用 COL_LENGTH 保护：若旧迁移未在该库应用（例如全新库只跑了本迁移），跳过拷贝而不是报错。
            // 必须用动态 SQL：同批次内刚 AddColumn 的列在编译期不可见（列名无效），EXEC 走延迟编译。
            migrationBuilder.Sql(@"
IF COL_LENGTH('Basic_Sys_Passport', 'IsGm') IS NOT NULL
BEGIN
    EXEC(N'
    UPDATE u
    SET u.IsGm = p.IsGm,
        u.GmLevel = p.GmLevel,
        u.GmRevokedAt = p.GmRevokedAt,
        u.GmRevokedReason = p.GmRevokedReason
    FROM Basic_Sys_User AS u
    INNER JOIN Basic_Sys_Passport AS p ON p.Id = u.PassportId
    WHERE p.IsGm = 1 OR p.GmLevel <> 0 OR p.GmRevokedAt IS NOT NULL;');
END");

            // 旧列自带默认约束（SqlServer 会生成 DF__xxx），必须先解绑再删除，否则 DROP COLUMN 报 5074。
            migrationBuilder.Sql(@"
DECLARE @df sysname, @sql nvarchar(max);
SELECT @df = dc.name
FROM sys.default_constraints dc
JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
WHERE dc.parent_object_id = OBJECT_ID('Basic_Sys_Passport') AND c.name = 'GmLevel';
IF @df IS NOT NULL BEGIN SET @sql = 'ALTER TABLE Basic_Sys_Passport DROP CONSTRAINT ' + QUOTENAME(@df); EXEC(@sql); END

SET @df = NULL;
SELECT @df = dc.name
FROM sys.default_constraints dc
JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
WHERE dc.parent_object_id = OBJECT_ID('Basic_Sys_Passport') AND c.name = 'GmRevokedReason';
IF @df IS NOT NULL BEGIN SET @sql = 'ALTER TABLE Basic_Sys_Passport DROP CONSTRAINT ' + QUOTENAME(@df); EXEC(@sql); END

SET @df = NULL;
SELECT @df = dc.name
FROM sys.default_constraints dc
JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
WHERE dc.parent_object_id = OBJECT_ID('Basic_Sys_Passport') AND c.name = 'IsGm';
IF @df IS NOT NULL BEGIN SET @sql = 'ALTER TABLE Basic_Sys_Passport DROP CONSTRAINT ' + QUOTENAME(@df); EXEC(@sql); END

IF COL_LENGTH('Basic_Sys_Passport', 'GmLevel') IS NOT NULL
    ALTER TABLE Basic_Sys_Passport DROP COLUMN GmLevel;
IF COL_LENGTH('Basic_Sys_Passport', 'GmRevokedAt') IS NOT NULL
    ALTER TABLE Basic_Sys_Passport DROP COLUMN GmRevokedAt;
IF COL_LENGTH('Basic_Sys_Passport', 'GmRevokedReason') IS NOT NULL
    ALTER TABLE Basic_Sys_Passport DROP COLUMN GmRevokedReason;
IF COL_LENGTH('Basic_Sys_Passport', 'IsGm') IS NOT NULL
    ALTER TABLE Basic_Sys_Passport DROP COLUMN IsGm;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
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

            // 回滚：把用户行的 GM 状态聚合回通行证（任一行 IsGm 即视为 GM，等级取最大）。
            // 同样用动态 SQL（本批次刚 AddColumn 的 Passport 列在编译期不可见）。
            migrationBuilder.Sql(@"
IF COL_LENGTH('Basic_Sys_User', 'IsGm') IS NOT NULL
BEGIN
    EXEC(N'
    UPDATE p
    SET p.IsGm = agg.IsGm,
        p.GmLevel = agg.GmLevel,
        p.GmRevokedAt = agg.GmRevokedAt,
        p.GmRevokedReason = agg.GmRevokedReason
    FROM Basic_Sys_Passport AS p
    INNER JOIN (
        SELECT u.PassportId,
               CASE WHEN SUM(CASE WHEN u.IsGm = 1 THEN 1 ELSE 0 END) > 0 THEN 1 ELSE 0 END AS IsGm,
               MAX(u.GmLevel) AS GmLevel,
               MAX(u.GmRevokedAt) AS GmRevokedAt,
               MAX(u.GmRevokedReason) AS GmRevokedReason
        FROM Basic_Sys_User AS u
        GROUP BY u.PassportId
    ) AS agg ON agg.PassportId = p.Id
    WHERE agg.IsGm = 1 OR agg.GmLevel <> 0 OR agg.GmRevokedAt IS NOT NULL;');
END");

            // 回滚同样要先解绑默认约束再删列。
            migrationBuilder.Sql(@"
DECLARE @df sysname, @sql nvarchar(max);
SELECT @df = dc.name
FROM sys.default_constraints dc
JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
WHERE dc.parent_object_id = OBJECT_ID('Basic_Sys_User') AND c.name = 'GmLevel';
IF @df IS NOT NULL BEGIN SET @sql = 'ALTER TABLE Basic_Sys_User DROP CONSTRAINT ' + QUOTENAME(@df); EXEC(@sql); END

SET @df = NULL;
SELECT @df = dc.name
FROM sys.default_constraints dc
JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
WHERE dc.parent_object_id = OBJECT_ID('Basic_Sys_User') AND c.name = 'GmRevokedReason';
IF @df IS NOT NULL BEGIN SET @sql = 'ALTER TABLE Basic_Sys_User DROP CONSTRAINT ' + QUOTENAME(@df); EXEC(@sql); END

SET @df = NULL;
SELECT @df = dc.name
FROM sys.default_constraints dc
JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
WHERE dc.parent_object_id = OBJECT_ID('Basic_Sys_User') AND c.name = 'IsGm';
IF @df IS NOT NULL BEGIN SET @sql = 'ALTER TABLE Basic_Sys_User DROP CONSTRAINT ' + QUOTENAME(@df); EXEC(@sql); END

IF COL_LENGTH('Basic_Sys_User', 'GmLevel') IS NOT NULL
    ALTER TABLE Basic_Sys_User DROP COLUMN GmLevel;
IF COL_LENGTH('Basic_Sys_User', 'GmRevokedAt') IS NOT NULL
    ALTER TABLE Basic_Sys_User DROP COLUMN GmRevokedAt;
IF COL_LENGTH('Basic_Sys_User', 'GmRevokedReason') IS NOT NULL
    ALTER TABLE Basic_Sys_User DROP COLUMN GmRevokedReason;
IF COL_LENGTH('Basic_Sys_User', 'IsGm') IS NOT NULL
    ALTER TABLE Basic_Sys_User DROP COLUMN IsGm;");
        }
    }
}
