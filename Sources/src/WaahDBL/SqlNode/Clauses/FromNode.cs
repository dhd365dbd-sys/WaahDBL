using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// 表池成员：一张「已由多表 <c>From&lt;T1,…,Tn&gt;(别名…)</c> 声明」的表（表名 + 别名）。
    /// <para>
    /// 只在 <see cref="FromNode.DeclaredTables"/> 里出现，不进入 <see cref="FromNode.Joins"/>。
    /// </para>
    /// </summary>
    public sealed class FromTableRef
    {
        /// <summary>架构/模式前缀（<c>dbo</c> / <c>public</c>）。null = 不生成前缀。</summary>
        public string Schema { get; private set; }

        /// <summary>数据库表名（已由 Metadata 层解析，非 CLR 类名）。</summary>
        public string TableName { get; private set; }

        /// <summary>表别名。</summary>
        public string Alias { get; private set; }

        /// <summary>
        /// CTE 引用名（当该表池位指向一个 CTE 而非物理表时非 null）。
        /// <para>
        /// 非 null 时 <see cref="Schema"/>/<see cref="TableName"/> 无意义，渲染为
        /// <c>cte_name [AS 别名]</c>（无 schema 前缀）。与 <see cref="FromNode.CteName"/> 同义，
        /// 只是挂在「表池成员」上 —— 多表逗号形态下每个成员各自可能是一个 CTE（V29）。
        /// </para>
        /// </summary>
        public string CteName { get; internal set; }

        /// <summary>
        /// 派生表源（当该表池位是「子查询派生表」而非物理表时非 null，主计划 V21 §阶段一）。
        /// 非 null 时 <see cref="Schema"/>/<see cref="TableName"/> 无意义，渲染为
        /// <c>(SELECT …) AS 别名</c>。由 <c>WithSubQuery</c> / <c>WithApply</c> 填充。
        /// </summary>
        public SqlNodeBase DerivedSource { get; internal set; }

        /// <summary>该位是否已被 JOIN / APPLY 消费（消费后不再作为逗号表重复渲染）。</summary>
        public bool IsConsumed { get; internal set; }

        /// <summary>
        /// 本成员的物理表名是<b>用户显式声明</b>的（<c>db.Table("t")</c> / 分表覆盖）。
        /// <para>与 <see cref="FromNode.ExplicitPhysicalName"/> 同义，只是挂在「表池成员」上 ——
        /// 多表链的逗号形态按表池渲染，失效名单的例外判据要能覆盖到它。</para>
        /// </summary>
        internal string ExplicitPhysicalName { get; set; }

        /// <summary>
        /// 该位是否是「<b>投影类占位</b>」（V49）：类型上没有 <c>[Table]</c> ——
        /// 它不是物理表，必须由 <c>WithSubQuery</c> / <c>WithApply</c> 绑定成派生表，
        /// 或本身是 CTE 引用（<see cref="CteName"/> 非空）。
        /// <para>
        /// <b>为什么要带上节点</b>：渲染出口不止一个（<c>MultiTableQueryBuilder</c> 的
        /// <c>Select</c> 之后会转到 <c>ProjectionBuilder</c>），守卫必须能<b>从节点</b>判定，
        /// 否则会漏掉出口（V49 首跑正是漏在投影链出口上）。
        /// </para>
        /// </summary>
        public bool IsProjectionPlaceholder { get; internal set; }

        /// <summary>构造表池成员。</summary>
        /// <param name="schema">架构前缀，可为 null。</param>
        /// <param name="tableName">数据库表名。</param>
        /// <param name="alias">表别名。</param>
        public FromTableRef(string schema, string tableName, string alias)
        {
            Schema = schema;
            TableName = tableName;
            Alias = alias;
        }
    }

    /// <summary>
    /// FROM 子句的数据源。单表时 <see cref="Joins"/> 为空；多表时承载 JOIN 树
    /// （主计划 §4.2）。JOIN 的左表永远是本节点（FROM 主表）。
    /// </summary>
    public sealed class FromNode : SqlNodeBase
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (SubQuery != null)
            {
                children.Add(SubQuery);
            }

            if (Joins != null)
            {
                for (int i = 0; i < Joins.Count; i++)
                {
                    children.Add(Joins[i]);
                }
            }

            if (DeclaredTables != null)
            {
                for (int i = 0; i < DeclaredTables.Count; i++)
                {
                    // 表池成员的派生源：FromTableRef 的字段（不是 SqlNodeBase 子类型），在宿主里展开。
                    // ★ 与上面 SubQuery / Joins 两段**同一个口径**：null 不是节点，不进序列。
                    //   `FromTableRef.DerivedSource` 在「物理表 / CTE 引用」时恒为 null
                    //   （只有逗号形态的派生表 `(SELECT …) AS x` 才有），所以
                    //   「FROM 里声明了多张物理表」的查询此前每张表都会往序列里塞一个 null。
                    //   ⚠️ 之前不出错，是**每个消费者都自觉在递归入口判了 null** ——
                    //   契约靠下游自觉而不是源头保证；新增一个照着「子节点都是真节点」写的
                    //   遍历器就会 NRE。判空放在这里，契约才名副其实。
                    SqlNodeBase derived = DeclaredTables[i].DerivedSource;
                    if (derived != null)
                    {
                        children.Add(derived);
                    }
                }
            }


            return children;
        }

        /// <summary>架构/模式前缀（<c>dbo</c> / <c>public</c>）。null = 不生成前缀。</summary>
        public string Schema { get; private set; }

        /// <summary>数据库表名（已由 Metadata 层解析，非 CLR 类名）。</summary>
        public string TableName { get; private set; }

        /// <summary>
        /// CTE 引用名（当本 FROM 是 CTE 数据源而非物理表时非 null，主计划 §4.7）。
        /// 非 null 时 <see cref="TableName"/>/<see cref="Schema"/> 无意义，渲染为 <c>cte_name [AS alias]</c>（无 schema 前缀）。
        /// </summary>
        public string CteName { get; internal set; }

        /// <summary>表别名。null = 不生成 AS 子句，列引用也不加限定。</summary>
        public string Alias { get; internal set; }

        /// <summary>
        /// 本数据源的物理表名是<b>用户显式声明</b>的（<c>db.Table("t")</c> / 分表覆盖），不是从
        /// <c>[Table]</c> 特性推出来的。null = 不是显式声明。
        /// <para>
        /// <b>唯一用途</b>：临时表会话丢失后，那个名字在「失效名单」里，任何提到它的语句都被拒。
        /// 而 <c>db.Table("t")</c> 是<b>显式表态</b>「我要物理表 t」，并且那张临时表已经随会话消失 ——
        /// 所以它是失效名单的<b>唯一例外</b>（见 <c>WaahDBLContext.EnsureNoLostTempTableReference</c>）。
        /// </para>
        /// <para>
        /// ★ <b>为什么标在节点上而不是按 SQL 文本猜</b>：文本层面
        /// <c>FROM "t"</c>（显式物理表）与 <c>FROM "t"</c>（临时表）<b>逐字相同</b>，
        /// 猜不出来。节点是唯一还知道"这个表名是谁声明的"的地方。
        /// </para>
        /// </summary>
        internal string ExplicitPhysicalName { get; set; }

        /// <summary>
        /// 由<b>表位</b>造 FROM 节点：CTE / 物理表一次判完，并把「显式物理表名」标记带过去。
        /// </summary>
        /// <param name="slot">表位（非 null）。</param>
        /// <param name="schema">已解析的 schema（调用方用 <c>slot.ResolveSchema(表元数据)</c>）。</param>
        /// <param name="tableName">已解析的表名（调用方用 <c>slot.ResolvePhysicalName(表元数据)</c>）。</param>
        /// <param name="alias">表别名。</param>
        internal static FromNode ForSlot(TableSlot slot, string schema, string tableName, string alias)
        {
            if (slot.IsCte)
            {
                return new FromNode(slot.CteName, alias);
            }

            FromNode node = new FromNode(schema, tableName, alias);
            node.ExplicitPhysicalName = slot.DeclaresPhysicalName ? slot.PhysicalName : null;
            return node;
        }

        /// <summary>
        /// 造<b>写目标</b>的 FROM 节点（INSERT / UPDATE / DELETE / UPSERT 的 Target）。
        /// </summary>
        /// <param name="schema">已解析的 schema。</param>
        /// <param name="tableName">已解析的表名。</param>
        /// <param name="targetSlot">目标表位（可为 null = 实体表）。</param>
        internal static FromNode ForTarget(string schema, string tableName, TableSlot targetSlot)
        {
            FromNode node = new FromNode(schema, tableName, null);
            if (targetSlot != null && targetSlot.DeclaresPhysicalName)
            {
                node.ExplicitPhysicalName = targetSlot.PhysicalName;
            }

            return node;
        }

        /// <summary>锁提示类型（主计划 §4.15）。默认 <see cref="LockType.None"/>。</summary>
        public LockType LockType { get; internal set; }

        /// <summary>JOIN 列表（有序，按声明顺序）。空 = 单表。</summary>
        public IList<JoinNode> Joins { get; private set; }

        /// <summary>
        /// 表池：多表 <c>From&lt;T1,…,Tn&gt;(别名…)</c> 声明的<b>全部</b>表（含主表，长度 = n）。
        /// <para>
        /// 单表 From / 子查询源 / CTE 源时为 <c>null</c>（= 非多表入口，渲染器不做形态判定）。
        /// 长度为 1 时等价于单表。
        /// </para>
        /// <para>
        /// <b>有意与 <see cref="Joins"/> 分离</b>：<c>Joins</c> 只装"已接入 FROM 的表"
        /// （供 <c>RenderFrom</c> 出 JOIN 关键字、PG 多表 DML 出逗号列表）；
        /// 表池只服务"<b>形态判定</b>"（全 JOIN / 全逗号，不混用）。
        /// 合并成一个字段会污染 PG 多表 UPDATE/DELETE 的逗号渲染路径。
        /// </para>
        /// </summary>
        public IList<FromTableRef> DeclaredTables { get; internal set; }

        /// <summary>
        /// 主表位是否是「<b>投影类占位</b>」（V49，单表链专用）：类型上没有 <c>[Table]</c>，
        /// 不是物理表，必须由 <c>WithSubQuery</c> 后置绑定成派生表。
        /// <para>
        /// 与 <see cref="FromTableRef.IsProjectionPlaceholder"/> 同一判据，只是单表链的
        /// 主表位就挂在本节点上（单表链不建表池）。守卫读它来决定「声明了占位却没绑定」。
        /// </para>
        /// </summary>
        public bool IsProjectionPlaceholder { get; internal set; }

        /// <summary>
        /// 子查询源（当本 FROM 是「派生表」而非物理表时非 null）。
        /// 非 null 时 <see cref="TableName"/> 等字段无意义，渲染为 <c>(SELECT …) AS 别名</c>。
        /// <para>
        /// <b>V49</b>：setter 由 <c>private</c> 放宽为 <c>internal</c> —— 单表链的
        /// <c>WithSubQuery</c> 要<b>后置</b>绑定派生表（<c>From&lt;占位类&gt;(别名)</c> 先建节点，
        /// <c>WithSubQuery</c> 再填源），无法走构造函数。与 <see cref="CteName"/> 的
        /// <c>internal set</c> 同构；渲染器仍读不到（它们不属于 <c>InternalsVisibleTo</c>）。
        /// </para>
        /// </summary>
        public SqlNodeBase SubQuery { get; internal set; }

        /// <summary>
        /// 构造 FROM 数据源。
        /// </summary>
        /// <param name="schema">架构前缀，可为 null。</param>
        /// <param name="tableName">数据库表名。</param>
        /// <param name="alias">表别名，可为 null。</param>
        public FromNode(string schema, string tableName, string alias)
        {
            Schema = schema;
            TableName = tableName;
            Alias = alias;
            Joins = new List<JoinNode>();
        }

        /// <summary>
        /// 构造「子查询源」FROM（派生表）。
        /// </summary>
        /// <param name="subQuery">子查询语句（SelectNode 或 SetOperationNode）。</param>
        /// <param name="alias">派生表别名（子查询源必须有别名）。</param>
        public FromNode(SqlNodeBase subQuery, string alias)
        {
            SubQuery = subQuery;
            Alias = alias;
            Joins = new List<JoinNode>();
        }

        /// <summary>
        /// 构造「CTE 引用」FROM（表位指向一个 CTE 名，V29 表位统一）。
        /// <para>
        /// <b>为什么必须是 public 构造函数</b>：<see cref="CteName"/> 的 setter 是 <c>internal</c>，
        /// 而 5 家 Provider 都不在 <c>InternalsVisibleTo</c> 名单里 —— 渲染器的表池路径
        /// （<c>RenderPoolTableSource</c>）要构造带 CTE 名的临时 <see cref="FromNode"/>，
        /// 只能经由构造函数写进去。
        /// </para>
        /// <para>
        /// 与 <see cref="FromNode(SqlNodeBase, string)"/> 的区别：那个第二参也是别名，
        /// 但第一参是 <c>SqlNodeBase</c>（派生表）。两者都传字面量 <c>null</c> 时会歧义 ——
        /// 本库无此调用（已核对），调用方传的都是有静态类型的变量。
        /// </para>
        /// </summary>
        /// <param name="cteName">CTE 名（非空）。</param>
        /// <param name="alias">表别名，可为 null。</param>
        public FromNode(string cteName, string alias)
        {
            CteName = cteName;
            Alias = alias;
            Joins = new List<JoinNode>();
        }
    }
}
