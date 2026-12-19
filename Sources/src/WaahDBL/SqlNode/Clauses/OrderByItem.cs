using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// ORDER BY 的一个排序项。
    /// </summary>
    public sealed class OrderByItem : SqlNodeBase
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (Expression != null)
            {
                children.Add(Expression);
            }


            return children;
        }

        /// <summary>排序表达式（通常是列引用）。</summary>
        public SqlNodeBase Expression { get; private set; }

        /// <summary>true = DESC，false = ASC（不显式输出 ASC，与三家 ORM 一致）。</summary>
        public bool Descending { get; private set; }

        /// <summary>
        /// NULL 排位（主计划 §4.17.4）。
        /// <para>
        /// <see cref="WaahDBL.NullPosition.Default"/> = 不输出任何排位子句，此时整条 ORDER BY
        /// 的渲染结果与本字段引入前<b>逐字节相同</b>。
        /// </para>
        /// <para>
        /// 非 Default 时「怎么写」由渲染器决定，<b>不是</b>能力位 —— 五家都能表达这个语义：
        /// PG / Oracle / SQLite 原生 <c>NULLS FIRST|LAST</c>；
        /// SQL Server / MySQL 精确改写为一个前置键
        /// <c>CASE WHEN col IS NULL THEN n ELSE m END</c>（升序）。
        /// </para>
        /// </summary>
        public NullPosition NullPosition { get; private set; }

        /// <summary>
        /// 反转本排序项的方向（<c>ASC</c> ⇄ <c>DESC</c>），<b>并同步翻转 NULL 排位</b>
        /// （<c>NULLS FIRST</c> ⇄ <c>NULLS LAST</c>）—— 用于 <c>Last</c> 族的
        /// 「反转 ORDER BY 后取第一行」。
        /// <para>
        /// <b>为什么 NULL 排位也必须翻</b>：整条排序被倒过来看，原来排在最前的 NULL 块
        /// 自然成为最后；只翻方向不翻排位，<c>NULLS FIRST</c> 的行会从「原本第一条」变成
        /// 「反转后的第一条附近」却仍被钉在最前，结果既不是第一行也不是最后一行。
        /// </para>
        /// <para>
        /// 返回<b>新实例</b>而不就地改：builder 的 <c>_node</c> 是链上共享的，
        /// 就地翻转会让「调过一次 Last() 之后 ToList() 的排序整体反过来」。
        /// </para>
        /// </summary>
        /// <returns>方向与 NULL 排位都已反转的排序项（表达式共享）。</returns>
        internal OrderByItem Reverse()
        {
            NullPosition flipped =
                NullPosition == NullPosition.First ? NullPosition.Last :
                NullPosition == NullPosition.Last ? NullPosition.First :
                NullPosition.Default;

            return new OrderByItem(Expression, !Descending, flipped);
        }

        /// <summary>
        /// 构造排序项（无 NULL 排位，走数据库默认）。
        /// </summary>
        /// <param name="expression">排序表达式。</param>
        /// <param name="descending">是否降序。</param>
        public OrderByItem(SqlNodeBase expression, bool descending)
            : this(expression, descending, NullPosition.Default)
        {
        }

        /// <summary>
        /// 构造排序项。
        /// </summary>
        /// <param name="expression">排序表达式。</param>
        /// <param name="descending">是否降序。</param>
        /// <param name="nullPosition">NULL 排位。</param>
        public OrderByItem(SqlNodeBase expression, bool descending, NullPosition nullPosition)
        {
            Expression = expression;
            Descending = descending;
            NullPosition = nullPosition;
        }
    }
}
