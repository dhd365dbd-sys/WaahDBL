using System;
using System.Collections.Generic;
using System.Data;
using System.Reflection;
using System.Text;
using WaahDBL.Metadata;

using System.Threading;
using System.Diagnostics;
namespace WaahDBL
{
    /// <summary>
    /// <b>值审计的语句类别</b>（<c>db.Aop.AuditValue</c> 用）。
    /// <para>
    /// <b>为什么不用 <see cref="SqlStatementKind"/></b>：那个枚举里 <c>Select</c> / <c>Ddl</c> /
    /// <c>Procedure</c> 在「逐列值」语境下永远不可能出现 —— 用它等于把不可能的状态摆进 API，
    /// 用户 switch 时还得写死分支。专用枚举只有三个<b>真会发生</b>的状态。
    /// </para>
    /// <para>
    /// <b>没有 <c>Delete</c></b>：值钩子只能改「已定下来的值」，改不了语句类型 ——
    /// 把 <c>DELETE</c> 变成「软删 UPDATE」需要换整条语句，不是改个参数能做到的。
    /// 要软删请显式写 <c>db.Update&lt;T&gt;().Set(x =&gt; x.IsDeleted, true)</c>。
    /// 删除行为的观测走 <see cref="Aop.Executed"/>（类别 + 影响行数）+ <c>OUTPUT deleted.*</c>。
    /// </para>
    /// </summary>
    public enum AopAuditKind
    {
        /// <summary>INSERT 的列值。</summary>
        Insert = 0,

        /// <summary>UPDATE 的 SET 赋值（含实体直传批量）。</summary>
        Update,

        /// <summary>
        /// UPSERT 的列值。
        /// <para>
        /// ⚠️ 同一组值<b>同时用于 INSERT 与冲突后 UPDATE 两个分支</b>（<c>INSERT … ON CONFLICT</c> /
        /// <c>ON DUPLICATE KEY</c> / <c>MERGE</c> 都是这个形状）—— 所以 <c>CreatedAt</c> 这类
        /// 「只在插入时写」的列在这里<b>没法区分</b>：要么两个分支都写、要么都不写。
        /// 需要严格区分就拆成显式 <c>Insert</c> / <c>Update</c> 两次调用。
        /// </para>
        /// </summary>
        Upsert
    }

    /// <summary>
    /// <b>被审计的那张表</b>（<see cref="AopAuditValueEventArgs.Table"/>）。
    /// <para>
    /// <b>为什么不把这些挂到列上</b>（如 <c>e.Property.TableName</c>）：<c>ColumnInfo</c> 是
    /// 元数据层的<b>全局缓存产物</b>，一张临时表和它的同名实体表<b>共用同一份列元数据</b> ——
    /// 把表身份挂到列上必然串味（临时表写入的审计会记成业务表，反之亦然）。
    /// 表身份属于「这次写的是哪张表」，是语句的属性，不是列的属性。
    /// </para>
    /// <para>
    /// <b>没有 <c>DatabaseName</c></b>：库名属于<b>连接</b>（运行时，可能因切连接而变），
    /// 不属于语句。绑定期给的「配置里的库名」在真正执行时不一定是那个库 —— 那是在撒谎。
    /// 要库名请从 <c>context.Connection.Database</c> 自取。
    /// </para>
    /// </summary>
    public sealed class AopAuditTable
    {
        internal AopAuditTable(
            Type entityType, string tableName, string schema, string alias, bool isTemp, bool isCte)
        {
            EntityType = entityType;
            TableName = tableName;
            Schema = schema;
            Alias = alias;
            IsTemp = isTemp;
            IsCte = isCte;
        }

        /// <summary>实体类型。</summary>
        public Type EntityType { get; private set; }

        /// <summary>
        /// 最终写入的<b>物理表名</b>：表位带覆盖（分表 / 临时表）时用它，否则用 <c>[Table]</c> 的默认表名。
        /// </summary>
        public string TableName { get; private set; }

        /// <summary>最终 schema（临时表为 <c>null</c> 或库名，见 <see cref="TableSlot.ResolveSchema"/>）。</summary>
        public string Schema { get; private set; }

        /// <summary>SQL 里的表别名；未指定为 <c>null</c>。</summary>
        public string Alias { get; private set; }

        /// <summary>
        /// 是否<b>临时表</b>。
        /// <para>
        /// 审计日志里必须能区分：临时表是一次性的中间结果，写进去的值通常<b>不该</b>进审计台账；
        /// 而它与业务表<b>同名</b>（<c>#hot</c> / <c>temp.hot</c>），光看表名分不出来。
        /// </para>
        /// </summary>
        public bool IsTemp { get; private set; }

        /// <summary>写目标是否是 CTE（仅 SQL Server 支持 DML-on-CTE）。</summary>
        public bool IsCte { get; private set; }

        /// <summary>诊断用文本（<b>不是</b> SQL）：<c>schema.table AS 别名</c>。</summary>
        public override string ToString()
        {
            string name = string.IsNullOrEmpty(Schema) ? TableName : Schema + "." + TableName;
            return string.IsNullOrEmpty(Alias) ? name : name + " AS " + Alias;
        }

        /// <summary>
        /// 由「实体元数据 + 表位」造出表身份。
        /// <para>
        /// 表名与 schema 一律走<b>表位的解析结果</b>（<c>ResolvePhysicalName</c> / <c>ResolveSchema</c>）——
        /// 这是分表覆盖与临时表的唯一正确来源；直接用 <c>table.TableName</c> 会把
        /// <c>db.Table("order_202601")</c> 的写入记成 <c>order</c>、把 <c>#hot</c> 记成业务表。
        /// </para>
        /// </summary>
        internal static AopAuditTable ForEntity(TableInfo table, TableSlot slot)
        {
            if (table == null)
            {
                return null;
            }

            string tableName = slot == null ? table.TableName : slot.ResolvePhysicalName(table);
            string schema = slot == null ? table.Schema : slot.ResolveSchema(table);

            return new AopAuditTable(
                table.EntityType,
                tableName,
                schema,
                slot == null ? null : slot.Alias,
                slot != null && slot.IsTemp,
                slot != null && slot.IsCte);
        }
    }

