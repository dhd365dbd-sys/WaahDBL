using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// <b>精确字符串相等</b>节点（D190）：区分大小写、区分尾随空格。
    /// <para>
    /// <b>为什么单列一个节点</b>：<c>col = @p0</c> 的语义<b>取决于列的 collation</b> ——
    /// SQL Server 默认大小写不敏感且<b>忽略尾随空格</b>（<c>'abc' = 'abc '</c> 为真）、
    /// MySQL 默认大小写不敏感；PostgreSQL / Oracle / SQLite 默认才是「逐字节」。
    /// 同一句 <c>x.Name == "abc"</c> 在五库可能命中 1 行或 3 行（真库实测 2026-11-09）。
    /// </para>
    /// <para>
    /// 普通 <c>==</c> 仍按列 collation（那是数据库的既有语义，本库不改），
    /// 需要「与 C# 的 <c>string.Equals(s, StringComparison.Ordinal)</c> 等价」时用本节点
    /// （<c>Sql.Func.ExactEquals(col, value)</c>）。
    /// </para>
    /// <para>
    /// 写法由渲染器决定：PostgreSQL / Oracle / SQLite 本就是逐字节比较（<c>=</c>）；
    /// MySQL 用 <c>BINARY</c> 两侧强制二进制比较；
    /// SQL Server 需要 <c>COLLATE Latin1_General_BIN2</c>（区分大小写）+ <c>DATALENGTH</c> 相等（区分尾随空格）。
    /// </para>
    /// </summary>
    public sealed class ExactStringEqualsNode : SqlNodeBase
    {
        /// <summary>左操作数（通常是列）。</summary>
        public SqlNodeBase Left { get; private set; }

        /// <summary>右操作数（通常是值 / 参数）。</summary>
        public SqlNodeBase Right { get; private set; }

        /// <summary>
        /// 构造精确字符串相等节点。
        /// </summary>
        /// <param name="left">左操作数。</param>
        /// <param name="right">右操作数。</param>
        public ExactStringEqualsNode(SqlNodeBase left, SqlNodeBase right)
        {
            Left = left;
            Right = right;
        }

        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            yield return Left;
            yield return Right;
        }
    }
}
