using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using WaahDBL.Dialect;
using WaahDBL.SqlNode;

namespace WaahDBL.Providers.PostgreSql
{
    /// <summary>
    /// PostgreSQL 语句渲染器：吃 <see cref="SqlNodeBase"/> 树，出 PostgreSQL 形态的 SQL 文本。
    /// <para>
    /// <b>SQL 语句怎么拼、词序怎么排，由本类自己决定</b>——
    /// Core 只通过 <see cref="IQueryRenderer"/> 调用它，不关心里面如何拼装。
    /// </para>
    /// <para>
    /// <b>已去公共化</b>：原先由 <c>_dialect.Switches</c> / <c>_dialect.Capabilities</c>
    /// 驱动的分流已<b>全部就地展开</b>成 PostgreSQL 的固定写法，本类不再读任何"通用渲染开关"：
    /// <list type="bullet">
    /// <item>多表 UPDATE / DELETE 是 <c>UPDATE o SET … FROM d, e</c> / <c>DELETE FROM o USING d, e</c>，
    /// JOIN 的 ON 条件平移进 WHERE</item>
    /// <item>集合运算差集用 <c>EXCEPT</c>（不是 Oracle 的 <c>MINUS</c>）</item>
    /// <item>递归 CTE 必须显式写 <c>WITH RECURSIVE</c></item>
    /// <item>横向连接用 <c>INNER / LEFT JOIN LATERAL</c>（不是 <c>APPLY</c>）</item>
    /// <item>多行插入走原生多组 <c>VALUES</c>（不是 Oracle 的 <c>INSERT ALL</c>）</item>
    /// </list>
    /// 其余四家各有自己的渲染器，与本类互不干扰。
    /// </para>
    /// <para>
    /// 不为节点实现 Accept/Visitor：渲染路径唯一，多态分派没有收益；
    /// 漏处理某类节点的风险由显式分派链末端的兜底分支承担（抛出而非静默跳过）。
    /// </para>
    /// </summary>
    internal sealed class PostgreSqlRenderer : RendererBase, IQueryRenderer
    {
        // 运算符优先级：数字越大结合越紧。仅用于判断子表达式是否需要括号。
        /// <summary>
        /// 是否正在渲染集合运算的操作数（V86）：为 <c>true</c> 时抑制操作数自己的 WITH ——
        /// 定义已由外层 <see cref="SetOperationNode"/> 统一输出（构建期按引用并集收集）。
        /// <para>用「保存 / 恢复」而不是直接置位，嵌套 compound 才不会把外层状态抹掉。</para>
        /// </summary>
        private bool _suppressOperandWith;

        /// <summary>
        /// 是否正在渲染 <c>WITH</c> 子句的某个 CTE 定义体（V86）。
        /// <para>
        /// 递归 CTE 的<b>递归成员</b>本身会引用该 CTE，于是它的 <see cref="SelectNode"/> 上也挂着
        /// 同一份定义。若在那个位置把定义「提升」到 compound 头部，就会渲染出
        /// <c>WITH RECURSIVE t AS (… UNION WITH t AS (…))</c> —— 定义体内部不允许再出现 WITH。
        /// 故进入 CTE 体时置位，集合运算的头部输出据此让路。
        /// </para>
        /// </summary>
        private bool _insideCteBody;
        private int _nextParamIndex;

        // V70（Upsert）：渲染 UPSERT 的 UPDATE 赋值时，把 existing/incoming 的哨兵列引用
        // 落成方言的「目标别名 / 源别名」。非 null 时 RenderColumn 据此替换哨兵；
        // 非 Upsert 语境恒为 null（普通 INSERT/UPDATE/SELECT 不受影响）。
       /// <summary>
        /// 渲染期选项（由 <see cref="WaahDBL.WaahDBLContext"/> 注入；未注入时 <c>null</c> = 全默认、一律从严）。
        /// <para>
        /// 只用于「能力位为假时抛还是降级」这类开关，如
        /// <see cref="WaahDBL.WaahDBLOptions.AllowStringAggOrderByDowngrade"/>。
        /// </para>
        /// </summary>
        public WaahDBLOptions Options { get; set; }

        /// <summary>
        /// 构造渲染器。
        /// </summary>
        /// <param name="dialect">目标方言（PostgreSQL）。</param>
        public PostgreSqlRenderer(IDialect dialect)
            : base(dialect)
        {
            if (dialect == null)
            {
                throw new ArgumentNullException("dialect");
            }
            _format = null;
            _sql = new SqlWriter(null);
            _parameters = new List<ParameterSpec>();
        }
       /// <summary>
        /// 渲染一棵 SqlNode 树。可重复调用，每次调用重置内部状态。
        /// </summary>
        /// <param name="node">语句节点。</param>
        /// <param name="format">美化配置，可为 <c>null</c>（= 单行输出）。</param>
        /// <returns>SQL 文本 + 参数清单。</returns>
        public RenderedSql Render(SqlNodeBase node, SqlFormatOptions format)
        {
            // ★ 并发守卫：渲染器在 Context 上复用，_sql / _parameters / _statementDepth
            //   都是实例字段。两个线程同时渲染会互相覆盖 —— 实测会破坏 StringBuilder
            //   内部状态并抛 ArgumentOutOfRangeException（报文指不到真正原因）。
            //   Context 本就按 DbContext 语义设计为单线程使用，这里把它变成显式契约。
            EnterRender();
            try
            {
                return RenderCore(node, format);
            }
            finally
            {
                ExitRender();
            }
        }

        /// <summary><see cref="Render"/> 的本体（并发守卫已在入口完成）。</summary>
        private RenderedSql RenderCore(SqlNodeBase node, SqlFormatOptions format)
        {
            if (node == null)
            {
                throw new ArgumentNullException("node");
            }

            // 美化配置是 per-call 的：同一个渲染器实例会被单行路径（ToRendered）与美化路径（ToRenderedPretty）复用，
            // 故每次进来自行重置（含 SqlWriter 的行宽/对齐配置）。
            _format = format == null ? null : format.Normalized();
            _sql = new SqlWriter(_format);

            // 换**新实例**而非 Clear()：渲染器实例在 Context 上被复用（见 IQueryRenderer 注释），
            // 而 RenderedSql.Parameters 是公开面、直接持有这个列表 —— Clear() 会**就地清空**
            // 先前调用已经交出去的参数表（第二次渲染静默篡改第一次的结果）。
            // 与上一行 _sql 的处理方式保持一致：每次渲染一件新容器。
            _parameters = new List<ParameterSpec>();

            _nextParamIndex = 0;

            // ★ V53：与 _nextParamIndex 同一处「每次渲染重置内部状态」。
            _statementDepth = 0;

            RenderStatement(node);

            string sqlText = SqlPostProcessor.Apply(_sql.ToString(), _format);

            return new RenderedSql(sqlText, _parameters);
        }

        // ─────────────────────────── 语句 ───────────────────────────

        private void RenderStatement(SqlNodeBase node)
        {
            // ★ V53（乙档兜底）：只在下钻到「语句级子结构」时递增 ——
            //   RenderSetOperand / RenderWithClause / FROM 派生表 / RenderInlineSubQuery
            //   四处都调用本方法，故一处加壳即全覆盖。
            //   ★ 用 try/finally 而不是「进入时 ++、正常出口 --」：
            //     ① 本方法体内有多个提前 return（各种节点类型分支）；
            //     ② 守卫抛异常时也必须把深度还回去，否则同一个渲染器实例的下一次渲染会从脏深度开始。
            _statementDepth++;
            try
            {
                RenderStatementCore(node);
            }
            finally
            {
                _statementDepth--;
            }
        }

        /// <summary>语句分派本体（原 <c>RenderStatement</c> 的体，逐字未改）。</summary>
        private void RenderStatementCore(SqlNodeBase node)
        {
            SelectNode select = node as SelectNode;
            if (select != null)
            {
                RenderSelect(select);
                return;
            }

            SetOperationNode setOp = node as SetOperationNode;
            if (setOp != null)
            {
                RenderSetOperation(setOp);
                return;
            }

            InsertNode insert = node as InsertNode;
            if (insert != null)
            {
                RenderInsert(insert);
                return;
            }

            UpdateNode update = node as UpdateNode;
            if (update != null)
            {
                RenderUpdate(update);
                return;
            }

            DeleteNode delete = node as DeleteNode;
            if (delete != null)
            {
                RenderDelete(delete);
                return;
            }

            UpsertNode upsert = node as UpsertNode;
            if (upsert != null)
            {
                RenderUpsert(upsert);
                return;
            }

            throw UnsupportedNode(node, "语句");
        }

