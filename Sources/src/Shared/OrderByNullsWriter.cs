using System;
using WaahDBL.SqlNode;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 渲染一个 <see cref="OrderByItem"/>，含 <c>NULLS FIRST|LAST</c> 的方言写法（W32 / Q32）。
    /// <para>
    /// <b>为什么在 <c>src/Shared/</c></b>：它要接 <see cref="SqlWriter"/>，而 SqlWriter 只以
    /// 「源码链接」形式活在五个 provider 程序集里（<c>WaahDBL.dll</c> 刻意不含任何渲染基础设施，
    /// 形态 C）。放 <c>src/WaahDBL/Dialect/</c> 会因跨程序集 + 无 <c>InternalsVisibleTo</c> 而不可见。
    /// </para>
    /// <para>
    /// <b>为什么是「共享写手」而不是能力位</b>：五家都能表达「NULL 排最前 / 最后」这个语义，
    /// 差别只在<b>怎么写</b>。按铁律「位管能不能、renderer 管怎么写」，这里不新增能力位
    /// （也就不会动那道「能力表字段总数必须是 25」的闸门），由各 renderer 直接选定写法。
    /// </para>
    /// <para>
    /// 两种写法：
    /// <list type="bullet">
    /// <item><b>原生</b>（PG / Oracle / SQLite 3.30+）：<c>&lt;expr&gt; [DESC] NULLS FIRST|LAST</c>。</item>
    /// <item><b>精确改写</b>（SQL Server / MySQL，无 <c>NULLS</c> 关键字）：
    /// 加一个「NULL 归位键」做前置排序键 ——<br/>
    /// <c>NULLS FIRST</c> → <c>CASE WHEN &lt;expr&gt; IS NULL THEN 0 ELSE 1 END, &lt;expr&gt; [DESC]</c><br/>
    /// <c>NULLS LAST</c> → <c>CASE WHEN &lt;expr&gt; IS NULL THEN 1 ELSE 0 END, &lt;expr&gt; [DESC]</c><br/>
    /// 归位键恒升序（0 在 1 前）⇒ NULL 行整块落到最前或最后；非 NULL 行内部仍由后一个键
    /// （同方向）决定 ⇒ <b>与原生写法逐位等价</b>，是精确改写不是近似。</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>零漂移保证</b>：<see cref="NullPosition.Default"/> 时本类只输出
    /// <c>&lt;expr&gt; [DESC]</c>，与 <c>OrderByItem.NullPosition</c> 引入前的渲染结果
    /// <b>逐字节相同</b>。
    /// </para>
    /// <para>
    /// <b>已知边界</b>（精确改写的固有代价，不是缺陷）：改写后排序键以表达式形态出现，
    /// 于是 SQL Server 的 <c>SELECT DISTINCT … ORDER BY</c>（要求排序项必须出现在选择列表里）
    /// 可能被拒。这是 T-SQL 自身的规则，且只在用户显式写了 NULL 排位时才触发。
    /// </para>
    /// </summary>
    internal static class OrderByNullsWriter
    {
        /// <summary>
        /// 渲染一个排序项。<b>不</b>负责项间分隔符（<c>", "</c>），那由调用方按自己的排版决定。
        /// </summary>
        /// <param name="sql">目标缓冲。</param>
        /// <param name="item">排序项。</param>
        /// <param name="nativeNullsPosition">
        /// true = 该方言原生支持 <c>NULLS FIRST|LAST</c>；false = 走 <c>CASE WHEN</c> 精确改写。
        /// </param>
        /// <param name="render">把表达式写进 <paramref name="sql"/> 的回调（各 renderer 的表达式渲染入口）。</param>
        public static void Write(
            SqlWriter sql,
            OrderByItem item,
            bool nativeNullsPosition,
            Action<SqlNodeBase> render)
        {
            if (sql == null)
            {
                throw new ArgumentNullException("sql");
            }

            if (item == null)
            {
                throw new ArgumentNullException("item");
            }

            if (render == null)
            {
                throw new ArgumentNullException("render");
            }

            if (item.NullPosition == NullPosition.Default)
            {
                render(item.Expression);
                WriteDirection(sql, item.Descending);
                return;
            }

            if (nativeNullsPosition)
            {
                render(item.Expression);
                WriteDirection(sql, item.Descending);
                sql.Append(item.NullPosition == NullPosition.First ? " NULLS FIRST" : " NULLS LAST");
                return;
            }

            bool nullsFirst = item.NullPosition == NullPosition.First;

            sql.Append("CASE WHEN ");
            render(item.Expression);
            sql.Append(" IS NULL THEN ");
            sql.Append(nullsFirst ? '0' : '1');
            sql.Append(" ELSE ");
            sql.Append(nullsFirst ? '1' : '0');
            sql.Append(" END, ");

            render(item.Expression);
            WriteDirection(sql, item.Descending);
        }

        private static void WriteDirection(SqlWriter sql, bool descending)
        {
            if (descending)
            {
                sql.Append(" DESC");
            }
        }
    }
}
