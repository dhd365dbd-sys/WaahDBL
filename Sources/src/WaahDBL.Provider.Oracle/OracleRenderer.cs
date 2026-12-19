using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Text;
using WaahDBL.Dialect;
using WaahDBL.SqlNode;

namespace WaahDBL.Providers.Oracle
{
    /// <summary>
    /// Oracle 语句渲染器：吃 <see cref="SqlNodeBase"/> 树，出 Oracle 形态的 SQL 文本。
    /// <para>
    /// <b>SQL 语句怎么拼、词序怎么排，由本类自己决定</b>——
    /// Core 只通过 <see cref="IQueryRenderer"/> 调用它，不关心里面如何拼装。
    /// </para>
    /// <para>
    /// <b>已去公共化</b>：原先由 <c>_dialect.Switches</c> / <c>_dialect.Capabilities</c>
    /// 驱动的分流已<b>全部就地展开</b>成 Oracle 的固定写法，本类不再读任何"通用渲染开关"：
    /// <list type="bullet">
    /// <item>多行插入改写为 <c>INSERT INTO … SELECT … FROM dual UNION ALL …</c>（Oracle 无多组 VALUES 语法，且 INSERT ALL 对 IDENTITY/序列有缺陷）</item>
    /// <item>集合运算差集用 <c>MINUS</c>（Oracle 没有 EXCEPT）</item>
    /// <item>递归 CTE 不写 <c>RECURSIVE</c> 关键字</item>
    /// <item>横向连接用 <c>INNER / LEFT JOIN LATERAL</c>（不是 <c>APPLY</c>）</item>
    /// <item><b>不支持</b>多表 UPDATE / DELETE —— 直接抛，不做等价翻译（23ai 之前无此语法）</item>
    /// <item><b>不支持</b> OUTPUT / RETURNING —— 按契约抛，不静默丢弃</item>
    /// </list>
    /// 其余四家各有自己的渲染器，与本类互不干扰。
    /// </para>
    /// <para>
    /// 不为节点实现 Accept/Visitor：渲染路径唯一，多态分派没有收益；
    /// 漏处理某类节点的风险由显式分派链末端的兜底分支承担（抛出而非静默跳过）。
    /// </para>
    /// </summary>
    internal sealed class OracleRenderer : RendererBase, IQueryRenderer
    {
        // 运算符优先级：数字越大结合越紧。仅用于判断子表达式是否需要括号。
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
        /// 待下沉的语句级 WITH 定义（V22 S3 · Oracle 专有）。
        /// <para>
        /// Oracle 没有"语句首 WITH"（<c>WITH … UPDATE</c> / <c>WITH … DELETE</c> 都不是合法语法），
        /// 定义只能挂进 UPDATE 的 SET 标量子查询或 DELETE 的 WHERE 子查询。故 <see cref="RenderUpdate"/> /
        /// <see cref="RenderDelete"/> 先把定义暂存在这里，由本语句<b>第一个</b>被渲染的子查询
        /// （<see cref="RenderInlineSubQuery"/>）取走并输出；直到语句渲染完都没人来取，就<b>丢弃</b>
        /// （拍板口径"无处安放则静默降级"，计划 §十二 口径 B）。
        /// </para>
        /// <para>
        /// 为什么不用 try/finally 而是靠 <see cref="Render"/> 入口重置：渲染器实例在 context 内复用，
        /// 而 <see cref="Render"/> 每次进来自行重置全部状态（含 <c>_sql</c>），在那里一并清空即可覆盖
        /// "中途抛异常"这条路径 —— 异常一旦抛出，本次渲染即终止，残留不会跨语句存活。
        /// </para>
        /// </summary>
        /// <summary>
        /// 是否正在渲染集合运算的操作数（V86）：为 <c>true</c> 时抑制操作数自己的 WITH ——
        /// 定义已由外层 <see cref="SetOperationNode"/> 统一输出（构建期按引用并集收集）。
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

        private IList<CteNode> _pendingSubqueryWith;