        /// <summary>
        /// 渲染 UPSERT（V70）。
        /// <para>
        /// <b>PostgreSQL 形态</b>：<c>INSERT INTO t (cols) VALUES (…) ON CONFLICT (keys) DO UPDATE SET col = EXCLUDED.col, … [WHERE … IS DISTINCT FROM …]</c>
        /// —— 新值用 <c>EXCLUDED</c>（裸关键字），目标旧值用裸列名；skipUnchanged 用 <c>IS DISTINCT FROM</c>（NULL 安全）。
        /// </para>
        /// </summary>
        private void RenderUpsert(UpsertNode node)
        {
            const string SourceAliasConst = "src";

            _sql.Append("INSERT INTO ");
            RenderTableSource(node.Target);

            _sql.Append(" (");
            for (int i = 0; i < node.Columns.Count; i++)
            {
                if (i > 0)
                {
                    _sql.Append(", ");
                }

                _sql.Append(_dialect.QuoteIdentifier(node.Columns[i].ColumnName));
            }

            _sql.Append(")");

            if (node.SourceTable != null)
            {
                // ★ 临时表批量路径（Upsert L3）：SELECT 源 = 临时表，数据已由 BulkLoad（COPY BINARY）灌入。
                //   PG 支持「INSERT … SELECT … ON CONFLICT DO UPDATE SET col = EXCLUDED.col」单条完成，
                //   EXCLUDED 即本次待插入行（无需行别名）—— 实测 2026-11-04 通过。
                _sql.Append(" SELECT ");
                for (int i = 0; i < node.Columns.Count; i++)
                {
                    if (i > 0)
                    {
                        _sql.Append(", ");
                    }

                    _sql.Append(_dialect.QuoteIdentifier(SourceAliasConst)).Append('.')
                        .Append(_dialect.QuoteIdentifier(node.SourceColumnNames != null ? node.SourceColumnNames[i] : node.Columns[i].ColumnName));
                }

                _sql.Append(" FROM ");
                RenderTableSource(node.SourceTable);
                _sql.Append(" AS ").Append(_dialect.QuoteIdentifier(SourceAliasConst));
            }
            else
            {
                _sql.Append(" VALUES ");
                for (int r = 0; r < node.Rows.Count; r++)
                {
                    if (r > 0)
                    {
                        _sql.Append(", ");
                    }

                    _sql.Append('(');
                    IList<SqlNodeBase> row = node.Rows[r];
                    for (int c = 0; c < row.Count; c++)
                    {
                        if (c > 0)
                        {
                            _sql.Append(", ");
                        }

                        RenderExpression(row[c], PrecedenceLowest);
                    }

                    _sql.Append(')');
                }
            }

            // ON CONFLICT (keys)：冲突键列表。
            _sql.Append(" ON CONFLICT (");
            for (int i = 0; i < node.ConflictKeys.Count; i++)
            {
                if (i > 0)
                {
                    _sql.Append(", ");
                }

                _sql.Append(_dialect.QuoteIdentifier(node.ConflictKeys[i].ColumnName));
            }

            // 冲突即跳过（D136）：PG 有原生 DO NOTHING，直接收尾 —— 后面没有更新清单可写。
            if (node.DoNothing)
            {
                _sql.Append(") DO NOTHING");
                return;
            }

            _sql.Append(") DO UPDATE SET ");

            // ★ <b>目标旧值也要带表名限定</b>（D252）：裸列名在与 <c>EXCLUDED.</c> 混用时 PG 报
            //   <c>42702 字段关联不明确</c> —— 输入是「赋值表达式同时引用 existing 和 incoming」
            //   （例如 <c>e.Qty + i.Qty</c>），此时 SET 右侧的裸 <c>"qty"</c> 与 <c>EXCLUDED."qty"</c> 撞名。
            //   WHERE 那侧早就发现了这个问题（见下面的注释），SET 这侧一直没改。
            //   PG 的 ON CONFLICT 不允许表别名，只能用表名（可选带 schema）。
            string targetQualifier = string.Empty;
            if (!string.IsNullOrEmpty(node.Target.Schema))
            {
                targetQualifier = _dialect.QuoteIdentifier(node.Target.Schema) + ".";
            }

            targetQualifier += _dialect.QuoteIdentifier(node.Target.TableName) + ".";

            _upsertTargetAlias = targetQualifier;
            _upsertSourceAlias = "EXCLUDED.";
            _upsertSourceUsesTargetColumnNames = true;
            _upsertSourceNode = node;
            try
            {
                for (int i = 0; i < node.UpdateAssignments.Count; i++)
                {
                    if (i > 0)
                    {
                        _sql.Append(", ");
                    }

                    SetAssignment assignment = node.UpdateAssignments[i];
                    _sql.Append(_dialect.QuoteIdentifier(assignment.Column.ColumnName));
                    _sql.Append(" = ");
                    RenderExpression(assignment.Value, PrecedenceLowest);
                }
            }
            finally
            {
                _upsertTargetAlias = null;
                _upsertSourceAlias = null;
                _upsertSourceUsesTargetColumnNames = false;
                _upsertSourceNode = null;
            }

            // 跳过无变化：WHERE (tbl.col IS DISTINCT FROM EXCLUDED.col OR …)——任一列变化才写。
            // ⚠️ WHERE 里的目标列必须用表名限定（裸列名在 ON CONFLICT 的 WHERE 中与 EXCLUDED 产生歧义，
            //   PG 报 42702 字段关联不明确）；PG 的 ON CONFLICT 不允许表别名，只能用表名（可选带 schema）。
            if (node.SkipUnchanged)
            {
                string tableQualifier = targetQualifier;
                _sql.Append(" WHERE (");
                for (int i = 0; i < node.UpdateAssignments.Count; i++)
                {
                    if (i > 0)
                    {
                        _sql.Append(" OR ");
                    }

                    string col = node.UpdateAssignments[i].Column.ColumnName;

                    // ★ 比较对象是「赋值结果」而不是源列（D252）：`e.Qty + i.Qty` 这类赋值
                    //   与 `EXCLUDED.qty` 不是一回事，拿源列比会静默少更新。
                    _sql.Append('(').Append(RenderAssignmentValue(node.UpdateAssignments[i], node,
                        tableQualifier, "EXCLUDED.", true)).Append(')');
                    _sql.Append(" IS DISTINCT FROM ");
                    _sql.Append(tableQualifier);
                    _sql.Append(_dialect.QuoteIdentifier(col));
                }

                _sql.Append(')');
            }

            // ★ RETURNING（D261）：PG 的 ON CONFLICT 支持 RETURNING，追加在语句末尾。
            //   投影只认「写入后的行」（RETURNING 没有 deleted 侧），与 IOutputDialect 的约定一致。
            RenderOutputClause(node.Output);
        }

        private void RenderInsert(InsertNode node)
        {
            // 语句级 WITH（V22）：PostgreSQL 与 SQL Server / SQLite 同形 —— WITH 在<b>语句首</b>
            // （`WITH c AS (…) INSERT INTO t (cols) SELECT …`），故必须是本方法的第一个动作、
            // 且必须排在目标表之前（列清单之后没有任何合法的 WITH 位置）。
            TryConsumeStatementWith(node);

            // PostgreSQL 走标准 INSERT INTO：(cols) VALUES (…), (…) —— 多行 VALUES 原生支持，
            // 不需要 Oracle 那种 INSERT ALL … SELECT FROM dual 改写。
            _sql.Append("INSERT INTO ");
            RenderTableSource(node.Target);

            // D141：全默认行 —— `INSERT INTO t DEFAULT VALUES`，RETURNING 排在它之后（与 PG 的
            // `VALUES … RETURNING …` 同一语序）。
            if (node.DefaultValues)
            {
                _sql.Append(" DEFAULT VALUES");
                RenderOutputClause(node.Output);
                return;
            }

            _sql.Append(" (");
            for (int i = 0; i < node.Columns.Count; i++)
            {
                if (i > 0)
                {
                    _sql.Append(", ");
                }

                _sql.Append(_dialect.QuoteIdentifier(node.Columns[i].ColumnName));
            }

            _sql.Append(')');

            // INSERT INTO SELECT（主计划 §5.1.3）：列已声明，随后是 SELECT 源。
            if (node.SelectSource != null)
            {
                // 兜底（构建层 hoisting 已保证常规路径不触发）：源上残留 WITH 时若照样内联，
                // 生成的是 `INSERT INTO t (cols) WITH … SELECT …` —— 位置非法。
                AssertSelectSourceWithoutWith(node.SelectSource);

                _sql.Append(' ');
                RenderSelect(node.SelectSource);

                // D392：冲突即跳过 —— 在 SELECT 源之后、RETURNING 之前。
                RenderInsertConflictSkip(node);

                // ⭐ RETURNING 排在整条语句的最后（SELECT 源之后）。
                RenderOutputClause(node.Output);
                return;
            }

            _sql.Append(" VALUES ");
            for (int r = 0; r < node.Rows.Count; r++)
            {
                if (r > 0)
                {
                    _sql.Append(", ");
                }

                _sql.Append('(');
                IList<SqlNodeBase> row = node.Rows[r];
                for (int c = 0; c < row.Count; c++)
                {
                    if (c > 0)
                    {
                        _sql.Append(", ");
                    }

                    RenderExpression(row[c], PrecedenceLowest);
                }

                _sql.Append(')');
            }

            // D392：冲突即跳过 —— 在 VALUES 之后、RETURNING 之前。
            RenderInsertConflictSkip(node);

            // ⭐ RETURNING 排在 VALUES 之后 —— PG 的 synopsis 里它是最后一项；
            //    放在 VALUES 之前是 SQL Server 的 OUTPUT 语序，PG 不接受。
            RenderOutputClause(node.Output);
        }

