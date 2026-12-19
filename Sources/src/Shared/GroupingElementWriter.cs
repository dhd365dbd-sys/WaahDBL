using System;
using System.Collections.Generic;
using WaahDBL.SqlNode;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 分组元素（<c>ROLLUP</c> / <c>CUBE</c> / <c>GROUPING SETS</c>）的文本拼装（D222）。
    /// <para>
    /// <b>为什么在 <c>src/Shared/</c></b>：三种方言（SQL Server / PostgreSQL / Oracle）的形态**逐字相同**，
    /// 只有 MySQL 是后缀写法；把它放这里，四家共用一份，避免各写一遍再慢慢飘。
    /// </para>
    /// <para>
    /// <b>★ 只有部分数据库支持</b>：不支持时根本到不了这里（构建期已否决），
    /// 所以本类不做任何方言判断，也不承担「缺能力怎么办」的决策。
    /// </para>
    /// </summary>
    internal static class GroupingElementWriter
    {
        /// <summary>
        /// 标准形态：<c>ROLLUP(a, b)</c> / <c>CUBE(a, b)</c> / <c>GROUPING SETS ((a, b), (a), ())</c>。
        /// 适用于 SQL Server / PostgreSQL / Oracle。
        /// </summary>
        /// <param name="sql">输出目标。</param>
        /// <param name="node">分组元素节点。</param>
        /// <param name="render">渲染单个列节点的回调（各 provider 自己的 <c>RenderExpression</c>）。</param>
        public static void Write(SqlWriter sql, GroupingElementNode node, Action<SqlNodeBase> render)
        {
            if (sql == null)
            {
                throw new ArgumentNullException("sql");
            }

            if (node == null)
            {
                throw new ArgumentNullException("node");
            }

            if (render == null)
            {
                throw new ArgumentNullException("render");
            }

            switch (node.Kind)
            {
                case GroupingElementKind.Rollup:
                    sql.Append("ROLLUP(");
                    WriteColumns(sql, node.Columns, render);
                    sql.Append(")");
                    return;

                case GroupingElementKind.Cube:
                    sql.Append("CUBE(");
                    WriteColumns(sql, node.Columns, render);
                    sql.Append(")");
                    return;

                case GroupingElementKind.GroupingSets:
                    sql.Append("GROUPING SETS (");
                    for (int i = 0; i < node.Sets.Count; i++)
                    {
                        if (i > 0)
                        {
                            sql.Append(", ");
                        }

                        sql.Append("(");
                        WriteColumns(sql, node.Sets[i], render);
                        sql.Append(")");
                    }

                    sql.Append(")");
                    return;

                default:
                    throw new NotSupportedException(
                        "未知的分组元素种类：" + node.Kind + "。这是本库内部不变量被破坏的信号，请报缺陷。");
            }
        }

        /// <summary>
        /// MySQL 的 <c>WITH ROLLUP</c> 形态：只写出**列清单**，关键字由
        /// <c>GROUP BY</c> 子句的渲染器在末尾补（因为 <c>WITH ROLLUP</c> 是整条子句的**后缀**）。
        /// </summary>
        /// <param name="sql">输出目标。</param>
        /// <param name="node">分组元素节点（只支持 <c>Rollup</c>；其余种类在 MySQL 上已被构建期否决）。</param>
        /// <param name="render">渲染单个列节点的回调。</param>
        public static void WriteWithRollupColumns(SqlWriter sql, GroupingElementNode node, Action<SqlNodeBase> render)
        {
            if (sql == null)
            {
                throw new ArgumentNullException("sql");
            }

            if (node == null)
            {
                throw new ArgumentNullException("node");
            }

            if (render == null)
            {
                throw new ArgumentNullException("render");
            }

            if (node.Kind != GroupingElementKind.Rollup)
            {
                throw new NotSupportedException(
                    "MySQL 只有 WITH ROLLUP 这一种分组元素（" + node.Kind + " 不适用）。"
                    + "本库已在构建期按能力位否决 Cube / GroupingSet，走到这里说明能力位与实际渲染不一致，请报缺陷。");
            }

            WriteColumns(sql, node.Columns, render);
        }

        private static void WriteColumns(SqlWriter sql, IList<SqlNodeBase> columns, Action<SqlNodeBase> render)
        {
            for (int i = 0; i < columns.Count; i++)
            {
                if (i > 0)
                {
                    sql.Append(", ");
                }

                render(columns[i]);
            }
        }
    }
}
