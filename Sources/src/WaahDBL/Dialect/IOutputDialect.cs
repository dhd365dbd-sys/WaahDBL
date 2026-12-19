using System.Collections.Generic;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// OUTPUT / RETURNING 子句的方言翻译钩子（D49 拆分的独立小接口）。
    /// <para>
    /// SQL Server 实现 <c>OUTPUT inserted.x, deleted.y</c>；PG/SQLite 实现 <c>RETURNING x, y</c>；
    /// MySQL / Oracle 不实现本接口 → 构建期抛 <c>NotSupportedException</c>。
    /// </para>
    /// </summary>
    public interface IOutputDialect
    {
        /// <summary>
        /// 渲染 OUTPUT/RETURNING 子句（含前导空格）。
        /// </summary>
        /// <param name="columns">
        /// 投影列清单。每项 = (伪表名, 列名, 别名)。
        /// 伪表名：SQL Server 是 "inserted"/"deleted"；PG/SQLite 无伪表（RETURNING 只认新行），
        /// 故伪表名恒为空串，由 provider 自行忽略。
        /// </param>
        /// <returns>子句文本，如 <c> OUTPUT inserted.id, deleted.status</c> 或 <c> RETURNING id, status</c>。</returns>
        string RenderOutputClause(IList<OutputColumn> columns);
    }

    /// <summary>
    /// OUTPUT/RETURNING 的一个投影列。
    /// </summary>
    public sealed class OutputColumn
    {
        /// <summary>伪表名（"inserted"/"deleted"），PG/SQLite 下为空串。</summary>
        public string PseudoTable { get; private set; }

        /// <summary>列名。</summary>
        public string ColumnName { get; private set; }

        /// <summary>结果别名。null = 不生成 AS。</summary>
        public string Alias { get; private set; }

        /// <summary>构造一个 OUTPUT 投影列。</summary>
        public OutputColumn(string pseudoTable, string columnName, string alias)
        {
            PseudoTable = pseudoTable;
            ColumnName = columnName;
            Alias = alias;
        }
    }
}
