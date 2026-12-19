using System;
using WaahDBL.Metadata;

namespace WaahDBL
{
    /// <summary>
    /// 表位（V29）：FROM 子句里<b>一个数据源</b>的声明，也就是 SQL 里 <c>表名 [AS 别名]</c> 的那两件套。
    /// <para>
    /// <b>为什么要有它</b>：本库此前的「表位」只有<b>别名</b>一格，没有<b>表名</b>这一格
    /// （表名一律靠 <c>[Table]</c> 特性回查）。于是 CTE 作为数据源时无处安放它的名字 ——
    /// 退化成用类名当表名，渲染出 <c>FROM [CteMap]</c> 这种静默错 SQL。
    /// 把「名字 + 别名」两件套显式化，CTE 就只是<b>表位的一种</b>，不再是独立的一套 API。
    /// </para>
    /// <para>
    /// <b>表位不含类型</b>（与 SQL 一致：<c>FROM cte AS m, tb AS j</c> 里没有类型）。
    /// 类型由 <c>From&lt;T1, T2&gt;(…)</c> 的<b>位置泛型</b>给 —— 这也是
    /// <c>db.Slot&lt;T&gt;("j")</c> 被删掉的原因（V29 三轮 A）。
    /// </para>
    /// <para>
    /// <b>两个入口</b>（V32 收敛后）：
    /// <list type="table">
    /// <listheader><term>写法</term><description>含义</description></listheader>
    /// <item><term><c>db["j"]</c></term><description>物理表位（索引器糖）</description></item>
    /// <item><term><c>ctes["CTE_MAP", "m"]</c></term><description>CTE 表位 + <b>把定义区一起带上</b>（自动挂 WITH）</description></item>
    /// </list>
    /// <b>V32 删掉了「静态 CTE 表位」</b>（原 <c>db.Slot(名, 别名)</c>）：它不带定义区、
    /// 「看着像表、其实是 CTE」，且其存在前提（递归自引用时定义还没构造出来）已被
    /// 「先声明集合、再装载定义」消除 —— 自引用直接用 <c>ctes[本名, 别名]</c>。
    /// </para>
    /// </summary>
    /// <summary>
    /// 临时表的<b>存活探针</b>：表位拿到的是一份引用，靠它判断「这张表还在不在」。
    /// <para>
    /// <b>为什么表位需要这个</b>：表位里只有一个名字（加上 schema 覆盖）。
    /// 而 MySQL / PostgreSQL / SQLite 上临时表是<b>遮蔽</b>同名实体表的 ——
    /// 临时表一旦被释放，同一个名字就落到业务表上：查询<b>不会报错</b>，只是数据悄悄换了张表。
    /// 所以只要有人拿旧表位拼 SQL，就必须当场拒绝，不能指望数据库报错。
    /// </para>
    /// <para>非临时表表位（物理表 / CTE）恒无探针 —— 它们没有「被我们自己删掉」这回事。</para>
    /// </summary>
    internal interface ITempTableGuard
    {
        /// <summary>表是否已被删除（推迟中的删除不算）。</summary>
        bool IsDropped { get; }

        /// <summary>
        /// 向数据库确认表<b>仍然存在</b>；不存在 ⇒ 抛 <see cref="InvalidOperationException"/>。
        /// <para>
        /// 与 <see cref="IsDropped"/> 分工不同：那位只知道「<b>我们</b>删过没有」，
        /// 对「表被外部删掉」无能为力 —— 而那正是表位漂移到同名实体表的入口。
        /// 本方法代价是<b>一次元数据往返</b>，故仅在
        /// <see cref="WaahDBLOptions.VerifyTempTableExistsOnUse"/> 开启时才被调用。
        /// </para>
        /// </summary>
        void VerifyExists();
    }

    /// <summary>
    /// 一个「表位」（V88）：持有一张临时表/CTE 在当前查询里的<b>名字与别名</b>，并负责它的生命周期。
    /// <para>
    /// 表位存在的理由是<b>名字必须唯一且可回收</b>：同一 Context 里重复声明同名临时表会互相覆盖，
    /// 而名字写死在调用点又会让并发查询撞车。调用方拿到的是这个对象，不是字符串。
    /// </para>
    /// </summary>
    public sealed class TableSlot
    {
        private readonly string _cteName;
        private readonly string _alias;
        private readonly CteSet _set;
        private readonly string _physicalName;
        private readonly string _schema;
        private readonly bool _hasSchemaOverride;
        private readonly bool _isTemp;
        private readonly ITempTableGuard _guard;

