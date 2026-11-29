/**
 * SQLite 查询结果映射模块。
 * 职责：封装「创建命令 → 执行读取 → 逐行映射」的通用样板，供备份导出等只读场景复用。
 * 复用约定：调用方传入 SQL 与行映射委托，本模块负责命令生命周期与异步读取；
 *          需要事务、参数或自定义命令配置时由调用方在创建命令后自行设置。
 * 关键约束：命令与读取器必须在使用后释放，映射委托不得持有读取器引用；
 *          查询文本必须由调用方以常量或参数化形式提供，本模块不拼接任何外部输入。
 */

using Microsoft.Data.Sqlite;

namespace ZhaiPhotos.Data.Sqlite;

/// <summary>SQLite 查询结果到强类型列表的通用映射工具。</summary>
public static class SqliteRowMapper
{
    /// <summary>执行查询并把每一行映射为目标类型。</summary>
    public static async Task<IReadOnlyList<T>> ReadAllAsync<T>(
        SqliteConnection connection,
        string sql,
        Func<SqliteDataReader, T> map,
        CancellationToken cancellationToken = default)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;

        var results = new List<T>();
        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(map(reader));
        }

        return results;
    }
}
