using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL.Dialect;
using WaahDBL.Execution;
using WaahDBL.Expressions;
using WaahDBL.Metadata;
using WaahDBL.SqlNode;

namespace WaahDBL
{
    /// <summary>
    /// UPSERT 构建链（V70，主计划 §5.8）。实体直传 <c>.Values(T)</c> / <c>.Values(IEnumerable&lt;T&gt;)</c>，
    /// 冲突键 <c>.On()</c>（有主键时可省略），冲突时的三种取舍 ——
    /// <c>.WhenMatched((existing, incoming) =&gt; …)</c>（写）、
    /// <c>.OnlyUpdateWhenChanged()</c>（仍写、但新旧相同时不写）、
    /// <c>.DoNothing()</c>（<b>完全不写</b>，D136）——
    /// 终止 <c>.Execute()</c> 返回 <see cref="UpsertResult"/>。
    /// <para>
    /// 三者的区别是<b>语句级</b>的，不是措辞差异：前两者都是 UPDATE（触发器、序列、行锁照旧），
    /// 只有 <c>.DoNothing()</c> 不产生写入。三者两两互斥，同时声明会在构建期抛。
    /// </para>
    /// <para>
    /// <b>为什么实体直传而非「列清单 + 位置值」</b>：位置对齐的写法是
    /// 「列错位」的温床 —— 匿名对象 <c>new { s.LotNo, s.Seq, s.Qty }</c> 与 <c>Values(lot, seq, 100)</c>
    /// 两处各写一遍列序，任何一处漏/错都会把值灌进错误的列且不报错。实体直传后列从
    /// <see cref="TableInfo.Columns"/> 自动推断（排除自增列），从根上杜绝位置错位。
    /// （Insert 侧原先保留的 <c>Values(params object[])</c> 已在 D194 删除，全库统一为实体直传。）
    /// </para>
    /// </summary>
    /// <typeparam name="T">实体类型（须带 <c>[Table]</c>）。</typeparam>
    public sealed class UpsertBuilder<T> where T : class
    {
        private readonly WaahDBLContext _context;
        private readonly TableInfo _table;
        private readonly TableSlot _slot;

        /// <summary>插入列（非自增列，按 <see cref="TableInfo.Columns"/> 顺序）。构造时确定。</summary>
        /// <summary>插入列（默认为全部非自增列；<see cref="Columns"/> 可覆盖，D273）。</summary>
        private IList<ColumnInfo> _insertColumns;

        /// <summary>收集的实体（单条或批量）。</summary>
        private readonly List<T> _entities;

        /// <summary>
        /// <c>.From(查询)</c> 的源（V92）。非 null 时 <see cref="_entities"/> 必为空 ——
        /// 两者是「从查询取数」与「从实体取数」两条互斥路径。
        /// </summary>
        private IProjectionNode _sourceQuery;

        /// <summary>显式冲突键列（未调 <c>.On()</c> 则为 null）。</summary>
        private IList<ColumnInfo> _conflictKeys;

        /// <summary>WhenMatched 的表达式（未调用则为 null）。</summary>
        private LambdaExpression _whenMatched;

        /// <summary>是否跳过无变化行。</summary>
        private bool _skipUnchanged;

        /// <summary>是否「冲突即跳过」（<c>.DoNothing()</c>，D136）。与 <see cref="_whenMatched"/> 互斥。</summary>
        private bool _doNothing;

        /// <summary>因批内重复冲突键被丢弃的行数（D137，只在 KeepFirst/KeepLast 时非 0）。</summary>
        private int _removedDuplicateRows;

        /// <summary>性能/策略配置。</summary>
        private readonly UpsertConfig _config;

        internal UpsertBuilder(WaahDBLContext context)
        {
            _context = context;
            _table = MetadataCache.Get(typeof(T));
            // ★ B54 / D328：只读视图不得作 UPSERT 目标。
            Dialect.ReadOnlyTargetGuard.EnsureWritable(_context.Dialect, _table, "UPSERT");
            _slot = null;
            _entities = new List<T>();
            _config = new UpsertConfig();

            // 列推断：插入列 = 所有非自增列。自增列（含自增主键）由数据库生成，不参与插入。
            // （临时表目标例外，见 ResolveInsertColumns。）
            _insertColumns = ResolveInsertColumns();
        }

        /// <summary>
        /// 表位构造（分表场景，V78）：写目标由表位给出（物理表名覆盖），列结构仍从 <typeparamref name="T"/> 取。
        /// <para>只接受物理表位；UPSERT 的 MERGE 语义只对物理表有意义，CTE 表位在此构建期否决。</para>
        /// </summary>
        internal UpsertBuilder(WaahDBLContext context, TableSlot slot)
        {
            if (context == null)
            {
                throw new ArgumentNullException("context");
            }

            if (slot == null)
            {
                throw new ArgumentNullException("slot");
            }

            if (slot.IsCte)
            {
                throw new WaahDBL.NotSupportedException(
                    "UPSERT（MERGE）只作用于物理表，不接受 CTE 表位。对查询结果做「插入或更新」无意义。",
                    "UPSERT",
                    context.Dialect.Name,
                    null);
            }

            // ★ 临时表存活检查。UpsertBuilder 不走 TableSlotResolver（它直接 MetadataCache.Get），
            //   所以必须在这里单独检查 —— 否则「释放后的旧表位」会在 UPSERT 上漏过去，
            //   静默把数据写进同名实体表。这是逐入口验证时实测发现的唯一漏点。
            slot.EnsureUsable(context);

            _context = context;
            _slot = slot;
            _table = MetadataCache.Get(typeof(T));
            // ★ B54 / D328：只读视图不得作 UPSERT 目标（表位构造重载）。
            Dialect.ReadOnlyTargetGuard.EnsureWritable(_context.Dialect, _table, "UPSERT");
            _entities = new List<T>();
            _config = new UpsertConfig();

            // 列推断：插入列 = 所有非自增列（临时表目标例外，见 ResolveInsertColumns）。
            _insertColumns = ResolveInsertColumns();
        }

        /// <summary>
        /// 本次 UPSERT 的目标是否<b>临时表</b>。
        /// <para>
        /// 临时表不复制「自增列由数据库生成」的语义：它的列是从实体结构建出来的普通列，
        /// 写入带 Id 的数据是常态。故插入列推断<b>不跳过自增列</b>，
        /// 冲突键也允许是自增列（往临时表里按 Id 去重合并是最常见的用法）。
        /// </para>
        /// </summary>
        private bool IsTempTarget
        {
            get { return _slot != null && _slot.IsTemp; }
        }

        /// <summary>插入列 = 全部列（临时表）或全部非自增列（实体表）。</summary>
        private List<ColumnInfo> ResolveInsertColumns()
        {
            List<ColumnInfo> columns = new List<ColumnInfo>();
            for (int i = 0; i < _table.Columns.Count; i++)
            {
                ColumnInfo column = _table.Columns[i];
                if (column.IsIdentity && !IsTempTarget)
                {
                    continue;
                }

                columns.Add(column);
            }

            return columns;
        }

        /// <summary>目标表的 schema：有表位就用表位的解析结果，否则用实体元数据。
        /// <para>
        /// <b>不能直接用 <c>_table.Schema</c></b>：临时表的 schema 与实体相反 ——
        /// SQL Server 的 <c>#t</c> 不能带 schema、MySQL 的临时表必须带库名。
        /// 漏了这一步会把临时表渲染成 <c>"dbo"."hot"</c>（PG / Oracle / SQLite 报对象不存在）。
        /// </para>
        /// </summary>
        private string TargetSchema
        {
            get { return _slot != null ? _slot.ResolveSchema(_table) : _table.Schema; }
        }

        /// <summary>目标表的物理名：表位带覆盖则用它，否则用 <c>[Table]</c> 的默认名。</summary>
        private string TargetTableName
        {
            get { return _slot != null ? _slot.ResolvePhysicalName(_table) : _table.TableName; }
        }

        /// <summary>
        /// 单条实体值。列从实体属性自动推断（排除自增列）。
        /// </summary>
        public UpsertBuilder<T> Values(T entity)
        {
            if (entity == null)
            {
                throw new ArgumentNullException("entity");
            }

            // ★ <b>两个方向都要拦</b>（D250）：<c>From</c> 里检查了「已有实体」，这里必须检查「已有源查询」——
            //   否则 <c>.From(q).Values(e)</c> 会静默丢掉 <c>e</c>（执行时按 <c>_sourceQuery != null</c> 优先走 From 分支）。
            //   「只拦一半」比「完全不拦」更糟：用户从一条方向收到过报错，会以为另一条方向也是安全的。
            EnsureNoFromSource("Values");

            // ★ Output 已经**按当时的实体列表构建过 node**（D263）：再加实体，
            //   那个 node 不会跟着更新 ⇒ ToList 回读的是旧批，新加的行被静默丢弃。
            EnsureNoPendingOutput("Values");

            _entities.Add(entity);
            return this;
        }

        /// <summary>
        /// 批量实体值。每行的列与单条一致（排除自增列）。
        /// </summary>
        public UpsertBuilder<T> Values(IEnumerable<T> entities)
        {
            if (entities == null)
            {
                throw new ArgumentNullException("entities");
            }

            // 同单条重载（D250 / D263）。
            EnsureNoFromSource("Values");
            EnsureNoPendingOutput("Values");

            foreach (T entity in entities)
            {
                if (entity == null)
                {
                    throw new ArgumentException("批量 Upsert 的实体里不允许出现 null 元素。", "entities");
                }

                _entities.Add(entity);
            }

            return this;
        }

        /// <summary>
        /// <b>以查询结果作为 UPSERT 源</b>（V92）：渲染成
        /// <c>INSERT … SELECT … FROM (子查询) AS …</c>，与
        /// <see cref="Values(T)"/> / <see cref="Values(IEnumerable{T})"/> <b>互斥</b>。
        /// <para>
        /// <b>源结果列名必须覆盖要写入的列</b>（缺一列在构建期抛，报文列出缺了哪个）。
        /// 映射按<b>名字</b>不按位置 —— 位置映射在列顺序被误改时会静默写错列，
        /// 与当年删掉 <c>Insert.Values(params object[])</c> 是同一条理由。
        /// </para>
        /// <para>
        /// <b>源里有重复冲突键时，本路径不做批内去重</b>（<see cref="Values(IEnumerable{T})"/> 那条路会做）。
        /// 去重是「同一次提交里的重复行」问题，而源是一整条查询，重复由它自己的 <c>Where</c>/<c>GroupBy</c> 决定。
        /// 于是五家结局<b>三种</b>：SQL Server / Oracle 主键冲突报错、PostgreSQL 报
        /// <c>cannot affect row a second time</c>、MySQL / SQLite 静默取最后一条 ——
        /// 同一份代码换库一个成功一个失败。**需要去重请在源查询里做**（<c>Distinct</c> / <c>GroupBy</c>）。
        /// </para>
        /// <para>
        /// <b>为什么源类型必须与目标同为 <typeparamref name="T"/></b>：
        /// <see cref="WhenMatched"/> 的签名是 <c>Func&lt;T, T, T&gt;</c>；
        /// 跨类型源需要另一套 API 面（<c>Func&lt;T, TSource, T&gt;</c> + 源列到目标列的映射规则），
        /// 留作后续。
        /// </para>
        /// </summary>
        /// <param name="source">源查询（本库的 <c>Select</c> 结果）。</param>
        public UpsertBuilder<T> From(IProjection<T> source)
        {
            if (source == null)
            {
                throw new ArgumentNullException("source");
            }

            if (_entities.Count > 0)
            {
                throw new InvalidOperationException(
                    "Upsert.From 与 Values 互斥：一个表示「从查询结果取数」，一个表示「从实体取数」，"
                    + "同时使用无法确定以哪个为准。二选一。");
            }

            IProjectionNode projection = source as IProjectionNode;
            if (projection == null)
            {
                throw new ArgumentException(
                    "Upsert.From 只接受本库构建的投影查询（IProjection<T>）。",
                    "source");
            }

            _sourceQuery = projection;
            return this;
        }

        /// <summary>
        /// 校验「还没指定源查询」—— 供 <see cref="Values(T)"/> 使用，与 <see cref="From"/> 的检查对称。
        /// </summary>
        private void EnsureNoFromSource(string operation)
        {
            if (_sourceQuery != null)
            {
                throw new InvalidOperationException(
                    "Upsert." + operation + " 与 From 互斥：一个表示「从查询结果取数」，一个表示「从实体取数」，"
                    + "同时使用无法确定以哪个为准（执行时 From 优先，实体会被静默丢弃）。二选一。");
            }
        }