        /// <summary>
        /// INSERT 的「冲突即跳过」（D392）：PostgreSQL 原生写法是 <c>ON CONFLICT DO NOTHING</c>。
        /// <para>
        /// <b>不带冲突目标</b>（没有 <c>(列清单)</c>）：表示任意唯一/排他约束冲突都跳过 ——
        /// 这正是 <c>InsertBuilder.IgnoreConflicts()</c> 的无键语义。带目标的
        /// <c>ON CONFLICT (键) DO NOTHING</c> 只管指定键，其他唯一约束冲突仍报错，不在本 API 语义内。
        /// </para>
        /// <para>
        /// 顺序固定：PG synopsis 为 <c>… [ ON CONFLICT … ] [ RETURNING … ]</c>，
        /// 故必须排在 SELECT / VALUES 之后、<c>RETURNING</c> 之前。
        /// </para>
        /// </summary>
        private void RenderInsertConflictSkip(InsertNode node)
        {
            if (node.IgnoreConflicts)
            {
                _sql.Append(" ON CONFLICT DO NOTHING");
            }
        }

        private void RenderUpdate(UpdateNode node)
        {
            // 语句级 WITH（V22）：语句首。必须在任何分支分流之前 —— 多表 UPDATE 也走同一语句首。
            TryConsumeStatementWith(node);

            if (node.From != null)
            {
                RenderMultiTableUpdate(node);
                return;
            }

            _sql.Append("UPDATE ");
            RenderTableSource(node.Target);
            _sql.Append(" SET ");

            RenderSetClause(node);

            if (node.Where != null)
            {
                _sql.Append(" WHERE ");
                RenderExpression(node.Where, PrecedenceLowest);
            }

            // ⭐ RETURNING 在 WHERE 之后（PG synopsis 里它是最后一项）。
            RenderOutputClause(node.Output);
        }

        /// <summary>
        /// 渲染 SET 子句（列 = 值）。多表与单表共用。
        /// </summary>
        private void RenderSetClause(UpdateNode node)
        {
            for (int i = 0; i < node.Set.Count; i++)
            {
                if (i > 0)
                {
                    _sql.Append(", ");
                }

                SetAssignment assignment = node.Set[i];
                // PostgreSQL：SET 目标列<b>不</b>带表限定 —— 其语法禁止 `UPDATE t SET t.col = …` 这种写法。

                _sql.Append(_dialect.QuoteIdentifier(assignment.Column.ColumnName));
                _sql.Append(" = ");
                RenderExpression(assignment.Value, PrecedenceLowest);
            }
        }

        /// <summary>
        /// 渲染多表 UPDATE（主计划 §5.2.2）。
        /// <para>
        /// <b>PostgreSQL 形态</b>：<c>UPDATE o SET … FROM d, e WHERE …</c>
        /// —— 关联表以<b>逗号列表</b>挂在 FROM 段（<c>UPDATE … FROM</c> 里没有 JOIN 语法），
        /// 因此 JOIN 的 ON 条件必须<b>平移进 WHERE</b>（多表 JOIN 只允许 InnerJoin，ON 与 WHERE 等价）。
        /// SQL Server（<c>FROM o JOIN d ON …</c>）与 MySQL（JOIN 在 SET 之前）是另外两种骨架，
        /// 各由自己的渲染器实现。
        /// </para>
        /// <para>
        /// ⚠️ 被更新的表<b>不能</b>再出现在 FROM 列表里（PG 会报
        /// <c>table name specified more than once</c>），故列表里必须跳过主表 ——
        /// 这正是 <see cref="MultiTableShapeClassifier.ShouldRenderAsCommaTable"/> 的判据之一。
        /// </para>
        /// </summary>
        private void RenderMultiTableUpdate(UpdateNode node)
        {
            MultiTableShape shape = MultiTableShapeClassifier.Classify(node.From, node.Where, _dialect.Name);

            // 多表时目标表是主表（Target），关联表进 FROM 逗号列表（不写 ON）。
            _sql.Append("UPDATE ");
            RenderTableSource(node.Target);
            _sql.Append(" SET ");
            RenderSetClause(node);
            RenderDmlTableList(node.From, node.Target.Alias, shape, " FROM ");

            // JOIN 的 ON 条件并入 WHERE（多表 JOIN 只允许 InnerJoin，ON 与 WHERE 等价）。
            SqlNodeBase effectiveWhere = MergeJoinOnIntoWhere(node.From, node.Where);

            if (effectiveWhere != null)
            {
                _sql.Append(" WHERE ");
                RenderExpression(effectiveWhere, PrecedenceLowest);
            }

            // ⭐ RETURNING 在 WHERE 之后（PG synopsis 里它是最后一项）。
            RenderOutputClause(node.Output);
        }

        private void RenderDelete(DeleteNode node)
        {
            // 语句级 WITH（V22）：语句首，同样先于分支分流。
            TryConsumeStatementWith(node);

            if (node.From != null)
            {
                RenderMultiTableDelete(node);
                return;
            }

            _sql.Append("DELETE FROM ");
            RenderTableSource(node.Target);

            if (node.Where != null)
            {
                _sql.Append(" WHERE ");
                RenderExpression(node.Where, PrecedenceLowest);
            }

            // ⭐ RETURNING 在 WHERE 之后（PG synopsis 里它是最后一项）。
            RenderOutputClause(node.Output);
        }

        /// <summary>
        /// 渲染多表 DELETE（主计划 §5.3.2）。
        /// <para>
        /// <b>PostgreSQL 形态</b>：<c>DELETE FROM o USING d, e WHERE …</c>
        /// —— 关联表以<b>逗号列表</b>挂在 USING 段（PG 没有 <c>DELETE … FROM … JOIN</c> 语法），
        /// 因此 JOIN 的 ON 条件必须<b>平移进 WHERE</b>。
        /// SQL Server / MySQL 走 <c>DELETE o FROM o JOIN d ON …</c>，是另一种骨架，由各自的渲染器实现。
        /// </para>
        /// </summary>
        private void RenderMultiTableDelete(DeleteNode node)
        {
            MultiTableShape shape = MultiTableShapeClassifier.Classify(node.From, node.Where, _dialect.Name);

            _sql.Append("DELETE FROM ");
            RenderTableSource(node.Target);
            RenderDmlTableList(node.From, node.Target.Alias, shape, " USING ");

            SqlNodeBase effectiveWhere = MergeJoinOnIntoWhere(node.From, node.Where);

            if (effectiveWhere != null)
            {
                _sql.Append(" WHERE ");
                RenderExpression(effectiveWhere, PrecedenceLowest);
            }

            // ⭐ RETURNING 在 WHERE 之后（PG synopsis 里它是最后一项）。
            RenderOutputClause(node.Output);
        }

        /// <summary>
        /// 渲染 JOIN 列表（各 JOIN 的右表 + ON 条件），不渲染主表。
        /// </summary>
        private void RenderJoins(FromNode from)
        {
            for (int i = 0; i < from.Joins.Count; i++)
            {
                JoinNode join = from.Joins[i];
                string keyword = GetJoinKeyword(join.Type);

                // JOIN 子句整体超长则换行；ON 条件单独再判一次（可换到 JOIN 下方缩进）。

                _sql.Append(' ').Append(keyword).Append(' ');
                RenderTableSource(join.Target);

                if (join.Type != JoinType.Cross && join.On != null)
                {
                    // ON 条件超长则换到下一行并多缩一级（"写到 join 的下面"）。
                    _sql.Append(" ON ");
                    RenderExpression(join.On, PrecedenceLowest);
                }
            }
        }

        /// <summary>
        /// 渲染多表 DML 的「关联表列表」（PG/SQLite 风格：逗号分隔、不写 ON）。
        /// <para>
        /// JOIN 形态列 <c>Joins</c> 的右表；<b>逗号形态列表池里除主表外的全部成员</b> ——
        /// 后者正是「From 声明了却没接入的表被静默丢弃」的堵口点：它们必须出现在这里。
        /// </para>
        /// <para>
        /// 被操作的<b>目标表不在列表里</b>：PG 的 <c>UPDATE … FROM</c> / <c>DELETE … USING</c>
        /// 都不允许目标表重复出现（会报 <c>table name specified more than once</c>）。
        /// </para>
        /// </summary>
        /// <param name="from">FROM 节点（JOIN 树与表池的宿主）。</param>
        /// <param name="primaryAlias">主表别名（跳过它）。</param>
        /// <param name="shape">已判定的形态。</param>
        /// <param name="leading">前导关键字：UPDATE 传 <c>" FROM "</c>，DELETE 传 <c>" USING "</c>。</param>
        /// <returns>写出了至少一项返回 true（决定要不要写前导关键字）。</returns>
        private bool RenderDmlTableList(FromNode from, string primaryAlias, MultiTableShape shape, string leading)
        {
            bool wrote = false;

            if (shape == MultiTableShape.CommaForm)
            {
                IList<FromTableRef> pool = from.DeclaredTables;
                for (int i = 0; i < pool.Count; i++)
                {
                    if (!MultiTableShapeClassifier.ShouldRenderAsCommaTable(pool[i], primaryAlias))
                    {
                        continue;
                    }

                    _sql.Append(wrote ? ", " : leading);
                    wrote = true;
                    RenderPoolTableSource(pool[i]);
                }

                return wrote;
            }

            if (HasNonInnerJoin(from))
            {
                // 「甲」形态（V55）：JOIN 链里有非 INNER 跳 —— 逗号化 + ON 平移会把它降级成 INNER，
                // 故改按真实 JOIN 类型渲染 JOIN 树（第 0 跳的 ON 仍在 WHERE 里，见 MergeJoinOnIntoWhere）。
                return RenderDmlJoinTree(from, leading, primaryAlias);
            }

            // JoinForm 且全 INNER：表名平铺（与逗号形态同形，只是成员来自 JOIN 树）。
            // ★ P66：目标表不进 FROM / USING —— 链根若正好是目标表则跳过；目标表非链根时（P58）
            //   链根必须出现，否则它会整条消失在 SQL 里（JOIN 右表里也没有它）。
            if (from.Alias != primaryAlias)
            {
                _sql.Append(leading);
                RenderTableSource(from);
                wrote = true;
            }

            for (int i = 0; i < from.Joins.Count; i++)
            {
                if (from.Joins[i].Target.Alias == primaryAlias)
                {
                    continue;
                }

                _sql.Append(wrote ? ", " : leading);
                wrote = true;
                RenderTableSource(from.Joins[i].Target);
            }

            return wrote;
        }