        /// <summary>
        /// 构造渲染器。
        /// </summary>
        /// <param name="dialect">目标方言（Oracle）。</param>
        public OracleRenderer(IDialect dialect)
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
            // 下沉状态必须跟着一起重置：上一条语句若走了"静默降级"（WITH 无处安放）而没被消费，
            // 残留会让下一条语句的子查询莫名多出一个 WITH。
            _pendingSubqueryWith = null;
            _suppressOperandWith = false;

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
        /// <b>Oracle 形态</b>：<c>MERGE INTO t target USING (SELECT … FROM dual [UNION ALL SELECT …]) source ON (…) WHEN MATCHED THEN UPDATE SET … WHEN NOT MATCHED THEN INSERT …</c>
        /// —— Oracle 无多组 VALUES 语法，故 source 用 <c>SELECT … FROM dual</c>（单行）或 <c>UNION ALL</c> 串联（多行）。
        /// </para>
        /// </summary>
        private void RenderUpsert(UpsertNode node)
        {
            const string targetAlias = "target";
            const string sourceAlias = "source";

            _sql.Append("MERGE INTO ");
            RenderTableSource(node.Target);
            _sql.Append(' ').Append(_dialect.QuoteIdentifier(targetAlias));

            // USING (SELECT … FROM dual [UNION ALL SELECT …]) source
            // ⚠️ Oracle 的 USING 子查询<b>没有</b>列别名列表（那是 SQL Server 的 VALUES 语法）；
            // 列别名已写进 SELECT 里（AS col），子查询外只跟别名。多写列表 → ORA-00969。
            if (node.SourceTable != null)
            {
                // ★ 临时表批量路径（Upsert L3）：USING 直接引用临时表，数据已由 BulkLoad（数组绑定）灌入。
                //   Oracle 的 MERGE 允许 USING <表> <别名>（实测 2026-11-04 通过），
                //   比 `USING (SELECT … UNION ALL …)` 少一层子查询。
                _sql.Append(" USING ");
                RenderTableSource(node.SourceTable);
                _sql.Append(' ').Append(_dialect.QuoteIdentifier(sourceAlias));
            }
            else
            {
                _sql.Append(" USING (SELECT ");
                IList<SqlNodeBase> firstRow = node.Rows[0];
                for (int c = 0; c < firstRow.Count; c++)
                {
                    if (c > 0)
                    {
                        _sql.Append(", ");
                    }

                    RenderExpression(firstRow[c], PrecedenceLowest);
                    _sql.Append(" AS ").Append(_dialect.QuoteIdentifier(node.Columns[c].ColumnName));
                }

                _sql.Append(" FROM dual");

                for (int r = 1; r < node.Rows.Count; r++)
                {
                    _sql.Append(" UNION ALL SELECT ");
                    IList<SqlNodeBase> row = node.Rows[r];
                    for (int c = 0; c < row.Count; c++)
                    {
                        if (c > 0)
                        {
                            _sql.Append(", ");
                        }

                        RenderExpression(row[c], PrecedenceLowest);
                    }

                    _sql.Append(" FROM dual");
                }

                _sql.Append(") ").Append(_dialect.QuoteIdentifier(sourceAlias));
            }

            // ON（冲突键）：target.key = source.key AND ...
            _sql.Append(" ON (");
            for (int i = 0; i < node.ConflictKeys.Count; i++)
            {
                if (i > 0)
                {
                    _sql.Append(" AND ");
                }

                _sql.Append(_dialect.QuoteIdentifier(targetAlias)).Append('.')
                    .Append(_dialect.QuoteIdentifier(node.ConflictKeys[i].ColumnName));
                _sql.Append(" = ");
                _sql.Append(_dialect.QuoteIdentifier(sourceAlias)).Append('.')
                    .Append(_dialect.QuoteIdentifier(SourceColumnName(node, node.ConflictKeys[i].ColumnName)));
            }

            _sql.Append(')');

            // 冲突即跳过（D136）：Oracle 的 MERGE 与 SQL Server 同理 ——
            // 「跳过」就是<b>不写 WHEN MATCHED</b>（真库实测：只留 WHEN NOT MATCHED 合法，
            // 匹配行原样保留）。故整段省略，不写空 SET。
            if (!node.DoNothing)
            {
                // WHEN MATCHED THEN UPDATE SET ... [WHERE 跳过无变化]
                // ⚠️ Oracle MERGE 的「条件更新」用 UPDATE 后的 WHERE，不是 SS 的 `WHEN MATCHED AND (...)`。
                _sql.Append(" WHEN MATCHED THEN UPDATE SET ");

                // 哨兵列引用：existing → target、incoming → source（完整前缀文本）。
                _upsertTargetAlias = _dialect.QuoteIdentifier(targetAlias) + ".";
                _upsertSourceAlias = _dialect.QuoteIdentifier(sourceAlias) + ".";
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
                    _upsertSourceNode = null;
                }

                // 跳过无变化：UPDATE 后的 WHERE（任一更新列新值 ≠ 旧值才写）。
                if (node.SkipUnchanged)
                {
                    _sql.Append(" WHERE ");
                    for (int i = 0; i < node.UpdateAssignments.Count; i++)
                    {
                        if (i > 0)
                        {
                            _sql.Append(" OR ");
                        }

                        string col = node.UpdateAssignments[i].Column.ColumnName;

                        // ★ <b>NULL 安全比较</b>（D248）：裸 `source.col <> target.col` 在任一侧为 NULL 时
                        //   结果是 <b>UNKNOWN</b>（不是 true）⇒ 「旧值 NULL、新值有值」这一整类行
                        //   <b>永远不更新</b>，且不报错。PG 用 `IS DISTINCT FROM`、SQLite 用 `IS NOT`
                        //   天然避开；SQL Server / Oracle 没有等价运算符（SS 的 IS DISTINCT FROM 要 2022+，
                //   基线是 2012），只能展开成三个条件。
                        string targetCol = _dialect.QuoteIdentifier(targetAlias) + "."
                            + _dialect.QuoteIdentifier(col);

                        // ★ 比较对象是<b>赋值结果</b>而不是源列（D252）：语义是「算出来的新值 ≠ 旧值才写」。
                        //   取源列只在一对一时等价；`WhenMatched` 写成 `e.Qty + i.Qty` 时会静默少更新。
                        string computed = RenderAssignmentValue(node.UpdateAssignments[i], node,
                            _dialect.QuoteIdentifier(targetAlias) + ".",
                            _dialect.QuoteIdentifier(sourceAlias) + ".", false);

                        _sql.Append('(')
                            .Append(computed).Append(" <> ").Append(targetCol)
                            .Append(" OR (").Append(computed).Append(" IS NULL AND ").Append(targetCol).Append(" IS NOT NULL)")
                            .Append(" OR (").Append(computed).Append(" IS NOT NULL AND ").Append(targetCol).Append(" IS NULL)")
                            .Append(')');
                    }
                }
            }

            // WHEN NOT MATCHED THEN INSERT (cols) VALUES (source.col, ...)
            _sql.Append(" WHEN NOT MATCHED THEN INSERT (");
            for (int i = 0; i < node.Columns.Count; i++)
            {
                if (i > 0)
                {
                    _sql.Append(", ");
                }

                _sql.Append(_dialect.QuoteIdentifier(node.Columns[i].ColumnName));
            }

            _sql.Append(") VALUES (");
            for (int i = 0; i < node.Columns.Count; i++)
            {
                if (i > 0)
                {
                    _sql.Append(", ");
                }

                _sql.Append(_dialect.QuoteIdentifier(sourceAlias)).Append('.')
                    .Append(_dialect.QuoteIdentifier(SourceColumnName(node, node.Columns[i].ColumnName)));
            }

            _sql.Append(')');
        }