        /// <summary>构造表位（统一入口；外部请用静态工厂）。</summary>
        /// <param name="cteName">CTE 名；null / 空 = 物理表位。</param>
        /// <param name="alias">表别名；物理表位可为 null（= 不加限定），CTE 表位必须非空。</param>
        /// <param name="set">随表位携带的定义区；null = 不携带。</param>
        /// <param name="physicalName">物理表名覆盖；null / 空 = 用 <c>[Table]</c> 特性回查的默认表名。</param>
        internal TableSlot(string cteName, string alias, CteSet set, string physicalName)
            : this(cteName, alias, set, physicalName, null, false, false, null)
        {
        }

        /// <summary>构造表位（带 schema 覆盖与临时表标记）。</summary>
        /// <param name="cteName">CTE 名；null / 空 = 物理表位。</param>
        /// <param name="alias">表别名。</param>
        /// <param name="set">定义区。</param>
        /// <param name="physicalName">物理表名（临时表放的是方言映射后的真实名）。</param>
        /// <param name="schema">
        /// schema 覆盖；null = 沿用 <c>[Table]</c> 的默认 schema。
        /// <para>
        /// <b>为什么需要覆盖</b>：临时表的 schema 与实体表不同 ——
        /// SQL Server 的 <c>#tmp</c> <b>不能</b>带 schema（带了就报对象名无效）；
        /// MySQL 的临时表则<b>必须</b>带库名（连接无默认库时）。
        /// 两者都不能靠「实体 schema」推导，只能由临时表自己携带。
        /// </para>
        /// </param>
        /// <param name="isTemp">是否临时表表位（决定 INSERT 是否允许显式写自增列等）。</param>
        internal TableSlot(string cteName, string alias, CteSet set, string physicalName,
            string schema, bool isTemp)
            : this(cteName, alias, set, physicalName, schema, true, isTemp, null)
        {
        }

        /// <summary>
        /// 全参构造（唯一真正初始化字段的地方）。
        /// <para>
        /// <b>为什么要有 <paramref name="hasSchemaOverride"/> 这一位</b>：
        /// 「schema 是 null」与「没有 schema 覆盖」是两件事 ——
        /// 临时表在 SQL Server 上就是要<b>不带</b> schema，若只靠 null 判断，
        /// 渲染会回退到实体 schema，变成 <c>[dbo].[#t]</c> 而表根本不存在。
        /// </para>
        /// <para>
        /// <paramref name="guard"/>：临时表的存活探针（见 <see cref="ITempTableGuard"/>），
        /// 非临时表表位传 null。
        /// </para>
        /// </summary>
        private TableSlot(string cteName, string alias, CteSet set, string physicalName,
            string schema, bool hasSchemaOverride, bool isTemp, ITempTableGuard guard)
        {
            // ★ B19：别名必须是**单个标识符**。别名会被整体加引号渲染（`[a.b]` / `"a b"`），
            //   于是 "a.b" 变成一个**名字里带点**的表，而不是「schema 限定」——
            //   渲染不会报错，SQL 却指向一个不存在的对象（或更糟：悄悄指向别的东西）。
            //   挂在本构造（唯一初始化字段处）⇒ 三个公开构造全部覆盖。
            //   ⚠️ null 放行（物理表位可以不加别名，见参数文档）。
            IdentifierGuard.EnsureAlias(alias, "alias", "表位（db.From / db.Table / ctes[…]）");

            _cteName = cteName;
            _alias = alias;
            _set = set;
            _physicalName = physicalName;
            _schema = schema;
            _hasSchemaOverride = hasSchemaOverride;
            _isTemp = isTemp;
            _guard = guard;
        }

        /// <summary>
        /// CTE 引用名；null / 空 = 本表位指向物理表。
        /// <para>非空时渲染为 <c>cte_name [AS 别名]</c>（无 schema 前缀），物理表名与元数据全部让位。</para>
        /// </summary>
        public string CteName
        {
            get { return _cteName; }
        }

        /// <summary>表别名（列限定的依据）。</summary>
        public string Alias
        {
            get { return _alias; }
        }