        /// <summary>
        /// JOIN 链里是否存在<b>非 INNER / CROSS</b> 的跳（V55）。
        /// <para>
        /// 这是「逗号化 + ON 平移」这条路的分水岭：全 INNER 时平移与 JOIN 等价（保持历史输出逐字节不变），
        /// 一旦出现 LEFT / RIGHT / FULL / APPLY，平移动词就变成语义改写，必须换成 JOIN 树渲染。
        /// </para>
        /// </summary>
        /// <param name="from">FROM 节点。</param>
        /// <returns>存在非 INNER / CROSS 跳返回 true。</returns>
        private static bool HasNonInnerJoin(FromNode from)
        {
            for (int i = 0; i < from.Joins.Count; i++)
            {
                JoinType type = from.Joins[i].Type;
                if (type != JoinType.Inner && type != JoinType.Cross)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 按<b>真实 JOIN 类型</b>渲染多表 DML 的 FROM 段（PG / SQLite 的「甲」形态，V55）。
        /// <para>
        /// 形态：<c>UPDATE t SET … FROM 首跳右表 LEFT JOIN 次跳右表 ON …[, …] WHERE 第 0 跳的 ON AND …</c>。
        /// 与 <see cref="RenderDmlTableList"/> 的逗号分支只差在"JOIN 关键字与 ON 留不留"：
        /// 后者把表名平铺、ON 全丢给 WHERE，前者保留跳与连接类型。
        /// </para>
        /// <para>
        /// <b>第 0 跳为什么不能出现在 JOIN 树里</b>：它的左端是<b>被更新的目标表</b>，
        /// 而目标表不允许出现在 FROM 列表（PG 报 <c>table name specified more than once</c>、
        /// SQLite 报 <c>target object/alias may not appear in FROM clause</c>）。
        /// 所以第 0 跳只能由 WHERE 表达 —— 那必然是 INNER 语义，
        /// 于是第 0 跳是 LEFT / RIGHT 时<b>无解</b>，在此抛（渲染期兜底；
        /// 构建期已由 <c>MultiTableDmlJoinGuard</c> 先拒一次）。
        /// </para>
        /// </summary>
        /// <param name="from">FROM 节点（JOIN 链非空）。</param>
        /// <param name="leading">前导关键字（<c>" FROM "</c>）。</param>
        /// <param name="primaryAlias">目标表别名（P66 渲染期兜底：JOIN 树形态要求它就是链根）。</param>
        /// <returns>恒为 true（至少写出了首跳右表）。</returns>
        private bool RenderDmlJoinTree(FromNode from, string leading, string primaryAlias)
        {
            // ★ P66 渲染期兜底：JOIN 树形态里目标表不能进 FROM / USING，故目标必须是链根。
            //   手写节点绕过构建期守卫（MultiTableDmlJoinGuard.EnsureTargetIsChainRootForJoinTree）时在此拦。
            if (primaryAlias != from.Alias)
            {
                bool deleteForm = leading != null
                    && leading.IndexOf("USING", StringComparison.Ordinal) >= 0;

                throw new NotSupportedException(
                    "方言 " + _dialect.Name + " 的多表 " + (deleteForm ? "DELETE" : "UPDATE")
                    + " 里，目标表 \"" + primaryAlias + "\" 不是链条首表 \"" + from.Alias
                    + "\"，而这条链里有非 INNER 连接（需要 JOIN 树形态）。该形态的 "
                    + (deleteForm ? "USING" : "FROM") + " 段里不能出现目标表 —— 目标表只能是链条首表。",
                    "多表 DML 的连接类型",
                    _dialect.Name,
                    null);
            }

            JoinNode first = from.Joins[0];
            if (first.Type != JoinType.Inner && first.Type != JoinType.Cross)
            {
                // ★ 骨架名按本次语句的段关键字派生（UPDATE…FROM / DELETE…USING）：
                // 这条渲染路径同时服务 UPDATE 与 DELETE，硬编码 UPDATE…FROM 会让 DELETE
                // 的报错指向一个并不存在的段（DELETE 用的是 USING）。
                bool deleteForm = leading != null
                    && leading.IndexOf("USING", StringComparison.Ordinal) >= 0;
                string skeleton = deleteForm ? "DELETE…USING" : "UPDATE…FROM";
                string clauseName = deleteForm ? "USING" : "FROM";

                throw new NotSupportedException(
                    "方言 " + _dialect.Name + " 写不出这个连接树：多表 DML 的第 1 跳"
                    + "（目标表与第一张关联表之间）是 " + GetJoinKeyword(first.Type) + "。"
                    + "该方言的 " + skeleton + " 里目标表不能出现在 " + clauseName + " 列表中，"
                    + "它与源表只能靠 WHERE 关联（必然是 INNER 语义），"
                    + "故「保留目标表所有行」这类语义在此方言上无法表达。"
                    + "出路：用自连接写法给目标表另起别名，把该连接挪到「别名副本 ↔ 关联表」之间。",
                    "多表 DML 的连接类型",
                    _dialect.Name,
                    null);
            }

            _sql.Append(leading);
            RenderTableSource(first.Target);

            for (int i = 1; i < from.Joins.Count; i++)
            {
                JoinNode join = from.Joins[i];
                string keyword = GetJoinKeyword(join.Type);

                _sql.Append(' ').Append(keyword).Append(' ');
                RenderTableSource(join.Target);

                if (join.Type != JoinType.Cross && join.On != null)
                {
                    _sql.Append(" ON ");
                    RenderExpression(join.On, PrecedenceLowest);
                }
            }

            return true;
        }

        /// <summary>
        /// 把 JOIN 的 ON 条件并入 WHERE（PG/SQLite 家族：UPDATE…FROM 无 JOIN，关联条件须平移 WHERE）。
        /// <para>
        /// ★ V55：JOIN 链里出现非 INNER 跳时<b>只并第 0 跳</b> —— 第 0 跳的左端是目标表
        /// （不在 FROM 里，只能由 WHERE 关联），后续跳的 ON 由 <see cref="RenderDmlJoinTree"/>
        /// 留在 JOIN 树上。把它们一并平移等于抹掉连接类型（LEFT 静默变 INNER）。
        /// </para>
        /// </summary>
        private SqlNodeBase MergeJoinOnIntoWhere(FromNode from, SqlNodeBase where)
        {
            // 全 INNER / CROSS ⇒ 全部平移（与 JOIN 等价，保持历史输出逐字节不变）；
            // 含非 INNER ⇒ 只平移第 0 跳。
            int hops = HasNonInnerJoin(from) ? 1 : from.Joins.Count;

            SqlNodeBase merged = where;
            for (int i = 0; i < hops; i++)
            {
                JoinNode join = from.Joins[i];
                if (join.On != null)
                {
                    merged = merged == null
                        ? join.On
                        : new BinaryNode(BinaryOperator.And, merged, join.On);
                }
            }

            return merged;
        }
        /// <summary>
        /// 渲染集合运算（UNION / UNION ALL / INTERSECT / EXCEPT）。
        /// 左右操作数是否需要括号由 <see cref="SetOperationParenthesisRules"/> 判定（V44）。
        /// </summary>
        private void RenderSetOperation(SetOperationNode node)
        {
            // ★ V86：WITH 只在 compound 头部输出一次，操作数自己的由 RenderSetOperand 抑制。
            //   CTE 定义体内（递归成员）不输出 —— 外层 WITH RECURSIVE 已经声明过它。
            if (!_insideCteBody)
            {
                TryConsumeStatementWith(node);
            }

            RenderSetOperand(node.Left, node.Operation, true);

            string keyword = GetSetOperationKeyword(node.Operation);

            // 集合运算：跟统一阈值走——超长才把关键字换到新行，上下都是完整 SQL 语句。
            _sql.Append(' ').Append(keyword).Append(' ');

            RenderSetOperand(node.Right, node.Operation, false);

            // ★ V84：compound 结尾的 ORDER BY / 分页直接挂在语句上 ——
            //   `… UNION … ORDER BY … LIMIT …`。PG 原生支持，不需要包派生表。
            RenderSetOperationTail(node);
        }

        /// <summary>
        /// 渲染集合运算 compound 的结尾排序与分页（V84）。
        /// <para>
        /// 与成员级的 top-N 是两件事：成员自己的 <c>ORDER BY/LIMIT</c> 留在成员 query block 内
        /// （必要时包 <c>__u</c> 派生表），这里渲染的是<b>整个 compound</b> 的排序与限行。
        /// </para>
        /// </summary>
        private void RenderSetOperationTail(SetOperationNode node)
        {
            if (node.OrderBy != null && node.OrderBy.Count > 0)
            {
                _sql.Append(" ORDER BY ");
                for (int i = 0; i < node.OrderBy.Count; i++)
                {
                    if (i > 0)
                    {
                        _sql.Append(", ");
                    }

                    OrderByItem item = node.OrderBy[i];
                    // PG 原生支持 NULLS FIRST|LAST（Q32）。
                    OrderByNullsWriter.Write(_sql, item, true,
                        expression => RenderExpression(expression, PrecedenceLowest));
                }
            }

            RenderPagination(node.Skip, node.Take);
        }

        /// <summary>
        /// 渲染集合运算的一个操作数（<paramref name="isLeft"/> = 是否位于父节点的左侧）。
        /// <para>
        /// <b>括号策略（V44）</b>：判据集中在
        /// <see cref="SetOperationParenthesisRules.NeedParentheses"/> —— 由「子算子 / 父算子 / 哪一侧」
        /// 与<b>本方言的分组模型</b>共同决定；六份渲染器（5 provider + Core 替身）共用同一句判据。
        /// </para>
        /// <para>
        /// ★ 不再读美化开关：括号是<b>语义正确性</b>问题，不是排版问题。旧判据
        /// （"嵌套就加括号" / "同算子才平铺"）在 SQLite 上会产出语法非法的
        /// <c>AS ((a UNION ALL b) UNION ALL c)</c>，在 <c>a - (b - c)</c> 处又会漏括号改语义。
        /// </para>
        /// </summary>
        private void RenderSetOperand(SqlNodeBase operand, SetOperation parentOperation, bool isLeft)
        {
            bool needParentheses = NeedsSetOperandParentheses(operand, parentOperation, isLeft);
            if (needParentheses)
            {
                _sql.Append('(');
            }

            // ★ V86：操作数自己的 WITH 由外层 compound 输出，这里抑制。
            bool previousSuppress = _suppressOperandWith;
            _suppressOperandWith = true;
            try
            {
                RenderStatement(operand);
            }
            finally
            {
                _suppressOperandWith = previousSuppress;
            }

            if (needParentheses)
            {
                _sql.Append(')');
            }
        }
        private string GetSetOperationKeyword(SetOperation operation)
        {
            switch (operation)
            {
                case SetOperation.Union: return "UNION";
                case SetOperation.UnionAll: return "UNION ALL";
                case SetOperation.Intersect: return "INTERSECT";
                case SetOperation.Except:
                    // PostgreSQL 用 EXCEPT；Oracle 用 MINUS（主计划 §4.6.4），由它自己的渲染器决定。
                    return "EXCEPT";
                default:
                    throw new System.InvalidOperationException("未识别的集合运算符 " + operation + "。");
            }
        }

        /// <summary>
        /// 渲染 WITH 子句（主计划 §4.7）。
        /// <para>
        /// <b>PostgreSQL 要求显式写 RECURSIVE</b>：列表里任一 CTE 递归，
        /// 整列表前必须加 <c>WITH RECURSIVE</c>，否则语法错误。
        /// SQL Server / Oracle 不需要该关键字，由各自的渲染器决定。
        /// </para>
        /// </summary>
        private void RenderWithClause(IList<CteNode> ctes)
        {
            bool anyRecursive = false;
            for (int i = 0; i < ctes.Count; i++)
            {
                if (ctes[i].IsRecursive)
                {
                    anyRecursive = true;
                    break;
                }
            }

            _sql.Append("WITH ");
            if (anyRecursive)
            {
                _sql.Append("RECURSIVE ");
            }

            for (int i = 0; i < ctes.Count; i++)
            {
                if (i > 0)
                {
                    _sql.Append(", ");
                }

                CteNode cte = ctes[i];
                _sql.Append(_dialect.QuoteIdentifier(cte.Name));

                if (cte.Columns.Count > 0)
                {
                    _sql.Append(" (");
                    for (int c = 0; c < cte.Columns.Count; c++)
                    {
                        if (c > 0)
                        {
                            _sql.Append(", ");
                        }

                        _sql.Append(_dialect.QuoteIdentifier(cte.Columns[c]));
                    }

                    _sql.Append(')');
                }

                _sql.Append(" AS (");
                bool previousInsideCte = _insideCteBody;
                _insideCteBody = true;
                try
                {
                    RenderStatement(cte.Body);
                }
                finally
                {
                    _insideCteBody = previousInsideCte;
                }
                _sql.Append(')');
            }

            _sql.Append(' ');
        }

        /// <summary>
        /// 渲染**语句级** WITH（V22），返回本节点是否带 WITH。
        /// <para>
        /// <b>调用位置即输出位置</b>：PostgreSQL 的语句级 WITH 在<b>语句首</b>，
        /// 故 <c>RenderInsert</c> / <c>RenderUpdate</c> / <c>RenderDelete</c> 的第一行就是调用点。
        /// MySQL 的 INSERT 例外（WITH 紧贴 SELECT 之前）、Oracle 的 UPDATE/DELETE 更是另走下沉形态，
        /// 它们不调本方法。
        /// </para>
        /// <para>
        /// 「Consume」指接管本节点的 WITH 输出，<b>不改动 AST</b> —— 渲染器要能对同一棵树重复渲染
        /// （见 <see cref="Render"/>）。一条语句的 WITH 列表有且只有一处载体 = 顶层语句节点，
        /// 由构建层 hoisting 保证（<c>InsertBuilder.HoistSourceWith</c>）。
        /// </para>
        /// </summary>
        /// <param name="node">语句节点。</param>
        /// <returns>是否输出了 WITH。</returns>
        private bool TryConsumeStatementWith(SqlNodeBase node)
        {
            // ★ V86：正在渲染集合运算的操作数 ⇒ 不输出它自己的 WITH。
            //   定义已由外层 compound 统一输出（SetOperationNode.With，构建期收集）。
            if (_suppressOperandWith)
            {
                return false;
            }

            IWithStatement statement = node as IWithStatement;
            if (statement == null || statement.With.Count == 0)
            {
                return false;
            }

            RenderWithClause(statement.With);
            return true;
        }

        /// <summary>
        /// 断言 INSERT 的 SELECT 源上没有残留 WITH（V22 兜底）。
        /// <para>
        /// 源上的 WITH 必须已被 hoisting 提升进 <see cref="InsertNode.With"/> 并清空 ——
        /// 否则内联渲染会产出 <c>INSERT INTO t (cols) WITH … SELECT …</c>，
        /// 而 INSERT 列清单与 SELECT 之间<b>没有</b>合法的 WITH 位置。
        /// </para>
        /// </summary>
        /// <param name="source">INSERT 的 SELECT 源。</param>
        private void AssertSelectSourceWithoutWith(SelectNode source)
        {
            if (source.With.Count == 0)
            {
                return;
            }

            throw new NotSupportedException(
                "INSERT 的 SELECT 源上残留 WITH 定义（" + source.With.Count + " 个）："
                + "语句级 WITH 必须提升到 InsertNode.With（构建层 hoisting 的职责），"
                + "渲染器不能把它内联到 INSERT 列清单之后。",
                "语句级 WITH",
                _dialect.Name,
                null);
        }

        /// <summary>
        /// 渲染 SELECT 语句。</summary>
        private void RenderSelect(SelectNode node)
        {
            RenderSelectCore(node);
        }

        /// <summary>
        /// 渲染 SELECT 的实际实现。
        /// </summary>
        /// <param name="node">SELECT 节点。</param>
        private void RenderSelectCore(SelectNode node)
        {
            if (node.From == null)
            {
                // AllowNoFrom 只给存在性探测（Any → EXISTS）用：最外层
                // `SELECT CASE WHEN EXISTS (…) THEN 1 ELSE 0 END` 本来就没有数据源。
                // 其余情形仍按「上游漏了表信息」直接抛，不把真 bug 变成静默产物。
                if (!node.AllowNoFrom)
                {
                    throw new NotSupportedException(
                        "SELECT 缺少 FROM 数据源。请检查 builder 入口是否漏掉了表信息。",
                        "SELECT 渲染",
                        _dialect.Name,
                        null);
                }

                // ★ V86：存在性探测的最外层（Any → EXISTS）也可能带 WITH ——
                //   集合运算的 Any() 会把 compound 的定义提到这层。本分支在常规 WITH 输出点
                //   之前就 return 了，必须在返回前补一次，否则 `EXISTS (SELECT 1 FROM (…) sq)`
                //   里引用的 CTE 名在整个语句里都找不到定义。
                if (node.With.Count > 0 && !_suppressOperandWith)
                {
                    RenderWithClause(node.With);
                }

                _sql.Append("SELECT ");
                if (IsPretty)
                {
                    RenderSelectItemsPretty(node.Items);
                }
                else
                {
                    for (int i = 0; i < node.Items.Count; i++)
                    {
                        if (i > 0)
                        {
                            _sql.Append(", ");
                        }

                        RenderSelectItem(node.Items[i]);
                    }
                }

                return;
            }

            // 多表形态判定（要么全 JOIN，要么全逗号，不混用）。
            // 判定器在 Core（MultiTableShapeClassifier）：五家渲染器 × SELECT/DML 两条路径
            // 共用同一份规则，这里只消费结果。多表 DML 不经过本方法，各自在渲染方法里就地判定。
            // ⚠ 形态判定必须是**局部变量**，不得存进实例字段：
            // 紧随其下的 RenderWithClause 会重入本方法（WITH → CTE 定义体 → RenderSelect），
            // 实例字段被内层覆盖后，外层 RenderFromByShape 读到的是陈旧值 ——
            // 外层单表 + 内层逗号形态会直接 NRE（外层 DeclaredTables == null），
            // 外层逗号 + 内层单表会静默少渲染表池成员。与 DML 侧写法保持一致。
            MultiTableShape shape = MultiTableShapeClassifier.Classify(node.From, node.Where, _dialect.Name);

            // ★ V86：作为集合运算操作数被渲染时，WITH 已由外层 compound 输出，这里跳过。
            if (node.With.Count > 0 && !_suppressOperandWith)
            {
                RenderWithClause(node.With);
            }

            _sql.Append("SELECT ");
            if (node.IsDistinct)
            {
                _sql.Append("DISTINCT ");
            }

            if (node.Items.Count == 0)
            {
                // 空投影 = SELECT *。正常路径由 Metadata 展开成显式列表，
                // 落到这里说明上游漏了展开——仍然渲染出来，但它是可疑形态。
                _sql.Append('*');
            }
            else if (IsPretty)
            {
                RenderSelectItemsPretty(node.Items);
            }
            else
            {
                for (int i = 0; i < node.Items.Count; i++)
                {
                    if (i > 0)
                    {
                        _sql.Append(", ");
                    }

                    RenderSelectItem(node.Items[i]);
                }
            }

            _sql.Append(" FROM ");
            RenderFromByShape(node.From, shape);

            if (node.Where != null)
            {
                _sql.Append(" WHERE ");
                RenderExpression(node.Where, PrecedenceLowest);
            }

            if (node.GroupBy.Count > 0)
            {
                _sql.Append(" GROUP BY ");
                for (int i = 0; i < node.GroupBy.Count; i++)
                {
                    if (i > 0)
                    {
                        _sql.Append(", ");
                    }

                    RenderExpression(node.GroupBy[i], PrecedenceLowest);
                }
            }

            if (node.Having != null)
            {
                _sql.Append(" HAVING ");
                RenderExpression(node.Having, PrecedenceLowest);
            }

            if (node.OrderBy.Count > 0)
            {
                _sql.Append(" ORDER BY ");
                for (int i = 0; i < node.OrderBy.Count; i++)
                {
                    if (i > 0)
                    {
                        _sql.Append(", ");
                    }

                    OrderByItem item = node.OrderBy[i];
                    // PG 原生支持 NULLS FIRST|LAST（Q32）。
                    OrderByNullsWriter.Write(_sql, item, true,
                        expression => RenderExpression(expression, PrecedenceLowest));
                }
            }

            RenderForUpdate(node);

            RenderPagination(node);
        }
     private void RenderPagination(SelectNode node)
        {
            RenderPagination(node.Skip, node.Take);
        }

        // ─────────────── 多表形态（要么全 JOIN，要么全逗号）───────────────
        // 判定与错误消息已收敛到 Core 的 MultiTableShapeClassifier.Classify：
        // 它只问两个与方言无关的事实（From 声明了几张表 / 其中几张真的接进了 FROM），
        // 因此五家渲染器 × SELECT/DML 两条路径必须共用同一份实现，
        // 否则「一处堵住、另一处原样敞着」会随复制体数量一起增长。

        /// <summary>
        /// 按形态渲染 FROM（SELECT 路径）。
        /// <para>
        /// 单表 / JOIN 形态走原来的 <see cref="RenderFrom"/>（零改动）；
        /// 逗号形态出「主表, 表池其余表」。
        /// </para>
        /// </summary>
        private void RenderFromByShape(FromNode from, MultiTableShape shape)
        {
            if (shape != MultiTableShape.CommaForm)
            {
                RenderFrom(from);
                return;
            }

            RenderTableSource(from);

            IList<FromTableRef> pool = from.DeclaredTables;
            for (int i = 0; i < pool.Count; i++)
            {
                // 跳过主表（已渲染）与已被 JOIN/APPLY 消费的表池成员 ——
                // 判据统一在 Core（MultiTableShapeClassifier），SELECT 与 DML 两条路径共用。
                if (!MultiTableShapeClassifier.ShouldRenderAsCommaTable(pool[i], from.Alias))
                {
                    continue;
                }

                _sql.Append(", ");
                RenderPoolTableSource(pool[i]);
            }
        }

        /// <summary>
        /// 把表池成员渲染成 <c>schema.表名 AS 别名</c>。
        /// <para>
        /// 借道 <see cref="RenderTableSource(FromNode)"/> 是为了让<b>引号规则、schema 前缀规则
        /// 单点存在</b>——表池成员与 JOIN 右表在 SQL 里是同一种东西，必须逐字节同形。
        /// 临时 <c>FromNode</c> 不填 <c>LockType</c>/<c>SubQuery</c>/<c>CteName</c>/<c>Joins</c>：
        /// 表池成员恒为物理表，锁提示由主表或 JOIN 侧承载。
        /// </para>
        /// </summary>
        private void RenderPoolTableSource(FromTableRef table)
        {
            // CTE 表位（V29）：借道 RenderTableSource 里既有的 CteName 分支 ——
            // 不自己拼 SQL，引号与 schema 前缀规则才能保持单点存在
            //（自己拼会在 Oracle 的「别名不带 AS」等规则上分叉）。
            if (!string.IsNullOrEmpty(table.CteName))
            {
                RenderTableSource(new FromNode(table.CteName, table.Alias));
                return;
            }

            if (table.DerivedSource != null)
            {
                RenderTableSource(new FromNode(table.DerivedSource, table.Alias));
                return;
            }

            RenderTableSource(new FromNode(table.Schema, table.TableName, table.Alias));
        }

        private void RenderFrom(FromNode node)
        {
            RenderTableSource(node);

            for (int i = 0; i < node.Joins.Count; i++)
            {
                JoinNode join = node.Joins[i];

                if (join.Type == JoinType.CrossApply || join.Type == JoinType.OuterApply)
                {
                    RenderApply(join);
                    continue;
                }

                string keyword = GetJoinKeyword(join.Type);

                _sql.Append(' ').Append(keyword).Append(' ');
                RenderTableSource(join.Target);

                if (join.Type != JoinType.Cross)
                {
                    if (join.On == null)
                    {
                        throw new NotSupportedException(
                            "非 CROSS 的 JOIN 必须有 ON 条件。",
                            "JOIN 渲染",
                            _dialect.Name,
                            null);
                    }

                    _sql.Append(" ON ");
                    RenderExpression(join.On, PrecedenceLowest);
                }
            }
        }

        /// <summary>
        /// 渲染横向连接（主计划 §4.11）：<c>CROSS JOIN LATERAL</c> / <c>LEFT JOIN LATERAL … ON TRUE</c>。
        /// <para>
        /// PostgreSQL 没有 APPLY，横向连接一律走 LATERAL（SQL Server / Oracle 用 CROSS / OUTER APPLY）。
        /// <b>LATERAL 必须挂在 JOIN 上，而 PG 的 INNER/LEFT JOIN 强制要 ON 子句</b> ——
        /// 所以 CROSS 语义只能写 <c>CROSS JOIN LATERAL</c>（CROSS JOIN 天然无 ON），
        /// OUTER 语义写 <c>LEFT JOIN LATERAL … ON TRUE</c>。
        /// 此前 CROSS 分支写的是 <c>INNER JOIN LATERAL</c> 且不带 ON ⇒ PG 报
        /// <c>42601 语法错误在输入的末尾</c>（V89 B0 真库用例发现；MySQL 允许无 ON 的 JOIN，故只是"一半方言能跑"）。
        /// </para>
        /// <para>
        /// SQLite 连 LATERAL 都没有 → 构建期就抛（silent fallback 禁令，不静默降级）。
        /// </para>
        /// </summary>
        private void RenderApply(JoinNode join)
        {
            bool cross = join.Type == JoinType.CrossApply;

            _sql.Append(cross ? " CROSS JOIN LATERAL " : " LEFT JOIN LATERAL ");
            RenderTableSource(join.Target);

            if (!cross)
            {
                _sql.Append(" ON TRUE");
            }
        }

        protected override void RenderTableSource(FromNode node)
        {
            if (node.SubQuery != null)
            {
                // 派生表：渲染为 (SELECT …) AS 别名。
                _sql.Append('(');
                RenderStatement(node.SubQuery);
                _sql.Append(')');

                if (!string.IsNullOrEmpty(node.Alias))
                {
                    _sql.Append(" AS ").Append(_dialect.QuoteIdentifier(node.Alias));
                }

                return;
            }

            if (!string.IsNullOrEmpty(node.CteName))
            {
                // CTE 引用：无 schema 前缀，直接 cte_name [AS alias]。
                _sql.Append(_dialect.QuoteIdentifier(node.CteName));

                if (!string.IsNullOrEmpty(node.Alias))
                {
                    _sql.Append(" AS ").Append(_dialect.QuoteIdentifier(node.Alias));
                }

                return;
            }

            // ★ 收口到 QualifiedTableName（P49）：与方言的 TRUNCATE / BulkInsert / L3 用同一份规则。
            _sql.Append(QualifiedTableName.Render(_dialect, node.Schema, node.TableName));

            if (!string.IsNullOrEmpty(node.Alias))
            {
                _sql.Append(" AS ").Append(_dialect.QuoteIdentifier(node.Alias));
            }

            // 表级锁提示（NoLock / SQL Server 的 ForUpdate 族 都贴表引用后；
            // PG/MySQL/Oracle 的 ForUpdate 是语句级，不在这里渲染）。
            if (node.LockType != LockType.None)
            {
                ILockDialect lockDialect = _dialect as ILockDialect;
                if (lockDialect != null)
                {
                    _sql.Append(lockDialect.RenderTableLockHint(node.LockType));
                }
            }
        }
        // ─────────────────────────── 表达式 ───────────────────────────

        protected override void RenderExpression(SqlNodeBase node, int parentPrecedence)
        {
            if (node == null)
            {
                throw new ArgumentNullException("node");
            }

            ColumnNode column = node as ColumnNode;
            if (column != null)
            {
                RenderColumn(column);
                return;
            }

            // 布尔列取反（值位）：有布尔类型的方言直接 NOT，只有 bit / NUMBER(1) 的走三支 CASE。
            // 「怎么写」由各 renderer 在此选定，不新增能力位（与 OrderByNullsWriter 同款分工）。
            BooleanValueNode booleanValue = node as BooleanValueNode;
            if (booleanValue != null)
            {
                BooleanValueWriter.Write(_sql, booleanValue, true,
                    expression => RenderExpression(expression, PrecedenceLowest));
                return;
            }

            ParamNode parameter = node as ParamNode;
            if (parameter != null)
            {
                RenderParameter(parameter);
                return;
            }

            LiteralNode literal = node as LiteralNode;
            if (literal != null)
            {
                RenderLiteral(literal);
                return;
            }

            // D141：`SET col = DEFAULT` / `VALUES (DEFAULT, …)` 里的**上下文关键字**。
            // 它只在上面两个位置合法（由构建器产出、用户拿不到构造入口），故这里直接原样输出，
            // 不加括号也不参数化 —— `(DEFAULT)` 在四家是语法错（实测只有 PG 接受括号形态）。
            DefaultValueNode defaultValue = node as DefaultValueNode;
            if (defaultValue != null)
            {
                _sql.Append("DEFAULT");
                return;
            }

            BinaryNode binary = node as BinaryNode;
            if (binary != null)
            {
                RenderBinary(binary, parentPrecedence);
                return;
            }

            // D186：(int) / (long) 的向零截断（五家写法不同，故独立一个节点）
            TruncateNode truncate = node as TruncateNode;
            if (truncate != null)
            {
                RenderTruncate(truncate);
                return;
            }

            // D190：精确字符串相等（区分大小写 + 尾随空格）
            ExactStringEqualsNode exact = node as ExactStringEqualsNode;
            if (exact != null)
            {
                RenderExactEquals(exact);
                return;
            }

            UnaryNode unary = node as UnaryNode;
            if (unary != null)
            {
                RenderUnary(unary, parentPrecedence);
                return;
            }

            // D222：分组元素（ROLLUP / CUBE / GROUPING SETS）。只出现在 GROUP BY 里，
            // 由翻译器保证（能力位不满足时构建期已否决），这里只管拼文本。
            GroupingElementNode groupingElement = node as GroupingElementNode;
            if (groupingElement != null)
            {
                GroupingElementWriter.Write(_sql, groupingElement,
                    delegate(SqlNodeBase inner) { RenderExpression(inner, PrecedenceLowest); });
                return;
            }

            CountStarNode countStar = node as CountStarNode;
            if (countStar != null)
            {
                _sql.Append("COUNT(*)");
                return;
            }

            FunctionNode function = node as FunctionNode;
            if (function != null)
            {
                RenderFunction(function);
                return;
            }

            CaseNode caseNode = node as CaseNode;
            if (caseNode != null)
            {
                RenderCase(caseNode);
                return;
            }

            RawNode raw = node as RawNode;
            if (raw != null)
            {
                RenderRaw(raw);
                return;
            }

            InNode inNode = node as InNode;
            if (inNode != null)
            {
                RenderIn(inNode);
                return;
            }

            BetweenNode between = node as BetweenNode;
            if (between != null)
            {
                RenderBetween(between);
                return;
            }

            LikeNode like = node as LikeNode;
            if (like != null)
            {
                RenderLike(like);
                return;
            }

            AggregateNode aggregate = node as AggregateNode;
            if (aggregate != null)
            {
                RenderAggregate(aggregate);
                return;
            }

            StringAggNode stringAgg = node as StringAggNode;
            if (stringAgg != null)
            {
                RenderStringAgg(stringAgg);
                return;
            }

            FalseNode falseNode = node as FalseNode;
            if (falseNode != null)
            {
                _sql.Append("1 = 0");
                return;
            }

            ExistsNode exists = node as ExistsNode;
            if (exists != null)
            {
                RenderExists(exists);
                return;
            }

            InSubqueryNode inSubquery = node as InSubqueryNode;
            if (inSubquery != null)
            {
                RenderInSubquery(inSubquery);
                return;
            }

            ScalarSubqueryNode scalarSubquery = node as ScalarSubqueryNode;
            if (scalarSubquery != null)
            {
                RenderScalarSubquery(scalarSubquery);
                return;
            }

            WindowNode window = node as WindowNode;
            if (window != null)
            {
                RenderWindow(window);
                return;
            }

            throw UnsupportedNode(node, "表达式");
        }

        /// <summary>
        /// 渲染子查询体（作为 SELECT 语句内联到表达式中）。子查询的 FROM 可能引用外层别名，
        /// 这里直接复用 <see cref="RenderSelect"/>，参数编号由全局 <c>_nextParamIndex</c> 保证连续。
        /// </summary>
        protected override void RenderInlineSubQuery(SelectNode subQuery)
        {
            // EXISTS 子查询里 SELECT 1 与 SELECT * 等价且更省（各库优化器都把它当"存在性"看）。
            // 这里直接渲染子查询的既有投影（由翻译器构造为 SELECT 1）。
            // ★ V53：改走 RenderStatement 而不是 RenderSelect —— 表达式内联子查询同样是
            //   **非顶层** SELECT，不计入嵌套深度的话乙档兜底会漏掉这条路径。
            //   RenderStatement 对 SelectNode 的分派就是 RenderSelect，输出逐字不变。
            RenderStatement(subQuery);
        }

        private void RenderRaw(RawNode node)
        {
            // 原生片段（P80 接线）：片段文本由 RawFragmentWriter 统一「套括号 + 把已登记的 @名字
            // 换成本方言前缀」，其余原样输出。占位符的名字来自用户在 Sql.Param(...) 里登记的载体，
            // 这里只负责把 ParamNode 收集进参数集合（供执行层绑定）。
            _sql.Append(RawFragmentWriter.Render(node.Sql, node.Parameters, _dialect.ParameterPrefix));

            for (int i = 0; i < node.Parameters.Count; i++)
            {
                ParamNode parameter = node.Parameters[i];
                string fullName = _dialect.ParameterPrefix + parameter.Name;
                _parameters.Add(new ParameterSpec(
                    fullName,
                    parameter.Value,
                    parameter.DbType,
                    parameter.Size,
                    parameter.Precision,
                    parameter.Scale,
                    parameter.ClrType));
            }
        }

        /// <summary>
        /// 渲染字符串聚合（V63）：<c>STRING_AGG(expr, sep)</c>；带排序时把 <c>ORDER BY</c> 放在
        /// <b>参数列表内、所有参数之后</b> —— <c>STRING_AGG(expr, sep ORDER BY k)</c>。
        /// <para>
        /// 这是 PostgreSQL 区别于 SQL Server / Oracle（<c>WITHIN GROUP</c>）与 MySQL（<c>SEPARATOR</c> 之前）
        /// 的位置。分隔符是编译期常量，内联为字面量。PG 原生支持 <c>NULLS FIRST|LAST</c>（排序键处原生输出）。
        /// </para>
        /// </summary>
        private void RenderStringAgg(StringAggNode node)
        {
            _sql.Append("STRING_AGG(");
            RenderExpression(node.Argument, PrecedenceLowest);
            _sql.Append(", ");
            SqlStringLiteral.Append(_sql, node.Separator);

            if (node.HasSortKeys)
            {
                _sql.Append(" ORDER BY ");
                for (int i = 0; i < node.SortKeys.Count; i++)
                {
                    if (i > 0)
                    {
                        _sql.Append(", ");
                    }

                    OrderByNullsWriter.Write(_sql, node.SortKeys[i], true,
                        expression => RenderExpression(expression, PrecedenceLowest));
                }
            }

            _sql.Append(')');
        }

        /// <summary>
        /// 渲染窗口函数（主计划 §4.8）：<c>fn(args) OVER (PARTITION BY … ORDER BY … [ROWS …])</c>。
        /// 五库语法一致，无需方言分支。
        /// </summary>
        private void RenderWindow(WindowNode node)
        {
            // PostgreSQL 8.4+ 原生支持窗口函数，无需能力门控。
            _sql.Append(GetWindowFunctionName(node.Function));
            _sql.Append('(');

            if (node.Function == WindowFunctionKind.Count && node.Arguments.Count == 0)
            {
                // COUNT(*) OVER (…)：无实参时是 COUNT(*)。
                _sql.Append('*');
            }
            else
            {
                for (int i = 0; i < node.Arguments.Count; i++)
                {
                    if (i > 0)
                    {
                        _sql.Append(", ");
                    }

                    RenderExpression(node.Arguments[i], PrecedenceLowest);
                }
            }

            _sql.Append(')');

            // OVER 子句：只有存在 PARTITION/ORDER/frame 之一时才渲染括号，否则空 OVER ()。
            _sql.Append(" OVER (");

            bool any = false;

            if (node.PartitionBy.Count > 0)
            {
                _sql.Append("PARTITION BY ");
                for (int i = 0; i < node.PartitionBy.Count; i++)
                {
                    if (i > 0)
                    {
                        _sql.Append(", ");
                    }

                    RenderExpression(node.PartitionBy[i], PrecedenceLowest);
                }

                any = true;
            }

            if (node.OrderBy.Count > 0)
            {
                if (any)
                {
                    _sql.Append(' ');
                }

                _sql.Append("ORDER BY ");
                for (int i = 0; i < node.OrderBy.Count; i++)
                {
                    if (i > 0)
                    {
                        _sql.Append(", ");
                    }

                    OrderByItem item = node.OrderBy[i];
                    // OVER(ORDER BY …) 同样原生支持 NULLS FIRST|LAST。
                    OrderByNullsWriter.Write(_sql, item, true,
                        expression => RenderExpression(expression, PrecedenceLowest));
                }

                any = true;
            }

            if (node.Frame != null)
            {
                if (any)
                {
                    _sql.Append(' ');
                }

                RenderWindowFrame(node.Frame);
                any = true;
            }

            _sql.Append(')');
        }
       private void RenderParameter(ParamNode node)
        {
            // ⚠️ 参数名在渲染期动态编号（p0/p1/…按收集顺序），而非用 ParamNode 里预先的 Name。
            //    理由：① 集合运算（UNION）把两个独立查询拼进一条 SQL 时，两边各有一组
            //    "p0" 会撞名；② 函数实参走 RenderToText 子片段渲染，参数也须与主集合连续编号。
            //    用全局 _nextParamIndex 计数，跨子片段/子查询连续递增。
            string fullName = _dialect.ParameterPrefix + "p" + _nextParamIndex.ToString(CultureInfo.InvariantCulture);
            _nextParamIndex++;
            _sql.Append(fullName);

            _parameters.Add(new ParameterSpec(
                fullName,
                node.Value,
                node.DbType,
                node.Size,
                node.Precision,
                node.Scale,
                node.ClrType));
        }

        /// <summary>
        /// 整数除法的截断包装（D186）。
        /// <para>
        /// 只有 <c>DialectCapabilities.IntegerDivisionTruncates = false</c> 的方言会走到这里；
        /// 包装后是一个函数调用（原子节点），故外层不需要再加括号。
        /// 左右操作数的括号口径与普通除法一致（右操作数按结合性抬一级，见 D185）。
        /// </para>
        /// </summary>
        /// <summary>
        /// 渲染<b>精确字符串相等</b>（D190）：区分大小写、区分尾随空格。
        /// <para>PostgreSql 的写法见 <c>ExactStringEqualsNode</c> 的说明。</para>
        /// </summary>
        private void RenderExactEquals(ExactStringEqualsNode node)
        {
            RenderExpression(node.Left, PrecedenceComparison);
            _sql.Append(" = ");
            RenderExpression(node.Right, PrecedenceComparison);
        }

        private void RenderTruncatedDivision(BinaryNode node)
        {
            _sql.Append("TRUNC(");
            RenderExpression(node.Left, PrecedenceMultiplicative);
            _sql.Append(" / ");
            RenderExpression(node.Right, RightOperandPrecedence(BinaryOperator.Divide, PrecedenceMultiplicative));
            _sql.Append(")");
        }

        /// <summary>
        /// 向零截断（D186）：对应 C# 的 <c>(int)</c> / <c>(long)</c> 显式转换。
        /// <para>
        /// 不用 <c>CAST(… AS int)</c>：PostgreSQL / Oracle 的 CAST 是<b>四舍五入</b>
        /// （真库实测 <c>CAST(1.5 AS int)</c> = 2），而 C# 的显式转换向零截断。
        /// </para>
        /// </summary>
        private void RenderTruncate(TruncateNode node)
        {
            _sql.Append("TRUNC(");
            RenderExpression(node.Operand, PrecedenceLowest);
            _sql.Append(")");
        }

        private void RenderBinary(BinaryNode node, int parentPrecedence)
        {
            // ★ D186：整数除法（两侧都是整型）在 MySQL / Oracle 上是**精确除法**，
            // C# 的 int/int 却向零截断（真库 7/2 = 3.5 vs 3）⇒ 按能力位补一层截断。
            if (node.IntegerDivision && !_dialect.Capabilities.IntegerDivisionTruncates)
            {
                RenderTruncatedDivision(node);
                return;
            }

            int precedence = GetPrecedence(node.Operator);

            // ── 可读性逻辑括号（受 ReadableParentheses 控制，独立于排版开关）──
            // AND 链不加括号：`a = 1 AND b = 2 AND c = 3` 平铺，而不是 `(a = 1) AND (b = 2)`。
            // OR 只有一侧是 AND 组合时才给那一侧加括号（见 RenderOrOperand）。
            if (ShouldUseReadableParentheses)
            {
                RenderBinaryMinimal(node, precedence, parentPrecedence);
                return;
            }

            bool needParentheses = precedence < parentPrecedence;

            if (needParentheses)
            {
                _sql.Append('(');
            }

            RenderExpression(node.Left, precedence);
            _sql.Append(' ').Append(GetOperatorText(node.Operator)).Append(' ');
            // ★ D185：右操作数按结合性抬一级（同级右侧必须背包），详见 RendererBase.RightOperandPrecedence。
            RenderExpression(node.Right, RightOperandPrecedence(node.Operator, precedence));

            if (needParentheses)
            {
                _sql.Append(')');
            }
        }

        // ─────────────────────────── 运算符表 ───────────────────────────
        private static int GetPrecedence(BinaryOperator op)
        {
            switch (op)
            {
                case BinaryOperator.Or:
                    return PrecedenceOr;

                case BinaryOperator.And:
                    return PrecedenceAnd;

                case BinaryOperator.Equal:
                case BinaryOperator.NotEqual:
                case BinaryOperator.LessThan:
                case BinaryOperator.LessThanOrEqual:
                case BinaryOperator.GreaterThan:
                case BinaryOperator.GreaterThanOrEqual:
                case BinaryOperator.Like:
                case BinaryOperator.NotLike:
                    return PrecedenceComparison;

                case BinaryOperator.Add:
                case BinaryOperator.Subtract:
                    return PrecedenceAdditive;

                case BinaryOperator.Multiply:
                case BinaryOperator.Divide:
                case BinaryOperator.Modulo:
                    return PrecedenceMultiplicative;

                // D189：按位运算的优先级**低于比较级**（C# 里 `&` 也低于 `==`），
                //   于是 `(a & b) == c` 会被自动加上括号 —— 而 SQL 的 `&` 优先级**高于** `=`，
                //   不补括号就会渲染成 `a & b = c` 并被库解析成 `(a & b) = c`（恰好对）
                //   反向的 `a & (b == c)` 在 C# 里对整型根本不成立，故无需考虑。
                //   `|` 再低一级，保证 `a & (b | c)` 会背包。
                case BinaryOperator.BitwiseOr:
                    return PrecedenceOr;

                case BinaryOperator.BitwiseAnd:
                    return PrecedenceAnd;

                default:
                    return PrecedenceComparison;
            }
        }

        protected override string GetOperatorText(BinaryOperator op)
        {
            switch (op)
            {
                case BinaryOperator.Equal:
                    return "=";

                case BinaryOperator.NotEqual:
                    // <> 是 ANSI 形态，五库一致受理；!= 不是标准写法，故不用。
                    return "<>";

                case BinaryOperator.LessThan:
                    return "<";

                case BinaryOperator.LessThanOrEqual:
                    return "<=";

                case BinaryOperator.GreaterThan:
                    return ">";

                case BinaryOperator.GreaterThanOrEqual:
                    return ">=";

                case BinaryOperator.And:
                    return "AND";

                case BinaryOperator.Or:
                    return "OR";

                case BinaryOperator.Add:
                    return "+";

                case BinaryOperator.Subtract:
                    return "-";

                case BinaryOperator.Multiply:
                    return "*";

                case BinaryOperator.Divide:
                    return "/";

                case BinaryOperator.Modulo:
                    // 本方言的 % 与 C# 语义一致（TRUNC：符号随被除数），直接用运算符。
                    // （Oracle 没有 % 运算符，其取模由 OracleRenderer.RenderModulo 展开为 a - b*TRUNC(a/b)。）
                    return "%";

                case BinaryOperator.BitwiseAnd:
                    return "&";

                case BinaryOperator.BitwiseOr:
                    return "|";

                case BinaryOperator.Like:
                    return "LIKE";

                case BinaryOperator.NotLike:
                    return "NOT LIKE";

                default:
                    throw new NotSupportedException(
                        "渲染器不认识二元运算符 " + op + "。",
                        "二元运算",
                        _dialect.Name,
                        null);
            }
        }
    }
}
