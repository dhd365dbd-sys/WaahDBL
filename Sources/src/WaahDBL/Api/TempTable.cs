using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using WaahDBL.Dialect;
using WaahDBL.Metadata;

namespace WaahDBL
{
    /// <summary>
    /// 临时表的索引定义（在 C# 语句里声明，不靠特性 —— 自由度更高）。
    /// </summary>
    /// <summary>
    /// 临时表的一个索引（内部数据载体）。
    /// <para>
    /// P37：原为 <c>public</c>，但构造函数是 internal、也没有任何公开 API 返回它 ——
    /// 用户既造不出也用不上，属于"公开面里的死代码"。按"公开面只留能用的东西"收回 internal。
    /// </para>
    /// </summary>
    internal sealed class TempTableIndex
    {
        internal TempTableIndex(string name, IReadOnlyList<ColumnInfo> columns)
        {
            Name = name;
            Columns = columns;
        }

        /// <summary>索引名（裸名，渲染时按方言加引用符）。</summary>
        public string Name { get; private set; }

        /// <summary>索引列（由表达式解析出的列元数据）。</summary>
        internal IReadOnlyList<ColumnInfo> Columns { get; private set; }
    }

    /// <summary>
    /// 临时表的<b>构建器</b>：先声明索引，再 <see cref="Create"/> 一次性建表。
    /// <para>
    /// <b>为什么索引必须在这里声明</b>：Oracle 的 GTT 在<b>表里有数据后</b>再建索引会报
    /// <c>ORA-14452</c>（实测），所以索引必须紧接建表、在写入任何数据之前执行 ——
    /// 由本构建器把「建表 + 建索引」合成一个步骤，用户没有机会插到中间。
    /// </para>
    /// </summary>
    /// <typeparam name="T">临时表的行类型（列名/类型/主键/自增都从这里来）。</typeparam>
    public sealed class TempTableBuilder<T> where T : class
    {
        private readonly WaahDBLContext _context;
        private readonly string _logicalName;
        private readonly TableInfo _table;
        private readonly List<TempTableIndex> _indexes = new List<TempTableIndex>();

        internal TempTableBuilder(WaahDBLContext context, string logicalName)
        {
            _context = context;
            _logicalName = logicalName;
            _table = MetadataCache.Get(typeof(T));
        }

        /// <summary>
        /// 声明一个索引（单列或复合列：<c>x =&gt; x.Status</c> / <c>x =&gt; new { x.A, x.B }</c>）。
        /// <para>必须在 <see cref="Create"/> 之前调用；建表后无法再补（Oracle 的 ORA-14452）。</para>
        /// </summary>
        /// <param name="name">索引名（裸名）。</param>
        /// <param name="column">索引列。</param>
        public TempTableBuilder<T> Index(string name, Expression<Func<T, object>> column)
        {
            return IndexCore(name, column);
        }

        // ★ 这里**没有** As(别名)：别名是「引用方式」，属于查询而不属于表。
        //   建表时就把别名焊死，会出现「同一张临时表在两个查询里要用不同别名」时无法表达的窘境
        //   （且 built 出来的对象是可变的，一处写错全局受污染）。
        //   正确写法是在使用处取一个别名视图：`db.From<T>(hot.As("o"))`（TempTable<T>.As 返回表位）。

        private TempTableBuilder<T> IndexCore(string name, Expression<Func<T, object>> columns)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentNullException("name", "db.TempTable 的索引名不能为空。");
            }

            IdentifierGuard.EnsureLogicalName(name, "name", "db.TempTable<T>().Index");