        /// <summary>本表位是否指向一个 CTE。</summary>
        public bool IsCte
        {
            get { return !string.IsNullOrEmpty(_cteName); }
        }

        /// <summary>
        /// 物理表名覆盖（分表用）；null / 空 = 用 <c>[Table]</c> 特性回查的默认表名。
        /// <para>
        /// 只在物理表位（<c>IsCte == false</c>）上有意义。设了它，渲染时表名用它、
        /// <b>schema 沿用</b> <c>[Table]</c> 特性里的默认 schema，列结构也照旧 ——
        /// 即「同一实体类型映射到另一张结构相同的物理表」（如按月分表）。
        /// </para>
        /// </summary>
        public string PhysicalName
        {
            get { return _physicalName; }
        }

        /// <summary>
        /// 解析本表位的<b>最终物理表名</b>：带 <see cref="PhysicalName"/> 覆盖则用它，
        /// 否则用 <paramref name="table"/> 元数据里的默认表名（分表覆盖的单一收口，V78）。
        /// </summary>
        /// <param name="table">行类型元数据（提供默认表名）。</param>
        internal string ResolvePhysicalName(TableInfo table)
        {
            return string.IsNullOrEmpty(_physicalName) ? table.TableName : _physicalName;
        }

        /// <summary>
        /// 解析本表位的<b>最终 schema</b>：有覆盖用覆盖，否则用实体元数据里的 schema。
        /// <para>
        /// 临时表必须走覆盖：SQL Server 的 <c>#t</c> 不能带 schema，
        /// MySQL 的临时表必须带库名 —— 两者都与实体 schema 无关。
        /// </para>
        /// </summary>
        /// <param name="table">行类型元数据（提供默认 schema）。</param>
        internal string ResolveSchema(TableInfo table)
        {
            // ★ 必须用「有没有覆盖」判断，而不是「schema 是否为 null」：
            //   临时表在 SQL Server / PG / SQLite / Oracle 上就是**不要** schema 限定，
            //   若按 null 回退到实体 schema，会渲染成 "dbo"."#t" / "dbo"."hot" —— 表根本不存在。
            if (_hasSchemaOverride)
            {
                return _schema;
            }

            return table == null ? null : table.Schema;
        }

        /// <summary>
        /// 本表位是否指向<b>临时表</b>。
        /// <para>
        /// 影响两件事：① 渲染时用 <see cref="ResolveSchema"/> 的覆盖值；
        /// ② INSERT 允许显式写入自增列（临时表不复制自增语义，G2 守卫不适用）。
        /// </para>
        /// </summary>
        public bool IsTemp
        {
            get { return _isTemp; }
        }

        /// <summary>
        /// 本表位是否<b>显式声明了物理表名</b>（<c>db.Table("t")</c> / 分表覆盖）。
        /// <para>
        /// <b>为什么要问这个</b>：临时表会话丢失后，那个名字进了「失效名单」，
        /// 任何提到它的语句都会被拒（防静默落回同名业务表）。但 <c>db.Table("t")</c>
        /// 是用户<b>明确声明"我要物理表 t"</b> —— 这句话本身就否定了"我在用那张临时表"，
        /// 而且那张临时表已经随会话消失。所以它是失效名单的<b>唯一例外</b>
        /// （判据从这里一路上到 <c>RenderedSql.ExplicitPhysicalNames</c>）。
        /// </para>
        /// <para>
        /// 临时表表位<b>永远</b>不算（它就是那个名字的占用者）；
        /// <c>db["别名"]</c> 不带表名，也不算。
        /// </para>
        /// </summary>
        internal bool DeclaresPhysicalName
        {
            get { return !_isTemp && !string.IsNullOrEmpty(_physicalName); }
        }

        /// <summary>
        /// 临时表表位（由 <c>db.TempTable&lt;T&gt;()</c> 创建，用户不应直接调）。
        /// </summary>
        /// <param name="physicalName">方言映射后的真实名字（已含 <c>#</c> 前缀等）。</param>
        /// <param name="schema">schema 覆盖；SQL Server 传 null，MySQL 传库名。</param>
        /// <param name="alias">表别名；可为 null。</param>
        /// <param name="guard">存活探针（临时表对象自己）；用于在表被删后拒绝继续使用。</param>
        internal static TableSlot Temp(string physicalName, string schema, string alias, ITempTableGuard guard)
        {
            return new TableSlot(null, alias, null, physicalName, schema, true, true, guard);
        }