    /// <summary>
    /// <b>值审计</b>事件参数（<c>db.Aop.AuditValue</c>）：每一列的值被固化进语句之前过一遍，
    /// 处理器可<b>读</b>也可<b>改</b>。
    /// <para>
    /// <b>为什么没有 <c>OldValue</c></b>（这是刻意的，不是漏了）：
    /// <list type="number">
    /// <item>一条 <c>UPDATE … WHERE</c> 影响 N 行，<b>旧值是 N 个各不相同的值</b>，不是单值 ——
    /// 硬塞进这个「一列一值」的 DTO 里，量纲就对不上；</item>
    /// <item>要拿到它必须多一次 SELECT，且不加锁就是竞态（读到旧值、写时已被别人改），
    /// 加 <c>FOR UPDATE</c> 就是锁等待 —— 把一条语句拆成两条，违背本库「你写什么就执行什么」；</item>
    /// <item>真正的旧值出口已经存在：<c>UPDATE … OUTPUT deleted.*, inserted.*</c>（SQL Server）/
    /// <c>RETURNING</c>（PG / SQLite / Oracle）。要「改前改后」用 <see cref="Aop.Executed"/> + <c>Output()</c>，
    /// 别在绑定期伪造。</item>
    /// </list>
    /// 所以只有 <see cref="NewValue"/>，名字直说它是「即将写进去的值」。
    /// </para>
    /// </summary>
    public sealed class AopAuditValueEventArgs : EventArgs
    {
        private object _newValue;

        internal AopAuditValueEventArgs(
            AopAuditKind kind, AopAuditTable table, ColumnInfo column,
            object entity, int? rowIndex, object newValue, bool isComputed, string operationId)
        {
            Kind = kind;
            Table = table;
            Column = column;
            Property = column.Property;
            Entity = entity;
            RowIndex = rowIndex;
            _newValue = newValue;
            IsComputed = isComputed;
            OperationId = operationId;
        }

        /// <summary>
        /// <b>本次审计属于哪一次逻辑操作</b>（与命令级事件的
        /// <see cref="AopExecutingEventArgs.OperationId"/> 同一套 id）。
        /// <para>
        /// <b>为什么值审计也需要它</b>：批量写入时值审计会按「行 × 列」触发成百上千次
        /// （100 行 × 4 列 = 400 次）。审计侧真正想记的是<b>一次写入操作</b>，
        /// 不是 400 条互不相干的记录 —— 拿 <see cref="OperationId"/> 分组 + 
        /// <see cref="RowIndex"/> 定位，才能还原成「这次批量写了什么」。
        /// </para>
        /// <para>
        /// <c>null</c> = 不在操作作用域内，典型是 <c>ToRendered()</c>（只渲染、未执行）
        /// 与 <c>db.Ado.*</c> 的裸 SQL —— 那些不算「一次写入操作」。
        /// </para>
        /// </summary>
        public string OperationId { get; private set; }

        /// <summary>语句类别（见 <see cref="AopAuditKind"/>）。</summary>
        public AopAuditKind Kind { get; private set; }

        /// <summary>被写的表（物理名 / schema / 别名 / 是否临时表）。</summary>
        public AopAuditTable Table { get; private set; }

        /// <summary>列元数据（复用 <c>Metadata.ColumnInfo</c>：属性名、列名、主键/自增/长度/精度都在）。</summary>
        public ColumnInfo Column { get; private set; }

        /// <summary>CLR 属性（= <see cref="ColumnInfo.Property"/>）；<c>e.Property.Name</c> 即属性名。</summary>
        public PropertyInfo Property { get; private set; }

        /// <summary>
        /// 实体行对象；<b>位置参数</b>路径（<c>Values(1, "a")</c>）与单语句 <c>Update</c> 为 <c>null</c>。
        /// <para>值改写<b>不会回写</b>它（见 <see cref="NewValue"/>）。</para>
        /// </summary>
        public object Entity { get; private set; }

        /// <summary>
        /// 行号（0 起）：实体批量 / 多行 <c>VALUES</c> 时指出是第几行；
        /// 「无行」路径（单语句 <c>Update … Set</c>）为 <c>null</c>。
        /// </summary>
        public int? RowIndex { get; private set; }

        /// <summary>
        /// 这一列的值是不是<b>表达式</b>而不是常量 —— 如 <c>Set(x =&gt; x.Qty, x =&gt; x.Qty + 1)</c>。
        /// <para>
        /// 为 <c>true</c> 时 <see cref="NewValue"/> 恒为 <c>null</c>：新值要等数据库执行时才算得出来，
        /// 框架拿不到。此时给 <see cref="NewValue"/> 赋值 = <b>用常量覆盖掉整个表达式</b>
        /// （<c>SET Qty = @p</c> 取代 <c>SET Qty = Qty + 1</c>）；不给就保持表达式原样。
        /// </para>
        /// </summary>
        public bool IsComputed { get; private set; }

        /// <summary>
        /// <b>即将写入的值</b>（可读可写）。写它 = 用该值覆盖这一列。
        /// <para>
        /// <b>只影响本次语句的参数，不回写实体对象</b>：改调用方的 POCO 是隐藏副作用
        /// （同一个对象后面还要拿去做别的操作时，值已经被偷偷改过）。需要回写自己写
        /// <c>e.Property.SetValue(e.Entity, e.NewValue, null)</c>。
        /// </para>
        /// <para>
        /// ⚠️ 每次<b>渲染</b>都会重新触发本事件（<c>Execute</c> 前渲染一次；先调
        /// <c>ToRendered()</c> 再 <c>Execute()</c> 就是两次）。所以「只在原值为 null 时才赋值」
        /// 这类写法在第二次渲染时看到的是上一次审计后的值 —— 要幂等的规则请自己判断。
        /// </para>
        /// </summary>
        public object NewValue
        {
            get { return _newValue; }
            set
            {
                _newValue = value;
                ValueChanged = true;
            }
        }