        /// <summary>
        /// 显式声明冲突键（单列或匿名复合键）。
        /// <para>
        /// 有主键时本方法可省略（自动推断主键）；无主键则必须显式声明，否则 <see cref="Execute"/>
        /// 抛 <see cref="InvalidOperationException"/>。
        /// </para>
        /// </summary>
        /// <summary>
        /// <b>显式声明插入分支要写哪些列</b>（D273）。
        /// <para>
        /// 默认（不调用本方法）是<b>全部非自增列</b> —— 那意味着「想让数据库取默认值的列」也会被写成
        /// <c>default(T)</c>（例如 <c>CreatedAt</c> 变成 <c>0001-01-01</c>）。
        /// 本方法让你只写关心的列，其余交给数据库默认值，与 <c>Insert</c> 的 <see cref="InsertBuilder{T}.Columns"/> 同语义。
        /// </para>
        /// <para>
        /// <b>它只影响 INSERT 分支</b>；UPDATE 分支由 <see cref="WhenMatched"/> 决定，未显式指定时
        /// 是「排除冲突键、其余新值覆盖」（那些"其余"也只在插入列范围内 —— 没写进去的列不会参与更新）。
        /// </para>
        /// <para>
        /// ⚠️ <b>冲突键必须在插入列里</b>：<c>On(x =&gt; x.TenantId)</c> 要求 <c>TenantId</c> 也在
        /// <c>Columns(...)</c> 中，否则插入时根本提供不了它的值，<c>ON CONFLICT</c> / <c>MERGE</c>
        /// 无从匹配（构建期否决，不等到执行）。
        /// </para>
        /// </summary>
        /// <param name="columns">匿名对象形式的列清单（<c>new { o.A, o.B }</c>）。</param>
        /// <returns>链自身。</returns>
        public UpsertBuilder<T> Columns(Expression<Func<T, object>> columns)
        {
            if (columns == null)
            {
                throw new ArgumentNullException("columns");
            }

            EnsureNoFromSource("Columns");
            EnsureNoPendingOutput("Columns");

            if (_entities.Count > 0)
            {
                throw new InvalidOperationException(
                    "已经声明过值行，不能再改列清单 —— 列序必须唯一。"
                    + "正确顺序是 .Columns(...) 在前、.Values(...) 在后。");
            }

            // Expression<Func<T, object>> 的匿名对象 body 会被装箱成 Convert(new { ... }, object)。
            Expression body = columns.Body;
            if (body.NodeType == ExpressionType.Convert || body.NodeType == ExpressionType.ConvertChecked)
            {
                body = ((UnaryExpression)body).Operand;
            }

            NewExpression newExpr = body as NewExpression;
            if (newExpr == null)
            {
                throw new NotSupportedException(
                    "Upsert 的 Columns 必须是匿名对象（new { o.Col1, o.Col2 }）。",
                    "UPSERT",
                    _context.Dialect.Name,
                    null);
            }

            List<ColumnInfo> resolved = new List<ColumnInfo>(newExpr.Arguments.Count);
            for (int i = 0; i < newExpr.Arguments.Count; i++)
            {
                MemberExpression member = newExpr.Arguments[i] as MemberExpression;
                if (member == null)
                {
                    throw new NotSupportedException(
                        "Upsert 的 Columns 匿名对象里只支持列引用（o.Col）。",
                        "UPSERT",
                        _context.Dialect.Name,
                        null);
                }

                ColumnInfo column = _table.FindColumn(member.Member.Name);
                if (column == null)
                {
                    throw new NotSupportedException(
                        "实体 " + _table.EntityType.Name + " 上不存在属性 " + member.Member.Name + "。",
                        "UPSERT",
                        _context.Dialect.Name,
                        null);
                }

                // 自增列：普通表拒绝（与 Insert 同规）；临时表放行（它的用途就是灌带 Id 的数据）。
                if (column.IsIdentity && !IsTempTarget)
                {
                    throw new NotSupportedException(
                        "UPSERT 的列清单不能包含自增列 " + column.ColumnName + " —— 它由数据库生成。"
                        + "要从清单里去掉该列；确需写值请改用临时表通道（UseTempDB）。",
                        "UPSERT",
                        _context.Dialect.Name,
                        null);
                }

                resolved.Add(column);
            }

            if (resolved.Count == 0)
            {
                throw new InvalidOperationException("Upsert.Columns 的列清单不能为空。");
            }

            _insertColumns = resolved;
            return this;
        }

        /// <summary>
        /// 声明冲突键（决定 <c>ON CONFLICT (...)</c> / <c>MERGE ... ON (...)</c> 的匹配列）。
        /// <para>
        /// 省略时用目标表的<b>主键</b>。显式指定时要求这些列在目标表上有<b>唯一约束</b>，
        /// 否则 PostgreSQL 会报 <c>there is no unique or exclusion constraint matching the ON CONFLICT specification</c>。
        /// </para>
        /// <para>
        /// 与 <see cref="Columns"/> 连用时，<b>冲突键必须也在插入列清单里</b>（否则插入时提供不了它的值）。
        /// </para>
        /// </summary>
        /// <param name="keys">冲突键列（<c>x =&gt; new { x.TenantId, x.LotNo }</c>）。</param>
        /// <returns>链自身。</returns>
        public UpsertBuilder<T> On(Expression<Func<T, object>> keys)
        {
            // ★ Output 之后改语义会让已构建的 node 过期（D267）：
            //   Output() 按「当时的键/赋值/策略」构建过 node，再改这些只会影响下一次构建 ——
            //   而 ToList 用的是旧 node，改动被静默丢弃。
            EnsureNoPendingOutput("On");
            if (keys == null)
            {
                throw new ArgumentNullException("keys");
            }

            _conflictKeys = ResolveKeyColumns(keys);
            return this;
        }

        /// <summary>
        /// 冲突时更新列：<c>.WhenMatched((existing, incoming) =&gt; new T { Qty = incoming.Qty })</c>。
        /// <para>
        /// <c>existing</c> = 目标表旧值，<c>incoming</c> = 本次插入的新值。两者都能在表达式里引用：
        /// <c>existing.Qty + incoming.Qty</c> 表示「旧值累加新值」，<c>incoming.Qty</c> 表示「新值覆盖」。
        /// </para>
        /// <para>
        /// 省略本方法 = 默认「排除冲突键列、其余全部用新值覆盖」。
        /// </para>
        /// </summary>
        public UpsertBuilder<T> WhenMatched(Expression<Func<T, T, T>> assignment)
        {
            // ★ Output 之后改语义会让已构建的 node 过期（D267）：
            //   Output() 按「当时的键/赋值/策略」构建过 node，再改这些只会影响下一次构建 ——
            //   而 ToList 用的是旧 node，改动被静默丢弃。
            EnsureNoPendingOutput("WhenMatched");
            if (assignment == null)
            {
                throw new ArgumentNullException("assignment");
            }

            if (_doNothing)
            {
                throw new InvalidOperationException(
                    "WhenMatched 与 DoNothing 互斥：「冲突即跳过」表示冲突时不碰那一行，"
                    + "「冲突时更新」表示要写它 —— 同时声明没有可执行的含义。"
                    + "若想跳过，去掉 WhenMatched；若想写，去掉 DoNothing。");
            }

            _whenMatched = assignment;
            return this;
        }

        /// <summary>
        /// 冲突时<b>什么都不做</b>（<c>DO NOTHING</c>，D136）：已存在的键原样保留，只插入新键。
        /// <para>
        /// 与 <see cref="OnlyUpdateWhenChanged"/> 的区别是<b>语义级</b>：那个仍然执行 UPDATE
        /// （只是加了「新旧不等才写」的过滤），于是 UPDATE 触发器照触发、自增/序列照耗；
        /// 本方法根本不产生写入。要「导入时补齐缺失行、不动已有行」就用这个。
        /// </para>
        /// <para>
        /// <b>与 <see cref="WhenMatched"/> 互斥</b>，两者同时调用会立即抛。
        /// </para>
        /// <para>
        /// 各方言落法（真库实测 2026-11-06）：
        /// <list type="bullet">
        /// <item>PostgreSQL / SQLite：<c>ON CONFLICT (键) DO NOTHING</c>（原生）。</item>
        /// <item>SQL Server / Oracle：MERGE <b>省略 WHEN MATCHED 子句</b>（原生，语义最接近）。</item>
        /// <item>MySQL：<b>没有</b> DO NOTHING，退化为 <c>ON DUPLICATE KEY UPDATE 冲突键列 = 自己</c>
        /// —— 值一个字节都不变，但<b>语句形态仍是 UPDATE</b>：UPDATE 触发器会触发、自增会消耗。
        /// 这是本库唯一一处「语义做不到纯净」的方言，且无法绕开：
        /// 另一条路 <c>INSERT IGNORE</c> 会把<b>数据截断</b>这类错误也降级成警告并<b>真的写入坏值</b>
        /// （真库实测：往 varchar(50) 主键插 300 字符，普通 INSERT 报 Data too long，IGNORE 却插入了被截断的行）——
        /// 静默坏数据比多一次同值 UPDATE 严重得多，故不采用。</item>
        /// </list>
        /// </para>
        /// </summary>
        public UpsertBuilder<T> DoNothing()
        {
            // ★ Output 之后改语义会让已构建的 node 过期（D267）：
            //   Output() 按「当时的键/赋值/策略」构建过 node，再改这些只会影响下一次构建 ——
            //   而 ToList 用的是旧 node，改动被静默丢弃。
            EnsureNoPendingOutput("DoNothing");
            if (_whenMatched != null)
            {
                throw new InvalidOperationException(
                    "DoNothing 与 WhenMatched 互斥：本链已经声明了「冲突时更新」的赋值表达式，"
                    + "再声明「冲突时跳过」没有可执行的含义。请二选一。");
            }

            if (_skipUnchanged)
            {
                throw new InvalidOperationException(
                    "DoNothing 与 OnlyUpdateWhenChanged 互斥：本链已经声明「跳过无变化行」，"
                    + "那是「仍执行 UPDATE、只是新旧相同不写」；而「冲突即跳过」根本没有更新分支，"
                    + "「新值是否等于旧值」无从谈起。要前者去掉 DoNothing，要后者去掉 OnlyUpdateWhenChanged。");
            }

            _doNothing = true;
            return this;
        }

        /// <summary>
        /// 跳过无变化行（新值 = 旧值则不写）。显式 opt-in。
        /// <para>
        /// MySQL 无法在 SQL 层表达，默认抛 <c>NotSupportedException</c>；可用
        /// <c>.Config(c =&gt; c.Behavior = UnsupportedUpsertBehavior.Fallback)</c> 显式降级。
        /// </para>
        /// <para>
        /// 注意它<b>不是</b> <c>DoNothing</c>：语句仍是 UPDATE（带过滤条件），
        /// 触发器与序列消耗照旧。要「冲突时不产生写入」请用 <see cref="DoNothing"/>。
        /// </para>
        /// </summary>
        public UpsertBuilder<T> OnlyUpdateWhenChanged()
        {
            // ★ Output 之后改语义会让已构建的 node 过期（D267）：
            //   Output() 按「当时的键/赋值/策略」构建过 node，再改这些只会影响下一次构建 ——
            //   而 ToList 用的是旧 node，改动被静默丢弃。
            EnsureNoPendingOutput("OnlyUpdateWhenChanged");
            if (_doNothing)
            {
                throw new InvalidOperationException(
                    "OnlyUpdateWhenChanged 与 DoNothing 互斥：本链已经声明「冲突即跳过」（没有更新分支），"
                    + "再声明「跳过无变化行」没有可执行的含义。请二选一。");
            }

            _skipUnchanged = true;
            return this;
        }

        /// <summary>
        /// 配置性能项（BatchSize / UseTempDB）与降级策略（Behavior）。
        /// </summary>
        public UpsertBuilder<T> Config(Action<UpsertConfig> configure)
        {
            if (configure == null)
            {
                throw new ArgumentNullException("configure");
            }

            configure(_config);
            return this;
        }

        /// <summary>
        /// 执行并返回 <see cref="UpsertResult"/>（受影响行数 + 是否降级）。
        /// <para>
        /// 常规路径按 <see cref="UpsertConfig.BatchSize"/> 分块执行（默认 1000 行/块），每块一条 SQL；
        /// 受影响行数为各块之和，降级标记取「任一块降级即 true」。
        /// </para>
        /// <para>
        /// 配 <c>.Config(c =&gt; c.UseTempDB = true)</c> 且方言支持时，走「临时表 + 批量灌入 + 单次 MERGE」路径
        /// （当前仅 SQL Server）。
        /// </para>
        /// </summary>
        public UpsertResult Execute()
        {
            PrepareEntities();

            // 操作级 AOP：多块 upsert 只发一次汇总（单块不发）。
            using (_context.Aop.BeginOperation(SqlStatementKind.Upsert))
            {
                return ExecuteCore();
            }
        }