        private void RenderInsert(InsertNode node)
        {
            // 语句级 WITH（V22 S3）：Oracle 没有"语句首 WITH"（`WITH … INSERT` 不是合法语法），
            // 唯一合法挂载点是 INSERT 的 SELECT 源 —— 输出成
            // `INSERT INTO t (cols) WITH c AS (…) SELECT …`（见下方 SELECT 源分支）。
            //
            // ★ 无 SELECT 源时（单行 VALUES / 多行 INSERT ALL）WITH 无处安放 → **拒绝渲染**。
            //   历史做法是「丢弃定义继续渲染（口径 B）」，但那会让用户显式写的 CTE 悄悄消失；
            //   若 VALUES 内部还套了引用该 CTE 的标量子查询，就会生成引用不存在 CTE 的 SQL
            //   （执行期 ORA-00942）—— 属静默降级，已废弃。
            if (node.SelectSource == null && node.With.Count > 0)
            {
                ThrowUnplaceableStatementWith("INSERT");
            }

            // D141：Oracle 的能力位是 EnumerateColumns（`DEFAULT VALUES` 报 ORA-00926、
            // `() VALUES ()` 报 ORA-00928，真库实测），构建器会把列清单补齐走常规路径，
            // 因此本标志在 Oracle 上**不可达**。万一是能力位被改错，这里必须炸而不是渲染
            // 一条 Oracle 看不懂的省略列语句。
            if (node.DefaultValues)
            {
                throw new NotSupportedException(
                    "Oracle 没有「省略列清单」的 INSERT 形态（`DEFAULT VALUES` / `() VALUES ()` 均语法错），"
                    + "全默认行必须逐列写出（InsertDefaultValuesForm = EnumerateColumns）。"
                    + "构建器应已补齐列清单 —— 走到这里说明能力位与构建器不一致。",
                    "INSERT DEFAULT VALUES",
                    _dialect.Name,
                    null);
            }

            // Oracle 多行插入（主计划 §5.5.2）：Oracle 没有"多组 VALUES"语法，
            // 多行必须改写为 INSERT INTO … SELECT … FROM dual UNION ALL SELECT … FROM dual。
            // 必须最先判断——它用 SELECT 源形态，与单行 VALUES 形态不同。
            if (node.SelectSource == null && node.Rows.Count > 1)
            {
                // 多行插入的 SELECT 源是固定的 `FROM dual` 形态，没有可挂 WITH 的位置
                // → 同上静默降级。
                RenderInsertAll(node);
                return;
            }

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

            _sql.Append(')');

            RenderOutputClause(node.Output);

            // INSERT INTO SELECT（主计划 §5.1.3）：列已声明，随后是 SELECT 源。
            // 语句级 WITH 就插在"列清单之后、SELECT 之前"—— 这是 Oracle 唯一的合法位置。
            if (node.SelectSource != null)
            {
                // 与 MySQL 同理：合法位置恰好在这儿，"语句上的定义"与"源上残留的定义"会同处一地，
                // 双双非空就连写成 `WITH a AS (…) WITH b AS (…)`（非法）。
                // 正常路径下构建层 hoisting 已清空源，这里是最后一道防线。
                if (node.SelectSource.With.Count > 0)
                {
                    throw new NotSupportedException(
                        "INSERT 的 SELECT 源上残留 WITH 定义（" + node.SelectSource.With.Count + " 个）："
                        + "语句级 WITH 必须提升到 InsertNode.With（构建层 hoisting 的职责），"
                        + "渲染器不能让它与语句上的定义连写。",
                        "语句级 WITH",
                        _dialect.Name,
                        null);
                }

                _sql.Append(' ');
                if (node.With.Count > 0)
                {
                    RenderWithClause(node.With);
                }

                RenderSelect(node.SelectSource);
                return;
            }

            _sql.Append(" VALUES ");            for (int r = 0; r < node.Rows.Count; r++)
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

        /// <summary>
        /// 渲染 Oracle 的多行插入（主计划 §5.5.2）。
        /// <para>
        /// ★ V72 从 <c>INSERT ALL … SELECT * FROM dual</c> 改为
        /// <c>INSERT INTO t (cols) SELECT … FROM dual UNION ALL SELECT … FROM dual</c>。
        /// 原因：Oracle 的 <c>INSERT ALL</c> 对 IDENTITY 列 / 序列有已知缺陷 —— 整个语句只取
        /// 一次 <c>NEXTVAL</c>，多行共享同一自增值，插带自增主键的表必然 ORA-00001 主键冲突。
        /// <c>INSERT INTO … SELECT … UNION ALL</c> 是官方推荐、对 IDENTITY 列行为正确的多行形态。
        /// </para>
        /// </summary>
        private void RenderInsertAll(InsertNode node)
        {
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

            _sql.Append(')');

            // 每行渲染成一个 `SELECT … FROM dual`，用 UNION ALL 串联。
            for (int r = 0; r < node.Rows.Count; r++)
            {
                _sql.Append(r == 0 ? " SELECT " : " UNION ALL SELECT ");

                IList<SqlNodeBase> row = node.Rows[r];
                for (int c = 0; c < row.Count; c++)
                {
                    if (c > 0)
                    {
                        _sql.Append(", ");
                    }

                    RenderExpression(row[c], PrecedenceLowest);
                }

                _sql.Append(" FROM dual");
            }
        }

        private void RenderUpdate(UpdateNode node)
        {
            // 语句级 WITH（V22 S3 · 位置下沉）：Oracle 无语句首 WITH，定义只能挂进本语句
            // **第一个被渲染的子查询** —— SET 先于 WHERE 渲染，故天然优先落在 SET 的标量子查询上，
            // SET 里没有才轮到 WHERE。两处都没有子查询时无处安放 → 静默降级丢弃（口径 B）。
            _pendingSubqueryWith = node.With.Count > 0 ? node.With : null;

            if (node.From != null)
            {
                RenderMultiTableUpdate(node);
                return;
            }

            _sql.Append("UPDATE ");
            RenderTableSource(node.Target);
            _sql.Append(" SET ");

            RenderSetClause(node);

            RenderOutputClause(node.Output);

            if (node.Where != null)
            {
                _sql.Append(" WHERE ");
                RenderExpression(node.Where, PrecedenceLowest);
            }

            // SET / WHERE 两处都没有子查询 ⇒ 待下沉的 CTE 一次都没被消费。
            // 拒绝渲染（历史口径 B 是丢弃，会让用户写的 CTE 悄悄消失）。
            EnsureNoUnconsumedStatementWith("UPDATE");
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
                // Oracle：SET 目标列<b>不</b>带表限定 —— 其语法禁止 `UPDATE t SET t.col = …` 这种写法。

                _sql.Append(_dialect.QuoteIdentifier(assignment.Column.ColumnName));
                _sql.Append(" = ");
                RenderExpression(assignment.Value, PrecedenceLowest);
            }
        }

        /// <summary>
        /// 渲染多表 UPDATE（主计划 §5.2.2）。
        /// <para>
        /// <b>Oracle 不支持多表 UPDATE</b>（23ai 之前没有 <c>UPDATE … FROM / JOIN</c> 语法），
        /// 也没有可等价翻译的通用改写 —— 只能抛。
        /// 构建期已由 <c>DmlCapabilityGuard.EnsureMultiTableDmlSupported</c> 据
        /// <c>SupportsMultiTableUpdate</c> 先拒一次（P21），<b>这里是渲染期兜底</b> ——
        /// 防用户手改方言的静态单例绕过构建期门禁。
        /// 支持多表的另三家各有自己的骨架：SQL Server <c>UPDATE o SET … FROM o JOIN d ON …</c>、
        /// MySQL <c>UPDATE o JOIN d ON … SET …</c>、PG / SQLite 关联表进 FROM 逗号列表。
        /// </para>
        /// <para>
        /// <b>P67b · 消息措辞</b>：主句用「<b>联表</b> UPDATE」而非「多表 UPDATE」——
        /// 「多表」会被误读为「一次改多张表」，而这里拦的是「<c>From</c> 里有多张表」。
        /// <c>Feature</c> 仍是 <c>"多表 UPDATE"</c>（既有分类名、已被断言钉住）。
        /// 与本类 <c>RenderMultiTableDelete</c> 同规（同一家两条兜底措辞必须一致）。
        /// </para>
        /// </summary>
        private void RenderMultiTableUpdate(UpdateNode node)
        {
            throw new NotSupportedException(
                "当前方言 " + _dialect.Name + " 不支持联表 UPDATE。",
                "多表 UPDATE",
                _dialect.Name,
                null);
        }