        /// <summary>
        /// <b>用之前先确认这张表还在</b>。
        /// <para>
        /// 所有「表位 → 表元数据」的入口（<c>From</c> / <c>InsertInto</c> / <c>Update</c> /
        /// <c>Delete</c> / <c>Upsert</c> / <c>Truncate</c>）都会调它一次。
        /// 不做这件事的后果不是报错，而是<b>查询结果悄悄漂移到同名实体表</b>。
        /// </para>
        /// <para>
        /// 两道检查，分工明确：
        /// <list type="number">
        /// <item><b>本地标记</b>（零成本）：表是被<b>我们</b>删的吗？—— 抓 <c>using</c> 结束后
        /// 仍拿着旧表位拼 SQL 的写法；</item>
        /// <item><b>回库探测</b>（一次往返，仅在
        /// <see cref="WaahDBLOptions.VerifyTempTableExistsOnUse"/> 开启时）：表<b>现在</b>还在吗？
        /// —— 抓「被外部 DROP / 别的工具清理」这类本地看不见的消失。</item>
        /// </list>
        /// 默认<b>只做第 1 道</b>：第 2 道要开连接，会让 <c>ToRendered()</c> 不再能离线渲染，
        /// 所以必须由用户显式打开（见该选项的说明）。
        /// </para>
        /// </summary>
        /// <param name="context">调用方上下文（读选项、拿连接）；传 null 则跳过回库探测。</param>
        /// <exception cref="InvalidOperationException">临时表已释放，或回库探测证明它已不存在。</exception>
        internal void EnsureUsable(WaahDBLContext context)
        {
            if (!_isTemp || _guard == null)
            {
                return;
            }

            if (_guard.IsDropped)
            {
                throw new InvalidOperationException(
                    "临时表表位 " + ToString() + " 已失效（表已被释放），不能再拼 SQL。"
                    + "这不是多余的检查：MySQL / PostgreSQL / SQLite 上临时表是**遮蔽**同名实体表的，"
                    + "临时表消失后同一个表名会落到业务表上 —— 继续用旧表位不会报错，"
                    + "只会静默读到（甚至改到）业务表，结果集凭空漂移。"
                    + "两条出路：① 把查询挪进 using 作用域内；② 确实要查实体表，就用 db.Table(表名) 显式指明。");
            }

            if (context != null && context.Options.VerifyTempTableExistsOnUse)
            {
                _guard.VerifyExists();
            }
        }

        /// <summary>
        /// 随表位携带的 CTE 定义区（只有 <c>ctes[…]</c> / <c>ctes.Slot(…)</c> 非 null）。
        /// <para>
        /// 「定义区随表位带入」= 组装 <c>From</c> 时把这些定义<b>按名幂等并入</b>语句的 WITH 列表
        /// （V29 R2：<c>.Ctes()</c> 因此可以删掉）。落点是 Core 把定义挂进 <c>SelectNode.With</c>，
        /// <b>不是</b> Provider 补 —— 渲染器只画 AST，不会反向扫树「发现」CTE。
        /// </para>
        /// </summary>
        internal CteSet Set
        {
            get { return _set; }
        }

        /// <summary>
        /// 物理表位（<c>db["j"]</c>）。
        /// </summary>
        /// <param name="alias">表别名；可为 null。</param>
        public static TableSlot Physical(string alias)
        {
            return new TableSlot(null, alias, null, null);
        }

        /// <summary>
        /// 物理表位 + <b>物理表名覆盖</b>（分表用，V78）。
        /// <para>
        /// <paramref name="physicalName"/> 覆盖 <c>[Table]</c> 特性回查的默认表名，
        /// schema 沿用默认、列结构照旧 —— 见 <see cref="PhysicalName"/>。
        /// 用户侧入口是 <c>db.Table(物理表名, 别名?)</c>，本工厂是其内部落点。
        /// </para>
        /// </summary>
        /// <param name="alias">表别名；可为 null。</param>
        /// <param name="physicalName">物理表名覆盖（非空）。</param>
        internal static TableSlot Physical(string alias, string physicalName)
        {
            return new TableSlot(null, alias, null, physicalName);
        }

