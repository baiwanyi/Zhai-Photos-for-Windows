/**
 * SQLite 动态 IN 子句模块。
 * 职责：统一生成参数名列表并绑定参数值，消除手写序号参数名的重复代码。
 * 复用约定：批量删除与批量查询的 IN 条件一律通过本模块生成参数名，实际值全部走参数绑定；
 *          调用方负责按 SQLite 变量上限对值集合分块，本模块只处理单块内的参数。
 * 关键约束：参数名由序号生成，绝不含外部数据，杜绝 SQL 拼接注入；
 *          绑定顺序必须与 Build 返回的参数名顺序严格一致，否则数据与条件错位。
 */

using Microsoft.Data.Sqlite;

namespace ZhaiPhotos.Data.Sqlite;

/// <summary>动态 IN 子句的参数名生成与绑定工具。</summary>
public static class SqliteInClause
{
    /// <summary>生成指定数量的顺序参数名，以逗号分隔。</summary>
    public static string Build(int count) =>
        string.Join(", ", Enumerable.Range(0, count).Select(index => $"@p{index}"));

    /// <summary>按与 Build 一致的顺序绑定参数值。</summary>
    public static void Bind<T>(
        SqliteParameterCollection parameters,
        IReadOnlyList<T> values,
        Func<T, object>? convert = null)
    {
        for (var index = 0; index < values.Count; index++)
        {
            var value = convert is null ? values[index] : convert(values[index]);
            parameters.AddWithValue($"@p{index}", value);
        }
    }
}