        /// <summary>处理器是否<b>写过</b> <see cref="NewValue"/>（诊断用；<c>IsComputed</c> 时用它决定是否丢弃表达式）。</summary>
        public bool ValueChanged { get; private set; }
    }
    /// <summary>
    /// <b>语句类别</b>：AOP 事件里用来区分"这条 SQL 是查询还是写入"。
    /// <para>
    /// 取值来源有两个，优先级从高到低：
    /// <list type="number">
    /// <item><b>调用路径已知</b>：<c>db.From&lt;T&gt;()</c> ⇒ <see cref="Select"/>、
    /// <c>InsertInto</c> ⇒ <see cref="Insert"/>、<c>Upsert</c> ⇒ <see cref="Upsert"/>、
    /// 临时表 DDL ⇒ <see cref="Ddl"/>、存储过程 ⇒ <see cref="Procedure"/>。</item>
    /// <item><b>裸 SQL 按首关键字推断</b>（<c>db.Ado.*</c>）：<c>SELECT</c>/<c>WITH</c> ⇒ Select、
    /// <c>INSERT</c> ⇒ Insert、<c>MERGE</c> ⇒ Upsert、<c>CREATE</c>/<c>DROP</c>/<c>ALTER</c> ⇒ Ddl、
    /// <c>EXEC</c>/<c>CALL</c>/<c>BEGIN</c> ⇒ Procedure，其余 ⇒ <see cref="Raw"/>。</item>
    /// </list>
    /// </para>
    /// <para>
    /// ⚠️ 推断是<b>尽力而为</b>：裸 SQL 里 <c>WITH … DELETE</c>（数据修改型 CTE）会落到
    /// <see cref="Select"/>，因为第一个关键字是 <c>WITH</c>。要准确就改用查询链（路径已知）。
    /// </para>
    /// </summary>
    public enum SqlStatementKind
    {
        /// <summary>无法判断（空文本 / 意外的语句）。</summary>
        Unknown = 0,

        /// <summary>查询。</summary>
        Select,

        /// <summary>插入。</summary>
        Insert,

        /// <summary>更新。</summary>
        Update,

        /// <summary>删除。</summary>
        Delete,

        /// <summary>插入或更新（<c>MERGE</c> / <c>ON CONFLICT</c> / <c>ON DUPLICATE KEY</c>）。</summary>
        Upsert,

        /// <summary>清空表（<c>TRUNCATE</c>）。</summary>
        Truncate,

        /// <summary>DDL（建/删表、建索引）。</summary>
        Ddl,

        /// <summary>存储过程调用。</summary>
        Procedure,

        /// <summary>裸 SQL，且首关键字无法归类。</summary>
        Raw
    }

    /// <summary>
    /// 一条参数快照（AOP 事件里用）。
    /// <para>
    /// <b>为什么是快照而不是 <c>DbParameter</c> 本身</b>：同一条命令可能被<b>反复执行</b>
    /// （<c>UpdateDataset</c> 逐行、批量分块）—— 参数值每次都不一样。
    /// 直接把活的参数对象交给事件处理器，日志里记下的会是「最后一次的值」。
    /// </para>
    /// </summary>
    public sealed class AopParameterInfo
    {
        internal AopParameterInfo(string name, object value, DbType? dbType)
        {
            Name = name;
            Value = value;
            DbType = dbType;
        }

        /// <summary>参数名（含方言前缀，如 <c>@p0</c>）。</summary>
        public string Name { get; private set; }

        /// <summary>参数值（执行那一刻的值；<c>DBNull</c> 归一为 <c>null</c>）。</summary>
        public object Value { get; private set; }

        /// <summary>声明的 <see cref="System.Data.DbType"/>（驱动未声明时为 null）。</summary>
        public DbType? DbType { get; private set; }

