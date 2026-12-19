using System;
using WaahDBL.Dialect;
using WaahDBL.SqlNode;

namespace WaahDBL.Expressions
{
    /// <summary>
    /// 构建期处理：<b>集合运算成员自带的排序/分页要变成「派生表」</b>，否则语义会被 SQL 标准吃掉。
    /// <para>
    /// <b>问题</b>：<c>a.Union(b.OrderBy(x =&gt; x.Id).Take(10))</c> 现在渲染成
    /// </para>
    /// <code>
    /// SELECT … FROM a
    /// UNION
    /// SELECT … FROM b ORDER BY Id LIMIT 10     ← ORDER BY / LIMIT 属于【整体】
    /// </code>
    /// <para>
    /// SQL 标准规定 compound（UNION/INTERSECT/EXCEPT）后面的 <c>ORDER BY</c>/<c>LIMIT</c> 作用于
    /// <b>合并后的结果</b>，不是最后一个分支。所以上面的语句不是「b 取 10 行再合并」，而是
    /// 「合并后取 10 行」—— 语法合法、<b>结果错</b>。SS / Oracle 的 <c>OFFSET … FETCH</c> 同理。
    /// </para>
    /// <para>
    /// <b>修法</b>：给该成员包一层 <c>SELECT * FROM (原成员) AS "__u"</c>，让 <c>ORDER BY/LIMIT</c>
    /// 留在子查询内部。派生表里的排序分页在五家都合法：PG/MySQL/SQLite 用 <c>LIMIT</c>、
    /// SQL Server 用 <c>OFFSET … FETCH</c>（SS 恰好要求派生表里的 ORDER BY 必须配 TOP/OFFSET/FETCH）、
    /// Oracle 用 <c>FETCH FIRST</c>。所以不需要能力位、也不需要方言分支。
    /// </para>
    /// <para>
    /// ★ 顺带消掉一个方言分裂：SQLite 的「compound 成员必须是 simple SELECT」限制针对的是
    /// <b>括号化的成员</b>；派生表 <c>FROM (sub) u</c> 它完全支持。所以「成员带分页」在五家统一。
    /// </para>
    /// <para>
    /// ★ <b>实测到的方言差异：SQL Server 本可以不包</b>。它的 <c>SELECT TOP n …</c> 是 SELECT 子句的
    /// 一部分，在 UNION 成员位<b>天然只作用于该成员</b>，语义本来就对（变异 M77「去掉全部包裹」时，
    /// 五家里只有 SS 的用例仍然通过）。其余四家的 <c>LIMIT</c>（PG/MySQL/SQLite）与
    /// <c>FETCH FIRST</c>（Oracle）都是 <b>compound 级</b>，不包就错。
    /// 本库<b>统一包</b>：多一层派生表对 SS 是纯冗余（优化器可折叠），换来五家产物形态一致、
    /// 且不必为「有没有 Skip」（SS 有 Skip 时走 OFFSET/FETCH）再分一个分支。
    /// </para>
    /// </summary>
    internal static class SetOperationMemberWrapper
    {
        /// <summary>
        /// 派生表别名。<b>固定值而非递增</b>：每个被包的成员都是一张独立的派生表，
        /// 别名只在各自的作用域内有效，同名不冲突；固定值让产物确定、金样稳定
        /// （递增序号会依赖调用顺序，同样的查询可能渲染出不同文本）。
        /// </summary>
        internal const string Alias = "__u";

        /// <summary>异常上的能力标签。</summary>
        private const string Feature = "集合运算成员排序";

        /// <summary>
        /// 必要时把成员包成派生表；不需要时原样返回。
        /// </summary>
        /// <param name="operand">集合运算的一个操作数（左或右）。</param>
        /// <param name="dialect">目标方言（仅用于报文）。</param>
        /// <returns>可直接参与集合运算的节点。</returns>
        internal static SqlNodeBase Wrap(SqlNodeBase operand, IDialect dialect)
        {
            SelectNode select = operand as SelectNode;
            if (select == null)
            {
                // 已经是 SetOperationNode（复合成员）：它的排序分页由外层控制，
                // 且内部每个叶子在各自构造时已处理过。
                return operand;
            }

            bool limiting = select.Take.HasValue || select.Skip.HasValue;
            bool ordering = select.OrderBy != null && select.OrderBy.Count > 0;

            if (!limiting && !ordering)
            {
                return operand;
            }

            // 只带 ORDER BY 不带分页：包成派生表也【不保证】顺序（SQL 不保证排序穿透集合运算），
            // 所以这是个无效写法，静默接受等于骗人 —— 构建期抛并给出两条真出路。
            if (!limiting)
            {
                throw OrderingWithoutLimit(dialect);
            }

            return BuildDerivedTable(select);
        }

        /// <summary>
        /// 把一条<b>已经带着排序/分页</b>的查询包成派生表 <c>SELECT * FROM (query) AS "__u"</c>。
        /// <para>
        /// 两条入口共用：① <see cref="Wrap"/>（叶子成员的排序分页写在 <see cref="SelectNode"/> 上）；
        /// ② 集合运算链的复合成员（排序分页还挂在 <c>SetOperationBuilder</c> 的字段上，
        /// 由它的 <c>WrapSetOperation()</c> 先落成 <see cref="SelectNode"/> 再交到这里）。
        /// </para>
        /// <para>
        /// ★ 这里<b>不再判断</b>有没有排序分页：调用方已经确认过需要包。
        /// </para>
        /// </summary>
        /// <param name="query">已带排序/分页的查询节点（<c>FROM</c> 里的子查询）。</param>
        /// <returns>包好派生表的 <see cref="SelectNode"/>。</returns>
        internal static SelectNode BuildDerivedTable(SelectNode query)
        {
            SelectNode wrapper = new SelectNode();

            // Items 留空 ⇒ 渲染 SELECT *（派生表原样透传内层的列与列名）。
            wrapper.From = new FromNode(query, Alias);
            return wrapper;
        }

        /// <summary>
        /// 「只带 ORDER BY、不带 Skip/Take」的统一否决异常。两条入口共用同一份文案与 Feature：
        /// ① 叶子成员（<see cref="Wrap"/> 检出 <c>OrderBy</c> 而无可分页）；
        /// ② 集合运算链上的复合成员（<c>SetOperationBuilder.BuildPendingOperand</c> 检出同样形态）。
        /// <para>
        /// 理由见 <see cref="Wrap"/> 的注释：SQL 标准不保证排序穿透集合运算，
        /// 静默接受这条 ORDER BY 等于骗人。
        /// </para>
        /// </summary>
        /// <param name="dialect">目标方言（仅用于报文）。</param>
        /// <returns>待抛的异常实例。</returns>
        internal static NotSupportedException OrderingWithoutLimit(IDialect dialect)
        {
            return new NotSupportedException(
                "集合运算的成员不能只带 ORDER BY 而不带 Skip/Take：SQL 标准不保证排序能穿透"
                + "集合运算（UNION 之后的顺序是任意的），这条 ORDER BY 不会产生任何效果，"
                + "包成派生表也一样。请二选一："
                + "① 你要的是「该成员取前 N 行」⇒ 加上 .Take(n)（必要时配 .Skip(n)），"
                + "本库会自动把它包成派生表；"
                + "② 你要的是「整体结果的顺序」⇒ 把 .OrderBy(...) 写在集合运算【之后】"
                + "（即 ISetQuery<T> 上的 OrderBy）。",
                Feature,
                dialect == null ? null : dialect.Name,
                null);
        }
    }
}