        /// <summary><see cref="Execute"/> 的执行主体（操作级作用域已由调用方开启）。</summary>
        private UpsertResult ExecuteCore()
        {
            EnsureNoPendingOutput("Execute");

            if (_sourceQuery != null)
            {
                return ExecuteFromSource();
            }

            if (_config.UseTempDB)
            {
                return ExecuteWithTempDb();
            }

            // ★ <b>分块路径必须有事务</b>（D248）：<see cref="BatchSize"/> 把一批拆成多条语句，
            //   没有事务时「第 1 块已提交、第 2 块失败」会留下<b>半批数据</b> —— 用户看到异常，
            //   以为整批没进，实际进去了一部分。
            //   对照：同库的 <c>UpdateDeleteBuilders</c> 分块 UPDATE 早就是「无事务则自开、全成或全滚」，
            //   Upsert 这条一直漏着。
            // ★ <b>单条快路径</b>（D249）：<c>_entities.Count == 1</c> 时只有一条 UPSERT 语句，
            //   它本身就原子，包一层事务等于白付两次往返（BEGIN + COMMIT）——
            //   MySQL/PG 上单条写入从 1 次往返变成 3 次，「每件产品上报」这类高频单条写会明显变慢。
            //   分块才需要事务：多条语句之间才有「半批」的可能。
            //   （IDENTITY_INSERT 包裹仍需，它不影响原子性。）
            if (_entities.Count == 1)
            {
                return ExecuteChunksWithIdentityWrap();
            }

            //   ★ <b>无条件开一层</b>：没有外层事务时它就是真事务（提交/回滚）；
            //   已有外层事务时它是<b>嵌套层</b>（SAVEPOINT）—— 失败只回滚到保存点，
            //   外层不受影响。这正是需要的语义：本次 upsert 的半批被撤销，外层还能继续。
            //   （早先试图「有外层就不开」是错的：那样失败时第一块的数据会被外层一并提交。）
            using (Execution.WaahDBLTransaction transaction = _context.BeginTransaction())
            {
                try
                {
                    UpsertResult result = ExecuteChunksWithIdentityWrap();
                    transaction.Commit();
                    return result;
                }
                catch
                {
                    // ★ <b>回滚失败不能顶掉原始异常</b>（D249）：<c>Rollback()</c> 现在带流式读器守卫、
                    //   内部也会发 SQL，连接已断时它抛 <c>InvalidOperationException</c> ——
                    //   用户看到的就成了「回滚失败」，而真正的原因（唯一约束冲突）被顶掉。
                    //   与 <c>ExecuteViaTempDb</c> 的 <c>catch when (failed)</c> 是同一原则。
                    try
                    {
                        transaction.Rollback();
                    }
                    catch
                    {
                        // 保留原始异常。
                    }

                    throw;
                }
            }
        }

        /// <summary>分块执行 + 必要的 <c>SET IDENTITY_INSERT</c> 包裹（事务由 <see cref="ExecuteCore"/> 负责）。</summary>
        private UpsertResult ExecuteChunksWithIdentityWrap()
        {
            // 临时表 + SQL Server：显式写自增列必须 SET IDENTITY_INSERT ON（与 InsertBuilder 同规）。
            // 不包裹会抛 "Cannot insert explicit value for identity column"（实测），
            // 而其余四库静默成功 —— 同一份代码换库一个成功一个失败。
            if (!NeedsIdentityInsertWrap())
            {
                return ExecuteViaChunks();
            }

            string tableRef = _context.Dialect.QuoteIdentifier(TargetTableName);
            _context.Ado.ExecuteSql("SET IDENTITY_INSERT " + tableRef + " ON");
            try
            {
                return ExecuteViaChunks();
            }
            finally
            {
                // OFF 放 finally：异常时也复位，否则该会话后续插入会被一直拦住。
                // ★ 但它自己失败不能顶掉原始异常（D257）：连接已断时它抛 InvalidOperationException，
                //   用户看到的就成了「关闭 IDENTITY_INSERT 失败」，真正成因被顶掉。
                try
                {
                    _context.Ado.ExecuteSql("SET IDENTITY_INSERT " + tableRef + " OFF");
                }
                catch
                {
                }
            }
        }

        /// <summary>临时表目标是否需要在写入时包裹 <c>SET IDENTITY_INSERT</c>。</summary>
        private bool NeedsIdentityInsertWrap()
        {
            if (!IsTempTarget)
            {
                return false;
            }

            ITempTableDialect tempDialect = _context.Dialect as ITempTableDialect;
            if (tempDialect == null || !tempDialect.NeedsIdentityInsertWrap)
            {
                return false;
            }

            for (int i = 0; i < _insertColumns.Count; i++)
            {
                if (_insertColumns[i].IsIdentity)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// <b>UseTempDB 路径的事务裁决</b>（与 <c>UpdateBuilder.ExecuteRows</c> 同规）。
        /// <para>
        /// 为什么不能简单「开事务包四步」：Oracle 建 staging 是 DDL（<c>GLOBAL TEMPORARY TABLE</c>），
        /// DDL 会把连接上未完成的工作<b>隐式提交</b> —— 事务包了也白包，反而让人误以为有原子性。
        /// </para>
        /// <list type="bullet">
        /// <item>有外层事务 + 隐式提交方言 ⇒ <b>回退 L2</b>（多行 VALUES），保住外层原子性；</item>
        /// <item>无外层事务 + 隐式提交方言 ⇒ 直接执行（不自开事务，开了也会被 DDL 提交）；</item>
        /// <item>其余（SS / MySQL / PG）⇒ 自开一层事务，整批要么全成、要么全滚。</item>
        /// </list>
        /// </summary>
        /// <summary>
        /// 把 staging 表名拆成 schema + table。
        /// <para>
        /// 方言的 <see cref="IUpsertBulkDialect.NewStagingTableName"/> 可能返回带 schema 的名字
        /// （MySQL 是 <c>"dbo.upd_staging_xxx"</c>，因为它的 TEMPORARY 表必须建在某个库下），
        /// 也可能返回裸名（PG / Oracle / SQL Server 的 <c>"upd_staging_xxx"</c> / <c>"#upsert_staging_xxx"</c>）。
        /// <c>FromNode</c> 只接受「schema 与 table 分开」的形态，故这里统一拆一次。
        /// </para>
        /// </summary>
        private static void SplitStagingName(string name, out string schema, out string table)
        {
            int dot = name == null ? -1 : name.LastIndexOf('.');
            if (dot > 0)
            {
                schema = name.Substring(0, dot);
                table = name.Substring(dot + 1);
            }
            else
            {
                schema = null;
                table = name;
            }
        }

        private UpsertResult ExecuteWithTempDb()
        {
            // useAsync = false ⇒ 内部所有往返都走同步分支，Task 立即完成 ⇒ 这里没有 sync-over-async 的死锁风险。
            return ExecuteWithTempDbCore(false, CancellationToken.None).GetAwaiter().GetResult();
        }

        /// <summary>
        /// <see cref="ExecuteWithTempDb"/> 的<b>异步版</b>（D305）。
        /// <para>
        /// ★ <b>此前这里是假的</b>：<c>ExecuteAsync</c> 的 <c>UseTempDB</c> 分支直接
        /// <c>return ExecuteWithTempDb();</c> —— 整条临时表通道（建表 / 灌数 / MERGE / 删表
        /// <b>四次同步往返</b>）全部在调用线程上跑完，并且<b>一次都不看 CancellationToken</b>。
        /// 一个已经取消的 upsert 会照常把这四次往返跑完。
        /// </para>
        /// <para>
        /// 现在：<b>裁决与编排只有一份</b>（<see cref="ExecuteWithTempDbCore"/>），
        /// <c>useAsync</c> 只决定「这一次往返怎么执行」——
        /// 三个 SQL 往返用 <c>ExecuteNonQueryAsync(ct)</c>，灌数那一步是驱动级 BulkCopy
        /// （无原生异步 API），如实同步，但<b>前后各查一次取消</b>。
        /// </para>
        /// </summary>
        private Task<UpsertResult> ExecuteWithTempDbAsync(CancellationToken cancellationToken)
        {
            return ExecuteWithTempDbCore(true, cancellationToken);
        }

        /// <summary>
        /// 临时表通道的<b>裁决 + 编排</b>（同步与异步共用这一份，D305）。
        /// <para>
        /// <paramref name="useAsync"/> 只影响「单条命令怎么执行」，不影响任何业务判断 ——
        /// 这样「有外层事务 + DDL 隐式提交 ⇒ 回退多行 VALUES」「无事件则自开一层」这些裁决
        /// 不会出现两份（D249 的教训：异步版曾经是独立实现，漏掉了三件同步版做过的事）。
        /// </para>
        /// </summary>
        private async Task<UpsertResult> ExecuteWithTempDbCore(bool useAsync, CancellationToken cancellationToken)
        {
            IUpsertBulkDialect bulkDialect = _context.Dialect as IUpsertBulkDialect;
            bool implicitCommit = bulkDialect != null && bulkDialect.StagingDdlImplicitCommit;

            if (_context.GetOpenTransaction() != null)
            {
                if (implicitCommit)
                {
                    // 有外层事务时走 L3 会静默破坏其原子性 → 回退多行 VALUES（语义相同、通道不同）。
                    // ★ 回退后仍要**自己开一层**（D251）：分块是多条语句，中途失败会留下半批；
                    //   而由调用方整体回滚外层事务，会把用户自己的操作一起撤掉。
                    //   开一层嵌套 ⇒ 失败只回滚到 SAVEPOINT，外层可继续。
                    using (Execution.WaahDBLTransaction fallbackTransaction = _context.BeginTransaction())
                    {
                        try
                        {
                            // 走<b>带 IDENTITY_INSERT 包裹</b>的版本（D252）：回退只换了通道，
                            // 「临时表目标是自增列、必须包裹」这条不变式并没有消失。
                            // 今天 Oracle 用不到这个包裹（它也不 implicitCommit），但「同一不变式多个出口」
                            // 只修一处，迟早会在某个方言上炸。
                            UpsertResult fallbackResult = useAsync
                                ? await ExecuteChunksWithIdentityWrapAsync(cancellationToken).ConfigureAwait(false)
                                : ExecuteChunksWithIdentityWrap();
                            fallbackTransaction.Commit();
                            return fallbackResult;
                        }
                        catch
                        {
                            try
                            {
                                fallbackTransaction.Rollback();
                            }
                            catch
                            {
                                // 回滚失败不覆盖原始异常（同 ExecuteCore）。
                            }

                            throw;
                        }
                    }
                }

                return await ExecuteViaTempDb(useAsync, cancellationToken).ConfigureAwait(false);
            }

            if (implicitCommit)
            {
                // 不自开事务：建表 DDL 会把它提交掉，等于白开。
                return await ExecuteViaTempDb(useAsync, cancellationToken).ConfigureAwait(false);
            }

            using (Execution.WaahDBLTransaction tx = _context.BeginTransaction())
            {
                try
                {
                    UpsertResult result = await ExecuteViaTempDb(useAsync, cancellationToken).ConfigureAwait(false);

                    // ★ B41 / D318：<b>异步入口不能同步阻塞提交</b>（D230）。
                    //   本方法本身是 `async Task<…>`（`useAsync` 只决定下游命令走哪条），
                    //   所以这里同步 `tx.Commit()` 就是在 async 方法里阻塞等一次数据库往返 ——
                    //   与 `InsertBuilder.ExecuteBulkAsync` 的 B35 是同一个缺陷、同一个修法。
                    if (useAsync)
                    {
                        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        tx.Commit();
                    }

                    return result;
                }
                catch
                {
                    // ★ 显式回滚（与异步版一致）：留一条脏事务会让下一次调用拿到"已死"的事务。
                    try
                    {
                        if (useAsync)
                        {
                            // 回滚用 None（B33 同口径）：取消时也必须真的回滚。
                            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                        }
                        else
                        {
                            tx.Rollback();
                        }
                    }
                    catch
                    {
                        // 回滚失败不覆盖原始异常（D258）。
                    }

                    throw;
                }
            }
        }

        /// <summary>常规路径：按 <see cref="UpsertConfig.BatchSize"/> 分块，每块一条多行 VALUES 的 UPSERT。</summary>
        private UpsertResult ExecuteViaChunks()
        {
            int total = 0;
            bool wasFallback = false;

            for (int start = 0; start < _entities.Count; start += RowsPerBatch)
            {
                int count = Math.Min(RowsPerBatch, _entities.Count - start);
                RenderedSql rendered = RenderChunk(start, count);

                using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Upsert))
                {
                    total += command.ExecuteNonQuery();
                }

                if (rendered.FallbackOccurred)
                {
                    wasFallback = true;
                }
            }

            return new UpsertResult(total, wasFallback, _removedDuplicateRows);
        }