        /// <summary><c>@p0=1</c> 形态的文本（便于日志）。</summary>
        public override string ToString()
        {
            return Name + "=" + (Value == null ? "NULL" : Convert.ToString(Value, System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    /// <summary>
    /// <b>执行前</b>事件参数（<c>db.Aop.Executing</c>）。
    /// </summary>
    public class AopExecutingEventArgs : EventArgs
    {
        internal AopExecutingEventArgs(
            SqlStatementKind kind, string sql, CommandType commandType, IReadOnlyList<AopParameterInfo> parameters,
            DateTimeOffset startTime, long startTimestamp)
        {
            Kind = kind;
            Sql = sql;
            CommandType = commandType;
            Parameters = parameters;
            StartTime = startTime;
            StartTimestamp = startTimestamp;
            State = new Dictionary<string, object>();

            // 默认「不在任何操作作用域内」；AopDbCommand 在进入执行时会挂上真实值。
            StatementIndex = -1;
        }

        /// <summary>语句类别（见 <see cref="SqlStatementKind"/> 的判定规则）。</summary>
        public SqlStatementKind Kind { get; private set; }

        /// <summary>
        /// <b>本次连接的目标名</b>（D288）—— 读写分离下是 <c>"工厂A·写"</c> / <c>"A·A从2"</c>；
        /// 未启用路由时为 <c>null</c>。
        /// <para>
        /// <b>为什么要在事件里带它</b>：分库项目排查"这条语句走了哪台"时，
        /// 事后读 <c>db.LastTargetName</c> 只能看到<b>最后一次</b>；
        /// 日志里带上它才能把「SQL」和「它跑在哪台」对应起来。
        /// </para>
        /// </summary>
        public string TargetName { get; internal set; }

        /// <summary>
        /// <b>本条语句属于哪一次逻辑操作</b> —— 同一次 <c>Execute</c> 内的多条 SQL 共享同一个 id。
        /// <para>
        /// <b>为什么需要它</b>：批量 DML 会把 N 行拆成多条 SQL（250 行 → 3 条），
        /// 命令级事件因此触发 3 次、每次只带其中一块。<b>但它们在语义上是「一次写入」</b>——
        /// 同一条语句模板、只是参数不同。把 <see cref="OperationId"/> 相同的若干条按
        /// <see cref="StatementIndex"/> 排序，就还原成「一次审计」，而不是 3 条互不相干的记录。
        /// </para>
        /// <para>
        /// <b>用法</b>：日志侧按 <c>OperationId</c> 分组，每组记一条审计；
        /// 需要细节时再展开每块的 <c>Sql</c> / <c>Parameters</c>。
        /// </para>
        /// <para>
        /// <c>null</c> = 不在操作作用域内：<c>db.Ado.*</c> 直接执行、纯查询（<c>ToList</c> 等），
        /// 或<b>没有订阅任何命令级事件</b>（零开销原则）。
        /// </para>
        /// </summary>
        public string OperationId { get; private set; }

        /// <summary>
        /// 本条语句在该操作内的<b>序号</b>（0 起）。批量分块时它就是「第几块」。
        /// <para>
        /// <c>-1</c> = 不在操作作用域内（与 <see cref="OperationId"/> 为 <c>null</c> 同步）。
        /// </para>
        /// <para>
        /// <b>总块数不在这里</b>：语句执行时还不知道后面还有几块。
        /// 要总数看 <see cref="Aop.OperationExecuted"/> 的 <c>Statements.Count</c>，
        /// 或自己按 <c>OperationId</c> 分组后数个数。
        /// </para>
        /// </summary>
        public int StatementIndex { get; private set; }

        /// <summary>挂到操作作用域（由 <c>AopDbCommand</c> 在进入执行时调用一次）。</summary>
        internal void AttachToOperation(string operationId, int statementIndex)
        {
            OperationId = operationId;
            StatementIndex = statementIndex;
        }

        /// <summary>
        /// 将要执行的 SQL 文本。<b>可改写</b>：赋值即在真正执行前替换命令文本。
        /// <para>
        /// 只替换文本、<b>不改参数集合</b>：改了 SQL 里的占位符却不加对应参数，执行时驱动会报参数缺失 ——
        /// 这是调用方的责任，框架不做占位符与参数的一致性校验（改写的自由度优先）。
        /// </para>
        /// </summary>
        public string Sql { get; set; }

        /// <summary>命令类型（<c>Text</c> / <c>StoredProcedure</c>）。</summary>
        public CommandType CommandType { get; private set; }

        /// <summary>
        /// 执行那一刻的参数快照（只读；值不会被后续执行改动）。
        /// <para>⚠️ 含原始值（可能有敏感信息），写日志前请自行脱敏。</para>
        /// </summary>
        public IReadOnlyList<AopParameterInfo> Parameters { get; private set; }

        /// <summary><c>@p0=1, @p1=abc</c> 形态的参数文本（便于日志）。</summary>
        public string ParametersText
        {
            get
            {
                if (Parameters == null || Parameters.Count == 0)
                {
                    return string.Empty;
                }

                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < Parameters.Count; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(", ");
                    }

                    sb.Append(Parameters[i].ToString());
                }

                return sb.ToString();
            }
        }

        /// <summary>
        /// 前后事件共享的字典：<c>Executing</c> 里塞的东西，<c>Executed</c> 里能取到
        /// （常用于放 scope id / 调用点标记，把两条日志串起来）。
        /// </summary>
        public Dictionary<string, object> State { get; internal set; }

        /// <summary>
        /// <b>本次执行的开始时间</b>（墙钟，带时区偏移）。
        /// <para>
        /// 取值点是「框架进入执行拦截」那一刻 —— 早于 <see cref="Sql"/> 提交给驱动，
        /// 因此也早于任何一条 SQL 真正到达数据库。与渲染 SQL 的那段时间无关。
        /// </para>
        /// <para>
        /// <b>为什么是 <see cref="DateTimeOffset"/> 而不是 <see cref="DateTime"/></b>：
        /// <c>DateTime</c> 的 <c>Kind</c> 在跨进程/跨机器传递时会被抹掉，
        /// 日志里出现「本地时间」与「UTC」混排就再也对不齐；偏移量一起带走才是无歧义的。
        /// 需要本地时间用 <c>e.StartTime.LocalDateTime</c>，需要 <c>DateTime</c> 用 <c>e.StartTime.DateTime</c>。
        /// </para>
        /// <para>
        /// 与 <see cref="AopExecutedEventArgs.EndTime"/> 的关系：<c>EndTime - StartTime</c>
        /// <b>恒等于</b> <see cref="AopExecutedEventArgs.Elapsed"/>。
        /// </para>
        /// </summary>
        public DateTimeOffset StartTime { get; private set; }

        /// <summary>
        /// <b>框架内部使用</b>：与 <see cref="StartTime"/> 同一刻取的单调时钟刻度
        /// （<see cref="System.Diagnostics.Stopwatch.GetTimestamp"/>）。
        /// <para>
        /// <b>为什么不用墙钟算耗时</b>：服务器会跑 NTP，墙钟可能<b>往回跳</b>。
        /// 用单调时钟算差值，耗时永远非负、也不会被校时压扁成 0。
        /// </para>
        /// </summary>
        internal long StartTimestamp { get; private set; }
    }

    /// <summary>
    /// <b>执行后</b>事件参数（<c>db.Aop.Executed</c>）：继承执行前那份，因此
    /// <see cref="AopExecutingEventArgs.State"/> 与 <see cref="AopExecutingEventArgs.Sql"/>
    /// 在这里同样可读（<see cref="AopExecutingEventArgs.Sql"/> 是<b>最终实际执行</b>的文本，含改写）。
    /// </summary>
    public sealed class AopExecutedEventArgs : AopExecutingEventArgs
    {
        internal AopExecutedEventArgs(
            AopExecutingEventArgs before, TimeSpan elapsed, int? rowsAffected, int? rowsRead, object result, Exception exception)
            : base(before.Kind, before.Sql, before.CommandType, before.Parameters, before.StartTime, before.StartTimestamp)
        {
            Elapsed = elapsed;
            EndTime = before.StartTime + elapsed;
            RowsAffected = rowsAffected;
            RowsRead = rowsRead;
            Result = result;
            Exception = exception;

            // 状态必须传下去 —— 这是「前后配对」的唯一手段。
            State = before.State;

            // 操作归属也要传下去：Executing 时已经分配了序号，Executed 必须沿用同一个，
            // 否则「前」拿 0、「后」拿 1，配起来就对不上了。
            AttachToOperation(before.OperationId, before.StatementIndex);
        }

        /// <summary>
        /// <b>本次执行的结束时间</b>（墙钟，带时区偏移）= <see cref="AopExecutingEventArgs.StartTime"/> + <see cref="Elapsed"/>。
        /// <para>
        /// <b>为什么是算出来的、不是结束时再取一次当前时间</b>：再取一次会引入两个问题 ——
        /// ① 服务器校时可能在执行途中把墙钟往回拨，<c>EndTime</c> 会跑到 <c>StartTime</c> 之前（日志看起来像穿越）；
        /// ② 两次取时间之间的微小误差会让 <c>EndTime - StartTime ≠ Elapsed</c>，
        /// 于是「同一个事件里的三个数」互相打脸。用 <see cref="Elapsed"/>（单调时钟）推出来，
        /// 三者的关系<b>永远自洽</b>：<c>EndTime - StartTime == Elapsed</c>。
        /// </para>
        /// <para>
        /// ⚠️ 查询类在<b>读器释放</b>时才发事件，所以 <c>EndTime</c> 是「读完/放弃读完」的时刻，
        /// 而不是「首行返回」的时刻 —— 与 <see cref="Elapsed"/> 的口径一致。
        /// </para>
        /// </summary>
        public DateTimeOffset EndTime { get; private set; }

        /// <summary>
        /// 框架拦截到的执行耗时（单调时钟测量，永不为负）。
        /// <para>
        /// 口径分两类：
        /// <list type="bullet">
        /// <item><b>非查询</b>：从「触发 <c>Executing</c>」到驱动返回（含 <c>Executing</c> 处理器自身耗时，通常微秒级）。</item>
        /// <item><b>查询</b>：到<b>读器释放</b>为止 —— 含真正读完/中途放弃所花的时间，这才是慢查询监控该看到的数。</item>
        /// </list>
        /// 不含 SQL 渲染与命令构建（那两步在创建命令时就结束了）。
        /// </para>
        /// </summary>
        public TimeSpan Elapsed { get; private set; }

        /// <summary>
        /// 影响行数（仅<b>非查询</b>类；查询类为 null）。
        /// <para>驱动对某些 DDL 会返回 -1，那是驱动行为，框架不改写。</para>
        /// </summary>
        public int? RowsAffected { get; private set; }

        /// <summary>
        /// 读取行数（仅<b>查询</b>类；非查询为 null）。跨多个结果集累加。
        /// </summary>
        public int? RowsRead { get; private set; }

        /// <summary>驱动返回值原件：非查询是行数，标量是那个值，查询是 null。</summary>
        public object Result { get; private set; }

        /// <summary>执行过程中的异常；成功时为 null。</summary>
        public Exception Exception { get; private set; }

        /// <summary>是否成功（<see cref="Exception"/> 为 null）。</summary>
        public bool Succeeded
        {
            get { return Exception == null; }
        }
    }

    /// <summary>
    /// <b>操作级</b>事件参数（V90）：<b>一次逻辑操作</b>期间执行的全部语句。
    /// <para>
    /// <b>为什么需要它</b>：命令级事件（<see cref="Aop.Executing"/> / <see cref="Aop.Executed"/>）
    /// 是「一条 SQL 一次」，而批量 DML 会把 N 行拆成多条 SQL 执行 ——
    /// 250 行的批量更新在命令级上呈现为 <b>3 次</b>事件，每次只带其中一块的文本。
    /// 想记「这次操作到底发了什么」的人只能自己拼，或者误以为第一条就是全部
    /// （<c>ToRendered().Sql</c> 只交付第一块的同一个坑）。
    /// </para>
    /// <para>
    /// <b>与命令级的关系</b>：<b>并存，不替代</b>。命令级仍是逐条的（慢 SQL 定位、单条失败、
    /// 逐条审计都依赖它），操作级只是在其上再叠一层汇总。二者触发顺序：
    /// 每条语句的 <c>Executed</c> 先发，全部结束后发一次本事件。
    /// </para>
    /// <para>
    /// <b>覆盖范围</b>：批量 DML（Insert / Update / Delete / Upsert 的多块路径）。
    /// 单条 SQL 的操作与单条命令等价，不再单独发 —— 免得同一件事被记两遍。
    /// </para>
    /// </summary>
    public sealed class AopOperationEventArgs : EventArgs
    {
        internal AopOperationEventArgs(
            SqlStatementKind kind, string operationId, IReadOnlyList<AopExecutedEventArgs> statements, TimeSpan elapsed)
        {
            Kind = kind;
            OperationId = operationId;
            Statements = statements;
            Elapsed = elapsed;

            int total = 0;
            System.Exception first = null;
            for (int i = 0; i < statements.Count; i++)
            {
                if (statements[i].RowsAffected.HasValue)
                {
                    total += statements[i].RowsAffected.Value;
                }

                if (first == null && statements[i].Exception != null)
                {
                    first = statements[i].Exception;
                }
            }

            TotalRowsAffected = total;
            Exception = first;

            // 模板视图：批量分块是「同一条语句模板 + 多组参数」，不是 N 条不同的 SQL。
            // 实测（200 行 / 100 = 2 块）：两块文本**逐字相同**（都 2965 字符），只有参数值不同。
            SqlTemplate = statements.Count > 0 ? statements[0].Sql : null;

            // 不同文本的数量：全整块 ⇒ 1；有残块 ⇒ 2（残块是同一模板按行数截断）。
            // 用「数不同」而不是「比长度」，因为用户真正关心的是「要存几份文本」。
            HashSet<string> distinct = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < statements.Count; i++)
            {
                distinct.Add(statements[i].Sql);
            }

            DistinctSqlCount = distinct.Count;
        }

        /// <summary>
        /// <b>本次操作的语句模板</b> —— 取第一条语句的 SQL。
        /// <para>
        /// <b>为什么只给一份就够</b>：批量 DML 是「<b>同一条模板 + 多组参数</b>」。
        /// 实测 200 行按 100 分块时，两块 SQL <b>逐字相同</b>（都 2965 字符），
        /// 差异只在参数值 —— 所以日志/审计侧只需存这一份文本，再按
        /// <see cref="Statements"/> 的顺序存各自的参数即可。
        /// </para>
        /// <para>
        /// ⚠️ <b>残块例外</b>：行数不是块大小整数倍时，最后一块的 SQL 更短
        /// （同一模板截断到剩余行数）。此时 <see cref="DistinctSqlCount"/> 为 2，
        /// 要精确比对就取 <c>Statements[i].Sql</c>。
        /// </para>
        /// </summary>
        public string SqlTemplate { get; private set; }

        /// <summary>
        /// 本次操作里<b>不同 SQL 文本的数量</b>：<c>1</c> = 所有语句逐字相同（纯整块）；
        /// <c>2</c> = 除整块外还有一个残块（末块更短）。
        /// <para>
        /// 用途：决定「要存几份文本」。等于 1 时只存 <see cref="SqlTemplate"/> 一份；
        /// 等于 2 时按 <c>Statements[i].Sql</c> 取（通常只有末块不同）。
        /// </para>
        /// </summary>
        public int DistinctSqlCount { get; private set; }

        /// <summary>本次操作的语句类别（<c>Update</c> / <c>Delete</c> / <c>Insert</c> / <c>Upsert</c>）。</summary>
        public SqlStatementKind Kind { get; private set; }

        /// <summary>
        /// <b>本次操作的 id</b> —— 与它包含的每条 <see cref="OperationId"/> <b>逐字相同</b>。
        /// <para>
        /// 作用：把「汇总事件」与「命令级事件」对上。只订阅命令级的人也能靠这个 id 自己聚合，
        /// 不必额外订阅本事件。
        /// </para>
        /// </summary>
        public string OperationId { get; private set; }

        /// <summary>
        /// 本次操作期间<b>实际执行</b>的全部语句，按执行顺序排列。
        /// 每条都是完整的 <see cref="AopExecutedEventArgs"/>（含 <c>Sql</c> / 参数 / 行数 / 耗时 / 异常）。
        /// </summary>
        public IReadOnlyList<AopExecutedEventArgs> Statements { get; private set; }

        /// <summary>本次操作的影响行数合计（<c>RowsAffected</c> 为 null 的语句按 0 计）。</summary>
        public int TotalRowsAffected { get; private set; }

        /// <summary>本次操作的墙钟总耗时（从进入操作到全部语句执行完）。</summary>
        public TimeSpan Elapsed { get; private set; }

        /// <summary>是否被拆成多条语句（<c>false</c> = 只有一条，此时操作级与命令级信息等价）。</summary>
        public bool IsBatched
        {
            get { return Statements.Count > 1; }
        }

        /// <summary>第一条失败语句的异常；全部成功时为 <c>null</c>。</summary>
        public Exception Exception { get; private set; }
    }

