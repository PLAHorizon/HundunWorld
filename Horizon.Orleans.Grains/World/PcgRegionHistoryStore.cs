using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace Horizon.Orleans.Grains.World;

/// <summary>
/// 区域文档的历史版本（SQL <c>pcg_region_revision</c>）：每次受理写一条，每区保留最近若干版。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么不进 Grain 状态</b>：Grain 状态是"当前这一版"，每区一份 JSON 已经够大；
/// 历史是"运营后悔药"，读少写多，放进 Redis 会挤占热数据。
/// </para>
/// <para>
/// <b>所有失败都不抛给提交路径</b>：历史写失败只记日志。文档已经受理、玩家已经收到新地形，
/// 因为"历史表写不进去"而回滚一次提交，比丢一条历史更糟。
/// </para>
/// <para>
/// 连接串为空时不注册这个服务，Grain 侧拿到 <c>null</c>，回滚接口返回"未配置"。
/// </para>
/// </remarks>
public sealed class PcgRegionHistoryStore
{
    /// <summary>每个区域保留的版本数（超出按最旧淘汰）。</summary>
    public const int KeepPerRegion = 50;

    private readonly string _connectionString;
    private readonly ILogger<PcgRegionHistoryStore>? _logger;
    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private volatile bool _schemaReady;

    public PcgRegionHistoryStore(string connectionString, ILogger<PcgRegionHistoryStore>? logger = null)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("历史库连接串为空。", nameof(connectionString));