        /// <summary>异步执行并返回 <see cref="UpsertResult"/>。UseTempDB 时退化为同步执行（SqlBulkCopy 无异步路径）。</summary>
        /// <remarks>★ SQLite 上会同步阻塞调用线程 —— 其驱动把 <c>*Async</c> 实现成「同步执行 + 已完成 Task」。详见 <see cref="WaahDBL.Dialect.DialectCapabilities.SupportsTrueAsyncExecution"/>。</remarks>
        public async Task<UpsertResult> ExecuteAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            PrepareEntities();

            // ★ 与同步版对称的操作级 AOP（D251）：此前异步路径没有这一层，
            //   多块 upsert 只发每块一条语句级审计，**没有那条「本次操作共 N 行」的汇总**。
            using (_context.Aop.BeginOperation(SqlStatementKind.Upsert))
            {
                return await ExecuteAsyncCore(cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// <see cref="ExecuteAsync"/> 的执行主体（操作级作用域已由调用方开启）——
        /// 与同步的 <c>ExecuteCore</c> 一一对称。
        /// </summary>
        private async Task<UpsertResult> ExecuteAsyncCore(CancellationToken cancellationToken)
        {
            EnsureNoPendingOutput("ExecuteAsync");

            // ★ <b>与同步版共用同一套裁决</b>（D249）：此前这里是<b>第二份独立实现</b> ——
            //   它自己写了一遍分块循环，于是漏掉了三件同步版做过的事：
            //   ① <c>UseTempDB</c> 的「有外层事务 + DDL 隐式提交 ⇒ 回退多行 VALUES」裁决
            //      （Oracle 上会<b>静默提交掉用户的外层事务</b>）；
            //   ② D248 才加上的分块事务；
            //   ③ <c>SET IDENTITY_INSERT</c> 包裹（SQL Server 临时表目标直接报错）。
            //   两份实现必然漂移 —— 现在只保留「怎么执行一条 SQL」这一处差异。
            if (_sourceQuery != null)
            {
                return await ExecuteFromSourceAsync(cancellationToken).ConfigureAwait(false);
            }

            if (_config.UseTempDB)
            {
                // ★ <b>走真异步入口</b>（D305）：此前是 <c>return ExecuteWithTempDb();</c> ——
                //   整条临时表通道（建表 / 灌数 / MERGE / 删表）在调用线程上同步跑完，
                //   且一次都不看 <paramref name="cancellationToken"/>。
                //   现在三个 SQL 往返是 ExecuteNonQueryAsync(ct)，灌数（BulkCopy 无异步 API）
                //   如实同步但前后检查取消；裁决仍走同一个 core，不会出现两份逻辑（D249 的教训）。
                return await ExecuteWithTempDbAsync(cancellationToken).ConfigureAwait(false);
            }

            // 与同步版对称的单条快路径（见 ExecuteCore 的说明）：一条语句天生原子，不包事务。
            if (_entities.Count == 1)
            {
                return await ExecuteChunksWithIdentityWrapAsync(cancellationToken).ConfigureAwait(false);
            }

            // 与同步版对称：分块 + 事务 + 可能的 IDENTITY_INSERT 包裹。
            using (Execution.WaahDBLTransaction transaction = _context.BeginTransaction())
            {
                try
                {
                    UpsertResult result = await ExecuteChunksWithIdentityWrapAsync(cancellationToken).ConfigureAwait(false);
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return result;
                }
                catch
                {
                    // 回滚失败不能顶掉原始异常（见 ExecuteCore 的同款处理）。
                    try
                    {
                        // ★ 收尾用 <c>CancellationToken.None</c>（D258）：取消时回滚也必须完成 ——
                        //   用已取消的 token，RollbackAsync 第一句守卫就会抛，回滚根本不做，
                        //   而异常又被本 catch 吞掉，等于「取消成功、回滚静默跳过」。
                        await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                    catch
                    {
                        // 保留原始异常：用户要看的是「唯一约束冲突」，不是「回滚也失败了」。
                    }

                    throw;
                }
            }
        }

        /// <summary>异步分块执行 + 必要的 <c>SET IDENTITY_INSERT</c> 包裹（事务由调用方负责）。</summary>
        private async Task<UpsertResult> ExecuteChunksWithIdentityWrapAsync(CancellationToken cancellationToken)
        {
            if (!NeedsIdentityInsertWrap())
            {
                return await ExecuteChunksAsync(cancellationToken).ConfigureAwait(false);
            }

            string tableRef = _context.Dialect.QuoteIdentifier(TargetTableName);

            // 走异步入口并透传 token（D251）：异步方法里做同步阻塞调用是「签名 async、行为 sync」。
            await _context.Ado.ExecuteSqlAsync("SET IDENTITY_INSERT " + tableRef + " ON", null, cancellationToken)
                .ConfigureAwait(false);

            try
            {
                return await ExecuteChunksAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                // ★ OFF 用 <c>CancellationToken.None</c>：此处可能正因取消/异常才走到这里，
                //   用已取消的 token 会让 OFF 被跳过，会话从此一直停在 IDENTITY_INSERT ON 状态。
                //   且它自己失败不能顶掉原始异常（D257）。
                try
                {
                    await _context.Ado.ExecuteSqlAsync("SET IDENTITY_INSERT " + tableRef + " OFF", null, CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch
                {
                }
            }
        }

        /// <summary>异步分块循环（与 <see cref="ExecuteViaChunks"/> 逐句对称，只差 <c>await</c>）。</summary>
        private async Task<UpsertResult> ExecuteChunksAsync(CancellationToken cancellationToken)
        {
            int total = 0;
            bool wasFallback = false;

            for (int start = 0; start < _entities.Count; start += RowsPerBatch)
            {
                int count = Math.Min(RowsPerBatch, _entities.Count - start);
                RenderedSql rendered = RenderChunk(start, count);

                using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Upsert))
                {
                    total += await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                if (rendered.FallbackOccurred)
                {
                    wasFallback = true;
                }
            }

            return new UpsertResult(total, wasFallback, _removedDuplicateRows);
        }

        /// <summary>异步执行 <c>.From(查询)</c> 形态。</summary>
        private async Task<UpsertResult> ExecuteFromSourceAsync(CancellationToken cancellationToken)
        {
            RenderedSql rendered = RenderFromSource();

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Upsert))
            {
                int affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                return new UpsertResult(affected, rendered.FallbackOccurred);
            }
        }

        /// <summary>
        /// 临时表批量路径（V70）：建临时表 → BulkCopy 灌入 → 单次 MERGE → 删临时表。
        /// <para>
        /// <b>四次往返，取消检查在每一次之前</b>（D305）：<paramref name="useAsync"/> 为 true 时
        /// 三个 SQL 往返走 <c>ExecuteNonQueryAsync</c>；灌数（<c>BulkLoad</c>）是驱动级 BulkCopy，
        /// <b>没有原生异步 API</b>，如实同步执行 —— 但前后各查一次取消，
        /// 所以「已取消」最多消耗一次灌数，而不是跑完整条链。
        /// </para>
        /// </summary>
        private async Task<UpsertResult> ExecuteViaTempDb(bool useAsync, CancellationToken cancellationToken)
        {
            // ★ 第一步之前就查：已取消的调用不该连建表都不必要地发出去。
            cancellationToken.ThrowIfCancellationRequested();

            IUpsertBulkDialect bulkDialect = _context.Dialect as IUpsertBulkDialect;
            if (bulkDialect == null)
            {
                throw new NotSupportedException(
                    "方言 " + _context.Dialect.Name + " 不支持 Upsert 临时表批量路径（UseTempDB = true）。"
                    + "该路径需要「驱动级灌数 + 临时表」两项能力，SQLite 两者皆无"
                    + "（其余四家 SQL Server / PostgreSQL / MySQL / Oracle 均支持）。"
                    + "请去掉 .Config(c => c.UseTempDB = true)，改用默认的多行 VALUES 路径。",
                    "UPSERT",
                    _context.Dialect.Name,
                    null);
            }

            // 守卫：冲突键解析 + 跳过无变化裁决（与常规路径同一守卫，保证语义一致）。
            UpsertGuardResult guard = ResolveGuard();
            IList<ColumnInfo> conflictKeys = guard.ConflictKeys;

            // 更新列：显式 WhenMatched 翻译，或省略时「排除冲突键列、其余新值覆盖」。
            // ⚠️ 临时表路径的参数收集器：BulkCopy 直接灌原始值、不走 SQL 参数，
            // 但 WhenMatched 翻译里可能出现常量（如 incoming.Qty + 1），仍需参数化。
            ParameterCollector parameters = new ParameterCollector();
            List<SetAssignment> updateAssignments = BuildUpdateAssignments(conflictKeys, parameters);

            // 列节点 + 冲突键节点。
            List<ColumnNode> columnNodes = BuildColumnNodes();
            List<ColumnNode> conflictKeyNodes = BuildConflictKeyNodes(conflictKeys);

            string tempTableName = bulkDialect.NewStagingTableName();
            string targetSchema = TargetSchema;
            string targetTableName = _slot != null ? _slot.ResolvePhysicalName(_table) : _table.TableName;
            // ★ <b>目标名必须走方言的限定名规则</b>（P49）：这里原先手拼
            //   <c>QuoteIdentifier(schema) + "." + QuoteIdentifier(table)</c> ——
            //   **完全不看</b> <see cref="Dialect.ISchemaCollapseDialect"/>。
            //   今天没炸，只是因为消费这个字符串的方言恰好只有 SQL Server
            //   （它的 <c>SELECT TOP 0 * INTO #stg FROM target</c> 用得上，而 SQL Server 从不折叠）；
            //   Oracle / MySQL 的实现都忽略这个参数（它们按列定义建窄表）。
            //   也就是说：这是一枚「换个方言实现就爆」的雷，而且它就在核心层，
            //   绕过了所有 provider 测试 —— 与 P47 同因（同一段逻辑多份实现）。
            string targetTable = QualifiedTableName.Render(_context.Dialect, targetSchema, targetTableName);

            bool skipUnchanged = guard.SkipUnchangedWasDowngraded ? false : _skipUnchanged;

            DbConnection connection = _context.GetOpenConnection();
            DbTransaction transaction = _context.GetOpenTransaction();

            // ★ #140：标记「主路径是否已失败」。用它区分 finally 里清理异常的两种处置：
            //   · 主路径正常  ⇒ 清理失败必须抛（临时表残留是事实，不能静默藏起来）；
            //   · 主路径已抛 ⇒ 清理失败只吞掉（否则用户看到的是「DROP 失败」，真正根因被覆盖）。
            // 最典型的踩坑场景：建 staging 表这一步就失败了，DROP 一张不存在的表必然再抛一次 ——
            // 修之前用户拿到的异常是「删临时表失败」，而真正的错因（建表 DDL 有问题）完全看不见。
            bool failed = false;

            try
            {
                // ① 建临时表（复制目标表结构）。经 CreateCommand 自动挂活动事务。
                //   ★ 失败时把 DDL 原文带进异常：这条路径涉及「方言 DDL + 驱动灌数 + 方言 UPSERT」
                //     三段拼接，出错时若只有驱动原始消息（如 MySQL 的 `No database selected`），
                //     根本定位不到是哪一段。带上 DDL 是最低成本的诊断改进。
                string createDdl = bulkDialect.RenderCreateStagingTable(targetTable, tempTableName, _insertColumns);
                try
                {
                    using (DbCommand create = _context.CreateCommand(createDdl, null, System.Data.CommandType.Text, SqlStatementKind.Ddl))
                    {
                        if (useAsync)
                        {
                            await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                        }
                        else
                        {
                            create.ExecuteNonQuery();
                        }
                    }
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        "Upsert 临时表批量路径：建 staging 表失败（方言 " + _context.Dialect.Name + "）。DDL："
                        + createDdl, ex);
                }

                // ② BulkCopy 灌入实体（复用同一连接；有活动事务时显式挂到外层事务，V73）。
                //   ★ V90 / E1 的 Upsert 分支：这条通道按**属性**读值灌 staging，不产生参数节点，
                //     所以 RenderChunk 里的 AuditValueBinder 覆盖不到它（实测审计回调 0 次、
                //     改写值不落库）。改由 StagingRows() 提供「审计后的克隆」。
                // ★ D187：灌 staging 不经过 ParameterBinder —— 空串要在这里挡。
                //   ⚠️ StagingRows() 会跑审计（每格恰一次），与 BulkRows() 同理只能求值一遍。
                IList<object> stagingRows = StagingRows();
                // ★ D358：值转换器不在这里否决 —— 方言的 <c>BulkLoad</c> 取值走
                //   <c>BulkValueNormalizer.Normalize(column, value)</c>，与单行通道同口径。

                EmptyStringWriteGuard.RequireRows(_context.Dialect, "Upsert 批量", _insertColumns, stagingRows);

                // ★ <b>Length 守卫也必须在这条通道上</b>（B10）：Upsert 的 <c>Values(...)</c> 只把实体
                //   存进列表（不像 <c>InsertBuilder.Values</c> 那样立刻建参数节点），而临时表通道
                //   又把它们直接交给 <c>BulkLoad</c> —— 这条路上<b>既没有</b> ParameterCollector
                //   的守卫，<b>也没有</b> DmlBulkExecutor 里那道 staging 守卫（那是 L3 批量
                //   UPDATE/DELETE 的路径，Upsert 不走它）。窄 staging 列 = 目标列真实宽度 ⇒
                //   超长值被驱动静默截断后 MERGE 进业务表，而 API 报成功。
                //   与上面两道姊妹守卫（Converter / EmptyString）同位置、同口径。
                ColumnLengthGuard.RequireRows(_insertColumns, stagingRows, "Upsert 批量");

                try
                {
                    // ★ 灌数前再查一次（D305）：BulkLoad 是驱动级 BulkCopy，没有原生异步 API，
                    //   一旦进去就要跑完。所以「能不能进」必须在进去之前判断。
                    cancellationToken.ThrowIfCancellationRequested();

                    bulkDialect.BulkLoad(connection, transaction, tempTableName, _insertColumns, stagingRows);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        "Upsert 临时表批量路径：灌数失败（方言 " + _context.Dialect.Name
                        + "，staging = " + tempTableName + "）。", ex);
                }

                // ③ 单次 MERGE（source = 临时表）。
                // ★ staging 名可能带 schema（MySQL 返回 "dbo.upd_staging_xxx"），必须拆成
                //   FromNode(schema, table) —— 否则渲染器把它当**一个含点号的标识符**整体加引号，
                //   生成 `dbo.upd_staging_xxx`（库不存在）⇒ 实测 MySQL 报 `No database selected`。
                //   SS / PG / Oracle 的 staging 名不含点号，拆分后退化为 schema=null，行为不变。
                string stageSchema;
                string stageTable;
                SplitStagingName(tempTableName, out stageSchema, out stageTable);

                // ★ 必须走 8 参全量重载并显式传 _doNothing：7 参重载
                //   (…, skipUnchanged, FromNode sourceTable) 会把 doNothing 默认为 false，
                //   于是 .DoNothing() + UseTempDB 时渲染器仍会写「WHEN MATCHED THEN UPDATE SET」，
                //   而 updateAssignments 在 DoNothing 下是空列表 ⇒ 生成空 SET 的非法 SQL。
                // ★ MERGE 之前再查一次（D305）：灌数可能是耗时最长的一步（几万行 BulkCopy），
                //   期间被取消的话，不该再把 MERGE 发出去 —— 否则「取消」等于「照常落库」。
                //   ⚠️ 位置必须在 <c>StatementCompiler.Compile</c> **之前**：渲染本身也是工作，
                //   已取消的调用连语句都不该生成（用例 `灌数后取消_不发MERGE` 就是靠这一点断言的）。
                cancellationToken.ThrowIfCancellationRequested();

                UpsertNode node = new UpsertNode(
                    FromNode.ForTarget(targetSchema, targetTableName, _slot),
                    columnNodes,
                    new List<IList<SqlNodeBase>>(),
                    conflictKeyNodes,
                    updateAssignments,
                    skipUnchanged,
                    _doNothing,
                    new FromNode(stageSchema, stageTable, null));

                RenderedSql rendered = StatementCompiler.Compile(
                    _context, node, null, "Upsert 临时表通道", StatementCompiler.GuardSet.CteOnly);

                int affected;

                // ★ B42 / D318：<b>临时表目标 + UseTempDB 也要 IDENTITY_INSERT 包裹</b>。
                //   可达路径：`IsTempTarget == true`（目标是临时表）⇒ `ResolveInsertColumns`
                //   **不跳过**自增列（145 行的判据是 `column.IsIdentity && !IsTempTarget`）
                //   ⇒ MERGE 的 INSERT 会显式写自增列 ⇒ SQL Server 报
                //   「Cannot insert explicit value for identity column」。
                //   同文件的 `ExecuteChunksWithIdentityWrap` 早就包了，只有这条临时表通道漏了
                //   （P-01：同一不变式、两个通道只修一个）。
                //   ★ 判据复用 `NeedsIdentityInsertWrap()` —— 不另写一份，否则又是两份会漂的判据。
                bool wrapIdentity = NeedsIdentityInsertWrap();

                if (wrapIdentity)
                {
                    await _context.Ado.ExecuteSqlAsync(
                        "SET IDENTITY_INSERT " + targetTable + " ON", null, cancellationToken)
                        .ConfigureAwait(false);
                }

                try
                {
                    using (DbCommand merge = _context.CreateCommand(rendered, SqlStatementKind.Upsert))
                    {
                        affected = useAsync
                            ? await merge.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false)
                            : merge.ExecuteNonQuery();
                    }
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        "Upsert 临时表批量路径：落库失败（方言 " + _context.Dialect.Name + "）。SQL："
                        + rendered.Sql, ex);
                }
                finally
                {
                    if (wrapIdentity)
                    {
                        // OFF 用 None + 失败不顶掉原始异常（AGENTS §1.3 的 ④）：
                        // 连接已断时它抛的错会把「MERGE 为什么失败」彻底盖掉。
                        try
                        {
                            await _context.Ado.ExecuteSqlAsync(
                                "SET IDENTITY_INSERT " + targetTable + " OFF", null, CancellationToken.None)
                                .ConfigureAwait(false);
                        }
                        catch
                        {
                        }
                    }
                }