    /// <summary>
    /// <b>AOP 门面</b>：<c>db.Aop.Executing</c> / <c>db.Aop.Executed</c>（语句级）与
    /// <c>db.Aop.AuditValue</c>（值级）。
    /// <para>
    /// 三段时间轴依次咬合：<b>值审计</b>（渲染期，逐列可改值）→ <b>Executing</b>（命令即将执行，可改 SQL 文本）
    /// → <b>Executed</b>（结果回来，带耗时/行数/异常）。
    /// </para>
    /// <para>
    /// <b>为什么是事件而不是 interface</b>：AOP 的典型用法是"这一个 Context 上挂一个日志/指标"，
    /// 用 <c>+=</c> 一行就能挂上；接口形态要么逼用户写一个空实现类，要么逼框架依赖 DI 容器。
    /// 需要复用逻辑时把处理器写成方法组即可（<c>db.Aop.Executed += OnExecuted;</c>）。
    /// </para>
    /// <para>
    /// <b>覆盖范围</b>：所有经 <c>DbCommand</c> 的路径 —— 单表/多表/投影查询、Insert / Update /
    /// Delete / Upsert / Truncate / OUTPUT、<c>db.Ado.*</c>（含存储过程）、临时表 DDL、
    /// 以及 L3 批量路径里的 SQL 语句。
    /// <b>不覆盖</b>驱动原生批量通道（<c>SqlBulkCopy</c> / <c>LOAD DATA</c> / <c>INSERT ALL</c>）——
    /// 它们没有 <c>DbCommand</c>，要观测请用方言的批量返回值或数据库侧监控。
    /// </para>
    /// <para>
    /// <b>开销</b>：没有订阅者时<b>零成本</b>（不建包装对象、不取时间戳、不拍参数快照）。
    /// 所以生产环境留着事件代码不会变慢，只有真正挂上处理器才付代价。
    /// </para>
    /// <para>
    /// ⚠️ <b>处理器抛异常会原样上抛</b>（不做吞掉降级）：日志组件写磁盘失败时，查询会跟着失败。
    /// 这是刻意选择 —— 「静默吞掉用户的 bug」比「暴露它」危害大得多。处理器里请自行 try/catch。
    /// </para>
    /// <para>
    /// ⚠️ <b>不要在处理器里用同一个 Context 执行 SQL</b>：会触发嵌套事件（可以递归下去）。
    /// 需要写审计表请另开 Context，或把数据排队到执行之外处理。
    /// </para>
    /// </summary>
    public sealed class Aop
    {
        private EventHandler<AopExecutingEventArgs> _executing;
        private EventHandler<AopExecutedEventArgs> _executed;
        private EventHandler<AopAuditValueEventArgs> _auditValue;