        _connectionString = connectionString;
        _logger = logger;
    }

    /// <summary>一条历史版本。</summary>
    public sealed class Entry
    {
        public long RegionId { get; set; }
        public int Revision { get; set; }
        public string ContentHash { get; set; } = string.Empty;
        public string BaseHash { get; set; } = string.Empty;
        public string Document { get; set; } = string.Empty;
        public long OperatorCharacterId { get; set; }
        public string Note { get; set; } = string.Empty;

        /// <summary>文档字节数（审计用；旧行迁移后为 0，不代表空文档）。</summary>
        public int DocumentBytes { get; set; }

        /// <summary>受理时间（UTC；读取时回填，写入以库内 SYSUTCDATETIME 为准）。</summary>
        public DateTime CreatedAtUtc { get; set; }
    }

    /// <summary>写一条历史（幂等：同区同修订只留一条）。失败返回 false，不抛。</summary>
    public async Task<bool> AppendAsync(Entry entry, CancellationToken cancellationToken = default)
    {
        if (entry is null || entry.RegionId <= 0 || entry.Revision <= 0)
            return false;

        try
        {
            await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);

            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            const string sql = @"
IF NOT EXISTS (SELECT 1 FROM dbo.pcg_region_revision WHERE RegionId = @RegionId AND Revision = @Revision)
BEGIN
    INSERT INTO dbo.pcg_region_revision
        (RegionId, Revision, ContentHash, BaseHash, Document, OperatorCharacterId, Note, DocumentBytes, CreatedAtUtc)
    VALUES
        (@RegionId, @Revision, @ContentHash, @BaseHash, @Document, @OperatorCharacterId, @Note, @DocumentBytes, SYSUTCDATETIME());
END";

            await using (var command = new SqlCommand(sql, connection))
            {
                command.Parameters.AddWithValue("@RegionId", entry.RegionId);
                command.Parameters.AddWithValue("@Revision", entry.Revision);
                command.Parameters.AddWithValue("@ContentHash", entry.ContentHash ?? string.Empty);
                command.Parameters.AddWithValue("@BaseHash", entry.BaseHash ?? string.Empty);
                command.Parameters.AddWithValue("@Document", entry.Document ?? string.Empty);
                command.Parameters.AddWithValue("@OperatorCharacterId", entry.OperatorCharacterId);
                command.Parameters.AddWithValue("@Note", Trim(entry.Note, 256));
                command.Parameters.AddWithValue("@DocumentBytes",
                    entry.DocumentBytes > 0 ? entry.DocumentBytes : (entry.Document?.Length ?? 0));
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await TrimAsync(connection, entry.RegionId, KeepPerRegion, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "区域历史写入失败（不影响提交）。Region={Region} Revision={Revision}",
                entry.RegionId, entry.Revision);
            return false;
        }
    }

    /// <summary>取某一版；没有返回 null。</summary>
    public async Task<Entry?> GetAsync(long regionId, int revision, CancellationToken cancellationToken = default)
    {
        if (regionId <= 0 || revision <= 0)
            return null;

        try
        {
            await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);

            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            const string sql = @"
SELECT RegionId, Revision, ContentHash, BaseHash, Document, OperatorCharacterId, Note,
       DocumentBytes, CreatedAtUtc
FROM dbo.pcg_region_revision
WHERE RegionId = @RegionId AND Revision = @Revision";

            await using var command = new SqlCommand(sql, connection);
            command.Parameters.AddWithValue("@RegionId", regionId);
            command.Parameters.AddWithValue("@Revision", revision);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                return null;

            return new Entry
            {
                RegionId = reader.GetInt64(0),
                Revision = reader.GetInt32(1),
                ContentHash = reader.GetString(2),
                BaseHash = reader.GetString(3),
                Document = reader.GetString(4),
                OperatorCharacterId = reader.GetInt64(5),
                Note = reader.GetString(6),
                DocumentBytes = reader.GetInt32(7),
                CreatedAtUtc = DateTime.SpecifyKind(reader.GetDateTime(8), DateTimeKind.Utc),
            };
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "区域历史读取失败。Region={Region} Revision={Revision}", regionId, revision);
            return null;
        }
    }

    /// <summary>本区历史修订（新 → 旧）。失败返回空数组。</summary>
    public async Task<int[]> ListRevisionsAsync(long regionId, int limit = 20,
                                                CancellationToken cancellationToken = default)
    {
        if (regionId <= 0 || limit <= 0)
            return Array.Empty<int>();

        try
        {
            await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);

            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            const string sql = @"
SELECT TOP (@Limit) Revision
FROM dbo.pcg_region_revision
WHERE RegionId = @RegionId
ORDER BY Revision DESC";

            await using var command = new SqlCommand(sql, connection);
            command.Parameters.AddWithValue("@RegionId", regionId);
            command.Parameters.AddWithValue("@Limit", limit);

            var revisions = new List<int>(limit);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                revisions.Add(reader.GetInt32(0));

            return revisions.ToArray();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "区域历史列表读取失败。Region={Region}", regionId);
            return Array.Empty<int>();
        }
    }

    /// <summary>
    /// 审计查询：只取摘要，不取文档正文（新 → 旧）。失败返回空数组。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="ListRevisionsAsync"/> 的分工：那个只回修订号（客户端用来挑"回滚到几版前"），
    /// 这个回"谁在什么时候改了多大一片"。审计查询如果连正文一起拖，一区 50 版 × 几十 KB
    /// 就是几 MB 的单次回包——它回答不了那个问题，只会把网关拖慢。
    /// </remarks>
    public async Task<Entry[]> ListAuditAsync(long regionId, int limit = 20,
                                              CancellationToken cancellationToken = default)
    {
        if (regionId <= 0 || limit <= 0)
            return Array.Empty<Entry>();

        try
        {
            await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);

            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            const string sql = @"
SELECT TOP (@Limit) RegionId, Revision, ContentHash, OperatorCharacterId, Note,
       DocumentBytes, CreatedAtUtc
FROM dbo.pcg_region_revision
WHERE RegionId = @RegionId
ORDER BY Revision DESC";

            await using var command = new SqlCommand(sql, connection);
            command.Parameters.AddWithValue("@RegionId", regionId);
            command.Parameters.AddWithValue("@Limit", limit);

            var entries = new List<Entry>(limit);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                entries.Add(new Entry
                {
                    RegionId = reader.GetInt64(0),
                    Revision = reader.GetInt32(1),
                    ContentHash = reader.GetString(2),
                    OperatorCharacterId = reader.GetInt64(3),
                    Note = reader.GetString(4),
                    DocumentBytes = reader.GetInt32(5),
                    CreatedAtUtc = DateTime.SpecifyKind(reader.GetDateTime(6), DateTimeKind.Utc),
                });
            }

            return entries.ToArray();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "区域审计读取失败。Region={Region}", regionId);
            return Array.Empty<Entry>();
        }
    }

    private static async Task TrimAsync(SqlConnection connection, long regionId, int keep,
                                        CancellationToken cancellationToken)
    {
        const string sql = @"
DELETE FROM dbo.pcg_region_revision
WHERE RegionId = @RegionId
  AND Id NOT IN (
      SELECT TOP (@Keep) Id
      FROM dbo.pcg_region_revision
      WHERE RegionId = @RegionId
      ORDER BY Revision DESC)";

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@RegionId", regionId);
        command.Parameters.AddWithValue("@Keep", keep);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task EnsureSchemaAsync(CancellationToken cancellationToken)
    {
        if (_schemaReady)
            return;

        await _schemaGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (_schemaReady)
                return;

            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            const string sql = @"
IF OBJECT_ID('dbo.pcg_region_revision', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.pcg_region_revision
    (
        Id                  BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        RegionId            BIGINT           NOT NULL,
        Revision            INT              NOT NULL,
        ContentHash         NVARCHAR(80)     NOT NULL,
        BaseHash            NVARCHAR(80)     NOT NULL,
        Document            NVARCHAR(MAX)    NOT NULL,
        OperatorCharacterId BIGINT           NOT NULL,
        Note                NVARCHAR(256)    NOT NULL,
        DocumentBytes       INT              NOT NULL DEFAULT 0,
        CreatedAtUtc        DATETIME2(3)     NOT NULL,
        CONSTRAINT UQ_pcg_region_revision UNIQUE (RegionId, Revision)
    );
END

-- 存量库补列（M5 审计）：老表没有 DocumentBytes 时补上，否则审计回答不了「改了多少字节」。
IF COL_LENGTH('dbo.pcg_region_revision', 'DocumentBytes') IS NULL
BEGIN
    ALTER TABLE dbo.pcg_region_revision
        ADD DocumentBytes INT NOT NULL CONSTRAINT DF_pcg_revision_bytes DEFAULT 0;
END";

            await using var command = new SqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            _schemaReady = true;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "区域历史表初始化失败；历史功能本轮不可用。");
        }
        finally
        {
            _schemaGate.Release();
        }
    }

    private static string Trim(string? value, int max) =>
        string.IsNullOrEmpty(value) ? string.Empty : (value.Length <= max ? value : value[..max]);
}
