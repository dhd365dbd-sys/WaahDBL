using System.Collections.Generic;
using WaahDBL.Dialect;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// UPSERT 语句节点（V70）。承载「插入或更新」的完整语义，由 <c>UpsertBuilder</c> 构造，
    /// 各 provider 的 <c>RenderUpsert</c> 按方言渲染成 <c>MERGE</c> / <c>ON CONFLICT</c> /
    /// <c>ON DUPLICATE KEY UPDATE</c> 三种形态之一。
    /// <para>
    /// 为什么是独立节点而不是复用 <see cref="InsertNode"/>：INSERT 与 UPSERT 的 SQL 形态在
    /// 五库上根本不同（SS/Oracle 走 MERGE、PG/SQLite 走 ON CONFLICT、MySQL 走 ODKU），
    /// 且 UPSERT 多出「冲突键」与「冲突时更新」两组语义，塞进 InsertNode 会让它背上
    /// 不属于它的字段。故单列节点、单走渲染分支。
    /// </para>
    /// </summary>
    public sealed class UpsertNode : SqlNodeBase
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (Target != null)
            {
                children.Add(Target);
            }

            if (Columns != null)
            {
                for (int i = 0; i < Columns.Count; i++)
                {
                    children.Add(Columns[i]);
                }
            }

            if (Rows != null)
            {
                for (int i = 0; i < Rows.Count; i++)
                {
                    IList<SqlNodeBase> row = Rows[i];
                    for (int j = 0; j < row.Count; j++)
                    {
                        children.Add(row[j]);
                    }
                }
            }

            if (ConflictKeys != null)
            {
                for (int i = 0; i < ConflictKeys.Count; i++)
                {
                    children.Add(ConflictKeys[i]);
                }
            }

            if (SourceTable != null)
            {
                children.Add(SourceTable);
            }

            if (UpdateAssignments != null)
            {
                for (int i = 0; i < UpdateAssignments.Count; i++)
                {
                    children.Add(UpdateAssignments[i]);
                }
            }


            return children;
        }

        /// <summary>
        /// <c>existing</c>（目标旧值）列引用的<b>哨兵别名</b>。
        /// <para>
        /// <c>WhenMatched((existing, incoming) =&gt; …)</c> 里 <c>existing.X</c> 翻译成
        /// <c>ColumnNode(本常量, "X")</c>。渲染器在 <c>RenderUpsert</c> 的表达式渲染里识别
        /// 本哨兵，把它落成方言的「目标旧值列」前缀（SS/Oracle 的 <c>target</c>、
        /// PG/MySQL/SQLite 的裸列名）。
        /// </para>
        /// <para>
        /// 用控制字符 <c>\u0001</c> 开头，保证与任何用户 SQL 别名都不可能撞名。
        /// </para>
        /// </summary>
        public const string TargetColumnAlias = "\u0001upsert_target";

        /// <summary>
        /// <c>incoming</c>（源新值）列引用的<b>哨兵别名</b>。语义与 <see cref="TargetColumnAlias"/> 对称，
        /// 落成方言的「源新值列」前缀（SS/Oracle 的 <c>source</c>、PG/SQLite 的 <c>EXCLUDED</c>、
        /// MySQL 的 <c>new</c>）。
        /// </summary>
        public const string SourceColumnAlias = "\u0001upsert_source";

        /// <summary>目标表（无别名）。</summary>
        public FromNode Target { get; private set; }

        /// <summary>要插入的列（有序），与 <see cref="Rows"/> 每行的值按位置对齐。</summary>
        public IList<ColumnNode> Columns { get; private set; }

        /// <summary>行集：每行是一组与 Columns 对齐的值表达式（已参数化）。</summary>
        public IList<IList<SqlNodeBase>> Rows { get; private set; }

        /// <summary>冲突键列（有序）。用于 MERGE 的 ON / ON CONFLICT 的 (…) 列表。</summary>
        public IList<ColumnNode> ConflictKeys { get; private set; }

        /// <summary>
        /// 可选的「源表」引用。null = 用 <see cref="Rows"/> 渲染多行 VALUES；
        /// 非 null = <c>SELECT … FROM &lt;源&gt;</c> 形态（V70 临时表批量路径 / V92 <c>.From(查询)</c>），
        /// <see cref="Rows"/> 在该变体下为空。
        /// </summary>
        public FromNode SourceTable { get; private set; }

        /// <summary>
        /// <b>源列名</b>（与 <see cref="Columns"/> 按下标一一对应）；<c>null</c> = 直接用
        /// <see cref="Columns"/> 的列名。
        /// <para>
        /// ★ <b>为什么需要这一层</b>（V92）：两个名字在两种路径下不是一回事 ——
        /// <list type="bullet">
        /// <item><b>临时表通道</b>：源表是按<b>物理列名</b>建的，所以源列名 = <c>Columns[i].ColumnName</c>（如 <c>lot_no</c>）。</item>
        /// <item><b><c>.From(查询)</c></b>：源是用户 <c>Select</c> 到 <c>T</c> 的结果，别名是<b>属性名</b>（如 <c>LotNo</c>）。
        /// 于是 <c>INSERT INTO t (lot_no) SELECT src.LotNo</c> —— INSERT 用物理名、SELECT 用属性名，<b>按位置对齐</b>。</item>
        /// </list>
        /// 若两者混用，就会渲出 <c>src.lot_no</c> 而源里只有 <c>LotNo</c> ⇒ 数据库报「无效列」。
        /// </para>
        /// </summary>
        public IList<string> SourceColumnNames { get; internal set; }

        /// <summary>
        /// 冲突时更新列（<c>SetAssignment</c> 列表）。值表达式里可能含
        /// <see cref="TargetColumnAlias"/> / <see cref="SourceColumnAlias"/> 哨兵列引用。
        /// <para>
        /// <c>UpsertBuilder</c> 已把「省略 <c>WhenMatched</c>」展开成「排除冲突键列、其余新值覆盖」，
        /// 故渲染器拿到的永远是<b>显式</b>的更新列清单，无需理解「省略」语义。
        /// </para>
        /// </summary>
        public IList<SetAssignment> UpdateAssignments { get; private set; }

        /// <summary>是否开启「跳过无变化行」（<c>.OnlyUpdateWhenChanged()</c>）。</summary>
        public bool SkipUnchanged { get; private set; }

        /// <summary>
        /// 是否为「冲突即跳过」（<c>.DoNothing()</c>，D136）。
        /// <para>
        /// <b>置 true 时 <see cref="UpdateAssignments"/> 必须为空</b>：语义上不存在更新分支，
        /// 让两份数据同时存在只会制造「渲染器听谁的」这种不确定。
        /// </para>
        /// <para>
        /// 五方言的落法<b>不是同一个语句形态</b>（真库实测 2026-11-06）：
        /// PG / SQLite 在 <c>ON CONFLICT</c> 后直接 <c>DO NOTHING</c>；
        /// MySQL <b>没有</b> <c>DO NOTHING</c>，退化为 <c>ON DUPLICATE KEY UPDATE 冲突键列 = 自己</c>
        /// （<b>不是</b> <c>INSERT IGNORE</c> —— IGNORE 会把超长值<b>截断后静默写入</b>，D136 已否决）；
        /// SQL Server / Oracle 的 MERGE <b>本该就没有</b> <c>WHEN MATCHED</c> 子句 ——
        /// 即「少写一段」，不是「多写一段」。
        /// </para>
        /// </summary>
        public bool DoNothing { get; private set; }

        /// <summary>
        /// OUTPUT / RETURNING 投影（D261，null 或空 = 不追加）。
        /// <para>
        /// <b>为什么 Upsert 也要有</b>：Insert / Update / Delete 三者都能回读受影响的行，
        /// 唯独「插或改」这条没有 —— 而它恰恰最需要：调用方往往要知道
        /// <b>这一行究竟是新插的还是被更新的</b>（或用自增值、或用触发器改过的列）。
        /// </para>
        /// <para>
        /// 支持范围与三者一致：SQL Server（MERGE 的 <c>OUTPUT</c>）/ PostgreSQL / SQLite（<c>RETURNING</c>）。
        /// MySQL 的 <c>ON DUPLICATE KEY UPDATE</c> 与 Oracle 的 MERGE 都不回读结果集，构建期否决。
        /// </para>
        /// </summary>
        public IList<OutputColumn> Output { get; internal set; }


        /// <summary>
        /// 构造 UPSERT 节点。
        /// </summary>
        /// <param name="target">目标表。</param>
        /// <param name="columns">插入列。</param>
        /// <param name="rows">值行集。</param>
        /// <param name="conflictKeys">冲突键列。</param>
        /// <param name="updateAssignments">冲突时更新列（已显式展开）。</param>
        /// <param name="skipUnchanged">是否跳过无变化行。</param>
        public UpsertNode(
            FromNode target,
            IList<ColumnNode> columns,
            IList<IList<SqlNodeBase>> rows,
            IList<ColumnNode> conflictKeys,
            IList<SetAssignment> updateAssignments,
            bool skipUnchanged)
            : this(target, columns, rows, conflictKeys, updateAssignments, skipUnchanged, null)
        {
        }

        /// <summary>
        /// 构造 UPSERT 节点（带 <c>DO NOTHING</c> 开关，D141）。
        /// </summary>
        /// <param name="target">目标表。</param>
        /// <param name="columns">插入列。</param>
        /// <param name="rows">值行集。</param>
        /// <param name="conflictKeys">冲突键列。</param>
        /// <param name="updateAssignments">冲突时更新列；<paramref name="doNothing"/> 为 true 时必须为空。</param>
        /// <param name="skipUnchanged">是否跳过无变化行。</param>
        /// <param name="doNothing">只插入不更新（各家长成三种形态，见 <see cref="DoNothing"/>）。</param>
        public UpsertNode(
            FromNode target,
            IList<ColumnNode> columns,
            IList<IList<SqlNodeBase>> rows,
            IList<ColumnNode> conflictKeys,
            IList<SetAssignment> updateAssignments,
            bool skipUnchanged,
            bool doNothing)
            : this(target, columns, rows, conflictKeys, updateAssignments, skipUnchanged, doNothing, null)
        {
        }

        /// <summary>
        /// 构造 UPSERT 节点（含可选源表，V70 临时表批量路径）。
        /// </summary>
        /// <param name="target">目标表。</param>
        /// <param name="columns">插入列。</param>
        /// <param name="rows">值行集。</param>
        /// <param name="conflictKeys">冲突键列。</param>
        /// <param name="updateAssignments">冲突时更新列（已显式展开）。</param>
        /// <param name="skipUnchanged">是否跳过无变化行。</param>
        /// <param name="sourceTable">源表（null = 多行 VALUES；非 null = USING 直接引用）。</param>
        public UpsertNode(
            FromNode target,
            IList<ColumnNode> columns,
            IList<IList<SqlNodeBase>> rows,
            IList<ColumnNode> conflictKeys,
            IList<SetAssignment> updateAssignments,
            bool skipUnchanged,
            FromNode sourceTable)
            : this(target, columns, rows, conflictKeys, updateAssignments, skipUnchanged, false, sourceTable)
        {
        }

        /// <summary>
        /// 构造 UPSERT 节点（完整形态：含「冲突即跳过」与可选源表）。
        /// </summary>
        /// <param name="target">目标表。</param>
        /// <param name="columns">插入列。</param>
        /// <param name="rows">值行集。</param>
        /// <param name="conflictKeys">冲突键列。</param>
        /// <param name="updateAssignments">冲突时更新列（<paramref name="doNothing"/> 为 true 时必须为空）。</param>
        /// <param name="skipUnchanged">是否跳过无变化行。</param>
        /// <param name="doNothing">是否「冲突即跳过」（此时无更新分支）。</param>
        /// <param name="sourceTable">源表（null = 多行 VALUES；非 null = USING 直接引用）。</param>
        public UpsertNode(
            FromNode target,
            IList<ColumnNode> columns,
            IList<IList<SqlNodeBase>> rows,
            IList<ColumnNode> conflictKeys,
            IList<SetAssignment> updateAssignments,
            bool skipUnchanged,
            bool doNothing,
            FromNode sourceTable)
        {
            if (doNothing && updateAssignments != null && updateAssignments.Count > 0)
            {
                // 节点自己兜一道：两种语义互斥，同时存在会让「渲染器听谁的」变成不确定行为。
                // 构建层的 .DoNothing() 已经拦过，这里是防止将来有人手工 new 出非法状态。
                throw new System.ArgumentException(
                    "UpsertNode：doNothing 为 true 时 updateAssignments 必须为空"
                    + "（「冲突即跳过」与「冲突时更新」是互斥语义）。",
                    "updateAssignments");
            }

            Target = target;
            Columns = columns;
            Rows = rows;
            ConflictKeys = conflictKeys;
            UpdateAssignments = updateAssignments;
            SkipUnchanged = skipUnchanged;
            DoNothing = doNothing;
            SourceTable = sourceTable;
        }
    }
}