        /// <summary>操作级订阅者（V90）：一次逻辑操作汇总一次，与命令级并存。</summary>
        private EventHandler<AopOperationEventArgs> _operationExecuted;

        internal Aop()
        {
        }

        /// <summary>
        /// <b>执行前</b>触发：可读可改 SQL 文本（改写在真正执行前生效）。
        /// </summary>
        public event EventHandler<AopExecutingEventArgs> Executing
        {
            add { _executing += value; }
            remove { _executing -= value; }
        }

        /// <summary>
        /// <b>执行后</b>触发：携带起止时间（<see cref="AopExecutingEventArgs.StartTime"/> /
        /// <see cref="AopExecutedEventArgs.EndTime"/>）、耗时、影响/读取行数、异常。
        /// <para>查询类在<b>读器释放</b>时触发（那时才知道读了多少行），非查询类在驱动返回后立即触发。</para>
        /// </summary>
        public event EventHandler<AopExecutedEventArgs> Executed
        {
            add { _executed += value; }
            remove { _executed -= value; }
        }

        /// <summary>
        /// <b>值审计</b>触发点：每一列的值被固化进语句之前过一遍，可读可改（见
        /// <see cref="AopAuditValueEventArgs.NewValue"/>）。
        /// <para>
        /// <b>触发时机 = 渲染期</b>（真正要生成 SQL 的那一刻），不是 <c>.Set()</c>/<c>.Values()</c>
        /// 调用时，也不是执行之后。两个后果都重要：
        /// <list type="bullet">
        /// <item>「建了不执行」不会凭空留下审计记录、也不会白白占一个时间戳；</item>
        /// <item>时间戳是<b>执行那一刻</b>的值，而不是构建那一刻 —— 延迟执行的场景不会记错时间。</item>
        /// </list>
        /// </para>
        /// <para>
        /// <b>覆盖范围</b>：走参数绑定的写入路径 ——
        /// <c>InsertInto&lt;T&gt;().Values(row)</c>（单实体 / 实体集合）、
        /// <c>Update&lt;T&gt;().Set(…)</c>（常量与表达式）、<c>Update&lt;T&gt;().Values(rows)</c>、
        /// <c>Upsert&lt;T&gt;().Values(entity)</c>。
        /// <b>不覆盖</b>：<c>Delete</c>（无值可审，见 <see cref="AopAuditKind"/>）、
        /// <c>INSERT INTO … SELECT</c>（值是查询表达式）、驱动原生批量通道
        /// （<c>SqlBulkCopy</c> / <c>COPY</c> / <c>LOAD DATA</c>，没有逐值通道）、
        /// <c>db.Ado.*</c> 的裸 SQL（框架不知道哪一列是哪一列）。
        /// </para>
        /// <para>
        /// <b>开销</b>：没有订阅者时<b>零成本</b>（不建绑定对象、不读属性、不逐列回调）。
        /// </para>
        /// <para>
        /// ⚠️ <b>处理器抛异常会原样上抛</b>，SQL 不会发出去（与 <see cref="Executing"/> 一致）。
        /// ⚠️ 每次<b>渲染</b>都触发；<c>ToRendered()</c> 后再 <c>Execute()</c> 是两次。
        /// </para>
        /// </summary>
        public event EventHandler<AopAuditValueEventArgs> AuditValue
        {
            add { _auditValue += value; }
            remove { _auditValue -= value; }
        }