        /// <summary>
        /// 把一串别名整体转成物理表位数组。
        /// <para>
        /// 用途：字符串形态的 <c>From&lt;T1, T2&gt;("a", "b")</c> 转调表位形态的内部构造。
        /// 字符串形态原样保留（既有 253 处调用 + 对外 API 兼容），表位形态是新增。
        /// </para>
        /// </summary>
        internal static TableSlot[] PhysicalArray(params string[] aliases)
        {
            if (aliases == null)
            {
                return new TableSlot[0];
            }

            TableSlot[] slots = new TableSlot[aliases.Length];
            for (int i = 0; i < aliases.Length; i++)
            {
                // ★ 别名非空必须构建期拦下（D288）：多表 From<T1,T2>("a", null) 会渲染成
                //   "FROM a, " 这种残缺 SQL，或者到驱动层才炸。
                if (aliases[i] == null)
                {
                    throw new ArgumentException(
                        "多表查询第 " + (i + 1) + " 张表的别名不能为 null。"
                        + "多表 From 要求每张表都给别名（否则无法写 Join 条件与列引用）。",
                        "aliases");
                }

                slots[i] = Physical(aliases[i]);
            }

            return slots;
        }

        /// <summary>
        /// CTE 表位（V32：<b>唯一</b>入口，必须携带定义区）。
        /// <para>
        /// 用户侧写法是 <c>ctes["CTE_MAP", "m"]</c>（<see cref="CteSet"/> 的两参索引器）。
        /// 定义区随表位带入语句 —— 这是「引用一个 CTE」与「让它的定义出现在 WITH 里」
        /// 合成一件事的机制。
        /// </para>
        /// <para>
        /// <b>为什么不再提供「不带定义区」的重载</b>：那种引用会渲染出「引用了却不存在于
        /// WITH 里」的名字，用途又只是绕开递归自引用的顺序问题 —— 而 V32 的声明/装载分离
        /// 已把该问题消除。
        /// </para>
        /// </summary>
        /// <param name="cteName">CTE 名（非空）。</param>
        /// <param name="alias">表别名（非空）。</param>
        /// <param name="set">随表位携带的定义区（非 null）。</param>
        internal static TableSlot Cte(string cteName, string alias, CteSet set)
        {
            if (string.IsNullOrEmpty(cteName))
            {
                throw new ArgumentNullException(
                    "cteName",
                    "CTE 表位必须给 CTE 名 —— 名字是它唯一的身份。");
            }

            if (string.IsNullOrEmpty(alias))
            {
                throw new ArgumentException(
                    "CTE 表位必须给别名（如 ctes[\"" + cteName + "\", \"m\"]）。"
                    + "别名不只是列限定用的简写：它是「这是一个 CTE 表位」与外层表位空间的唯一标记，"
                    + "缺了它 CTE 名就无从绑定。",
                    "alias");
            }

            return new TableSlot(cteName, alias, set, null);
        }

        /// <summary>
        /// 换一个别名：同一个数据源、另一个表位（<b>不可变</b>，原表位不受影响）。
        /// <para>
        /// 用途：同一个表在一次查询里叫 <c>o</c>、另一次查询里叫 <c>x</c> ——
        /// 别名是「引用方式」，属于查询而不属于表，所以这里返回新表位而不是改自己。
        /// </para>
        /// <para>
        /// ★ 必须<b>原样带走</b> schema 覆盖与临时表标记：临时表表位丢了这个标记，
        /// SQL Server 会渲染成 <c>[dbo].[#t]</c>（对象名无效）、INSERT 也会重新走自增守卫。
        /// </para>
        /// </summary>
        /// <param name="alias">新别名。</param>
        /// <returns>换了别名的表位。</returns>
        public TableSlot As(string alias)
        {
            return new TableSlot(_cteName, alias, _set, _physicalName, _schema, _hasSchemaOverride, _isTemp, _guard);
        }

        /// <summary>诊断用文本（<b>不是</b> SQL）：物理表位不含表名，故只能标出「物理表」+ 别名。</summary>
        public override string ToString()
        {
            if (IsCte)
            {
                return string.IsNullOrEmpty(_alias) ? _cteName : _cteName + " AS " + _alias;
            }

            string name = string.IsNullOrEmpty(_physicalName) ? "(物理表)" : _physicalName;
            return string.IsNullOrEmpty(_alias) ? name : name + " AS " + _alias;
        }
    }
}
