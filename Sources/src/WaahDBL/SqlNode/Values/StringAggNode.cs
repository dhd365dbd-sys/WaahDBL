using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// 字符串聚合节点（<c>Sql.StringAgg</c>，V63）。
    /// <para>
    /// <b>为什么不并入 <see cref="AggregateNode"/></b>：SQL 骨架差异太大 ——
    /// 连「函数名」本身都由方言决定（SQL Server / PostgreSQL 用 <c>STRING_AGG</c>、
    /// MySQL 与 SQLite 用 <c>GROUP_CONCAT</c>、Oracle 用 <c>LISTAGG</c>），
    /// 且排序段的位置有三派（<c>WITHIN GROUP (ORDER BY …)</c> / 参数列表内 / <c>SEPARATOR</c> 之前）。
    /// 塞进 <see cref="AggregateNode"/> 只会让它背上 <c>AggregateKind</c> 里一个
    /// 「名字由方言定」的伪成员，反而更难维护。
    /// </para>
    /// <para>
    /// <b>逐方言形态</b>（无排序 / 带排序）：
    /// <list type="bullet">
    /// <item>SQL Server：<c>STRING_AGG(x, s)</c> / <c>STRING_AGG(x, s) WITHIN GROUP (ORDER BY k)</c></item>
    /// <item>PostgreSQL：<c>string_agg(x, s)</c> / <c>string_agg(x, s ORDER BY k)</c></item>
    /// <item>MySQL：<c>GROUP_CONCAT(x SEPARATOR s)</c> / <c>GROUP_CONCAT(x ORDER BY k SEPARATOR s)</c></item>
    /// <item>Oracle：<c>LISTAGG(x, s)</c> / <c>LISTAGG(x, s) WITHIN GROUP (ORDER BY k)</c></item>
    /// <item>SQLite：<c>GROUP_CONCAT(x, s)</c> / <b>不支持</b>（见 <c>SupportsStringAggOrderBy</c>）</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>不含 DISTINCT</b>：V63 拍板不做 —— SQL Server 的 <c>STRING_AGG</c> 完全不支持
    /// <c>DISTINCT</c>、SQLite 的 <c>GROUP_CONCAT(DISTINCT x, s)</c> 报
    /// <c>DISTINCT aggregates must have exactly one argument</c>，做了反而制造方言不一致。
    /// 按铁律「没有 API 就不留位」，故本节点也不留该字段。
    /// </para>
    /// </summary>
    public sealed class StringAggNode : SqlNodeBase
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (Argument != null)
            {
                children.Add(Argument);
            }

            if (SortKeys != null)
            {
                for (int i = 0; i < SortKeys.Count; i++)
                {
                    children.Add(SortKeys[i].Expression);
                }
            }


            return children;
        }

        /// <summary>被聚合的表达式（列引用 / 标量函数 / 跨表拼接等，与普通聚合参数位等价）。</summary>
        public SqlNodeBase Argument { get; private set; }

        /// <summary>
        /// 分隔符。<b>存 string 而不是 <see cref="SqlNodeBase"/></b>：
        /// 它被约束为编译期字符串常量（翻译器守卫），渲染时内联为 SQL 字面量 ——
        /// 类型本身就是这条约束的载体，不存在「分隔符是个列」这种形态。
        /// </summary>
        public string Separator { get; private set; }

        /// <summary>
        /// 聚合内的排序键（可为空列表 = 无排序）。空列表与 <c>null</c> 等价，构造时一律归一化为空列表，
        /// 免得渲染器各处判空。
        /// </summary>
        public IList<OrderByItem> SortKeys { get; private set; }

        /// <summary>是否带排序位（<see cref="SortKeys"/> 非空）。</summary>
        public bool HasSortKeys
        {
            get { return SortKeys.Count > 0; }
        }

        /// <summary>
        /// 构造字符串聚合节点。
        /// </summary>
        /// <param name="argument">被聚合的表达式。</param>
        /// <param name="separator">分隔符（编译期字符串常量）。</param>
        /// <param name="sortKeys">排序键（可为 null = 无排序）。</param>
        public StringAggNode(SqlNodeBase argument, string separator, IList<OrderByItem> sortKeys)
        {
            Argument = argument;
            Separator = separator;
            SortKeys = sortKeys ?? new List<OrderByItem>();
        }
    }
}
