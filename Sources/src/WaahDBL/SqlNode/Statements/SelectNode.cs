using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// SELECT 语句节点。M1 覆盖：投影 + FROM + WHERE + ORDER BY + 分页。
    /// 后续章节按需扩展字段（JOIN / GROUP BY / HAVING / 集合运算 / CTE），
    /// 已落位字段的形状不变。
    /// </summary>
    public sealed class SelectNode : SqlNodeBase, IWithStatement
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (Items != null)
            {
                for (int i = 0; i < Items.Count; i++)
                {
                    children.Add(Items[i].Expression);
                }
            }

            if (From != null)
            {
                children.Add(From);
            }

            if (Where != null)
            {
                children.Add(Where);
            }

            if (GroupBy != null)
            {
                for (int i = 0; i < GroupBy.Count; i++)
                {
                    children.Add(GroupBy[i]);
                }
            }

            if (Having != null)
            {
                children.Add(Having);
            }

            if (OrderBy != null)
            {
                for (int i = 0; i < OrderBy.Count; i++)
                {
                    children.Add(OrderBy[i].Expression);
                }
            }

            if (With != null)
            {
                for (int i = 0; i < With.Count; i++)
                {
                    children.Add(With[i]);
                }
            }


            return children;
        }

        /// <summary>投影列表。空列表 = <c>SELECT *</c>（M1 未用时才会出现，正常路径由 Metadata 展开全列）。</summary>
        public IList<SelectItem> Items { get; private set; }

        /// <summary>数据源。</summary>
        public FromNode From { get; set; }

        /// <summary>WHERE 条件树。null = 无 WHERE。</summary>
        public SqlNodeBase Where { get; set; }

        /// <summary>
        /// GROUP BY 列列表（有序，V19）。空 = 无 GROUP BY。
        /// 每个元素是一列分组键表达式（如 <c>b.LotNo</c>），多列分组按声明顺序渲染。
        /// </summary>
        public IList<SqlNodeBase> GroupBy { get; private set; }

        /// <summary>
        /// HAVING 条件树（V19）。null = 无 HAVING。与 WHERE 同构，多次调用按 AND 叠加。
        /// </summary>
        public SqlNodeBase Having { get; set; }

        /// <summary>ORDER BY 列表（有序）。</summary>
        public IList<OrderByItem> OrderBy { get; private set; }

        /// <summary>是否 SELECT DISTINCT。</summary>
        public bool IsDistinct { get; set; }

        /// <summary>
        /// 是否允许渲染成<b>没有 FROM</b> 的 SELECT（默认 <c>false</c> = 沿用「缺数据源直接抛」）。
        /// <para>
        /// 只有<b>存在性探测</b>一个场景需要：<c>Any()</c> 渲染成
        /// <c>SELECT CASE WHEN EXISTS (…) THEN 1 ELSE 0 END</c>，最外层没有数据源
        /// （见 <c>Api/ExistsProbe.cs</c>）。
        /// </para>
        /// <para>
        /// ★ 为什么必须是<b>显式开关</b>而不是把守卫放宽：那个 <c>throw</c> 是「上游漏了表信息」的
        /// 唯一报警点，放宽会让真 bug 变成一条静默的 <c>FROM dual</c> / 无源查询。
        /// 五家里只有 Oracle 的 SELECT 语法强制要 FROM，它在渲染时补 <c>FROM dual</c>。
        /// </para>
        /// </summary>
        public bool AllowNoFrom { get; set; }

        /// <summary>跳过的行数（OFFSET）。null = 不生成。</summary>
        public int? Skip { get; set; }

        /// <summary>取的行数（LIMIT/FETCH）。null = 不生成。</summary>
        public int? Take { get; set; }

        /// <summary>
        /// 语句级锁目标列表（主计划 §4.15，语句级锁）。空 = 无 <c>FOR UPDATE</c> 子句。
        /// <para>
        /// SQL Server 不用（走表级提示 <c>FromNode.LockType</c>）；
        /// PG/MySQL 取其中的 <see cref="LockTarget.Alias"/> 渲染 <c>FOR UPDATE OF a, b</c>；
        /// Oracle 取 <c>别名 + 列名</c> 渲染 <c>FOR UPDATE OF "a"."Id"</c>（V52 A3）。
        /// </para>
        /// <para>
        /// ★ <b>V52 A1</b>：本字段是「投影节点搬运清单」的一员 ——
        /// <c>Select</c> 会新建另一个 <c>SelectNode</c>（<c>QueryBuilder.SelectCore</c> /
        /// <c>MultiTableQueryBuilder.Select</c> / <c>SubQueryJoinBuilder.Select</c> 三处），
        /// 漏搬即<b>静默丢锁</b>（P0-b①：PG/MySQL/Oracle 一条锁都不输出，不报错）。
        /// 与 <see cref="LockType"/> 必须同搬。
        /// </para>
        /// </summary>
        public IList<LockTarget> ForUpdateTargets { get; private set; }

        /// <summary>
        /// 语句级锁类型（主计划 §4.15 / V50B §4）：决定 <c>FOR UPDATE</c> 之后是否追加
        /// <c> NOWAIT</c>（<c>ForUpdateNoWait</c>）或 <c> SKIP LOCKED</c>（<c>ForUpdateSkipLocked</c>）。
        /// 仅当 <see cref="ForUpdateTargets"/> 非空时有意义（两者同生命周期，搬运也必须同搬）。
        /// <para>
        /// ★ 与 <c>FromNode.LockType</c> 的分工：后者是<b>表级</b>提示（SQL Server 的 <c>WITH (…)</c> 用），
        /// 本属性是<b>语句级</b>子句（PG/MySQL/Oracle 的 <c>FOR UPDATE</c> 用）。
        /// </para>
        /// <para>
        /// ★ PG/MySQL/Oracle 的语法只允许<b>一个</b>等待修饰 ⇒ 同一语句内所有 ForUpdate 族目标必须同型，
        /// 由构建器（<c>QueryBuilder</c> / <c>MultiTableQueryBuilder</c>）校验，不同型直接抛。
        /// </para>
        /// </summary>
        public LockType LockType { get; set; }

        /// <summary>
        /// WITH 子句的 CTE 定义列表（主计划 §4.7）。空 = 无 WITH。
        /// 有序（按依赖拓扑排好序），渲染为 <c>WITH [RECURSIVE] cte1 AS (...), cte2 AS (...)</c>。
        /// </summary>
        public IList<CteNode> With { get; private set; }

        /// <summary>
        /// 构造一个空的 SELECT 语句节点。
        /// </summary>
        public SelectNode()
        {
            Items = new List<SelectItem>();
            GroupBy = new List<SqlNodeBase>();
            OrderBy = new List<OrderByItem>();
            ForUpdateTargets = new List<LockTarget>();
            With = new List<CteNode>();
        }

        /// <summary>
        /// 浅拷贝本节点（子节点共享引用）。
        /// <para>
        /// 抽出来的唯一动机：<see cref="CloneWithTake"/> 与 <see cref="CloneForLast"/> 都需要
        /// 「逐字段搬运」这份清单。两份各写一遍迟早漂移，而漏搬一个字段（比如 <c>With</c>
        /// 或 <c>ForUpdateTargets</c>）就是一次<b>静默丢子句</b>——不报错、SQL 只是少了点什么。
        /// </para>
        /// </summary>
        private SelectNode ShallowClone()
        {
            SelectNode copy = new SelectNode();

            copy.From = From;
            copy.Where = Where;
            copy.Having = Having;
            copy.IsDistinct = IsDistinct;
            copy.Skip = Skip;
            copy.Take = Take;
            copy.AllowNoFrom = AllowNoFrom;
            copy.LockType = LockType;

            for (int i = 0; i < Items.Count; i++)
            {
                copy.Items.Add(Items[i]);
            }

            for (int i = 0; i < GroupBy.Count; i++)
            {
                copy.GroupBy.Add(GroupBy[i]);
            }

            for (int i = 0; i < OrderBy.Count; i++)
            {
                copy.OrderBy.Add(OrderBy[i]);
            }

            for (int i = 0; i < ForUpdateTargets.Count; i++)
            {
                copy.ForUpdateTargets.Add(ForUpdateTargets[i]);
            }

            for (int i = 0; i < With.Count; i++)
            {
                copy.With.Add(With[i]);
            }

            return copy;
        }

        /// <summary>
        /// <b>浅拷贝</b>本节点，并剥掉「结果集级」子句（ORDER BY / 分页 / 锁 / WITH）——
        /// 用于把一条查询包成<b>派生表</b>再在外层做标量聚合（<c>Count()</c> 数分组数/去重行数）。
        /// <para>
        /// <b>为什么这几项必须剥</b>：
        /// <list type="bullet">
        /// <item><c>ORDER BY</c> / 分页：对「数多少行」没有意义，某些方言在派生表里还直接报语法错；</item>
        /// <item><c>FOR UPDATE</c>：锁不该跟着一条只读计数走；</item>
        /// <item><c>WITH</c>：CTE 定义<b>不能</b>写在派生表里（<c>FROM (WITH … SELECT …)</c> 五家全非法），
        /// 必须由调用方提升到外层语句 —— 所以这里清掉，而不是悄悄留在原地。</item>
        /// </list>
        /// </para>
        /// </summary>
        /// <returns>可安全包进派生表的副本。</returns>
        /// <param name="keepPaging">
        /// <b>true</b> = 保留 <c>ORDER BY</c> / <c>Skip</c> / <c>Take</c>。<b>这是必须的</b>：
        /// 分页<b>改变行数</b>，而「数有多少行」「有没有行」的语义都建立在<b>分页之后</b>的结果集上
        /// （<c>q.Take(10).Count()</c> 必须是 10，不是全表行数）。另外 <c>OFFSET</c> 在五家都要求
        /// <c>ORDER BY</c>，剥了排序会让派生表直接语法错。
        /// <para>
        /// <b>false</b> = 剥掉排序与分页。只适用于<b>确定没有分页</b>的场景（纯聚合），
        /// 省掉一次无意义的排序。
        /// </para>
        /// </param>
        internal SelectNode CloneForDerivedAggregate(bool keepPaging)
        {
            SelectNode copy = ShallowClone();

            if (!keepPaging)
            {
                copy.OrderBy.Clear();
                copy.Skip = null;
                copy.Take = null;
            }

            // 锁：派生表里没有意义，且多数方言不允许子查询带 FOR UPDATE。
            copy.ForUpdateTargets.Clear();
            copy.LockType = LockType.None;

            // WITH：CTE 定义不能写在派生表里（五家全非法），由调用方提升到外层。
            copy.With.Clear();

            return copy;
        }

        /// <summary>
        /// <b>浅拷贝</b>本节点（子节点共享引用），并把 <c>Take</c> <b>收窄</b>到
        /// <paramref name="take"/> —— 用于 <c>First</c> / <c>Single</c> 族「只读 N 行」。
        /// <para>
        /// <b>为什么不就地改 <c>Take</c></b>：builder 的 <c>_node</c> 是链上共享的，
        /// 就地改会让「同一个 builder 调一次 First 之后，后续 ToList 也只回一行」——
        /// 而且 <c>_node</c> 是 <c>readonly</c>，本来也只能克隆。
        /// </para>
        /// <para>
        /// <b>为什么是 min 而不是直接赋值</b>：用户可能已经写过 <c>.Take(0)</c> / <c>.Take(3)</c>。
        /// 此时 <c>First()</c> 的语义是「在这个已限行的结果里取第一行」——
        /// <c>Take(0)</c> 必须仍然返回空集（否则 <c>First</c> 该抛却不抛），
        /// <c>Take(3)</c> 收窄到 1 才是对的。任何「放大」都会改变结果集。
        /// </para>
        /// </summary>
        /// <param name="take">期望的最大行数（必须 ≥ 0）。</param>
        /// <returns>新的 SELECT 节点（<c>Take</c> 已收窄）。</returns>
        internal SelectNode CloneWithTake(int take)
        {
            SelectNode copy = ShallowClone();
            copy.Take = Take.HasValue && Take.Value < take ? Take.Value : take;
            return copy;
        }

        /// <summary>
        /// <b>浅拷贝</b>本节点，并把它改写成「与原查询行序相反、只取一行」的形态 ——
        /// 用于 <c>Last</c> / <c>LastOrDefault</c> 族。
        /// <para>
        /// <b>原理</b>：一行 SQL 只能从头取（<c>LIMIT 1</c> / <c>TOP (1)</c> /
        /// <c>FETCH FIRST 1 ROWS ONLY</c>，没有通用的「取尾」），所以「最后一行」
        /// = 把 <c>ORDER BY</c> 整条倒过来之后的<b>第一行</b>。
        /// 每个排序项的方向与 NULL 排位都要反转，见 <see cref="OrderByItem.Reverse"/>。
        /// </para>
        /// <para>
        /// <b>前置条件由 <c>LastGuard</c> 在构建期把关</b>（必须有 ORDER BY、且不能已有
        /// <c>Skip</c>/<c>Take</c>），本方法不做否决 —— 节点层只管形状，语义防线在 Api 层。
        /// 因此这里只需要把 <c>Take</c> 钉成 1（取尾必须限一行）；<c>Skip</c> 保持原样，
        /// 理由见方法内注释。
        /// </para>
        /// </summary>
        /// <returns>新的 SELECT 节点（排序项已反转、只取 1 行）。</returns>
        internal SelectNode CloneForLast()
        {
            SelectNode copy = ShallowClone();

            copy.OrderBy.Clear();
            for (int i = 0; i < OrderBy.Count; i++)
            {
                copy.OrderBy.Add(OrderBy[i].Reverse());
            }

            // ★ 故意<b>不</b>清 Skip：LastGuard 已保证它进来时是 null，而万一那道防线将来被绕过，
            //   保留原值至少会让「跳过 N 行」这个用户意图还留在 SQL 里（能被看出来是错的）；
            //   主动清掉反倒是把一条子句静默吞了 —— 与本项目「绝不静默」相悖。
            //   Take 无法同样处理（取尾必须限 1 行），它由 LastGuard 兜底。
            copy.Take = 1;

            return copy;
        }
    }
}