            IReadOnlyList<ColumnInfo> resolved = ResolveColumns(columns);
            _indexes.Add(new TempTableIndex(name, resolved));
            return this;
        }

        /// <summary>解析索引列表达式 → 列元数据（单列 / 匿名类型复合列）。</summary>
        private IReadOnlyList<ColumnInfo> ResolveColumns(Expression<Func<T, object>> columns)
        {
            if (columns == null)
            {
                throw new ArgumentNullException("columns");
            }

            List<ColumnInfo> result = new List<ColumnInfo>();
            Expression body = StripConvert(columns.Body);

            NewExpression composite = body as NewExpression;
            if (composite != null)
            {
                for (int i = 0; i < composite.Arguments.Count; i++)
                {
                    result.Add(ResolveOne(StripConvert(composite.Arguments[i])));
                }

                return result;
            }

            result.Add(ResolveOne(body));
            return result;
        }

        private ColumnInfo ResolveOne(Expression expression)
        {
            MemberExpression member = expression as MemberExpression;
            if (member == null)
            {
                throw new NotSupportedException(
                    "索引列只支持属性引用（x => x.Status 或 x => new { x.A, x.B }），"
                    + "实际是 " + expression.NodeType + "。",
                    "临时表索引",
                    _context.Dialect.Name,
                    null);
            }

            ColumnInfo info = _table.FindColumn(member.Member.Name);
            if (info == null)
            {
                throw new NotSupportedException(
                    "实体 " + typeof(T).Name + " 上不存在属性 " + member.Member.Name + "。",
                    "临时表索引",
                    _context.Dialect.Name,
                    null);
            }

            return info;
        }

        private static Expression StripConvert(Expression node)
        {
            UnaryExpression unary = node as UnaryExpression;
            while (unary != null && unary.NodeType == ExpressionType.Convert)
            {
                node = unary.Operand;
                unary = node as UnaryExpression;
            }

            return node;
        }

        /// <summary>
        /// <b>建表</b>（顺带建索引），返回可 <c>using</c> 的临时表对象。
        /// </summary>
        /// <returns>临时表（Dispose 时自动清理）。</returns>
        public TempTable<T> Create()
        {
            ITempTableDialect dialect = _context.Dialect as ITempTableDialect;
            if (dialect == null)
            {
                throw new NotSupportedException(
                    "方言 " + _context.Dialect.Name + " 不支持临时表（未实现 ITempTableDialect）。",
                    "临时表",
                    _context.Dialect.Name,
                    null);
            }

            // ★ 事务规则（实测依据）：
            //   Oracle 的 CREATE 是 DDL —— 会把用户事务隐式提交；其余四家的 CREATE 虽不提交，
            //   但会被回滚（PG/SS/SQLite）或不可回滚（MySQL），释放时的 DROP 语义也随之分叉。
            //   统一要求「建表在事务外」，语义可预测、五家一致。
            if (_context.GetOpenTransaction() != null)
            {
                throw new InvalidOperationException(
                    "不能在有活动事务时创建临时表。"
                    + (_context.Dialect is ITempTableDialect && dialect.TempTableDdlImplicitCommit
                        ? "方言 " + _context.Dialect.Name + " 的建表是 DDL，会隐式提交当前事务（用户数据会静默落库）。"
                        : "其余方言上建表会随事务回滚，导致释放时表已不存在、语义分叉。")
                    + "两条出路：① 把 db.TempTable(...) 挪到事务外；② 事务改在 using 内部开启。");
            }

            string mappedName = dialect.MapTempTableName(_logicalName);
            string schema = dialect.MapTempTableSchema(_table.Schema);

            // ★ 先登记「活表名册」再建表 —— 顺序是刻意的：
            //   若先建表、后登记，中间存在一个毫秒级窗口：表已在库里、名册还不知道它。
            //   此时另一个线程调用 DropOrphanTempTables 扫到它，就会把这张"刚出生"的表当残留删掉，
            //   建表调用随后返回、用户用到一半发现表没了（实测：残留清理用例并发跑时偶发 ORA-00942）。
            //   反过来"先登记后建表"最多多留一条无害的记录（建表失败时补一次注销）。
            // ★ <b>先读"之前是否已活着"，再 MarkAlive</b>（P41-c）。
            //   反过来（先 MarkAlive 再读）这个值<b>恒为 true</b> ⇒ 失败分支永不撤销 ⇒
            //   名字永久留在进程级存活册里，而 DropOrphanTempTables 靠它跳过"活表" ⇒
            //   库里残留的半成品永远不被清理（Oracle 上是永久垃圾），字典只增不减。
            bool trackerWasAlive = TempTableTracker.IsAlive(mappedName);
            TempTableTracker.MarkAlive(mappedName);

            // ★ 名字**先**登记（P41）：建表 DDL 的文本里已经有它，
            //   登记之后这条 CREATE 才会被判成「要临时表会话」，
            //   从而落在**已有临时表的那条连接**上 —— 否则 SetRoute 之后建的第二张表
            //   会落到另一个会话，同一个 Context 里出现两个会话，联表查询直接崩。
            // ★ 记下「是不是本次新加的」：同名重复创建时它<b>本来就在</b>，
            //   失败分支若无条件撤销，会把第一张成功表的名字也抹掉（P41-b）。
            bool nameAdded = _context.RegisterTempTableName(mappedName);

            bool tableCreated = false;

            try
            {
                // 走 ExecuteTempTableDdl：执行完就把「持有临时表的会话」钉在这条连接上。
                // 传 mappedName：这条 CREATE 成功后，同名的"失效"记录才被摘掉
                // （用户从「会话丢失」恢复的唯一正当途径，见 ExecuteTempTableDdl）。
                _context.ExecuteTempTableDdl(dialect.RenderCreateTempTable(
                    mappedName, schema, _table.Columns, _table.UniqueConstraints), mappedName);

                // ★ 走到这里 = 表是我建的（后面的索引失败也归我清理）。
                tableCreated = true;

                for (int i = 0; i < _indexes.Count; i++)
                {
                    TempTableIndex index = _indexes[i];
                    _context.ExecuteTempTableDdl(
                        dialect.RenderCreateTempIndex(mappedName, schema, index.Name, index.Columns));
                }
            }
            catch
            {
                // ★ <b>顺序要紧（P41-b）</b>：补删的 DROP 必须在<b>撤销名字之前</b>发 ——
                //   名字在册时它才被识别成"碰临时表"，才会发到**已钉住的会话**（半成品所在的库）。
                //   反过来先撤名字，这条 DROP 就按当前 route 发出去：清错库，
                //   而真正的半成品留在原会话里，下次同名建表撞"表已存在"。
                if (tableCreated)
                {
                    try
                    {
                        // 走 ExecuteTempTableDdl 而不是 Ado.ExecuteSql：即使名字已被撤销，
                        // 这条 DDL 也要落在建表的那条连接上。
                        _context.ExecuteTempTableDdl(dialect.RenderDropTempTable(mappedName, schema));
                    }
                    catch
                    {
                        // 吞掉：原始异常才是根因。
                    }
                }

                // 只撤**本次**登记的那一份：同名失败时第一张表还要靠它继续被识别成临时表。
                if (!trackerWasAlive)
                {
                    TempTableTracker.MarkDropped(mappedName);
                }

                if (nameAdded)
                {
                    _context.UnregisterTempTableName(mappedName);
                }

                throw;
            }

            // 表位不带别名：别名在使用处给（hot.As("o")），见上面关于「没有 As」的说明。
            // 表位带「存活探针」= 本对象：表被释放后，任何拿旧表位拼 SQL 的尝试都会当场被拒。
            TempTable<T> table = new TempTable<T>(_context, dialect, _logicalName, mappedName, schema);
            TableSlot slot = TableSlot.Temp(mappedName, schema, null, table);
            table.AttachSlot(slot);

            // ★ 登记到 Context：这是「保证删除」的最后一道防线。
            //   用户在 using 体内抛异常、忘了写 using、或事务没结束就退出作用域时，
            //   Dispose 未必跑得到 / 跑得成；Context 释放时会把登记表里剩下的全部尽力清掉。
            _context.RegisterTempTable(table);

            return table;
        }

        // ══════════════════════════════════════════════════════════════
        //  从查询建表（「临时表 = 一条 SELECT 的结果」）
        // ══════════════════════════════════════════════════════════════

        /// <summary>
        /// <b>按查询结果建临时表</b>（模式 A：列按位置对齐）。
        /// <para>
        /// 用法：<c>db.TempTable&lt;HotOrder&gt;("hot").CreateFrom(db.From&lt;Order&gt;("o").Where(…).Select(o =&gt; new HotOrder { … }))</c>。
        /// 表结构与 <typeparamref name="T"/> 一致（含 <see cref="Index"/> 声明的索引），
        /// 内容 = 查询结果的快照；返回的临时表随后与 <see cref="Create"/> 的产物完全等价。
        /// </para>
        /// <para>
        /// <b>最省事的写法是整实体投影</b>：源表与目标表同构时写 <c>.Select(o =&gt; o)</c> ——
        /// 它展开成「实体元数据顺序」的列，与建表列序天然一致，不用逐列抄一遍。
        /// 逐列投影 <c>new T { … }</c> 也支持，但列序由书写顺序决定，必须与目标列序一致。
        /// </para>
        /// <para>
        /// <b>为什么不是数据库的 <c>CREATE TABLE AS SELECT</c></b>（实测依据，不是偏好）：
        /// <list type="bullet">
        /// <item><b>Oracle 的 CTAS 不允许绑定变量</b>（<c>ORA-01027</c>，连
        /// <c>EXECUTE IMMEDIATE … USING</c> 也一样）—— 想按条件筛选就写不了参数化查询；</item>
        /// <item><b>Oracle 的 GTT 有数据后不能再建索引</b>（<c>ORA-14452</c>）——
        /// 而 CTAS 一建完表就有数据，等于永久放弃索引；</item>
        /// <item>SQL Server 根本没有 <c>CREATE TABLE AS SELECT</c>（只有 <c>SELECT … INTO</c>，
        /// 且同样不能带索引/主键）。</item>
        /// </list>
        /// 于是统一走「按 <typeparamref name="T"/> 结构建空表（含索引）→ <c>INSERT INTO … SELECT</c>
        /// 灌数」：五方言一条路径、参数可用、索引可用、失败时语义一致。
        /// </para>
        /// <para>
        /// <b>代价</b>：列由 <typeparamref name="T"/> 定义而不是由 SELECT 推导 ——
        /// 投影列的类型必须能放进 <typeparamref name="T"/> 对应的列（由数据库做隐式转换）。
        /// 想做「列类型随查询自动变」的表，那不是本 API 的语义（那种表也没有类型可供后续 <c>From&lt;T&gt;</c> 读）。
        /// </para>
        /// </summary>
        /// <typeparam name="TResult">SELECT 投影类型。</typeparam>
        /// <param name="select">已构建的投影查询（<c>db.From&lt;Src&gt;().Where(…).Select(…)</c>）。</param>
        /// <returns>已灌好数据的临时表（Dispose 时清理）。</returns>
        public TempTable<T> CreateFrom<TResult>(IProjection<TResult> select)
        {
            if (select == null)
            {
                throw new ArgumentNullException("select");
            }

            TempTable<T> table = Create();
            try
            {
                // 列清单：未显式声明 → 全部列（临时表目标含自增列）；列数在 InsertBuilder 里构建期校验。
                _context.InsertInto<T>(table.Slot).From(select).Execute();
                return table;
            }
            catch
            {
                table.DropQuietly();
                throw;
            }
        }

        /// <summary>
        /// <b>按查询结果建临时表</b>（模式 B：显式列映射）。
        /// <para>
        /// 用法：<c>db.TempTable&lt;HotOrder&gt;("hot").CreateFrom(db.From&lt;Order&gt;("o").Where(…), (h, o) =&gt; new { h.Id, h.Amount })</c>。
        /// 第一个 lambda 参数是<b>目标列占位</b>（<c>h.Id</c> = 目标表这一列），
        /// 第二个是源表；成员的顺序即插入列的顺序。
        /// </para>
        /// <para>
        /// 与模式 A 的区别：源查询可以<b>不投影</b>（<c>db.From&lt;Order&gt;()</c> 直接给），
        /// 列由 lambda 显式挑选，因此允许「源列比目标列多」「列名不同」「列来自表达式」。
        /// </para>
        /// </summary>
        /// <typeparam name="TSrc">源表实体类型。</typeparam>
        /// <param name="source">源查询（未投影的 <c>db.From&lt;TSrc&gt;()…</c>）。</param>
        /// <param name="mapping">列映射 lambda。</param>
        /// <returns>已灌好数据的临时表（Dispose 时清理）。</returns>
        public TempTable<T> CreateFrom<TSrc>(
            IFrom<TSrc> source,
            Expression<Func<T, TSrc, object>> mapping)
            where TSrc : class
        {
            if (source == null)
            {
                throw new ArgumentNullException("source");
            }

            if (mapping == null)
            {
                throw new ArgumentNullException("mapping");
            }

            TempTable<T> table = Create();
            try
            {
                IReadOnlyList<string> names = TryExtractMappingNames(mapping);
                InsertBuilder<T> insert = _context.InsertInto<T>(table.Slot);
                if (names != null)
                {
                    // 目标列 = mapping 的成员名。不先声明的话 InsertBuilder 会按「全部列」推断，
                    // 于是「只搬 3 列的映射」会撞上「目标 5 列」的列数校验。
                    insert.ColumnsByNames(names, "db.TempTable<T>().CreateFrom");
                }

                insert.From(mapping, source).Execute();
                return table;
            }
            catch
            {
                table.DropQuietly();
                throw;
            }
        }

        /// <summary>
        /// 从模式 B 的 mapping 里取出目标列名（<c>new { h.Id, h.Amount }</c> 的 <c>Id</c> / <c>Amount</c>）。
        /// <para>
        /// 拿不到（形态不是 <c>new { … }</c> / <c>new T { … }</c>）时返回 <c>null</c> ——
        /// 让 <see cref="InsertBuilder{T}.From{TSrc}(Expression{Func{T, TSrc, object}}, IFrom{TSrc})"/>
        /// 抛出它自己那条更完整的诊断，而不是在这里造一个次品错误。
        /// </para>
        /// </summary>
        private static IReadOnlyList<string> TryExtractMappingNames<TSrc>(Expression<Func<T, TSrc, object>> mapping)
            where TSrc : class
        {
            Expression body = StripConvert(mapping.Body);

            NewExpression anonymous = body as NewExpression;
            if (anonymous != null)
            {
                if (anonymous.Members == null)
                {
                    return null;
                }

                List<string> names = new List<string>(anonymous.Arguments.Count);
                for (int i = 0; i < anonymous.Members.Count; i++)
                {
                    names.Add(anonymous.Members[i].Name);
                }

                return names;
            }

            MemberInitExpression init = body as MemberInitExpression;
            if (init != null)
            {
                List<string> names = new List<string>(init.Bindings.Count);
                for (int i = 0; i < init.Bindings.Count; i++)
                {
                    MemberAssignment assignment = init.Bindings[i] as MemberAssignment;
                    if (assignment == null)
                    {
                        return null;
                    }

                    names.Add(assignment.Member.Name);
                }

                return names;
            }

            return null;
        }

    }

    /// <summary>
    /// 临时表的<b>兜底清理</b>契约（内部）。
    /// <para>
    /// <c>WaahDBLContext.Dispose</c> 会遍历登记表逐个调用它 —— 这是「using 一定删得掉」之外的最后保障：
    /// 用户忘了写 <c>using</c>、using 体内改了流程（<c>return</c> 前手工 <c>Dispose</c> 了 Context）、
    /// 或者在事务里调 <c>Drop()</c> 被推迟，都由这里收尾。
    /// </para>
    /// <para>
    /// 实现必须<b>吞掉所有异常</b>：清理是善后，任何抛出都会盖住用户真正关心的原始异常
    /// （Context.Dispose 常常在 <c>finally</c> 里）。幂等也是硬要求。
    /// </para>
    /// </summary>
    internal interface ITempTableCleanup
    {
        /// <summary>
        /// 方言映射后的<b>真实表名</b>（<c>#hot</c> / <c>TMP_abc</c> / <c>tmp_1</c>）。
        /// <para>
        /// ★ <b>路由判定的依据</b>（P38）：<c>WaahDBLContext</c> 用它在每条语句发出前
        /// 判断「这条 SQL 是不是碰了临时表」，从而强制走主库 —— 临时表只存在于创建它的会话连接上。
        /// 名字取<b>映射后</b>的：SQL 里出现的就是它，取逻辑名会一个也匹配不上。
        /// </para>
        /// </summary>
        string MappedName { get; }

        /// <summary>是否有「被推迟的删除」等待执行（事务未结束时 Drop 会推迟）。</summary>
        bool HasDeferredDrop { get; }

        /// <summary>
        /// 执行清理（幂等、绝不抛出），返回<b>这张表是否已经不在了</b>（P43）。
        /// <para>
        /// <b>为什么要返回布尔而不是 void</b>：调用方（<c>CleanupTempTables</c>）据此决定
        /// 「要不要把它从兜底名单里摘掉」。原先无论成败都摘 —— 于是<b>连接瞬断</b>导致 DROP 失败时，
        /// 这张表就永远退出了重试队列（下次事务结束 / Context 释放都不会再试）。
        /// 其余四家的临时表随会话消失，漏一次无所谓；<b>Oracle 的 GTT 是 schema 里的持久对象</b>，
        /// 漏一次就是库里一个永久 <c>TMP_</c> 垃圾表 —— 长期运行的 MES 会持续攒。
        /// </para>
        /// <para>
        /// true 的三种情形：① 本次删掉了；② 本来就已经删过（<c>_dropped</c>）；
        /// ③ 会话已丢（表随会话蒸发，再发 DROP 只会再抛一次）。
        /// false = 真的失败了（连接断 / 权限 / ORA-14452 有人占用），应当<b>留着下次再试</b>。
        /// </para>
        /// </summary>
        /// <returns>表是否已不在。</returns>
        bool CleanupBeforeContextDispose();

        /// <summary>
        /// <b>会话已经丢失</b>：连接被关闭 / 换成了新连接（P41）。
        /// <para>
        /// 临时表是会话级对象 —— 会话没了，表就没了（不是"被删"，是"随会话蒸发"）。
        /// 实现必须把自己标成不可用（<c>Slot</c> / <c>VerifyExists</c> 要抛明确原因），
        /// 并且<b>不要</b>再去发 DROP：新连接上没有这张表，DROP 只会再抛一次。
        /// </para>
        /// <para>与 <see cref="CleanupBeforeContextDispose"/> 同样吞掉所有异常。</para>
        /// </summary>
        void OnSessionLost();
    }

    /// <summary>
    /// 一个已创建的<b>临时表</b>：本身是表位（可传给 <c>From</c> / <c>InsertInto</c> / <c>Update</c> / <c>Delete</c>），
    /// 并在 <see cref="Dispose"/> 时自动清理。
    /// <para>
    /// <b>生命周期规则</b>（全部由实测支撑，见各方法注释）：
    /// 建表在事务外、释放在事务外、释放幂等（表不存在不报错）。
    /// </para>
    /// <para>
    /// <b>「一定删得掉」的边界</b>（诚实交代，别承诺做不到的事）：
    /// <list type="bullet">
    /// <item>正常退出 / 体内抛异常 ⇒ <c>Dispose</c> 立即删 ✓；</item>
    /// <item>忘了 <c>using</c> / 删除被推迟 ⇒ <c>WaahDBLContext.Dispose</c> 兜底删 ✓；</item>
    /// <item>有活动事务时 <c>Drop()</c> ⇒ <b>推迟</b>到事务结束后删（不抛、不残留）✓；</item>
    /// <item><b>进程崩溃 / 连接被强杀</b> ⇒ 兜底代码根本不会执行。四种方言上临时表是<b>会话级</b>的，
    /// 连接一断库自己就清了；<b>只有 Oracle</b>（GTT 是 schema 里的持久对象）会留下 <c>TMP_</c> 前缀的表，
    /// 需要人工清理 —— 这是唯一无法在本框架内消除的残留。</item>
    /// <item><b>连接池复用</b>：连接归还到池时<b>没有断</b>，临时表还挂在那个会话上。本库靠
    /// <see cref="WaahDBLContext.Dispose"/> 的兜底把它删掉（所以「忘了 using」通常不会漏），
    /// 但<b>进程崩溃</b>时那段兜底不会跑 —— 池里的旧连接随之失效，下次取到新连接就看不到了；
    /// <b>Oracle 不适用这条</b>：GTT 是 schema 里的对象，与连接无关。</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>长期运行的服务该做什么</b>：启动时（建连之后、业务开始之前）调一次
    /// <see cref="WaahDBLContext.DropOrphanTempTables"/>，把上一次进程崩溃留下的 <c>TMP_</c> 表清掉。
    /// <list type="bullet">
    /// <item><b>只有 Oracle 真的需要它</b> —— 其余四家是会话级的，孤儿表随连接消亡，
    /// 该 API 会直接返回 0（按方言能力判断，不是抛异常）。</item>
    /// <item><b>不能在事务内调用</b>：Oracle 的 <c>DROP</c> 是 DDL，会隐式提交用户事务；
    /// 其余方言的 DDL 会随事务回滚 —— 两头都不对，所以调用时直接抛。</item>
    /// <item><b>阈值别传 <c>TimeSpan.Zero</c></b>：那会把「刚建出来、正在用」的表也当成残留。
    /// 本进程内的表有存活登记册兜着，但<b>多进程共享同一 schema</b> 时登记册管不了别的进程 ——
    /// 传一个实际值（例如 <c>TimeSpan.FromHours(1)</c>）。</item>
    /// </list>
    /// </para>
    /// </summary>
    /// <typeparam name="T">行类型。</typeparam>
    public sealed class TempTable<T> : IDisposable, IAsyncDisposable, ITempTableCleanup, ITempTableGuard where T : class
    {
        private readonly WaahDBLContext _context;
        private readonly ITempTableDialect _dialect;
        private readonly string _mappedName;
        private readonly string _schema;
        private TableSlot _slot;
        private bool _dropped;
        private bool _dropDeferred;

        /// <summary>
        /// 会话已丢失（P41）：连接被关闭/替换，表随会话消失。
        /// <para>
        /// 与 <see cref="_dropped"/> 分开记：两者都让对象不可用，但<b>原因不同</b>，
        /// 报错必须说清是哪一种（"已释放"和"会话丢了"给用户的出路不一样）。
        /// </para>
        /// </summary>
        private bool _sessionLost;

        internal TempTable(WaahDBLContext context, ITempTableDialect dialect,
            string logicalName, string mappedName, string schema)
        {
            _context = context;
            _dialect = dialect;
            _mappedName = mappedName;
            _schema = schema;
            LogicalName = logicalName;
        }

        /// <summary>
        /// 挂上表位（建表后立刻调用一次）。
        /// <para>
        /// 之所以分两步：表位要带「存活探针」，而探针就是本对象 —— 先有对象才能造表位。
        /// </para>
        /// </summary>
        /// <param name="slot">表位。</param>
        internal void AttachSlot(TableSlot slot)
        {
            _slot = slot;
        }

        /// <summary>用户给的逻辑名（映射前的名字）。</summary>
        public string LogicalName { get; private set; }

        /// <summary>方言映射后的真实名字（如 <c>#hot</c> / <c>ORA$PTT_hot</c>）。</summary>
        public string MappedName
        {
            get { return _mappedName; }
        }

        /// <summary>
        /// 临时表的<b>表位</b>：传给 <c>db.From&lt;T&gt;(hot.Slot)</c> 等
        /// （也可直接写 <c>db.From&lt;T&gt;(hot)</c>，见隐式转换）。
        /// <para>
        /// <b>已释放后访问会抛</b>。这不是多余的保护：表位里只有一个表名，
        /// 而 MySQL / PostgreSQL / SQLite 上临时表是<b>遮蔽</b>同名实体表的 ——
        /// 临时表一旦消失，同一个表名就落到业务表上。若继续允许用旧表位拼 SQL，
        /// 用户会在毫无察觉的情况下<b>读到、甚至改到业务表</b>。
        /// 与其让数据库报「表不存在」（实际上不会报，因为同名实体表在），不如在这里明确拒绝。
        /// </para>
        /// </summary>
        /// <exception cref="InvalidOperationException">表已释放（见 <see cref="IsDropped"/>）。</exception>
        public TableSlot Slot
        {
            get
            {
                if (_dropped)
                {
                    throw new InvalidOperationException(CreateUnusableMessage("不能再当表位用"));
                }

                return _slot;
            }
        }

        /// <summary>
        /// 「这个临时表已经不能用」的统一报错（P41）—— <b>按原因分叉</b>。
        /// <para>
        /// 两种原因给用户的出路完全不同，混成一句话就是在误导：
        /// <list type="bullet">
        /// <item><b>已释放</b>（用户自己 <c>Drop()</c> 或 <c>using</c> 结束）⇒ 把查询挪回作用域内；</item>
        /// <item><b>会话丢失</b>（连接被关闭/替换）⇒ 表已随会话消失，只能<b>重建</b>，
        /// 而且"挪回作用域内"根本救不了 —— 会话没了就是没了。</item>
        /// </list>
        /// </para>
        /// </summary>
        /// <param name="action">调用方想做的事（拼进消息，便于定位是哪个入口）。</param>
        private string CreateUnusableMessage(string action)
        {
            if (_sessionLost)
            {
                return "临时表 " + LogicalName + "（物理名 " + _mappedName + "）" + action + "，"
                    + "但它所在的数据库会话已丢失 —— 连接被关闭或换成了新连接，临时表已随会话消失。"
                    + "临时表是会话级对象：换一条连接就是一个新会话，表不会跟过去。"
                    + "请重建临时表（新的 db.TempTable&lt;T&gt;().Create()）；"
                    + "并注意不要在读表期间切换路由、关闭连接或让连接被回收。";
            }

            return "临时表 " + LogicalName + " 已释放，" + action + "。"
                + "这不是多余的检查：MySQL / PostgreSQL / SQLite 上临时表是**遮蔽**同名实体表的，"
                + "临时表消失后同一个表名会落到业务表上 —— 继续用旧表位拼 SQL 会在无感知的情况下读到/改到业务表。"
                + "请把查询挪进 using 作用域内。";
        }

        /// <summary>
        /// 取一个<b>别名视图</b>：同一个临时表、另一个表位（<b>不改本对象</b>）。
        /// <para>
        /// 写法：<c>db.From&lt;T1, T2&gt;(hot.As("o"), db["c"]).InnerJoin&lt;T1, T2&gt;((o, c) =&gt; …)</c>。
        /// 别名是「这次查询里怎么称呼它」，所以属于<b>使用处</b>而不是建表处；
        /// 同一张临时表可以在一个查询里叫 <c>o</c>、下一个查询里叫 <c>x</c>，互不影响。
        /// </para>
        /// <para>
        /// <b>什么时候必须给别名</b>：参与联表（<c>From&lt;T1, T2&gt;</c>）时必给 ——
        /// 引擎按「ON 谓词的参数名 = 别名」绑定左右表。单表查询可以不加（列不加限定，SQL 更短）。
        /// </para>
        /// </summary>
        /// <param name="alias">别名（单个标识符）。</param>
        /// <returns>带别名的表位（生命周期仍归本对象，<c>Dispose</c> 照常清理）。</returns>
        public TableSlot As(string alias)
        {
            IdentifierGuard.EnsureAlias(alias, "alias", "TempTable<T>.As");
            return Slot.As(alias);
        }

        /// <summary>把临时表当表位用（<c>db.From&lt;T&gt;(hot)</c> 直接可用）。</summary>
        /// <param name="table">临时表。</param>
        public static implicit operator TableSlot(TempTable<T> table)
        {
            return table == null ? null : table.Slot;
        }

        /// <summary>
        /// <b>向数据库确认这张临时表仍然存在</b>，不存在就抛。
        /// <para>
        /// <b>什么时候需要它</b>：<see cref="IsDropped"/> 只反映「<b>我们</b>删过没有」。
        /// 若表是被<b>外部</b>删掉的（人工 <c>DROP</c>、清理工具、上一轮异常残留被清），
        /// 它仍然是 <c>false</c> —— 而在 MySQL / PostgreSQL / SQLite 上临时表<b>遮蔽</b>同名实体表，
        /// 表一消失，同一个表名就落到业务表上：查询<b>不报错</b>，只是读写悄悄换了张表。
        /// 想让每次使用都自动确认，打开
        /// <see cref="WaahDBLOptions.VerifyTempTableExistsOnUse"/>（代价是一次往返 + 渲染不再离线）。
        /// </para>
        /// <para>
        /// <b>只读</b>：五家都是发一条元数据查询（<c>OBJECT_ID</c> / <c>pg_class</c> /
        /// <c>SHOW CREATE TABLE</c> / <c>user_tables</c> / <c>sqlite_temp_master</c>），
        /// 不改任何数据与结构；表不存在时<b>只返回 false、不抛数据库异常</b>，由这里统一抛。
        /// </para>
        /// </summary>
        /// <returns>本对象（可链式：<c>Create().VerifyExists()</c>）。</returns>
        /// <exception cref="InvalidOperationException">表已被释放，或已不存在于数据库。</exception>
        public TempTable<T> VerifyExists()
        {
            if (_dropped)
            {
                throw new InvalidOperationException(CreateUnusableMessage("无从确认存在性"));
            }

            // ★ 必须拿「临时表会话」那条连接（P41-b）：默认的 GetOpenConnection() 按当前 route 走，
            //   表建在 A、切到 B 之后检查就会跑到 B —— 那里当然"不存在"，于是误报「表被外部删掉」。
            if (!_dialect.TempTableExists(
                _context.GetOpenConnection(true), _mappedName, _schema))
            {
                throw new InvalidOperationException(
                    "临时表 " + LogicalName + "（物理名 " + _mappedName + "）在数据库里已不存在 —— "
                    + "它被外部删掉了（人工 DROP / 清理工具 / 会话被重置），而本对象并不知道。"
                    + "此时绝不能再拿它的表位拼 SQL：MySQL / PostgreSQL / SQLite 上临时表是**遮蔽**"
                    + "同名实体表的，表消失后同一个名字会落到业务表上 —— 语句不会报错，"
                    + "只会静默读写业务表，结果集凭空漂移。"
                    + "请重建临时表，或改用 db.Table(表名) 显式指明要查的实体表。");
            }

            return this;
        }

        /// <summary>
        /// <b><see cref="VerifyExists"/> 的异步版</b>（P40）—— 一次真正的异步元数据往返。
        /// <para>
        /// <b>为什么需要它</b>：<c>VerifyExists()</c> 内部走同步 <c>ExecuteScalar</c>；
        /// 在 async 流程里调它就是在异步方法里做同步 IO（本库把这种写法当缺陷，D230）。
        /// 之前没有异步入口，async 调用方只能二选一：阻塞，或者放弃确认。
        /// </para>
        /// <para>
        /// <b>不做「假异步」</b>：方言若没实现 <see cref="ITempTableAsyncDialect"/>（第三方 provider），
        /// 这里<b>直接拒绝</b>并说明出路，而不是偷偷转调同步版 —— 那正是 D230 要消灭的形态。
        /// 五家内置 provider 都实现了，正常用不到这条异常。
        /// </para>
        /// </summary>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>本对象（可链式：<c>await CreateAsync().VerifyExistsAsync()</c>）。</returns>
        /// <exception cref="InvalidOperationException">表已被释放，或已不存在于数据库。</exception>
        /// <exception cref="NotSupportedException">当前方言未实现异步存在性探测。</exception>
        public async System.Threading.Tasks.Task<TempTable<T>> VerifyExistsAsync(
            System.Threading.CancellationToken cancellationToken = default(System.Threading.CancellationToken))
        {
            if (_dropped)
            {
                throw new InvalidOperationException(CreateUnusableMessage("无从确认存在性"));
            }

            ITempTableAsyncDialect asyncDialect = _dialect as ITempTableAsyncDialect;

            if (asyncDialect == null)
            {
                throw new NotSupportedException(
                    "当前方言 " + _context.Dialect.Name + " 没有实现异步临时表存在性探测（ITempTableAsyncDialect）。"
                    + "这不是用法错误，而是 provider 的能力缺口 —— 本库拒绝在异步方法里偷偷调同步版本。"
                    + "两条出路：① 该 provider 实现 ITempTableAsyncDialect（判据必须与同步版一致）；"
                    + "② 在同步流程里用 VerifyExists()。",
                    "临时表异步探测",
                    _context.Dialect.Name,
                    null);
            }

            // ★ 同同步版：必须是临时表会话（P41-b）。
            bool exists = await asyncDialect.TempTableExistsAsync(
                _context.GetOpenConnection(true), _mappedName, _schema, cancellationToken).ConfigureAwait(false);

            if (!exists)
            {
                // 消息与同步版逐字一致：同一个事实不该因为同步/异步而说得不一样。
                throw new InvalidOperationException(
                    "临时表 " + LogicalName + "（物理名 " + _mappedName + "）在数据库里已不存在 —— "
                    + "它被外部删掉了（人工 DROP / 清理工具 / 会话被重置），而本对象并不知道。"
                    + "此时绝不能再拿它的表位拼 SQL：MySQL / PostgreSQL / SQLite 上临时表是**遮蔽**"
                    + "同名实体表的，表消失后同一个名字会落到业务表上 —— 语句不会报错，"
                    + "只会静默读写业务表，结果集凭空漂移。"
                    + "请重建临时表，或改用 db.Table(表名) 显式指明要查的实体表。");
            }

            return this;
        }

        /// <summary>表位守卫的入口（与 <see cref="VerifyExists"/> 同一实现）。</summary>
        void ITempTableGuard.VerifyExists()
        {
            VerifyExists();
        }

        /// <summary>
        /// <b>清理</b>临时表（幂等：已删过或本就不存在都直接返回）。
        /// <para>
        /// <b>有活动事务时会「推迟」而不是抛</b>：DROP 是 DDL —— Oracle 上它会隐式提交用户事务
        /// （未提交的业务数据被静默落库），其余方言上它会被事务回滚（表反而留下）。
        /// 两条路都不可接受，所以既不能立即删、也不能不管：这里只做个标记，
        /// 真正的删除交给<b>事务结束</b>（Commit/Rollback 之后）或 <c>WaahDBLContext.Dispose</c>。
        /// </para>
        /// <para>
        /// 为什么不抛：<c>using</c> 退出时抛异常会让用户看到一条与业务无关的错误，
        /// 而表<b>照样留在库里</b>——既没解决问题，又盖住了原始异常。推迟清理两头都不误。
        /// </para>
        /// <para>想立刻确认表已消失，可读 <see cref="IsDropped"/>；想检查是否还在等，读 <see cref="IsDropDeferred"/>。</para>
        /// </summary>
        public void Drop()
        {
            if (_dropped)
            {
                return;
            }

            if (_context.GetOpenTransaction() != null)
            {
                _dropDeferred = true;   // 事务结束后由 Context 收尾（见 OnTransactionEnded/Aborted）
                return;
            }

            DropCore();
        }

        /// <summary>
        /// 表是否已被<b>本对象</b>删除（推迟中的不算）。
        /// <para>
        /// ⚠️ 它<b>只反映「我们自己删过没有」</b>：表若被外部删掉（人工 DROP / 清理工具 /
        /// 会话被重置），这里仍然是 <c>false</c>。想知道「现在还在不在」，用
        /// <see cref="VerifyExists"/>（一次往返），或打开
        /// <see cref="WaahDBLOptions.VerifyTempTableExistsOnUse"/> 让它自动检查。
        /// </para>
        /// </summary>
        public bool IsDropped
        {
            get { return _dropped; }
        }

        /// <summary>
        /// 删除是否被<b>推迟</b>（调用 <see cref="Drop"/> 时有活动事务，等事务结束/Context 释放时执行）。
        /// </summary>
        public bool IsDropDeferred
        {
            get { return _dropDeferred; }
        }

        /// <summary>真正发 DROP（假定事务已结束）。</summary>
        private void DropCore()
        {
            if (_dropped)
            {
                return;
            }

            _context.Ado.ExecuteSql(_dialect.RenderDropTempTable(_mappedName, _schema));
            _dropped = true;
            _dropDeferred = false;
            _context.UnregisterTempTable(this);
            TempTableTracker.MarkDropped(_mappedName);
        }

        /// <summary>是否有等待执行（被推迟）的删除。</summary>
        bool ITempTableCleanup.HasDeferredDrop
        {
            get { return _dropDeferred && !_dropped; }
        }

        /// <summary>
        /// <b>会话丢失</b>（P41）：标成不可用，且<b>不</b>尝试 DROP —— 新连接上没有这张表。
        /// </summary>
        void ITempTableCleanup.OnSessionLost()
        {
            _sessionLost = true;
            _dropped = true;
            _dropDeferred = false;

            // 名册也要撤：残留清理扫的是"库里的表"，这张已经不在了。
            TempTableTracker.MarkDropped(_mappedName);
        }

        /// <summary>
        /// 兜底清理（由 Context 在事务结束或自身释放时调用）。
        /// <para>吞掉所有异常：清理是善后，不能盖住用户真正关心的原始异常。</para>
        /// </summary>
        bool ITempTableCleanup.CleanupBeforeContextDispose()
        {
            if (_dropped)
            {
                return true;   // 早就删过了：对调用方而言"已经不在了"。
            }

            try
            {
                DropCore();
                return true;
            }
            catch
            {
                // 连接已断 / 权限不足 / 表已被外部删掉 —— 本次放弃，但**不谎报成功**：
                // 返回 false 让调用方把这张表留在重试队列里（P43）。

                // ★ 但"DROP 失败"不等于"表还在"（P44）。失败之后**再问一次库**：
                //   若表确实已经不在，就必须如实返回 true —— 否则这个"其实已经没了"的名字
                //   会永久占着 <c>_tempTableNames</c>，而 <c>ReleaseTempTableSessionIfIdle</c>
                //   要求"对象表与名字表都空"才拆钉子 ⇒ **会话钉子永远拆不掉** ⇒
                //   下一个 <c>BeginTransaction()</c> 仍然开在旧连接上 ⇒ 事务内业务 DML 写进旧库/旧租户。
                //   「DROP 报错但表已不存在」不是理论情况：连接瞬断时命令可能已在服务端执行完，
                //   客户端只丢掉了响应。
                if (IsVerifiablyGone())
                {
                    _dropped = true;
                    _dropDeferred = false;
                    TempTableTracker.MarkDropped(_mappedName);
                    return true;
                }

                return false;
            }
        }

        /// <summary>
        /// DROP 失败之后再确认一次「表到底还在不在」（P44）—— <b>只用于失败路径</b>。
        /// <para>
        /// 判据来自方言的 <see cref="ITempTableDialect.TempTableExists"/>（五家各一条元数据查询）。
        /// 返回 <c>true</c> 只在<b>确证不存在</b>时：查不到（false）⇒ 已经没了；
        /// 查询本身失败（连接断 / 读器开着 / 会话丢了）⇒ <b>不知道</b>，按"还在"处理（保守）。
        /// </para>
        /// <para>
        /// <b>为什么保守那一侧是对的</b>：把"还在"误判成"没了"会让名字被摘掉、钉子被拆掉，
        /// 后续提到这张表的语句被路由到另一个库 —— 若那边有同名业务表，就是<b>静默写错库</b>。
        /// 反过来把"没了"误判成"还在"，代价只是钉子多留一会儿（一次多余的重试）。
        /// </para>
        /// </summary>
        private bool IsVerifiablyGone()
        {
            try
            {
                // 必须拿「临时表会话」那条连接：默认 GetOpenConnection() 按当前 route 走，
                // 表建在 A、切到 B 之后去 B 检查，得到的"不存在"毫无意义（那正是
                // VerifyExists 注释里说的同一个坑）。
                return !_dialect.TempTableExists(_context.GetOpenConnection(true), _mappedName, _schema);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 释放（重复调用安全）。<b>与 <see cref="Drop"/> 的唯一区别：这里不抛。</b>
        /// <para>
        /// <b>为什么 Dispose 必须吞异常</b>：它几乎总在 <c>using</c> 的收尾里执行，
        /// 一旦抛出就会<b>顶掉 using 体内的原始异常</b> —— 用户看到"删表失败"，
        /// 真正的原因（约束冲突 / 连接断开）被盖住。这与 D257（<c>IDENTITY_INSERT OFF</c> 失败不顶原始异常）、
        /// D258（Rollback 失败不顶原始异常）是同一条原则，只是位置在 <c>Dispose</c>。
        /// </para>
        /// <para>
        /// 明确要"删不掉就报错"的调用方请用 <see cref="Drop"/>（它仍然抛）。
        /// 想知道表还在不在，读 <see cref="IsDropped"/> / <see cref="IsDropDeferred"/>。
        /// </para>
        /// </summary>
        public void Dispose()
        {
            DropQuietly();
        }

        /// <summary>
        /// <b>收尾用的静默删除</b>：吞掉失败，供 <b>四处</b>共用 ——
        /// <c>Dispose</c> / <c>DisposeAsync</c> / <c>IAsyncDisposable.DisposeAsync</c>，
        /// 以及 <see cref="TempTableBuilder{T}"/> 的两次"灌数失败清半成品"
        /// （<c>CreateFrom</c> 的模式 A / B）。
        /// <para>
        /// 灌数失败那条尤其不能抛：原始异常（列数不匹配、类型转换失败、查询本身报错）才是用户要看的，
        /// 让 DROP 的次生异常盖住它等于丢掉根因；而 Oracle 的 GTT 是 schema 里的持久对象，
        /// 不清理就会一直留在库中 —— 两个要求只能靠"吞掉异常但照常清理"同时满足。
        /// </para>
        /// <para>
        /// <b>为什么必须收敛成一处</b>：三处各写一份 try/catch 时，只要漏一处就是
        /// 「同步修了、异步没修」—— P37 复查正是这样：<c>Dispose()</c> 已经吞了，
        /// 两个 <c>DisposeAsync()</c> 还在直接 <c>Drop()</c>，
        /// 于是 <c>await using</c> 的下场与修复前完全一样（次生异常顶掉体内原始异常）。
        /// </para>
        /// <para>
        /// 吞掉的理由：连接已断 / Oracle 的 GTT 仍有行（ORA-14452）/ 权限不足 ——
        /// 都只能放弃，交由方言自身的会话清理（Oracle 还有启动期的 <c>DropOrphanTempTables</c>）。
        /// </para>
        /// <para>
        /// 用例在 Core 层（不连库）：<c>TempTableDisposeTests</c>
        /// （<c>TempTableTestDialect</c> + <c>FakeConnection.ExecuteThrows</c>，同步与异步各两条）。
        /// 不用真库的原因：SS / PG / SQLite 的 DROP 都是 <c>IF EXISTS</c>，删不存在的表会<b>成功</b>；
        /// 能真正复现"DROP 失败"的只有 Oracle 的 ORA-14452，造那个夹具的代价远高于一条假连接。
        /// </para>
        /// </summary>
        internal void DropQuietly()
        {
            try
            {
                Drop();
            }
            catch
            {
                // 保留原始异常 —— 这是收尾，不是业务动作。
            }
        }

        /// <summary>
        /// 释放（异步签名保持对称；实现内部为同步 DDL —— DROP 在五库都没有异步 API）。
        /// <para>想用 <c>await using</c> 请见 <see cref="IAsyncDisposable"/> 的显式实现。</para>
        /// </summary>
        public System.Threading.Tasks.Task DisposeAsync()
        {
            // ★ 与 Dispose 同一行为（DropQuietly）：DROP 在五库都没有异步 API，
            //   但"收尾不许抛"这条与同步版完全一致 —— 见 DropQuietly 的说明。
            DropQuietly();
            return System.Threading.Tasks.Task.CompletedTask;
        }

        /// <summary>
        /// <c>await using</c> 支持（与 <see cref="IDisposable"/> 的 <c>using</c> 等价）。
        /// <para>
        /// 显式实现：IAsyncDisposable 要求返回 <c>ValueTask</c>，而本类的
        /// <see cref="DisposeAsync"/> 返回 <c>Task</c>（与库内其余 <c>*Async</c> 一致）；
        /// 两者签名不同，只能一个走接口、一个走公有方法。
        /// </para>
        /// </summary>
        System.Threading.Tasks.ValueTask IAsyncDisposable.DisposeAsync()
        {
            // ★ await using 走这里 —— 与 DisposeAsync / Dispose 必须是同一行为。
            DropQuietly();
            return default(System.Threading.Tasks.ValueTask);
        }
    }
}