        private void RenderDelete(DeleteNode node)
        {
            // 语句级 WITH（V22 S3 · 位置下沉）：DELETE 只有 WHERE 一个可挂载点
            //（`DELETE FROM t` 的 FROM 不接受 WITH），故定义只能下沉进 WHERE 的子查询；
            // WHERE 里没有子查询时无处安放 → 静默降级丢弃（口径 B）。
            _pendingSubqueryWith = node.With.Count > 0 ? node.With : null;

            if (node.From != null)
            {
                RenderMultiTableDelete(node);
                return;
            }

            _sql.Append("DELETE FROM ");
            RenderTableSource(node.Target);

            RenderOutputClause(node.Output);

            if (node.Where != null)
            {
                _sql.Append(" WHERE ");
                RenderExpression(node.Where, PrecedenceLowest);
            }

            // DELETE 只有 WHERE 一个挂载点；WHERE 无子查询 ⇒ CTE 无处安放 → 拒绝渲染。
            EnsureNoUnconsumedStatementWith("DELETE");
        }

        /// <summary>
        /// 渲染多表 DELETE（主计划 §5.3.2）。
        /// <para>
        /// <b>Oracle 不支持多表 DELETE</b>（没有 <c>DELETE … FROM … JOIN / USING</c> 语法），
        /// 也没有可等价翻译的通用改写 —— 只能抛。
        /// 构建期已由 <c>DmlCapabilityGuard.EnsureMultiTableDmlSupported</c> 据
        /// <c>SupportsMultiTableDelete</c> 先拒一次（P21），<b>这里是渲染期兜底</b>。
        /// 支持多表的另三家各有自己的骨架：SQL Server / MySQL <c>DELETE o FROM o JOIN d ON …</c>、
        /// PG / SQLite <c>DELETE FROM o USING d</c>。
        /// </para>
        /// <para>
        /// <b>P67b · 消息措辞</b>：主句用「<b>联表</b> DELETE」而非「多表 DELETE」——
        /// 「多表」会被误读为「一次删多张表」，而这里拦的是「<c>From</c> 里有多张表」。
        /// <c>Feature</c> 仍是 <c>"多表 DELETE"</c>（既有分类名、已被断言钉住）。
        /// </para>
        /// </summary>
        private void RenderMultiTableDelete(DeleteNode node)
        {
            throw new NotSupportedException(
                "当前方言 " + _dialect.Name + " 不支持联表 DELETE。",
                "多表 DELETE",
                _dialect.Name,
                null);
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
        /// 渲染集合运算（UNION / UNION ALL / INTERSECT / EXCEPT）。
        /// 左右操作数是否需要括号由 <see cref="SetOperationParenthesisRules"/> 判定（V44）。
        /// </summary>
        private void RenderSetOperation(SetOperationNode node)
        {
            // ★ V86：WITH 只在 compound 头部输出一次，操作数自己的由 RenderSetOperand 抑制。
            if (node.With.Count > 0 && !_suppressOperandWith && !_insideCteBody)
            {
                RenderWithClause(node.With);
            }

            RenderSetOperand(node.Left, node.Operation, true);

            string keyword = GetSetOperationKeyword(node.Operation);

            // 集合运算：跟统一阈值走——超长才把关键字换到新行，上下都是完整 SQL 语句。
            _sql.Append(' ').Append(keyword).Append(' ');

            RenderSetOperand(node.Right, node.Operation, false);

            // ★ V84：compound 结尾的 ORDER BY / 分页直接挂在语句上（FETCH FIRST / OFFSET … FETCH NEXT）。
            RenderSetOperationTail(node);
        }

        /// <summary>
        /// 渲染集合运算 compound 的结尾排序与分页（V84）。
        /// <para>
        /// 与成员级的 top-N 是两件事：成员自己的 <c>ORDER BY/FETCH</c> 留在成员 query block 内，
        /// 这里渲染的是<b>整个 compound</b> 的排序与限行。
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
                    // Oracle 原生支持 NULLS FIRST|LAST（Q32）。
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
                    // Oracle 没有 EXCEPT 关键字，差集用 MINUS（等价改写，主计划 §4.6.4）。
                    return "MINUS";
                default:
                    throw new System.InvalidOperationException("未识别的集合运算符 " + operation + "。");
            }
        }

        /// <summary>
        /// 渲染 WITH 子句（主计划 §4.7）。
        /// <para>
        /// <b>Oracle 不写 RECURSIVE 关键字</b>：递归 CTE 直接 <c>WITH cte AS (…)</c> 就成立
        /// （Oracle 走 <c>CONNECT BY</c> / 递归 WITH 两套体系，此处用后者）。
        /// PG / MySQL / SQLite 的语法要求显式写 <c>WITH RECURSIVE</c>，由各自的渲染器决定。
        /// </para>
        /// </summary>
        private void RenderWithClause(IList<CteNode> ctes)
        {
            _sql.Append("WITH ");

            for (int i = 0; i < ctes.Count; i++)
            {
                if (i > 0)
                {
                    _sql.Append(", ");
                }

                CteNode cte = ctes[i];
                _sql.Append(_dialect.QuoteIdentifier(cte.Name));

                IList<string> columns = cte.Columns;

                // ★ Oracle 的<b>递归</b> WITH 强制要求列别名列表（否则 ORA-32039
                //   "递归 WITH 子句必须具有列别名列表"）。CteBody 不主动填 Columns（其它方言不需要），
                //   故这里为递归 CTE 从投影别名兜底推导 —— 只补递归，普通 CTE 的 SQL 形态保持不变。
                if ((columns == null || columns.Count == 0) && cte.IsRecursive)
                {
                    columns = InferRecursiveCteColumns(cte);
                }

                if (columns != null && columns.Count > 0)
                {
                    _sql.Append(" (");
                    for (int c = 0; c < columns.Count; c++)
                    {
                        if (c > 0)
                        {
                            _sql.Append(", ");
                        }

                        _sql.Append(_dialect.QuoteIdentifier(columns[c]));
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
        /// 为<b>递归</b> CTE 推导列别名列表（Oracle 的 <c>ORA-32039</c> 硬要求）。
        /// <para>
        /// 列名取自<b>第一个成员的投影别名</b>：递归 CTE 的 body 是 <c>SetOperationNode</c>
        ///（锚点 UNION ALL 成员），左子树即锚点；非递归形状则直接是 <c>SelectNode</c>。
        /// </para>
        /// <para>
        /// 推导不出来就抛，<b>不静默生成缺列清单的 SQL</b> —— 那会在数据库上以 <c>ORA-32039</c> 失败，
        /// 且错误信息完全指不到本库的投影上。
        /// </para>
        /// </summary>
        private IList<string> InferRecursiveCteColumns(CteNode cte)
        {
            SelectNode select = cte.Body as SelectNode;
            if (select == null)
            {
                SetOperationNode setOp = cte.Body as SetOperationNode;
                if (setOp != null)
                {
                    select = setOp.Left as SelectNode;
                }
            }

            if (select == null || select.Items.Count == 0)
            {
                throw new NotSupportedException(
                    "Oracle 的递归 WITH 必须带列别名列表（ORA-32039），但无法从 CTE 的投影推导出列名。"
                    + "请给递归 CTE 的投影显式指定列别名（如 Select(x => new CteRow { Id = x.Id })）。",
                    "递归 CTE 列清单",
                    _dialect.Name,
                    null);
            }

            List<string> columns = new List<string>(select.Items.Count);
            for (int i = 0; i < select.Items.Count; i++)
            {
                string alias = select.Items[i].Alias;
                if (string.IsNullOrEmpty(alias))
                {
                    throw new NotSupportedException(
                        "Oracle 的递归 WITH 要求投影的每一列都有别名（第 " + (i + 1) + " 列没有）。"
                        + "请用匿名类型/实体投影显式命名列（如 Select(x => new CteRow { Id = x.Id })）。",
                        "递归 CTE 列清单",
                        _dialect.Name,
                        null);
                }

                columns.Add(alias);
            }

            return columns;
        }

        /// <summary>
        /// <b>语句级 WITH 无处安放 ⇒ 拒绝渲染</b>（取代历史「口径 B 静默降级」）。
        /// <para>
        /// Oracle 没有语句首 WITH（<c>WITH … UPDATE</c> / <c>WITH … DELETE</c> / <c>WITH … INSERT</c>
        /// 都不是合法语法），CTE 定义只能挂进某条子查询。当整条语句里没有任何可挂载的子查询时，
        /// 定义就无处可放。
        /// </para>
        /// <para>
        /// <b>为什么必须抛而不是丢弃</b>：丢弃用户显式写的 CTE 是<b>静默降级</b> ——
        /// 若语句里恰好还有引用这些 CTE 的位置（如 INSERT…VALUES 内部套的标量子查询），
        /// 就会生成引用不存在 CTE 的 SQL，直到执行期才以 <c>ORA-00942</c> 暴露。
        /// 项目铁律是「不支持就构建期/渲染期抛，绝不静默降级」，故此处一律拒绝。
        /// </para>
        /// </summary>
        /// <param name="dmlKeyword">语句关键字（用于报错定位）。</param>
        private void ThrowUnplaceableStatementWith(string dmlKeyword)
        {
            throw new NotSupportedException(
                "Oracle 不支持语句首 WITH（`WITH … " + dmlKeyword + "` 不是合法语法），"
                + "它的 CTE 只能挂进本条 " + dmlKeyword + " 的子查询里；"
                + "但本语句没有可挂载的子查询，CTE 定义无处安放。"
                + "本库拒绝静默丢弃这些定义（那会留下引用不存在 CTE 的 SQL，执行期报 ORA-00942）。"
                + "两条出路：① 把 CTE 改写成内联子查询，直接写进 SET / WHERE / SELECT 源；"
                + "② 若确实要复用同一份结果，改用临时表分两步执行（先建表再 DML）。",
                "语句级 WITH",
                _dialect.Name,
                null);
        }

        /// <summary>
        /// 语句渲染完毕后检查：若暂存的 CTE 定义一次都没被下沉消费，说明无处安放 → 抛。
        /// <para>
        /// 与 <see cref="ThrowUnplaceableStatementWith"/> 的区别只在触发时机：
        /// 本方法用于「渲染完才知道有没有被消费」的 UPDATE / DELETE（消费点在子查询里），
        /// 而 INSERT 在渲染前就能判定（没有 SELECT 源即无处安放）。
        /// </para>
        /// </summary>
        /// <param name="dmlKeyword">语句关键字（用于报错定位）。</param>
        private void EnsureNoUnconsumedStatementWith(string dmlKeyword)
        {
            if (_pendingSubqueryWith == null || _pendingSubqueryWith.Count == 0)
            {
                return;
            }

            ThrowUnplaceableStatementWith(dmlKeyword);
        }

        /// <summary>
        /// 把暂存的语句级 WITH 定义下沉进当前子查询（V22 S3 · Oracle 专有的"位置下沉"）。
        /// <para>
        /// ⚠️ 已知局限（拍板时已接受）：下沉只覆盖"单引用点"场景。若同一条 UPDATE 的 SET 与
        /// WHERE 各含子查询、且都引用同一 CTE，定义只会在先渲染的那个子查询里出现，后一个
        /// 子查询作用域内看不到它 —— 生成的是引用不存在 CTE 的 SQL。这是 Oracle 语法本身的
        /// 硬伤（一条 UPDATE 里不存在能同时覆盖 SET 与 WHERE 两个独立子查询的作用域），
        /// 非本实现可绕。
        /// </para>
        /// </summary>
        /// <param name="subQuery">即将渲染的子查询。</param>
        private void SinkPendingWithIntoSubQuery(SelectNode subQuery)
        {
            IList<CteNode> pending = _pendingSubqueryWith;
            if (pending == null)
            {
                return;
            }

            _pendingSubqueryWith = null;

            if (subQuery.With.Count > 0)
            {
                // 两个 WITH 不能连写（`(WITH a AS (…) WITH b AS (…) SELECT …)` 非法）。
                // 历史做法是「保留子查询自身的、丢弃待下沉的（口径 B 静默降级）」——
                // 那会让用户显式写的 CTE 悄悄消失，故改为拒绝渲染。
                throw new NotSupportedException(
                    "Oracle 的 CTE 只能挂进子查询，而本条语句要下沉的 CTE 与子查询自带的 CTE 冲突 ——"
                    + "一个子查询里不能连写两个 WITH。本库拒绝静默丢弃其中一组定义。"
                    + "两条出路：① 把两组 CTE 合并成一个 .With(...) 调用（同名去重）；"
                    + "② 把外层 CTE 改写进子查询内部。",
                    "语句级 WITH",
                    _dialect.Name,
                    null);
            }

            RenderWithClause(pending);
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

                // ★ Oracle 的 SELECT 语法强制要数据源（23c 之前 `SELECT 1` 是语法错），
                //   补 dual。写成裸标识符、不走 IdentifierGuard —— 加了双引号变成小写 "dual"
                //   反而找不到对象（Oracle 里该表是 SYS.DUAL）。
                _sql.Append(" FROM dual");
                return;
            }

            // 多表形态判定（要么全 JOIN，要么全逗号，不混用）。
            // 判定器在 Core（MultiTableShapeClassifier）：五家渲染器 × SELECT/DML 两条路径
            // 共用同一份规则，这里只消费结果。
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
                    // Oracle 原生支持 NULLS FIRST|LAST（Q32）。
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
        /// 把表池成员渲染成 <c>schema.表名 别名</c>（无 AS，理由见 <see cref="RenderTableSource(FromNode)"/>）。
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
        /// 渲染横向连接（主计划 §4.11）：<c>CROSS APPLY</c> / <c>OUTER APPLY</c>。
        /// <para>
        /// ★ <b>Oracle 没有 <c>LATERAL</c> 关键字</b>（V89 B0 订正）：12c 起横向连接写成
        /// <c>CROSS APPLY (子查询) 别名</c> / <c>OUTER APPLY (子查询) 别名</c>，
        /// 与 SQL Server 同形；<c>INNER / LEFT JOIN LATERAL … ON TRUE</c> 是 PG / MySQL 8.0.14+ 的写法。
        /// 此前本方法是从 <c>PostgreSqlRenderer.RenderApply</c> 逐字复制的，
        /// 生成的 <c>INNER JOIN LATERAL</c> 在 Oracle 上必然 ORA-00933。
        /// </para>
        /// <para>
        /// APPLY 的右操作数天然相关（内层引用外层列），不需要 ON 子句 —— 这是它与 JOIN 的差别，
        /// 也是这里不像 <c>RenderJoins</c> 那样写 <c>ON …</c> 的原因。
        /// SQLite 连 APPLY 都没有 → 构建期由 <c>JoinCapabilityGuard</c> 否决（不静默降级）。
        /// </para>
        /// </summary>
        private void RenderApply(JoinNode join)
        {
            bool cross = join.Type == JoinType.CrossApply;

            _sql.Append(cross ? " CROSS APPLY " : " OUTER APPLY ");
            RenderTableSource(join.Target);
        }

        /// <summary>
        /// 渲染表引用：<c>[schema.]表名 别名</c>。
        /// <para>
        /// <b>Oracle 的表别名不带 AS。</b>官方 SELECT 语法图里，<c>t_alias</c>（相关名）直接跟在
        /// <c>query_table_expression</c> 之后，语法图与 <c>t_alias</c> 的定义中<b>均无 <c>AS</c></b>；
        /// 只有 <c>c_alias</c>（列别名）那一节写明 <i>"The AS keyword is optional"</i>。
        /// 可见 <c>AS</c> 只属于列别名，写成 <c>FROM t AS x</c> 会直接报
        /// <b>ORA-00933: SQL command not properly ended</b>（五家里只有 Oracle 如此；
        /// SQL Server / MySQL / PG / SQLite 的表别名都接受 <c>AS</c>）。
        /// </para>
        /// <para>
        /// 派生表、CTE 引用、物理表遵守同一条规则，故本方法<b>一律不加 <c>AS</c></b>。
        /// 注意区分：<c>WITH cte AS (…)</c> 的 <c>AS</c>（<see cref="RenderWithClause"/>）与
        /// 列别名的 <c>AS</c>（<c>RenderSelectItem</c>）都是合法的，不动。
        /// </para>
        /// </summary>
        protected override void RenderTableSource(FromNode node)
        {
            if (node.SubQuery != null)
            {
                // 派生表：渲染为 (SELECT …) 别名（无 AS）。
                _sql.Append('(');
                RenderStatement(node.SubQuery);
                _sql.Append(')');

                if (!string.IsNullOrEmpty(node.Alias))
                {
                    _sql.Append(' ').Append(_dialect.QuoteIdentifier(node.Alias));
                }

                return;
            }

            if (!string.IsNullOrEmpty(node.CteName))
            {
                // CTE 引用：无 schema 前缀，直接 cte_name [别名]（无 AS）。
                _sql.Append(_dialect.QuoteIdentifier(node.CteName));

                if (!string.IsNullOrEmpty(node.Alias))
                {
                    _sql.Append(' ').Append(_dialect.QuoteIdentifier(node.Alias));
                }

                return;
            }

            // ★ 收口到 <see cref="QualifiedTableName.Render"/>（P49）：与方言的
            //   RenderTruncate / BulkInsert / L3 的 MERGE·DELETE 用**同一份**折叠规则。
            //   此前这里是独立一份（三行分支），与方言那份只靠注释同步。
            _sql.Append(QualifiedTableName.Render(_dialect, node.Schema, node.TableName));

            if (!string.IsNullOrEmpty(node.Alias))
            {
                _sql.Append(' ').Append(_dialect.QuoteIdentifier(node.Alias));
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
                BooleanValueWriter.Write(_sql, booleanValue, false,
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
            // 语句级 WITH 的下沉消费点（V22 S3）：UPDATE / DELETE 的 WITH 无处前置，
            // 只能落进"本语句第一个被渲染的子查询"，且必须铺在括号内、SELECT 之前
            // —— 故这里要在 RenderSelect 之前动手。
            SinkPendingWithIntoSubQuery(subQuery);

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
            // 换成 Oracle 的冒号前缀」，其余原样输出。占位符的名字来自用户在 Sql.Param(...) 里
            // 登记的载体，这里只负责把 ParamNode 收集进参数集合（供执行层绑定）。
            _sql.Append(RawFragmentWriter.Render(node.Sql, node.Parameters, _dialect.ParameterPrefix));

            for (int i = 0; i < node.Parameters.Count; i++)
            {
                ParamNode parameter = node.Parameters[i];
                string fullName = _dialect.ParameterPrefix + parameter.Name;

                object value;
                DbType? dbType;
                NormalizeValueAndDbType(parameter.Value, parameter.DbType, out value, out dbType);

                _parameters.Add(new ParameterSpec(
                    fullName,
                    value,
                    dbType,
                    parameter.Size,
                    parameter.Precision,
                    parameter.Scale,
                    parameter.ClrType));
            }
        }

        /// <summary>
        /// 渲染字符串聚合（V63）：<c>LISTAGG(expr, sep)</c>；带排序时
        /// <c>LISTAGG(expr, sep) WITHIN GROUP (ORDER BY k)</c>。
        /// <para>
        /// ★ <b>分隔符必须显式</b>：Oracle 的 <c>LISTAGG</c> 省略分隔符时默认用 <c>NULL</c>（不是逗号），
        /// 与 MySQL 的默认逗号静默不同 —— 故本库把分隔符定为必填编译期常量（见翻译器守卫）。
        /// <c>WITHIN GROUP</c> 与 <c>ORDER BY</c> 同进同退，故无排序形态不带该段。
        /// Oracle 原生支持 <c>NULLS FIRST|LAST</c>（排序键处原生输出）。
        /// </para>
        /// </summary>
        private void RenderStringAgg(StringAggNode node)
        {
            _sql.Append("LISTAGG(");
            RenderExpression(node.Argument, PrecedenceLowest);
            _sql.Append(", ");
            SqlStringLiteral.Append(_sql, node.Separator);
            _sql.Append(')');

            if (node.HasSortKeys)
            {
                _sql.Append(" WITHIN GROUP (ORDER BY ");
                for (int i = 0; i < node.SortKeys.Count; i++)
                {
                    if (i > 0)
                    {
                        _sql.Append(", ");
                    }

                    OrderByNullsWriter.Write(_sql, node.SortKeys[i], true,
                        expression => RenderExpression(expression, PrecedenceLowest));
                }

                _sql.Append(')');
            }
        }

        /// <summary>
        /// 渲染窗口函数（主计划 §4.8）：<c>fn(args) OVER (PARTITION BY … ORDER BY … [ROWS …])</c>。
        /// 五库语法一致，无需方言分支。
        /// </summary>
        private void RenderWindow(WindowNode node)
        {
            // Oracle 9i+ 原生支持窗口函数（分析函数），无需能力门控。

            // ★ D231：PERCENT_RANK / CUME_DIST 必须 CAST 成 BINARY_DOUBLE。
            //
            //   它们在 Oracle 里返回 **NUMBER(38 位精度)** 的比率，而 ODP.NET 把 NUMBER 读成
            //   .NET decimal 时**只要精度超过 28 位就抛**
            //   `OverflowException: Arithmetic operation resulted in an overflow`（堆栈落在
            //   `Oracle.ManagedDataAccess.Types.DecimalConv.GetDecimal`）—— 而且这是**读取阶段**
            //   的事，与目标 CLR 类型无关：真库实测 `SELECT 1/7 FROM dual` 无论按 decimal 还是
            //   double 读都溢出，`CAST(1/7 AS BINARY_DOUBLE)` 则正常得 0.142857。
            //
            //   为什么是 BINARY_DOUBLE 而不是 NUMBER(p,s)：这两个函数的 C# 返回类型就是 double，
            //   用 Oracle 的原生双精度承载是类型对齐；CAST 成定点数会引入精度/舍入的主观选择。
            //   只包这两个 —— RANK / DENSE_RANK / ROW_NUMBER / NTILE 返回整数，精度不超 28 位。
            bool castToDouble = node.Function == WindowFunctionKind.PercentRank
                || node.Function == WindowFunctionKind.CumeDist;

            if (castToDouble)
            {
                _sql.Append("CAST(");
            }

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

            if (castToDouble)
            {
                _sql.Append(" AS BINARY_DOUBLE)");
            }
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

            object value;
            DbType? dbType;
            NormalizeValueAndDbType(node.Value, node.DbType, out value, out dbType);

            _parameters.Add(new ParameterSpec(
                fullName,
                value,
                dbType,
                node.Size,
                node.Precision,
                node.Scale,
                node.ClrType));
        }

        /// <summary>
        /// 把「通用 DbType + CLR 值」归一化为 Oracle 驱动可接受的形态。
        /// <para>
        /// <b>为什么必须在这层做</b>：核心层的 <see cref="WaahDBL.Metadata.TypeRegistry"/> 把 <c>bool</c> 映射成
        /// <c>DbType.Boolean</c>（跨库统一的白名单），但 Oracle 的 <c>OracleParameter</c>
        /// <b>不接受 <c>DbType.Boolean</c></b>（<c>set_DbType</c> 直接抛
        /// <c>ArgumentException: Value does not fall within the expected range</c>）——
        /// Oracle 没有原生 boolean，布尔列落库是 <c>NUMBER(1)</c>，值应写 0/1。
        /// 其余四家（SS/MySQL/PG/SQLite）都原生支持 <c>DbType.Boolean</c>，无需归一化。
        /// </para>
        /// </summary>
        /// <param name="value">原始值。</param>
        /// <param name="dbType">原始声明类型。</param>
        /// <param name="normalizedValue">归一化后的值。</param>
        /// <param name="normalizedDbType">归一化后的声明类型。</param>
        private static void NormalizeValueAndDbType(object value, DbType? dbType, out object normalizedValue, out DbType? normalizedDbType)
        {
            normalizedValue = value;
            normalizedDbType = dbType;

            if (!dbType.HasValue)
            {
                return;
            }

            switch (dbType.Value)
            {
                case DbType.Boolean:
                    // Oracle 无原生 boolean：DbType.Boolean 的 setter 不抛，但执行期 Oracle 驱动
                    // 会按 BOOLEAN 类型发送值，而布尔列落库是 NUMBER(1)，于是 ORA-00932
                    // （应为 NUMBER 却获得 BOOLEAN）。故归一化为 short(0/1) + DbType.Int16。
                    normalizedDbType = DbType.Int16;
                    if (value is bool)
                    {
                        normalizedValue = (short)((bool)value ? 1 : 0);
                    }
                    break;

                case DbType.DateTime2:
                    // OracleParameter 不接受 DbType.DateTime2（set_DbType 抛 ArgumentException）。
                    // DateTime2 是 .NET 的高精度时间，Oracle 用 DbType.DateTime 承载（DATE 精度到秒，
                    // TIMESTAMP 到小数秒；真库映射里 datetime → DATE，故 DateTime 足够）。
                    normalizedDbType = DbType.DateTime;
                    break;

                case DbType.Guid:
                    // Oracle 无原生 GUID 类型；真库里 uniqueidentifier 落成 VARCHAR2(36) 字符串。
                    // 值同步转成 36 字符 GUID 字符串，避免 Oracle 驱动把 Guid 塞进字符串列报错。
                    normalizedDbType = DbType.String;
                    if (value is Guid)
                    {
                        normalizedValue = ((Guid)value).ToString();
                    }
                    break;
            }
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
        /// <para>Oracle 的写法见 <c>ExactStringEqualsNode</c> 的说明。</para>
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

            // ★ V64：Oracle 没有 % 运算符（写出来是 ORA-00911 非法字符），
            //   且原生 MOD(n1,n2) 的语义是 FLOOR（朝 −∞ 取整、符号随除数），与 C# 的 %（TRUNC，符号随被除数）
            //   在负数上分岔：MOD(-15,4)=1 而 C# 的 -15%4=-3。
            //   故此处把 a % b 展开为 `a - b*TRUNC(a/b)` —— TRUNC 复刻 C# 的整数除法（朝 0 截断）。
            //   四家（SS/PG/MySQL/SQLite）的 % 本就合法且与 C# 一致，只有 Oracle 走这条分支。
            if (node.Operator == BinaryOperator.Modulo)
            {
                RenderModulo(node, parentPrecedence);
                return;
            }

            // ★ D189：Oracle 没有 `&` / `|` 运算符，走展开式（与取模同一个理由：
            //   写出来是 ORA-00911 非法字符）。
            if (node.Operator == BinaryOperator.BitwiseAnd || node.Operator == BinaryOperator.BitwiseOr)
            {
                RenderBitwise(node, parentPrecedence);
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

        /// <summary>
        /// 渲染 Oracle 的按位运算：<c>a &amp; b</c> → <c>BITAND(a, b)</c>，
        /// <c>a | b</c> → <c>a + b - BITAND(a, b)</c>。
        /// <para>
        /// <b>为什么 OR 要展开</b>：Oracle 既没有 <c>&amp;</c> 也没有 <c>|</c>；官方只给 <c>BITAND</c>。
        /// 而按位或恒等于 <c>a + b - (a &amp; b)</c>（二进制逐位相加，进位只发生在同为 1 的位），
        /// 对补码负数同样成立，故直接展开，不引其它函数。
        /// </para>
        /// <para>
        /// <b>文本只取一次</b>：OR 的展开式里左右操作数各出现<b>两次</b>，用
        /// <see cref="WrapOperand"/> 拿文本再复用，保证参数占位符只分配一次
        /// （与 <see cref="RenderModulo"/> 同一手法）。
        /// </para>
        /// </summary>
        private void RenderBitwise(BinaryNode node, int parentPrecedence)
        {
            int precedence = GetPrecedence(node.Operator);
            bool needParentheses = precedence < parentPrecedence;

            if (needParentheses)
            {
                _sql.Append('(');
            }

            // ★ 括号规则（D185 / P37）：
            //   OR 展开成 `L + R - BITAND(L, R)`，两个操作数出现的位置不同：
            //   · L 出现在 `+`/`-` 的<b>左侧</b>（二者左结合，同级不必加括号）→ Additive 即够；
            //   · R 出现在 `<c>+</c>` 的<b>右侧</b> → 按 D185 的「右操作数按结合性抬一级」必须 Additive + 1。
            //   不抬也能算对（`L + (b ± c) ≡ L + b ± c`，加法/减法的代数性质兜住了），
            //   但那是<b>靠算术巧合</b>：将来 Additive 级扩进新算符就会变成静默算错。
            //   对照 RenderModulo 的右侧（Multiplicative + 1）与 RenderTruncatedDivision（左 5 右 6）。
            string left = WrapOperand(node.Left, PrecedenceAdditive);
            string right = WrapOperand(node.Right, PrecedenceAdditive + 1);

            if (node.Operator == BinaryOperator.BitwiseAnd)
            {
                _sql.Append("BITAND(").Append(left).Append(", ").Append(right).Append(')');
            }
            else
            {
                _sql.Append(left).Append(" + ").Append(right)
                    .Append(" - BITAND(").Append(left).Append(", ").Append(right).Append(')');
            }

            if (needParentheses)
            {
                _sql.Append(')');
            }
        }

        /// <summary>
        /// 渲染 Oracle 的取模：把 <c>a % b</c> 展开为 <c>a - b * TRUNC(a / b)</c>。
        /// <para>
        /// <b>为什么不用 <c>MOD(a, b)</c></b>：Oracle 的 <c>MOD(n1, n2)</c> 官方定义是
        /// <c>n1 - n2 * FLOOR(n1 / n2)</c>（朝 −∞ 取整，符号随除数），
        /// 而 C# 的 <c>%</c> 等价于 <c>a - b * TRUNC(a / b)</c>（朝 0 取整，符号随被除数）。
        /// 二者只差取整方向，也只在负数上分岔：<c>MOD(-15,4)=1</c> 而 <c>-15%4=-3</c>。
        /// 若图省事直接写 <c>MOD</c>，等于把现在「Oracle 报语法错、当场可见」退化成
        /// 「负数静默算错」——违反不静默降级，故必须用 TRUNC 形态。
        /// </para>
        /// <para>
        /// 括号规则（与库内 <c>precedence &lt; parentPrecedence</c> 口径一致）：
        /// 用 <c>GetPrecedence(Modulo)</c> 判断自身是否被包裹；
        /// 左右操作数按「在展开式里的位置」各自补必要括号 ——
        /// 左侧同时出现在 <c>left - …</c> 与 <c>TRUNC(left / right)</c>，需 ≥ 乘法级；
        /// 右侧出现在除数位而 <c>/</c> 是左结合，需 &gt; 乘法级。
        /// </para>
        /// </summary>
        private void RenderModulo(BinaryNode node, int parentPrecedence)
        {
            int precedence = GetPrecedence(node.Operator);
            bool needParentheses = precedence < parentPrecedence;

            if (needParentheses)
            {
                _sql.Append('(');
            }

            // ★ 文本只取一次：参数占位符因此只分配一次 —— 展开式里同一占位符出现两次，
            //   而参数列表里仍只有一条（正是「同一参数被引用两次」的语义）。
            string left = WrapOperand(node.Left, PrecedenceMultiplicative);
            string right = WrapOperand(node.Right, PrecedenceMultiplicative + 1);

            _sql.Append(left).Append(" - ")
                .Append(right).Append(" * TRUNC(")
                .Append(left).Append(" / ").Append(right).Append(')');

            if (needParentheses)
            {
                _sql.Append(')');
            }
        }

        /// <summary>
        /// 取操作数的片段文本，并按「所在位置要求的最低优先级」补括号（供展开式里的运算符位置使用）。
        /// </summary>
        private string WrapOperand(SqlNodeBase operand, int requiredPrecedence)
        {
            string text = RenderToText(operand);
            return PrecedenceOf(operand) < requiredPrecedence ? "(" + text + ")" : text;
        }

        /// <summary>
        /// 节点「顶层运算符」的优先级；非二元节点（列 / 字面量 / 参数 / 函数调用）视为原子。
        /// </summary>
        private static int PrecedenceOf(SqlNodeBase node)
        {
            BinaryNode binary = node as BinaryNode;
            return binary != null ? GetPrecedence(binary.Operator) : PrecedenceAtom;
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
                    return PrecedenceMultiplicative;

                // ★ V64：Oracle 的取模由 RenderModulo 展开为 `a - b*TRUNC(a/b)`（见 RenderBinary 特判），
                //   展开后顶层是减法 ⇒ 不再是乘法级。
                //   返回 Comparison 级（低于 Additive）的理由：减法左结合，`x + a - b` 会被解析成
                //   `(x + a) - b`，故取模作 `+ / -` 的右操作数时必须加括号；
                //   而取模作 `=` 的左操作数（Comparison 级）时又不该加多余括号 —— 取 Comparison 级两头都对。
                case BinaryOperator.Modulo:
                    return PrecedenceComparison;

                // D189：Oracle 没有 `&` / `|` 运算符 —— 与、或分别渲染成
                //   `BITAND(a, b)`（函数调用 = 原子）与 `a + b - BITAND(a, b)`（顶层是减法 = 加法级）。
                //   这两个值只影响「本节点作为别人的操作数时要不要加括号」。
                case BinaryOperator.BitwiseAnd:
                    return PrecedenceAtom;

                case BinaryOperator.BitwiseOr:
                    return PrecedenceAdditive;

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
                    // ★ V64 收口：取模不经过本表 —— RenderBinary 开头即把 Modulo 交给 RenderModulo
                    //   展开成 `a - b*TRUNC(a/b)`。能走到这里说明特判被移除或绕过；
                    //   宁可当场炸，也不能静默生成 Oracle 不认的 `%`（D52）。
                    throw new NotSupportedException(
                        "Oracle 的取模应走 RenderModulo 展开，但走到了运算符文本表。"
                        + "这通常意味着 RenderBinary 里的 Modulo 特判被移除或被绕过。",
                        "取模渲染",
                        _dialect.Name,
                        null);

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