        /// <summary>是否有 <c>AuditValue</c> 订阅者（内部用：无订阅者时不走值审计路径）。</summary>
        internal bool HasAuditValue
        {
            get { return _auditValue != null; }
        }

        /// <summary>是否有 <c>Executing</c> 订阅者（内部用：无订阅者时不包装命令）。</summary>
        internal bool HasExecuting
        {
            get { return _executing != null; }
        }

        /// <summary>是否有 <c>Executed</c> 订阅者。</summary>
        internal bool HasExecuted
        {
            get { return _executed != null; }
        }

        /// <summary>
        /// 是否有<b>命令级</b>订阅者（<c>Executing</c> / <c>Executed</c>）——
        /// false ⇒ 不包装 <c>DbCommand</c>，零开销。
        /// <para>
        /// <b>刻意不含 <c>AuditValue</c></b>：值审计发生在<b>渲染期</b>，与命令包装毫无关系。
        /// 只订阅审计的人不该因此付一层命令装饰器的代价。
        /// </para>
        /// </summary>
        internal bool HasAny
        {
            get { return _executing != null || _executed != null || _operationExecuted != null; }
        }

        internal void OnExecuting(AopExecutingEventArgs args)
        {
            EventHandler<AopExecutingEventArgs> handler = _executing;
            if (handler != null)
            {
                handler(this, args);
            }
        }

        internal void OnExecuted(AopExecutedEventArgs args)
        {
            EventHandler<AopExecutedEventArgs> handler = _executed;
            if (handler != null)
            {
                handler(this, args);
            }
        }

        internal void OnAuditValue(AopAuditValueEventArgs args)
        {
            EventHandler<AopAuditValueEventArgs> handler = _auditValue;
            if (handler != null)
            {
                handler(this, args);
            }
        }

        // ══════════════════════ 操作级（多语句汇总，V90） ══════════════════════

        /// <summary>
        /// 当前操作的作用域（<b>每个 Context 一个</b>，P37）。
        /// <para>
        /// <b>为什么从 <c>static AsyncLocal</c> 改成实例字段</b>：<c>AsyncLocal</c> 是<b>进程级</b>的 ——
        /// 它只按「异步流」分组，<b>不区分是哪个 Context</b>。于是：
        /// </para>
        /// <list type="bullet">
        /// <item>同一个异步流里两个 Context 各自批量写，<b>后者会并入前者的作用域</b>：
        /// 汇总里混进别的 Context 的 SQL、<c>TotalRowsAffected</c> 一起加错；</item>
        /// <item>文档那句「另开一个 Context 写审计表可以避开」<b>是假的</b> —— 作用域是静态的，
        /// 换 Context 照样串。</item>
        /// </list>
        /// <para>
        /// <b>现在的语义</b>（按实例存，就是按 Context 存）：
        /// </para>
        /// <list type="bullet">
        /// <item><b>不同 Context 完全隔离</b> —— 各看各的 <see cref="OperationScope"/>，
        /// 并发/交错都不会串台；</item>
        /// <item><b>同一 Context 内的嵌套与子任务并入同一作用域</b>：一条连接本来就是一条串行语句流，
        /// 子任务里发的 SQL 仍属于这次操作的审计范围。要<b>独立汇总</b>，请另开 Context
        ///（现在真的有效）。</item>
        /// </list>
        /// </summary>
        private OperationScope _currentScope;

        internal OperationScope CurrentScope
        {
            get { return _currentScope; }
            set { _currentScope = value; }
        }

        /// <summary>是否有<b>操作级</b>订阅者。</summary>
        internal bool HasOperationSubscriber
        {
            get { return _operationExecuted != null; }
        }

        /// <summary>
        /// <b>读器是否需要包一层</b>（B52 / D327）—— 与 <c>AopDbCommand.End()</c> 的触发判据<b>同源</b>。
        /// <para>
        /// <b>缺陷</b>：包装判据原来是 <c>HasExecuted</c>，而 <c>End()</c> 的判据是
        /// <c>HasExecuted || HasOperationSubscriber</c>。只订阅 <c>OperationExecuted</c>
        /// （审计最常见的用法）时，读器不被包装 ⇒ <c>AopDataReader.Complete()</c> 不执行
        /// ⇒ <c>End()</c> 不执行 ⇒ 读类语句永远不会进入操作汇总。
        /// </para>
        /// <para>
        /// 今天写路径不发 reader，所以触发不到；但只要给 <c>OUTPUT</c> 挂上操作作用域（B51），
        /// 这就是半截 —— 两处判据必须一起收拢，故抽成这个属性、两处都引它。
        /// </para>
        /// </summary>
        internal bool NeedsReaderWrapper
        {
            get { return HasExecuted || HasOperationSubscriber; }
        }

