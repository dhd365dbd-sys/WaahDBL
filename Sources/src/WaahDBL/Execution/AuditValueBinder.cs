using System;
using WaahDBL.Dialect;
using WaahDBL.Metadata;

namespace WaahDBL.Execution
{
    /// <summary>
    /// <b>值审计的调用点</b>：把「这次写哪张表、是哪类语句」固定下来，逐列回调
    /// <see cref="Aop.AuditValue"/> 并回传处理后的值。
    /// <para>
    /// <b>为什么要有这一层</b>：同一个回调要在四个构建器（Insert / Update 单语句 / Update 批量 /
    /// Upsert）里各接一次。若每个构建器自己拼 <see cref="AopAuditValueEventArgs"/>，迟早有一处
    /// 忘了传 <see cref="AopAuditValueEventArgs.Entity"/>、忘了 <c>RowIndex</c>、或把
    /// <c>IsTemp</c> 丢了 —— 那种偏差不会报错，只会让审计台账悄悄失真。收口到这里，
    /// 「事件参数的形状」只有一份。
    /// </para>
    /// <para>
    /// <b>为什么无订阅者时返回 <see cref="Inactive"/> 单例</b>：值审计对每个单元格都要问一次，
    /// 任何分配都会乘上「行数 × 列数」。共享一个空实现 = 一次 bool 判断，零分配。
    /// </para>
    /// </summary>
    internal sealed class AuditValueBinder
    {
        /// <summary>无订阅者时用的空实现（<see cref="IsActive"/> 恒 false）。</summary>
        internal static readonly AuditValueBinder Inactive = new AuditValueBinder();

        private readonly Aop _aop;
        private readonly AopAuditKind _kind;
        private readonly AopAuditTable _table;
        private readonly string _operationId;

        /// <summary>
        /// 目标方言 —— <b>只为空串门禁</b>（B23 / D313）。
        /// <para>
        /// 审计是<b>写入</b>路径的唯一漏斗：处理器把值改成 <c>""</c> 时，参数通道的长度守卫
        /// （挂在 <c>ParameterCollector.Add</c>）与批量通道的守卫（挂在 <c>Values()</c>）
        /// <b>看的都是原值</b>，改写后的值两边都绕过。
        /// </para>
        /// </summary>
        private readonly IDialect _dialect;

        private AuditValueBinder()
        {
        }

        private AuditValueBinder(
            Aop aop, AopAuditKind kind, AopAuditTable table, string operationId, IDialect dialect)
        {
            _aop = aop;
            _kind = kind;
            _table = table;
            _operationId = operationId;
            _dialect = dialect;
        }

        /// <summary>
        /// 造一个调用点；没有 <c>AuditValue</c> 订阅者（或元数据缺失）⇒ <see cref="Inactive"/>。
        /// <para>
        /// 每次<b>渲染</b>调用一次即可（不是每个值一次）：表身份只在这里解析一次，
        /// 之后逐列复用，避免「每格都算一遍分表名/schema」。
        /// </para>
        /// </summary>
        /// <param name="context">上下文（取 <see cref="Aop"/>）。</param>
        /// <param name="kind">语句类别。</param>
        /// <param name="table">实体元数据。</param>
        /// <param name="slot">表位（决定物理名覆盖 / 临时表 / 别名）；可为 null。</param>
        /// <returns>调用点。</returns>
        internal static AuditValueBinder Create(
            WaahDBLContext context, AopAuditKind kind, TableInfo table, TableSlot slot)
        {
            if (context == null || table == null)
            {
                return Inactive;
            }

            Aop aop = context.Aop;
            if (aop == null || !aop.HasAuditValue)
            {
                return Inactive;
            }

            AopAuditTable identity = AopAuditTable.ForEntity(table, slot);
            if (identity == null)
            {
                return Inactive;
            }

            // 当前是否在「一次逻辑操作」内（批量 DML 的 Execute 会开作用域）：
            // 有 ⇒ 本次审计属于那次操作，审计侧可按 id 把成百上千次回调聚成一条记录；
            // 无（如 ToRendered 预览）⇒ null，那不是一次真实写入。
            // ★ 用本 Context 的 Aop 实例（P37）：作用域不再跨 Context 共享。
            Aop.OperationScope scope = aop.CurrentScope;

            return new AuditValueBinder(
                aop, kind, identity, scope == null ? null : scope.OperationId, context.Dialect);
        }

        /// <summary>是否有订阅者（false ⇒ 调用方直接走原路径，连属性都不必预先读）。</summary>
        internal bool IsActive
        {
            get { return _aop != null; }
        }

