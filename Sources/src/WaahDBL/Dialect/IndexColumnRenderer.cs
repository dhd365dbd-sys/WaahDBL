using System;
using System.Collections.Generic;
using System.Text;
using WaahDBL.Ddl;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 索引键列的表达式形态（D381）。说明「表达式本体需要几层括号」，
    /// <b>不是</b>整条键列表的括号 —— 那一层由调用方（<c>RenderCreateIndex</c>）加。
    /// </summary>
    public enum IndexExpressionSyntax
    {
        /// <summary>不支持表达式键（SQL Server：必须先建计算列）。渲染器遇到表达式直接抛。</summary>
        Unsupported = 0,

        /// <summary>
        /// 表达式本体不加括号：<c>(expr)</c>（Oracle / SQLite）。
        /// 键列表已经是一层，表达式再包一层只是噪音。
        /// </summary>
        Bare,

        /// <summary>
        /// 表达式本体要一层括号：<c>((expr))</c>（PostgreSQL / MySQL 8.0.13+）。
        /// <para>
        /// 这两家把键列表里<b>没有括号的值</b>一律当列名，所以表达式必须自己带一层，
        /// 否则 <c>lower(name)</c> 会被解析成一个叫 <c>lower(name)</c> 的列。
        /// </para>
        /// </summary>
        Parenthesized
    }

    /// <summary>
    /// 索引键列的<b>唯一</b>拼装实现（D381）。
    /// <para>
    /// <b>为什么必须收口</b>：此前五个方言各有一份几乎相同的 <c>JoinIndexColumns</c> ——
    /// 这正是 P-01「多出口只修一处」的温床：加表达式 / 前缀长度时若只改其中一份，
    /// 那一家会静默建出<b>另一条索引</b>（键变了、语句还成功）。
    /// 与 <see cref="QualifiedTableName.Render"/> 同一处理方式：一个不变式只有一处实现。
    /// </para>
    /// <para>
    /// <b>它是 public 的原因</b>：五个 provider 是独立程序集，渲染前都要拼同一段键列 ——
    /// 这是「方言实现者的工具」，不是业务 API。
    /// </para>
    /// <para>
    /// <b>不在这里判「这个方言支不支持表达式」</b>：由调用方传
    /// <see cref="IndexExpressionSyntax"/> 说明自己的语法形态，
    /// <see cref="IndexExpressionSyntax.Unsupported"/> 就是「这家没有」。
    /// 这样「谁支持」这件事留在各方言（与 D370 的幂等建索引、D375 的约束改名同一分工），
    /// 报文里也说得清是哪一家不行。
    /// </para>
    /// </summary>
    public static class IndexColumnRenderer
    {
        /// <summary>
        /// 拼装索引键列清单（<c>col1, col2 DESC, name(10), lower(email)</c>）。
        /// </summary>
        /// <param name="dialect">方言（用它的引用符与名字）。</param>
        /// <param name="columns">键列清单（已由 <see cref="DdlDefinitionGuard"/> 校验过）。</param>
        /// <param name="expressionSyntax">本方言的表达式括号形态。</param>
        /// <param name="supportsPrefixLength">本方言是否支持前缀长度（只有 MySQL）。</param>
        /// <returns>以 <c>, </c> 连接的键列片段。</returns>
        /// <exception cref="NotSupportedException">
        /// 方言不支持表达式键（<paramref name="expressionSyntax"/> 为
        /// <see cref="IndexExpressionSyntax.Unsupported"/>）却给了表达式；
        /// 或方言不支持前缀长度却给了 <see cref="DdlIndexColumn.PrefixLength"/>。
        /// </exception>
        public static string Join(
            IDialect dialect,
            IList<DdlIndexColumn> columns,
            IndexExpressionSyntax expressionSyntax,
            bool supportsPrefixLength)
        {
            if (dialect == null)
            {
                throw new ArgumentNullException("dialect");
            }

            if (columns == null)
            {
                throw new ArgumentNullException("columns");
            }

            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < columns.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                AppendColumn(sb, dialect, columns[i], expressionSyntax, supportsPrefixLength);
            }

            return sb.ToString();
        }

        private static void AppendColumn(
            StringBuilder sb,
            IDialect dialect,
            DdlIndexColumn column,
            IndexExpressionSyntax expressionSyntax,
            bool supportsPrefixLength)
        {
            if (column == null)
            {
                // DdlDefinitionGuard 已拦，这里只防方言实现被直接调用时崩成 NullReference，
                // 那样报文里没有任何指向。
                throw new ArgumentException("索引键列定义为 null。", "columns");
            }

            if (column.Expression != null)
            {
                AppendExpression(sb, dialect, column, expressionSyntax);
                return;
            }

            sb.Append(dialect.QuoteIdentifier(column.Name));

            if (column.PrefixLength.HasValue)
            {
                if (!supportsPrefixLength)
                {
                    throw new WaahDBL.NotSupportedException(
                        dialect.Name + " 不支持索引前缀长度（" + column.Name + "("
                        + column.PrefixLength.Value + ")）。"
                        + "前缀长度是 MySQL 专有语法，用于给 TEXT / BLOB 列建索引；"
                        + "其余四家要么直接支持整列索引，要么用表达式键代替 —— "
                        + "静默忽略前缀会建出与预期不同的整列索引，本库不做。",
                        "DDL.INDEX",
                        dialect.Name,
                        null);
                }

                sb.Append('(').Append(column.PrefixLength.Value).Append(')');
            }

            if (column.Descending)
            {
                sb.Append(" DESC");
            }
        }

        private static void AppendExpression(
            StringBuilder sb,
            IDialect dialect,
            DdlIndexColumn column,
            IndexExpressionSyntax expressionSyntax)
        {
            switch (expressionSyntax)
            {
                case IndexExpressionSyntax.Bare:
                    sb.Append(column.Expression);
                    break;

                case IndexExpressionSyntax.Parenthesized:
                    sb.Append('(').Append(column.Expression).Append(')');
                    break;

                default:
                    throw new WaahDBL.NotSupportedException(
                        dialect.Name + " 不支持表达式索引（Expression = \"" + column.Expression + "\"）。"
                        + "SQL Server 要求先建计算列、再对计算列建索引 —— "
                        + "本库的列模型没有「计算列」这一形态，所以这里构建期否决，"
                        + "不发出一条注定失败的 CREATE INDEX。"
                        + "替代方案：用 db.Ado 先建计算列（ALTER TABLE … ADD … AS (expr)），"
                        + "再用普通列建索引；或者整条语句走 db.Ado 发方言原句。",
                        "DDL.INDEX",
                        dialect.Name,
                        null);
            }

            if (column.Descending)
            {
                sb.Append(" DESC");
            }
        }
    }
}