        /// <summary>
        /// <b>操作级</b>事件：一次逻辑操作（如「批量更新 250 行」被拆成 3 条 SQL）<b>只触发一次</b>，
        /// 事件里带全部语句。
        /// <para>
        /// 与命令级并存：每条语句仍各自触发 <see cref="Executed"/>，本事件在全部结束后再发一次。
        /// </para>
        /// </summary>
        public event EventHandler<AopOperationEventArgs> OperationExecuted
        {
            add { _operationExecuted += value; }
            remove { _operationExecuted -= value; }
        }

        /// <summary>
        /// 开启一个操作作用域，<c>using</c> 结束时汇总发一次 <see cref="OperationExecuted"/>。
        /// <para>
        /// 两种情况返回 <c>null</c>（调用方 <c>using (…) { }</c> 对 null 是安全的）：
        /// <b>没有订阅者</b>（零开销）、<b>已在作用域内</b>（嵌套不重复收集，
        /// 否则内层语句会被外层再记一遍）。
        /// </para>
        /// <para>
        /// ★ <b>「有订阅者」的判断包含命令级</b>（<c>Executing</c> / <c>Executed</c>），
        /// 不只是 <see cref="OperationExecuted"/>：操作 id 与序号（<c>OperationId</c> /
        /// <c>StatementIndex</c>）正是给<b>命令级</b>处理器用来把批量多次执行聚成一次审计的。
        /// 只订阅命令级却拿不到 id，等于这个能力白做。
        /// </para>
        /// </summary>
        /// <param name="kind">本次操作的语句类别。</param>
        /// <returns>作用域（可 <c>using</c>）或 <c>null</c>。</returns>
        internal IDisposable BeginOperation(SqlStatementKind kind)
        {
            if (_currentScope != null)
            {
                return null;
            }

            // 只有订阅了操作级才需要收集语句本身；只订阅命令级 / 值审计的，只需要 id + 序号。
            bool collectStatements = _operationExecuted != null;

            // ★ 三类订阅者都算「用得上操作 id」：
            //   · Executed / Executing —— 把批量拆出的多条 SQL 聚成一次审计；
            //   · AuditValue —— 把成百上千次「行 × 列」回调聚成一次写入
            //     （只订阅审计、不订阅命令级是最常见的用法，漏了它等于能力形同虚设）。
            if (!collectStatements && _executing == null && _executed == null && _auditValue == null)
            {
                return null;
            }

            return new OperationScope(this, kind, collectStatements);
        }

        /// <summary>把一条已执行语句挂到当前作用域（每个命令执行完调用一次）。</summary>
        internal void AppendStatement(AopExecutedEventArgs args)
        {
            OperationScope scope = _currentScope;
            if (scope != null)
            {
                scope.Append(args);
            }
        }

        private void OnOperationExecuted(AopOperationEventArgs args)
        {
            EventHandler<AopOperationEventArgs> handler = _operationExecuted;
            if (handler != null)
            {
                handler(this, args);
            }
        }

        /// <summary>一次操作的作用域：收集其间的所有语句，<c>Dispose</c> 时汇总发一次事件。</summary>
        internal sealed class OperationScope : IDisposable
        {
            private readonly Aop _owner;
            private readonly SqlStatementKind _kind;
            private readonly long _startTimestamp = Stopwatch.GetTimestamp();
            private readonly List<AopExecutedEventArgs> _statements = new List<AopExecutedEventArgs>();
            private readonly object _sync = new object();
            private readonly bool _collectStatements;
            private int _sequence;
            private bool _disposed;

            internal OperationScope(Aop owner, SqlStatementKind kind, bool collectStatements)
            {
                _owner = owner;
                _kind = kind;
                _collectStatements = collectStatements;

                // 「一次逻辑操作」的身份：批量拆成几条 SQL 就共用一个 id，
                // 让命令级处理器能把它们聚成一条审计记录（见 AopExecutingEventArgs.OperationId）。
                OperationId = Guid.NewGuid().ToString("N");

                _owner._currentScope = this;
            }

            /// <summary>本次操作的 id（同一次操作内的所有语句共享）。</summary>
            internal string OperationId { get; private set; }

            /// <summary>取下一条语句的序号（0 起）。由命令包装在<b>进入执行时</b>调用一次。</summary>
            internal int NextSequence()
            {
                return _sequence++;
            }

            internal void Append(AopExecutedEventArgs args)
            {
                // 只订阅命令级时不收集：id + 序号已经够聚合，没必要为汇总事件攒一份用不上的列表。
                if (!_collectStatements)
                {
                    return;
                }

                // ★ 加锁（P37）：同一 Context 上的子任务/并发语句会往同一个列表里写。
                //   裸 List 并发 Add 会**丢元素**（两个线程抢同一个 index）或**破坏内部数组**
                //   （扩容时读到半成品），而这里的元素正是审计汇总本身 —— 丢了不报错、只少了行。
                lock (_sync)
                {
                    _statements.Add(args);
                }
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;

                if (ReferenceEquals(_owner._currentScope, this))
                {
                    _owner._currentScope = null;
                }

                // 取快照：Dispose 之后仍可能有在途语句往列表里写（子任务尚未结束），
                // 直接把 _statements 交出去会让事件处理方看到「还在变」的集合。
                List<AopExecutedEventArgs> snapshot;
                lock (_sync)
                {
                    snapshot = new List<AopExecutedEventArgs>(_statements);
                }

                // 0 条：什么都没发（空集合早退、构建期否决前就抛了）。
                // 1 条：操作级与命令级信息完全等价，再发一次只会让同一件事被记两遍。
                if (snapshot.Count <= 1)
                {
                    return;
                }

                _owner.OnOperationExecuted(new AopOperationEventArgs(
                    _kind, OperationId, snapshot, Stopwatch.GetElapsedTime(_startTimestamp)));
            }
        }
    }
}