        /// <summary>
        /// 审计一个<b>常量值</b>：返回最终要绑进 SQL 的值。
        /// </summary>
        /// <param name="column">列元数据。</param>
        /// <param name="entity">实体行对象（位置参数路径为 null）。</param>
        /// <param name="rowIndex">行号（无行概念的路径为 null）。</param>
        /// <param name="value">原值。</param>
        /// <returns>审计后的值（处理器没改就是原值）。</returns>
        internal object Apply(ColumnInfo column, object entity, int? rowIndex, object value)
        {
            if (_aop == null)
            {
                return value;
            }

            AopAuditValueEventArgs args = new AopAuditValueEventArgs(
                _kind, _table, column, entity, rowIndex, value, false, _operationId);

            _aop.OnAuditValue(args);

            // ★ <b>审计改写出来的值同样要过长度守卫</b>（B10）。理由：
            //   ① 参数通道的守卫挂在 `ParameterCollector.Add`，那一步读的是<b>原值</b>；
            //      审计在 `ApplyAuditValues` 里直接改 `ParamNode.Value`，绕过了守卫。
            //   ② 原生批量通道的守卫挂在 `InsertBuilder.Values()`（构造期，读原值）；
            //      审计在 `BulkRows()` 里克隆后改值，同样绕过。
            //   两处都是「守卫看的是原值、真正发出去的是审计值」—— 审计把 8 字符改成 17 字符时，
            //   驱动照样静默截断。放在这里（所有审计路径的唯一漏斗）一处即覆盖全部通道。
            RequireLengthWithinDeclared(column, args.NewValue);

            // ★ B23 / D313：<b>空串同样要在这里判</b>。
            //   B10 修长度守卫时只补了长度、漏了空串 —— 于是 Oracle 上审计把值改成 ""
            //   （脱敏 / 打码的典型写法）会静默落库成 NULL，而不经审计直接写 "" 会抛。
            //   放在长度守卫旁边：两件事是同一个「改写后的值也要合规」的不变式。
            //   ⚠️ 只在本层判，**不能**把空串门禁塞回 `ParameterBinder.Resolve`（B22 的教训：
            //   那里同时服务查询参数，`Coalesce(x.Barcode, string.Empty)` 会被误伤）。
            EmptyStringWriteGuard.RequireValue(_dialect, "值审计改写", column.ColumnName, args.NewValue);

            return args.NewValue;
        }

        /// <summary>
        /// 审计一个<b>表达式赋值</b>（<c>SET Qty = Qty + 1</c>）：这种值在执行前算不出来，
        /// 所以只告诉处理器「这一列被算出来了」；处理器<b>写</b> <c>NewValue</c> 则表示
        /// 「用常量覆盖掉整个表达式」。
        /// </summary>
        /// <param name="column">列元数据。</param>
        /// <param name="entity">实体行对象。</param>
        /// <param name="rowIndex">行号。</param>
        /// <param name="replacement">处理器写的常量值（仅返回 true 时有效）。</param>
        /// <returns>处理器是否要覆盖掉表达式。</returns>
        internal bool TryApplyComputed(ColumnInfo column, object entity, int? rowIndex, out object replacement)
        {
            replacement = null;

            if (_aop == null)
            {
                return false;
            }

            AopAuditValueEventArgs args = new AopAuditValueEventArgs(
                _kind, _table, column, entity, rowIndex, null, true, _operationId);

            _aop.OnAuditValue(args);

            if (!args.ValueChanged)
            {
                return false;
            }

            // ★ 用常量覆盖整个表达式时，那个常量同样会落进这一列（B10）——
            //   守卫挂在参数收集器上的话它读不到这个值，所以在这里补一次。
            RequireLengthWithinDeclared(column, args.NewValue);

            // ★ B23 / D313：常量覆盖同样要过空串门禁（与 Apply 那条同一个不变式）。
            EmptyStringWriteGuard.RequireValue(_dialect, "值审计改写", column.ColumnName, args.NewValue);

            replacement = args.NewValue;
            return true;
        }

        /// <summary>
        /// 审计结果必须仍在列的声明长度内（<c>[Column(Length)]</c> / <c>DbType="varchar(n)"</c>）。
        /// <para>
        /// <b>为什么审计也要受这条约束</b>：Length 是<b>列的物理上限</b>，与值从哪来无关。
        /// 审计把它改长 ⇒ 驱动仍按列宽截断 ⇒ 用户以为加密/脱敏后的值落库了，实际只落了前半截。
        /// 判据与报文复用 <see cref="ColumnLengthGuard"/>（不另写一份）。
        /// </para>
        /// </summary>
        /// <param name="column">列元数据。</param>
        /// <param name="value">审计后的值（可为 null）。</param>
        private static void RequireLengthWithinDeclared(ColumnInfo column, object value)
        {
            if (value == null)
            {
                return;
            }

            ColumnLengthGuard.Require(
                ColumnLengthGuard.EffectiveLength(column),
                column == null ? null : column.ColumnName,
                value);
        }
    }
}
