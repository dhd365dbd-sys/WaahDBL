using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>分组元素的种类（D222）。</summary>
    public enum GroupingElementKind
    {
        /// <summary><c>ROLLUP(c1, c2, …)</c>：逐级小计（含总计）。</summary>
        Rollup = 0,

        /// <summary><c>CUBE(c1, c2, …)</c>：所有维度组合（含总计）。</summary>
        Cube = 1,

        /// <summary><c>GROUPING SETS ((…), (…), ())</c>：显式分组集列表。</summary>
        GroupingSets = 2
    }

    /// <summary>
    /// <b>分组元素</b>节点（D222）：<c>GROUP BY</c> 列表里的一个「复合元素」。
    /// <para>
    /// 为什么单独建节点而不是把 <c>ROLLUP</c> 当成 <see cref="FunctionNode"/>：
    /// 它出现在 <c>GROUP BY</c> 子句而不是值位，且 <c>GROUPING SETS</c> 的形状是
    /// <b>列表的列表</b>（<c>((a,b),(a),())</c>），函数节点装不下；更关键的是
    /// <b>MySQL 的渲染完全不同</b>（<c>a, b WITH ROLLUP</c> 是<b>后缀</b>，
    /// 不由元素自己渲染，而由 <c>GROUP BY</c> 子句的渲染器在末尾补），
    /// 若混进函数族，渲染器要在一个「永远只被当值用」的分支里处理子句级细节。
    /// </para>
    /// <para>
    /// <b>★ 只有部分数据库支持</b>：本库不做 <c>UNION ALL</c> 模拟，
    /// 方言缺该语法时由 <c>GroupingElementGuard</c> 在构建期否决。
    /// </para>
    /// </summary>
    public sealed class GroupingElementNode : SqlNodeBase
    {
        /// <summary>构造一个分组元素节点。</summary>
        /// <param name="kind">元素种类。</param>
        /// <param name="columns"><c>ROLLUP</c> / <c>CUBE</c> 的列（<c>GroupingSets</c> 时为 null）。</param>
        /// <param name="sets"><c>GROUPING SETS</c> 的分组集列表（每个元素是一组列；空列表 = 空集）。</param>
        public GroupingElementNode(
            GroupingElementKind kind,
            IList<SqlNodeBase> columns,
            IList<IList<SqlNodeBase>> sets)
        {
            Kind = kind;
            Columns = columns ?? new List<SqlNodeBase>();
            Sets = sets ?? new List<IList<SqlNodeBase>>();
        }

        /// <summary>元素种类。</summary>
        public GroupingElementKind Kind { get; private set; }

        /// <summary><c>ROLLUP</c> / <c>CUBE</c> 的列；<c>GroupingSets</c> 时为空集合。</summary>
        public IList<SqlNodeBase> Columns { get; private set; }

        /// <summary><c>GROUPING SETS</c> 的分组集列表；其它种类时为空集合。</summary>
        public IList<IList<SqlNodeBase>> Sets { get; private set; }

        /// <summary>直接子节点：<c>Columns</c> 或 <c>Sets</c> 里出现的列（按书写顺序）。</summary>
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            for (int i = 0; i < Columns.Count; i++)
            {
                yield return Columns[i];
            }

            for (int i = 0; i < Sets.Count; i++)
            {
                IList<SqlNodeBase> set = Sets[i];
                for (int k = 0; k < set.Count; k++)
                {
                    yield return set[k];
                }
            }
        }
    }
}