                return new UpsertResult(affected, guard.SkipUnchangedWasDowngraded, _removedDuplicateRows);
            }
            catch
            {
                // 只做标记，异常原样上抛 —— 这里不包装、不改变类型，行为与没有 catch 等价。
                failed = true;
                throw;
            }
            finally
            {
                // ④ 删临时表（无论成败都尝试清理）。
                //   ★ 先清理、再让异常继续传播：finally 保证这段在「原始异常抛出前」执行过。
                try
                {
                    using (DbCommand drop = _context.CreateCommand(
                        bulkDialect.RenderDropStagingTable(tempTableName), null,
                        System.Data.CommandType.Text, SqlStatementKind.Ddl))
                    {
                        // ★ 清理**不响应取消**（D305）：调用方已取消时表已经建出来了，
                        //   这里再抛一次只会让 staging 表永久残留。所以显式用 CancellationToken.None
                        //   —— 与本库「收尾 SQL 用 None」的既定约定一致（AGENTS §1.3 的 ④）。
                        if (useAsync)
                        {
                            await drop.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
                        }
                        else
                        {
                            drop.ExecuteNonQuery();
                        }
                    }
                }
                catch when (failed)
                {
                    // 已有原始异常在传播 ⇒ 清理失败只吞掉，绝不覆盖根因。
                    // 走到这里说明库里可能残留了一张 staging 表（名字见 tempTableName），
                    // 但它是一次性的临时对象，下次调用会换新名字，不影响正确性。
                }
            }
        }

        /// <summary>
        /// 临时表通道要的行：<b>值审计后的克隆</b>；无 <c>AuditValue</c> 订阅者时回落到裸实体。
        /// <para>
        /// <b>为什么 Upsert 有两条审计路径</b>：常规路径（<see cref="ExecuteViaChunks"/>）在
        /// <see cref="RenderChunk"/> 里把审计结果写进<b>参数节点</b>；临时表路径
        /// （<see cref="ExecuteViaTempDb"/>）由驱动按<b>属性</b>直接灌 staging，没有参数节点可改 ——
        /// 所以必须改「交给通道的那批行」。两条路径互斥（一次执行只走一条），
        /// 因此同一格的审计<b>仍然只触发一次</b>，不会出现「L2 审一遍、L3 再审一遍」。
        /// </para>
        /// <para>
        /// ★ 与 <c>UpdateBuilder.StagingRows</c> / <c>InsertBuilder.BulkRows</c> 同一套机制
        /// （<see cref="DmlAuditProjection.CloneWithAudit"/>）：改的是<b>克隆</b>，
        /// 调用方实体一个字段都不动（D124「不回写实体」）。
        /// </para>
        /// </summary>
        /// <returns>交给 <c>IUpsertBulkDialect.BulkLoad</c> 的行集合。</returns>
        private IList<object> StagingRows()
        {
            IList<object> audited = DmlAuditProjection.CloneWithAudit(
                _context, AopAuditKind.Upsert, _table, _slot, _insertColumns, _entities);

            if (audited != null)
            {
                return audited;
            }

            return ToObjectList();
        }

        private List<object> ToObjectList()
        {
            List<object> objects = new List<object>(_entities.Count);
            for (int i = 0; i < _entities.Count; i++)
            {
                objects.Add(_entities[i]);
            }

            return objects;
        }

        private List<ColumnNode> BuildColumnNodes()
        {
            List<ColumnNode> columnNodes = new List<ColumnNode>(_insertColumns.Count);
            for (int i = 0; i < _insertColumns.Count; i++)
            {
                columnNodes.Add(new ColumnNode(null, _insertColumns[i].ColumnName));
            }

            return columnNodes;
        }

        private List<ColumnNode> BuildConflictKeyNodes(IList<ColumnInfo> conflictKeys)
        {
            List<ColumnNode> conflictKeyNodes = new List<ColumnNode>(conflictKeys.Count);
            for (int i = 0; i < conflictKeys.Count; i++)
            {
                conflictKeyNodes.Add(new ColumnNode(null, conflictKeys[i].ColumnName));
            }

            return conflictKeyNodes;
        }

        private UpsertGuardResult ResolveGuard()
        {
            UnsupportedUpsertBehavior behavior = _config.Behavior ?? _context.Options.UpsertBehavior;
            UpsertGuardResult result = UpsertCapabilityGuard.Resolve(
                _context.Dialect,
                _conflictKeys,
                _table.PrimaryKeys,
                _skipUnchanged,
                behavior,
                IsTempTarget);

            EnsureConflictKeysInInsertColumns(result.ConflictKeys);
            return result;
        }

        /// <summary>
        /// 冲突键必须出现在插入列清单里（D273）。
        /// <para>
        /// <b>为什么必须拦</b>：<c>Columns(...)</c> 缩小了插入列之后，若 <c>On(...)</c> 指定的键不在其中，
        /// 插入分支<b>根本提供不了这个键的值</b>（只能是数据库默认值 / 序列值），
        /// <c>ON CONFLICT</c> / <c>MERGE</c> 就永远匹配不上 —— 整条语句退化成「只会插入」，
        /// 而调用方以为自己写的是 upsert。
        /// </para>
        /// <para>
        /// 典型触发：<c>.Columns(new { o.Name, o.Qty }).On(o =&gt; o.Id)</c> —— <c>Id</c> 是自增列，
        /// 既不在插入列里、也无法由调用方赋值。
        /// </para>
        /// </summary>
        /// <param name="conflictKeys">解析后的冲突键列。</param>
        private void EnsureConflictKeysInInsertColumns(IList<ColumnInfo> conflictKeys)
        {
            for (int i = 0; i < conflictKeys.Count; i++)
            {
                ColumnInfo key = conflictKeys[i];
                bool found = false;
                for (int c = 0; c < _insertColumns.Count; c++)
                {
                    if (ReferenceEquals(_insertColumns[c], key))
                    {
                        found = true;
                        break;
                    }
                }

                if (!found)
                {
                    throw new InvalidOperationException(
                        "冲突键列 " + key.ColumnName + " 不在插入列清单里："
                        + "插入分支无法提供它的值，冲突匹配永远不会成立（语句退化成「只插入」）。"
                        + "请把它加进 .Columns(...)，或改用 .On(...) 指定一个在插入列里的键。");
                }
            }
        }

        /// <summary>
        /// 渲染完整产物（单块 SQL + 参数清单），不执行。供 Golden 测试断言。
        /// <para>
        /// 只渲染<b>第一块</b>（对齐 <see cref="InsertBuilder{T}.ToRendered"/> 的分块语义）；
        /// 空实体集合时抛 <see cref="InvalidOperationException"/>。
        /// </para>
        /// </summary>
        public RenderedSql ToRendered()
        {
            EnsureNoPendingOutput("ToRendered");

            PrepareEntities();

            if (_sourceQuery != null)
            {
                return RenderFromSource();
            }

            if (_config.UseTempDB)
            {
                // ★ 与 ExecuteViaTempDb 的 ③ 段保持一致：只渲染、不建表 / 不灌数 / 不删表。
                //   生成的 SQL 里 staging 表名是「凭空生成的」——因为本方法不执行，该表并不存在；
                //   这只影响可执行性，不影响形态断言。改 ③ 段时务必同步这里。
                //
                // ⚠️ <b>因此这个分支的输出不能做金样（golden sample）</b>：表名带随机后缀，
                //   每次调用都不同。要断言只能查「形态」（含 CREATE / INSERT / MERGE / DROP 四段），
                //   不能整条相等 —— 否则用例会变成「每次失败」。
                IUpsertBulkDialect tempBulk = _context.Dialect as IUpsertBulkDialect;
                if (tempBulk == null)
                {
                    throw new NotSupportedException(
                        "方言 " + _context.Dialect.Name + " 不支持 Upsert 临时表批量路径（UseTempDB = true）。",
                        "UPSERT",
                        _context.Dialect.Name,
                        null);
                }

                string tempName = tempBulk.NewStagingTableName();
                UpsertGuardResult tempGuard = ResolveGuard();
                ParameterCollector tempParameters = new ParameterCollector();

                List<SetAssignment> tempAssignments = BuildUpdateAssignments(tempGuard.ConflictKeys, tempParameters);

                string tempTargetName = _slot != null ? _slot.ResolvePhysicalName(_table) : _table.TableName;

                string tempStageSchema;
                string tempStageTable;
                SplitStagingName(tempName, out tempStageSchema, out tempStageTable);

                UpsertNode tempNode = new UpsertNode(
                    FromNode.ForTarget(TargetSchema, tempTargetName, _slot),
                    BuildColumnNodes(),
                    new List<IList<SqlNodeBase>>(),
                    BuildConflictKeyNodes(tempGuard.ConflictKeys),
                    tempAssignments,
                    tempGuard.SkipUnchangedWasDowngraded ? false : _skipUnchanged,
                    _doNothing,
                    new FromNode(tempStageSchema, tempStageTable, null));

                return StatementCompiler.Compile(
                    _context, tempNode, null, "Upsert 批量预渲染", StatementCompiler.GuardSet.CteOnly);
            }

            return RenderChunk(0, Math.Min(RowsPerBatch, _entities.Count));
        }

        // ─────────────────────────── 内部构建 ───────────────────────────

        /// <summary>
        /// 构建「冲突时更新」的赋值清单 —— 三条路（常规 / 临时表执行 / 临时表只渲染）
        /// 共用同一个出口，避免「某条路忘了 DoNothing」这种只在真库才炸的偏差。
        /// <para>
        /// <c>.DoNothing()</c> 时返回<b>空列表</b>：这是语义（没有更新分支），不是「还没填」。
        /// 若这里退化成 <c>BuildDefaultUpdateAssignments</c>，五种方言都会渲染出
        /// 「要不要更新」的自相矛盾产物（PG/SQLite 是 <c>DO UPDATE SET</c> 后空、SS/Oracle 是空 SET）。
        /// </para>
        /// </summary>
        private List<SetAssignment> BuildUpdateAssignments(IList<ColumnInfo> conflictKeys, ParameterCollector parameters)
        {
            if (_doNothing)
            {
                return new List<SetAssignment>();
            }

            return _whenMatched != null
                ? TranslateWhenMatched(conflictKeys, parameters)
                : BuildDefaultUpdateAssignments(conflictKeys);
        }

        /// <summary>解析冲突键列（<c>.On(s =&gt; s.Col)</c> 或 <c>.On(s =&gt; new { s.A, s.B })</c>）。</summary>
        private IList<ColumnInfo> ResolveKeyColumns(Expression<Func<T, object>> keys)
        {
            Expression body = keys.Body;
            if (body.NodeType == ExpressionType.Convert || body.NodeType == ExpressionType.ConvertChecked)
            {
                body = ((UnaryExpression)body).Operand;
            }

            // 单列：s => s.Id（MemberExpression）。
            MemberExpression single = body as MemberExpression;
            if (single != null)
            {
                return new List<ColumnInfo> { ResolveColumnByProperty(single.Member.Name) };
            }

            // 复合：s => new { s.A, s.B }（NewExpression）。
            NewExpression multi = body as NewExpression;
            if (multi != null)
            {
                List<ColumnInfo> columns = new List<ColumnInfo>(multi.Arguments.Count);
                for (int i = 0; i < multi.Arguments.Count; i++)
                {
                    MemberExpression member = multi.Arguments[i] as MemberExpression;
                    if (member == null)
                    {
                        throw new NotSupportedException(
                            "Upsert 的 On 匿名对象里只支持列引用（s.Col）。",
                            "UPSERT",
                            _context.Dialect.Name,
                            null);
                    }

                    columns.Add(ResolveColumnByProperty(member.Member.Name));
                }

                return columns;
            }

            throw new NotSupportedException(
                "Upsert 的 On 必须是列引用（s.Col）或匿名对象（new { s.A, s.B }）。",
                "UPSERT",
                _context.Dialect.Name,
                null);
        }

        private ColumnInfo ResolveColumnByProperty(string propertyName)
        {
            ColumnInfo column = _table.FindColumn(propertyName);
            if (column == null)
            {
                throw new NotSupportedException(
                    "实体 " + _table.EntityType.Name + " 上不存在属性 " + propertyName + "。",
                    "UPSERT",
                    _context.Dialect.Name,
                    null);
            }

            return column;
        }

        private void EnsureHasEntities()
        {
            if (_entities.Count == 0 && _sourceQuery == null)
            {
                throw new InvalidOperationException("Upsert 需要至少一个 .Values(...) 或一个 .From(查询)。");
            }
        }

        /// <summary>
        /// 构建期准备：非空校验 + <b>批内重复冲突键</b>的检测/消解（D137）。
        /// <para>
        /// 必须在<b>任何</b>渲染/执行之前跑（三个入口：同步 / 异步 / 只渲染），
        /// 且必须在<b>冲突键解析之后</b>——键集合来自 <c>.On()</c> 或主键推断，只有守卫知道。
        /// 分块、临时表、bulk 三条路径都从 <see cref="_entities"/> 取数据，
        /// 所以在这里原地裁剪一次，三条路径自动一致。
        /// </para>
        /// <para>
        /// 为什么在这里做而不是依赖数据库：批内重复键的结局<b>五家三种</b>（SS/Oracle 主键冲突、
        /// PG 报 <c>cannot affect row a second time</c>、MySQL/SQLite 静默取最后），
        /// 而且<b>随 BatchSize 变化</b>（1000 行/块报错、1 行/块静默）。库内拦下才能保证
        /// 「同一份代码在任何库、任何批次大小下结果相同」。
        /// </para>
        /// </summary>
        /// <summary>
        /// 「构建期准备已完成」标志（D251）。
        /// <para>
        /// <b>为什么要幂等</b>：<c>PrepareEntities</c> 被 <c>Execute</c> / <c>ExecuteAsync</c> / <c>ToRendered</c>
        /// 三个入口各调一次，而它内部会<b>重新执行批内去重</b>并覆盖 <c>_removedDuplicateRows</c>。
        /// 先 <c>ToRendered()</c> 再 <c>Execute()</c> 时，第二次去重面对的是<b>已裁剪过</b>的集合，
        /// 于是丢弃数被归零 —— <c>UpsertResult.SkippedDuplicateRows</c> 静默变 0。
        /// </para>
        /// </summary>
        private bool _prepared;

        /// <summary>
        /// <b>实际分块行数</b>：<see cref="UpsertConfig.BatchSize"/> 再按「方言单语句参数上限 ÷ 列数」封顶（D252）。
        /// <para>
        /// <b>为什么必须封顶</b>：SQL Server 的单语句参数上限是 <b>2098</b>（<c>sp_executesql</c> 自占 2），
        /// 而默认 <c>BatchSize = 1000</c> —— 只要实体有 3 个非自增列，1000 行 × 3 列 = 3000 参数，
        /// <b>一次就必抛</b>。抛的还是执行期那道「参数太多」的守卫，文案让用户「减小 BatchSize」，
        /// 等于让用户替库兜底。Insert 早已按这个公式封顶（<c>InsertBuilder.ResolveRowsPerBatch</c>），
        /// Upsert 一直没跟。
        /// </para>
        /// </summary>
        private int RowsPerBatch
        {
            get
            {
                int rows = _config.BatchSize;

                IStatementParameterLimitDialect limit = _context.Dialect as IStatementParameterLimitDialect;
                if (limit == null || limit.MaxStatementParameterCount <= 0)
                {
                    return rows;
                }

                int columnCount = _insertColumns == null ? 0 : _insertColumns.Count;
                if (columnCount <= 0)
                {
                    return rows;
                }

                // ★ <b>余量不是 1</b>（D254）：一条 UPSERT 的参数 =
                //     行数 × 列数
                //   + SET 侧常量（每列最多 1 个）
                //   + <c>SkipUnchanged</c> 时 WHERE 侧再渲一份（每列最多再 1 个）
                //   早先只扣 1，是因为这个公式最早给 Insert 写的 —— Insert 的 SET 侧不产生参数，
                //   扣 1 够用。套到 Upsert 上就少了一截：4 列 × 524 行 = 2096，再加 3 列各带一个字面常量
                //   × 2 份 = 2102 &gt; 2098，照样在执行期被守卫打回。
                //   按上界「列数 × 2 + 1」预留（每列的常量参数实际很少，但按最坏情况算是安全的）。
                int reserved = _insertColumns.Count * 2 + 1;
                int budget = limit.MaxStatementParameterCount;
                if (budget > reserved)
                {
                    budget -= reserved;
                }

                int capped = budget / columnCount;
                if (capped < 1)
                {
                    capped = 1;
                }

                return Math.Min(rows, capped);
            }
        }

        private void PrepareEntities()
        {
            if (_prepared)
            {
                return;
            }

            // ★ BatchSize 必须 > 0（D252）：与 Insert / 批量更新保持一致（它们都有这条）。
            //   设 0 会让分块循环一次都不进（静默不发 SQL），设负数会让 new List(count) 直接抛
            //   ArgumentOutOfRangeException —— 两种都比构建期一句人话难查。
            if (_config.BatchSize <= 0)
            {
                // 与 Insert / 批量更新同一类型同一文案（D253）：同一规则三处两种类型，
                // 调用方 catch 时就得记两套。
                throw new ArgumentException("BatchSize 必须 > 0。", "batchSize");
            }

            EnsureHasEntities();

            // From 形态没有实体：批内重复键的检测/消解不适用（去重是「同一次提交里的重复行」问题，
            // 而源是一整条查询，重复由它自己的 Where/GroupBy 决定）。
            if (_sourceQuery != null)
            {
                // ★ <b>不能静默吃掉 UseTempDB</b>（D250）：执行分支里 From 排在 UseTempDB 之前，
                //   两者同时设置时临时表通道就被无声忽略 —— 结果虽然还是对的，但用户显式给的配置失效了，
                //   这正是「绝不静默降级」禁止的形态。放这里（PrepareEntities）是因为它覆盖
                //   Execute / ExecuteAsync / ToRendered 三个入口，且此刻 Config 已经定稿。
                if (_config.UseTempDB)
                {
                    throw new InvalidOperationException(
                        "Upsert.From 与 UseTempDB = true 互斥：临时表通道用来把内存实体批量灌进库，"
                        + "而 From 的数据源本身就是一条查询（库内搬运），不需要中转表。"
                        + "请去掉 UseTempDB，或改用 .Values(...)。");
                }

                // ★ 同款理由适用于 DuplicateKeys（D253）：From 路径<b>不做批内去重</b>
                //   （源是一整条查询，重复由它自己的 Where/GroupBy 决定），
                //   用户设了 KeepFirst / KeepLast 也不会生效 —— 不拦就是静默吃掉配置。
                //   只拦非默认值：ThrowException 是默认，无法区分「没设」与「显式设成默认」。
                if (_config.DuplicateKeys != DuplicateKeyBehavior.ThrowException)
                {
                    throw new InvalidOperationException(
                        "Upsert.From 与 DuplicateKeys 的 KeepFirst / KeepLast 互斥："
                        + "From 路径的源是一整条查询，不做批内去重（去重由源查询自己的 Where / GroupBy / Distinct 决定），"
                        + "设了也不会生效。请去掉该配置，或改用 .Values(...)。");
                }

                _prepared = true;
                return;
            }

            if (_entities.Count <= 1)
            {
                // 单条不存在批内重复，省掉键解析与字典分配（Upsert 最常见的调用形态）。
                _prepared = true;
                return;
            }

            IList<ColumnInfo> conflictKeys = ResolveGuard().ConflictKeys;
            _removedDuplicateRows = DuplicateKeyInspector.Resolve(
                _entities, conflictKeys, _config.DuplicateKeys, _context.Dialect.Name);

            _prepared = true;
        }

        /// <summary>
        /// 渲染 <c>.From(查询)</c> 形态（V92）：一条 <c>INSERT … SELECT … FROM (子查询) AS …</c>，
        /// <b>不分块</b>（源是一整条查询，没有「批」的概念）。
        /// </summary>
        private RenderedSql RenderFromSource()
        {
            UpsertGuardResult guard = ResolveGuard();
            IList<ColumnInfo> conflictKeys = guard.ConflictKeys;

            EnsureSourceCoversColumns(_sourceQuery);

            ParameterCollector parameters = new ParameterCollector();

            List<ColumnNode> conflictKeyNodes = new List<ColumnNode>(conflictKeys.Count);
            for (int i = 0; i < conflictKeys.Count; i++)
            {
                conflictKeyNodes.Add(new ColumnNode(null, conflictKeys[i].ColumnName));
            }

            List<SetAssignment> updateAssignments = BuildUpdateAssignments(conflictKeys, parameters);

            // ★ 源 = 派生表，**alias 传 null**：RenderTableSource 对子查询只渲染 (SELECT …)，
            //   别名由各家渲染器自己加（PG 用 "src"、MySQL 用 "new" …）。
            //   若这里也传别名，会渲染成 `(…) AS "src" AS "src"` —— 语法错误。
            FromNode sourceTable = new FromNode(_sourceQuery.Node, null);

            // ★ 源列名 ≠ 目标列名（V92）：INSERT 用物理列名（lot_no），
            //   而用户的 Select 别名是属性名（LotNo）。两者按**位置**对齐。
            List<string> sourceColumnNames = new List<string>(_insertColumns.Count);
            for (int i = 0; i < _insertColumns.Count; i++)
            {
                sourceColumnNames.Add(_insertColumns[i].Property != null
                    ? _insertColumns[i].Property.Name
                    : _insertColumns[i].ColumnName);
            }

            UpsertNode node = new UpsertNode(
                FromNode.ForTarget(TargetSchema, TargetTableName, _slot),
                BuildColumnNodes(),
                new List<IList<SqlNodeBase>>(),
                conflictKeyNodes,
                updateAssignments,
                guard.SkipUnchangedWasDowngraded ? false : _skipUnchanged,
                _doNothing,
                sourceTable);

            node.SourceColumnNames = sourceColumnNames;

            RenderedSql rendered = StatementCompiler.Compile(
                _context, node, null, "Upsert 渲染", StatementCompiler.GuardSet.CteOnly);

            // 降级副本必须**带上全部字段**（P44）：手写 new RenderedSql(...) 会把
            // ExplicitPhysicalNames 丢掉，于是 db.Table("x") 的 Upsert 在会话丢失后被守卫误杀。
            // 降级副本必须**带上全部字段**（P44）：手写 new RenderedSql(...) 会把
            // ExplicitPhysicalNames 丢掉，于是 db.Table("x") 的 Upsert 在会话丢失后被守卫误杀。
            return guard.SkipUnchangedWasDowngraded ? rendered.AsFallback() : rendered;
        }

        /// <summary>执行 <c>.From(查询)</c> 形态（单条语句，一次往返）。</summary>
        private UpsertResult ExecuteFromSource()
        {
            RenderedSql rendered = RenderFromSource();

            using (DbCommand command = _context.CreateCommand(rendered, SqlStatementKind.Upsert))
            {
                int affected = command.ExecuteNonQuery();
                return new UpsertResult(affected, rendered.FallbackOccurred);
            }
        }

        /// <summary>
        /// 校验「源查询的输出列覆盖要写入的列」（V92）。
        /// <para>
        /// 映射按<b>名字</b>：渲染时是 <c>SELECT src."列名" FROM (…) AS src</c>，
        /// 源里没有这个列名就会在数据库侧报「无效列」——那是最难查的一类错（SQL 是运行时拼的）。
        /// </para>
        /// <para>
        /// <b>无法确定列名时放行</b>：`Select` 到表达式且无别名（例如 <c>Select(x =&gt; new Order { Qty = x.A * x.B })</c>）
        /// 时拿不到确定的名字，此时不做静态判断，交给数据库 —— 宁可少拦一次，也不误拦合法查询。
        /// </para>
        /// </summary>
        private void EnsureSourceCoversColumns(IProjectionNode source)
        {
            HashSet<string> available = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            IList<SelectItem> items = source.Node.Items;
            for (int i = 0; i < items.Count; i++)
            {
                SelectItem item = items[i];
                string name = item.Alias;

                if (string.IsNullOrEmpty(name))
                {
                    ColumnNode column = item.Expression as ColumnNode;
                    if (column != null)
                    {
                        name = column.ColumnName;
                    }
                }

                if (!string.IsNullOrEmpty(name))
                {
                    available.Add(name);
                }
            }

            // 一个都确定不下来 ⇒ 不做静态判断（见上面的说明）。
            if (available.Count == 0)
            {
                return;
            }

            List<string> missing = new List<string>();
            for (int i = 0; i < _insertColumns.Count; i++)
            {
                // ★ 比对的是**属性名**（源查询的输出列名），不是物理列名 ——
                //   源是 `Select` 到 T 的结果，别名是属性名（LotNo），而物理名是 lot_no。
                string targetName = _insertColumns[i].Property != null
                    ? _insertColumns[i].Property.Name
                    : _insertColumns[i].ColumnName;

                if (!available.Contains(targetName))
                {
                    missing.Add(targetName);
                }
            }

            if (missing.Count > 0)
            {
                throw new NotSupportedException(
                    "Upsert.From：源查询缺少目标列 " + string.Join(", ", missing)
                    + "（源输出：" + string.Join(", ", available) + "）。"
                    + "两种改法：① 在 Select 里补上该列（别名与目标属性名一致）；"
                    + "② 改用 .Values(...) 走实体路径。"
                    // 早先这里写了「用 .Columns(...) 显式声明子集」——**UpsertBuilder 没有这个方法**
                    // （Columns 只在 InsertBuilder 上），等于把用户指向一条不存在的路（D251）。
                    + "（UpsertBuilder 没有 .Columns(...)，子集只能靠「Select 少投影」表达。）",
                    "UPSERT",
                    _context.Dialect.Name,
                    null);
            }
        }

        /// <summary>渲染 [start, start+count) 一段实体为一条 UPSERT SQL。</summary>
        /// <summary><c>OUTPUT</c> / <c>RETURNING</c> 投影（D261；null 或空 = 不追加）。</summary>
        private IList<OutputColumn> _outputColumns;

        /// <summary>
        /// 已经调过 <see cref="Output{TResult}(Expression{Func{T, TResult}})"/> 时拒绝走普通执行路径（D263）。
        /// <para>
        /// <b>为什么必须拦</b>：<c>Output</c> 的语义是「把写入的行读回来」，而
        /// <c>Execute</c> / <c>ToRendered</c> 走的是 <c>ExecuteNonQuery</c> —— 它<b>不读结果集</b>。
        /// 用户写了 <c>Output(...)</c> 却调 <c>Execute()</c>，多半是以为两者能叠加；
        /// 实际结果要么是行被静默丢弃，要么（SQL Server）执行报错。
        /// </para>
        /// </summary>
        private void EnsureNoPendingOutput(string operation)
        {
            if (_outputColumns != null)
            {
                throw new InvalidOperationException(
                    "Upsert." + operation + " 不能与 Output(...) 连用："
                    + "Output 要求把写入的行<b>读回来</b>，而 " + operation + " 不读结果集（ExecuteNonQuery），"
                    + "结果会被静默丢弃。请改用 .Output(...).ToList() / .ToScalar()。");
            }
        }

        /// <summary>
        /// 构建一块的 <see cref="UpsertNode"/>（D261 抽出：<see cref="RenderChunk"/> 与
        /// <see cref="Output{TResult}(Expression{Func{T, TResult}})"/> 必须用<b>同一份</b>构建逻辑，否则两条路径迟早漂移）。
        /// </summary>
        /// <param name="start">起始行下标。</param>
        /// <param name="count">行数。</param>
        /// <param name="includeOutput">是否把 <c>OUTPUT</c>/<c>RETURNING</c> 挂到 node 上（只有 Output 路径为 true）。</param>
        /// <param name="skipUnchangedDowngraded">「跳过无变化」是否被降级（供调用方回填 WasFallback）。</param>
        private UpsertNode BuildChunkNode(
            int start, int count, bool includeOutput, out bool skipUnchangedDowngraded)
        {
            // 守卫：冲突键解析 + 跳过无变化裁决。
            UpsertGuardResult guard = ResolveGuard();
            IList<ColumnInfo> conflictKeys = guard.ConflictKeys;

            // 每块独立的参数收集器（值参数化 + WhenMatched 翻译共用，块间不串号）。
            ParameterCollector parameters = new ParameterCollector();

            // 列清单（ColumnNode）与值行。
            List<ColumnNode> columnNodes = new List<ColumnNode>(_insertColumns.Count);
            for (int i = 0; i < _insertColumns.Count; i++)
            {
                columnNodes.Add(new ColumnNode(null, _insertColumns[i].ColumnName));
            }

            List<IList<SqlNodeBase>> rows = new List<IList<SqlNodeBase>>(count);

            // 值审计：一组值同时用于 INSERT 与冲突后 UPDATE 两个分支，
            // 所以 Kind 是 Upsert 而不是 Insert/Update 各报一次（见 AopAuditKind.Upsert）。
            AuditValueBinder binder = AuditValueBinder.Create(_context, AopAuditKind.Upsert, _table, _slot);

            for (int e = start; e < start + count; e++)
            {
                T entity = _entities[e];
                List<SqlNodeBase> row = new List<SqlNodeBase>(_insertColumns.Count);
                for (int c = 0; c < _insertColumns.Count; c++)
                {
                    ColumnInfo column = _insertColumns[c];
                    object value = column.Property.GetValue(entity, null);
                    if (binder.IsActive)
                    {
                        value = binder.Apply(column, entity, e, value);
                    }

                    // ★ <b>空串守卫</b>（P-01 / D303）：<c>InsertBuilder.AppendRow</c> 有一份，
                    //   而 Upsert 有**自己的**取值循环，此前只调了 <c>parameters.Add</c> ——
                    //   参数收集器里只有长度守卫，没有空串守卫。
                    //   于是在 Oracle（'' 即 NULL）上：Insert 写 "" 构建期抛，Upsert 写 "" **静默变 NULL**。
                    //   ★ 位置必须在 <c>binder.Apply</c> 之后：审计把非空改写成空串时，判的必须是最终值。
                    EmptyStringWriteGuard.RequireValue(
                        _context.Dialect, "Upsert", column.ColumnName, value);

                    row.Add(parameters.Add(value, column));
                }

                rows.Add(row);
            }

            // 冲突键列（ColumnNode）。
            List<ColumnNode> conflictKeyNodes = new List<ColumnNode>(conflictKeys.Count);
            for (int i = 0; i < conflictKeys.Count; i++)
            {
                conflictKeyNodes.Add(new ColumnNode(null, conflictKeys[i].ColumnName));
            }

            // 更新列：显式 WhenMatched 翻译，或省略时「排除冲突键列、其余新值覆盖」。
            List<SetAssignment> updateAssignments = BuildUpdateAssignments(conflictKeys, parameters);

            UpsertNode node = new UpsertNode(
                FromNode.ForTarget(TargetSchema,
                    _slot != null ? _slot.ResolvePhysicalName(_table) : _table.TableName, _slot),
                columnNodes,
                rows,
                conflictKeyNodes,
                updateAssignments,
                guard.SkipUnchangedWasDowngraded ? false : _skipUnchanged,
                _doNothing);

            // ★ OUTPUT/RETURNING（D261）：三种形态都追加在语句**末尾**
            //   （PG/SQLite 的 RETURNING、SQL Server MERGE 的 OUTPUT 都在所有 WHEN 之后）。
            //   `includeOutput` 区分两条路径（D263）：只有 `Output()` 构造的 node 带子句；
            //   普通 `Execute` 的语句**绝不能**带 —— 它用 `ExecuteNonQuery`，
            //   而带 RETURNING 的语句会返回结果集（SQL Server 上直接返回 -1 / 报错）。
            node.Output = includeOutput ? _outputColumns : null;

            skipUnchangedDowngraded = guard.SkipUnchangedWasDowngraded;
            return node;
        }

        private RenderedSql RenderChunk(int start, int count)
        {
            bool skipUnchangedDowngraded;
            UpsertNode node = BuildChunkNode(start, count, false, out skipUnchangedDowngraded);

            RenderedSql rendered = StatementCompiler.Compile(
                _context, node, null, "Upsert 渲染", StatementCompiler.GuardSet.CteOnly);

            // 降级标记：把「跳过无变化」是否被降级写入渲染产物，供 Execute 回填 WasFallback。
            // ★ 同样用 AsFallback（P44）：两处各写一遍已经导致过一次字段丢失。
            return skipUnchangedDowngraded ? rendered.AsFallback() : rendered;
        }

        /// <summary>
        /// 追加 <c>OUTPUT</c> 并返回可枚举的结果，<b>同时投影旧值与新值</b>（D266）。
        /// <para>
        /// 参数顺序 = <b>(incoming, existing)</b>：第 1 个是待写入的行（<c>inserted</c>）、
        /// 第 2 个是库里原来的行（<c>deleted</c>）—— <b>与 UPDATE 的双参 <c>Output</c> 保持同一约定</b>。
        /// 典型用法是比较<b>改前改后</b>的差异（「从 10 改成 20」）。
        /// </para>
        /// <para>
        /// ⚠️ 注意它与 <see cref="WhenMatched"/> 的参数顺序<b>相反</b>：
        /// <c>WhenMatched((existing, incoming) =&gt; …)</c> 是「旧在前」，
        /// 而 <c>Output((incoming, existing) =&gt; …)</c> 是「新在前」——
        /// 前者是「拿两个值算一个新值」，后者是「把两个值都读回来」，两种语义用了相反的顺序。
        /// 这个不一致是历史遗留（UPDATE 的 Output 先定），不要凭直觉写，看注释。
        /// </para>
        /// <para>
        /// <b>只有 SQL Server 能回读旧值</b>（MERGE 的 <c>OUTPUT deleted.*, inserted.*</c>）；
        /// PostgreSQL / SQLite 的 <c>RETURNING</c> 只有写入后的行 ⇒ 用到 <c>existing</c> 时构建期否决，
        /// 不让它被静默渲染成「两列都是新值」。
        /// </para>
        /// </summary>
        /// <typeparam name="TResult">结果类型。</typeparam>
        /// <param name="projection">双参投影（(incoming, existing) =&gt; …）：第 1 个新值、第 2 个旧值。</param>
        /// <returns>可枚举的结果。</returns>
        public OutputQuery<TResult> Output<TResult>(Expression<Func<T, T, TResult>> projection)
        {
            if (projection == null)
            {
                throw new ArgumentNullException("projection");
            }

            return BuildOutput<TResult>(projection);
        }

        /// <summary>
        /// 追加 <c>OUTPUT</c> / <c>RETURNING</c> 并返回可枚举的结果（D261）。
        /// <para>
        /// <b>支持范围</b>：SQL Server（<c>MERGE ... OUTPUT ...</c>）/ PostgreSQL / SQLite（<c>RETURNING</c>）。
        /// MySQL 的 <c>ON DUPLICATE KEY UPDATE</c> 与 Oracle 的 MERGE 都不能回读结果集 —— 构建期否决。
        /// </para>
        /// <para>
        /// ⚠️ <b>批内有重复键时（<c>DuplicateKeys = KeepLast / KeepFirst</c>），
        /// 丢弃数拿不到</b>：去重发生在 <see cref="PrepareEntities"/> 里，而本方法返回的是
        /// <c>List&lt;TResult&gt;</c> —— 没有 <c>UpsertResult.SkippedDuplicateRows</c> 那个字段。
        /// 返回的行数会比传入的少，但<b>少了几条不会告诉你</b>。
        /// 需要这个数字时请改用 <c>.Execute()</c>（它返回 <c>UpsertResult</c>），或者自己先去重。
        /// </para>
        /// <para>
        /// <b>与分块互斥</b>：OUTPUT 要求「一条语句」，而 <c>BatchSize</c> 会把一批拆成多条；
        /// 拆开后每条只回读自己那几十行，调用方拿到的是「一堆互不相干的片段」。
        /// 这里直接否决（与 Insert 同规），而不是静默忽略 BatchSize。
        /// </para>
        /// </summary>
        /// <typeparam name="TResult">结果类型（可写属性由投影的成员初始化器决定）。</typeparam>
        /// <param name="projection">投影（单参 = 待写入/已写入的新行）。</param>
        /// <returns>可枚举的结果（含 <see cref="OutputQuery{TResult}.ToList"/> 等）。</returns>
        public OutputQuery<TResult> Output<TResult>(Expression<Func<T, TResult>> projection)
        {
            if (projection == null)
            {
                throw new ArgumentNullException("projection");
            }

            return BuildOutput<TResult>(projection);
        }

        /// <summary>单参 / 双参两个 <c>Output</c> 重载的共用实现（D266）。</summary>
        /// <typeparam name="TResult">结果类型。</typeparam>
        /// <param name="projection">投影 lambda（形参个数决定 inserted / deleted 的绑定）。</param>
        private OutputQuery<TResult> BuildOutput<TResult>(LambdaExpression projection)
        {
            OutputCapabilityGuard.EnsureOutputSupported(_context.Dialect, "UPSERT");

            PrepareEntities();

            if (_sourceQuery != null)
            {
                throw new NotSupportedException(
                    "Upsert.Output 暂不支持 From(查询) 形态：该形态的源是一整条查询，"
                    + "投影列与目标列的对应关系需要在渲染期才确定。请改用 .Values(...) 后 Output。",
                    "Upsert.Output",
                    _context.Dialect.Name,
                    null);
            }

            if (_config.UseTempDB)
            {
                throw new NotSupportedException(
                    "Upsert.Output 与 UseTempDB = true 互斥：临时表通道是「四步」（建表/灌数/MERGE/删表），"
                    + "OUTPUT 只能挂在其中一条语句上，回读到的行数与「本次写入」对不上。",
                    "Upsert.Output",
                    _context.Dialect.Name,
                    null);
            }

            if (_entities.Count > RowsPerBatch)
            {
                throw new NotSupportedException(
                    "Upsert.Output 要求整批走<b>一条语句</b>，但当前 " + _entities.Count
                    + " 行超过了单条语句的容量（" + RowsPerBatch + " 行，按方言参数上限与列数算出）。"
                    + "OUTPUT 会把 BatchSize 静默忽略，回读结果与调用方的预期对不上。"
                    + "两条出路：① 自己分批调用（每批不超过上面这个容量）；"
                    + "② 不要 Output，改用 .Execute()，需要回读就按业务键再查一次。",
                    "Upsert.Output",
                    _context.Dialect.Name,
                    null);
            }

            OutputParseResult parsed = OutputProjectionParser.Parse(projection, _table, false);
            _outputColumns = parsed.Columns;

            bool skipUnchangedDowngraded;
            UpsertNode node = BuildChunkNode(0, _entities.Count, true, out skipUnchangedDowngraded);

            return new OutputQuery<TResult>(
                _context, node, parsed.ResultProperties, parsed.Constructor, parsed.ConstructorParameters);
        }

        /// <summary>
        /// 翻译显式 <c>WhenMatched((existing, incoming) =&gt; new T { … })</c> 为 SetAssignment 列表。
        /// <para>
        /// <c>existing</c> / <c>incoming</c> 分别绑定到哨兵别名（<see cref="UpsertNode.TargetColumnAlias"/> /
        /// <see cref="UpsertNode.SourceColumnAlias"/>），由方言渲染器识别并落成「旧值列 / 新值列」前缀。
        /// </para>
        /// </summary>
        private List<SetAssignment> TranslateWhenMatched(IList<ColumnInfo> conflictKeys, ParameterCollector parameters)
        {
            LambdaExpression lambda = _whenMatched;

            // 两个参数：existing（旧值）、incoming（新值），都绑定到目标表，但用哨兵别名区分。
            var bindings = new List<SourceBinding>();
            bindings.Add(new SourceBinding(lambda.Parameters[0].Name, _table, UpsertNode.TargetColumnAlias));
            bindings.Add(new SourceBinding(lambda.Parameters[1].Name, _table, UpsertNode.SourceColumnAlias));

            SqlExpressionTranslator translator = new SqlExpressionTranslator(
                bindings, parameters, _context.Dialect);

            Expression body = lambda.Body;
            if (body.NodeType == ExpressionType.Convert || body.NodeType == ExpressionType.ConvertChecked)
            {
                body = ((UnaryExpression)body).Operand;
            }

            List<SetAssignment> assignments = new List<SetAssignment>();

            // 具名对象初始化器：new T { A = expr, B = expr }。
            MemberInitExpression memberInit = body as MemberInitExpression;
            if (memberInit != null)
            {
                for (int i = 0; i < memberInit.Bindings.Count; i++)
                {
                    MemberAssignment assignment = memberInit.Bindings[i] as MemberAssignment;
                    if (assignment == null)
                    {
                        throw new NotSupportedException(
                            "Upsert 的 WhenMatched 只支持「列 = 表达式」形态。",
                            "UPSERT",
                            _context.Dialect.Name,
                            null);
                    }

                    ColumnInfo column = ResolveColumnByProperty(assignment.Member.Name);
                    SqlNodeBase value = translator.Translate(assignment.Expression);
                    assignments.Add(new SetAssignment(new ColumnNode(null, column.ColumnName), value));
                }

                EnsureAssignmentsNotEmpty(assignments);
                return assignments;
            }

            // 匿名对象：new { A = expr, B = expr }（NewExpression，成员名在 Members 里）。
            NewExpression newExpr = body as NewExpression;
            if (newExpr != null)
            {
                for (int i = 0; i < newExpr.Arguments.Count; i++)
                {
                    string memberName = newExpr.Members != null && newExpr.Members[i] != null
                        ? newExpr.Members[i].Name
                        : null;

                    if (memberName == null)
                    {
                        throw new NotSupportedException(
                            "Upsert 的 WhenMatched 匿名对象里必须显式写成员名（new { Qty = … }）。",
                            "UPSERT",
                            _context.Dialect.Name,
                            null);
                    }

                    ColumnInfo column = ResolveColumnByProperty(memberName);
                    SqlNodeBase value = translator.Translate(newExpr.Arguments[i]);
                    assignments.Add(new SetAssignment(new ColumnNode(null, column.ColumnName), value));
                }

                EnsureAssignmentsNotEmpty(assignments);
                return assignments;
            }

            throw new NotSupportedException(
                "Upsert 的 WhenMatched 必须是 new T { … } 或 new { … } 形态。",
                "UPSERT",
                _context.Dialect.Name,
                null);
        }

        /// <summary>
        /// <b>空赋值清单 = 无效 SQL</b>（D136 顺带修）：修前 <c>.WhenMatched((e, i) =&gt; new T { })</c>
        /// 会渲染出 <c>… UPDATE SET</c> 后面什么都没有（五方言全中），只能等执行时炸在数据库侧，
        /// 报错还指不到「你写了个空的 WhenMatched」。
        /// <para>
        /// 用户写空对象的真实意图几乎一定是「冲突时别动」——那正是 <c>.DoNothing()</c>，所以文案直接指路。
        /// </para>
        /// </summary>
        private void EnsureAssignmentsNotEmpty(List<SetAssignment> assignments)
        {
            if (assignments.Count > 0)
            {
                return;
            }

            throw new InvalidOperationException(
                "Upsert 的 WhenMatched 没有给出任何要更新的列（空对象），会渲染出 "
                + "「UPDATE SET」后面为空的非法 SQL。两种可能："
                + "① 你想「冲突时什么都不做」⇒ 用 .DoNothing()（不产生写入，也不触发 UPDATE）；"
                + "② 你想跳过没变化的行 ⇒ 用 .OnlyUpdateWhenChanged() 并给出要更新的列。");
        }

        /// <summary>
        /// 省略 WhenMatched 时的默认更新列：排除冲突键列，其余插入列全部用「新值覆盖」
        /// （值引用哨兵 <see cref="UpsertNode.SourceColumnAlias"/> 的新值列）。
        /// </summary>
        private List<SetAssignment> BuildDefaultUpdateAssignments(IList<ColumnInfo> conflictKeys)
        {
            List<SetAssignment> assignments = new List<SetAssignment>();

            for (int i = 0; i < _insertColumns.Count; i++)
            {
                ColumnInfo column = _insertColumns[i];

                if (IsConflictKey(column, conflictKeys))
                {
                    continue;   // 冲突键列在 ON 命中时值相等，更新它是空操作，跳过。
                }

                // 新值覆盖：列 = 源新值列（哨兵，方言落成 EXCLUDED/new/source）。
                SqlNodeBase sourceColumn = new ColumnNode(UpsertNode.SourceColumnAlias, column.ColumnName);
                assignments.Add(new SetAssignment(new ColumnNode(null, column.ColumnName), sourceColumn));
            }

            return assignments;
        }

        private static bool IsConflictKey(ColumnInfo column, IList<ColumnInfo> conflictKeys)
        {
            for (int i = 0; i < conflictKeys.Count; i++)
            {
                if (conflictKeys[i].ColumnName == column.ColumnName)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
