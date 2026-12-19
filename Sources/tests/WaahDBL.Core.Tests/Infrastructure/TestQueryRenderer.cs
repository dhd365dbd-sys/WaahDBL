using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using WaahDBL.Dialect;
using WaahDBL.SqlNode;

namespace WaahDBL.Core.Tests.Infrastructure
{
    /// <summary>
    /// <b>测试基建</b>：Core 单测专用的语句渲染器（原 Core <c>SqlRenderer</c> 的搬迁副本）。
    /// <para>
    /// <b>为什么它活在测试程序集里</b>：<c>WaahDBL.dll</c> 的定位是
    /// 「C# 调用 → SqlNode 抽象语法树」，任何 SQL 文本拼装都归 provider。
    /// 但 Core 单测有约 170 条 <c>ToRendered()</c> golden 断言，需要一台渲染器才能跑；
    /// 而它们用的是桩方言 <see cref="TestDialect"/>（双引号标识符、LIMIT 分页），
    /// 换成任何一家真实 provider 的渲染器都会让全部金样改写。
    /// 因此把这台渲染器留在测试侧当"替身"，Core 产物保持零 SQL 生成。
    /// </para>
    /// <para>
    /// <b>它不是设计样本</b>：五家 provider 各有自己的渲染器实现，本类不参与演进，
    /// 也不应被任何生产代码引用。
    /// </para>
    /// </summary>
    public sealed class TestQueryRenderer : IQueryRenderer
    {
        // 运算符优先级：数字越大结合越紧。仅用于判断子表达式是否需要括号。
        private const int PrecedenceLowest = 0;
        private const int PrecedenceOr = 1;
        private const int PrecedenceAnd = 2;
        private const int PrecedenceComparison = 3;
        private const int PrecedenceAdditive = 4;
        private const int PrecedenceMultiplicative = 5;
        private const int PrecedenceAtom = 9;

        private readonly IDialect _dialect;

        /// <summary>
        /// 是否正在渲染集合运算的操作数（V86）：为 <c>true</c> 时抑制操作数自己的 WITH。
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


        private SqlFormatOptions _format;
        private SqlWriter _sql;
        private List<ParameterSpec> _parameters;
        private int _nextParamIndex;

        /// <summary>
        /// 渲染期选项（由 <see cref="WaahDBLContext"/> 注入；未注入时 <c>null</c> = 全默认）。
        /// <para>
        /// 本替身不消费任何能力位（见 <c>RenderWindow</c> 的"无需能力门控"注释），
        /// 该属性只为满足 <see cref="IQueryRenderer"/> 契约而存在。
        /// </para>
        /// </summary>
        public WaahDBLOptions Options { get; set; }

        /// <summary>
        /// 构造渲染器（单行输出）。
        /// </summary>
        /// <param name="dialect">目标方言。</param>
        public TestQueryRenderer(IDialect dialect)
            : this(dialect, null)
        {
        }

        /// <summary>
        /// 构造渲染器。
        /// <para>
        /// <paramref name="formatOptions"/> 为 <c>null</c> 或 <c>Enabled = false</c> 时，
        /// 输出与历史版本<b>逐字节一致</b>的单行 SQL；启用后按配置输出多行、缩进、列对齐的 SQL。
        /// </para>
        /// </summary>
        /// <param name="dialect">目标方言。</param>
        /// <param name="formatOptions">美化配置，可为 null（= 单行）。</param>
        public TestQueryRenderer(IDialect dialect, SqlFormatOptions formatOptions)
        {
            if (dialect == null)
            {
                throw new ArgumentNullException("dialect");
            }

            _dialect = dialect;
            _format = formatOptions == null ? null : formatOptions.Normalized();
            _sql = new SqlWriter(_format);
            _parameters = new List<ParameterSpec>();
        }

        /// <summary>
        /// 当前是否启用美化（换行/缩进/对齐）。
        /// <para>
        /// 注意与"逻辑括号"分开：<c>IsPretty</c> 只表示<b>排版</b>是否启用；
        /// 去括号由 <see cref="ShouldUseReadableParentheses"/> 单独判定（两个开关相互独立）。
        /// 也就是说可以"只调括号不排版"。
        /// </para>
        /// </summary>
        private bool IsPretty
        {
            get { return _format != null && _format.Enabled; }
        }

        /// <summary>
        /// 当前是否按可读性输出逻辑括号（独立于 <see cref="IsPretty"/>；只对排版出口生效，单行出口恒为最简括号）。
        /// </summary>
        private bool ShouldUseReadableParentheses
        {
            get { return _format != null && _format.ReadableParentheses; }
        }

        /// <summary>
        /// 渲染一棵 SqlNode 树。可重复调用，每次调用重置内部状态。
        /// </summary>
        /// <param name="node">语句节点。</param>
        /// <returns>SQL 文本 + 参数清单。</returns>
        /// <summary>
        /// <see cref="IQueryRenderer"/> 契约实现：先记下本次的美化配置，再转交单参重载。
        /// </summary>
        public RenderedSql Render(SqlNodeBase node, SqlFormatOptions format)
        {
            _format = format;
            return Render(node);
        }

        public RenderedSql Render(SqlNodeBase node)
        {
            if (node == null)
            {
                throw new ArgumentNullException("node");
            }

            _sql.Clear();

            // 换**新实例**而非 Clear()：本渲染器与五家 provider 渲染器同型 —— 实例在 Context 上被复用，
            // 而 RenderedSql.Parameters 是公开面、直接持有这个列表。Clear() 会**就地清空**先前调用
            // 已经交出去的参数表（第二次渲染静默篡改第一次的结果）。P13/Bug3 已修五家，这里同步。
            _parameters = new List<ParameterSpec>();

            _nextParamIndex = 0;

            RenderStatement(node);

            return new RenderedSql(_sql.ToString(), _parameters);
        }

        // ─────────────────────────── 语句 ───────────────────────────

        private void RenderStatement(SqlNodeBase node)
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

            // ★ D348：UPSERT（此前 Core 层从未渲染过该节点）。
            UpsertNode upsert = node as UpsertNode;
            if (upsert != null)
            {
                RenderUpsert(upsert);
                return;
            }

            DeleteNode delete = node as DeleteNode;
            if (delete != null)
            {
                RenderDelete(delete);
                return;
            }

            throw UnsupportedNode(node, "语句");
        }

        private void RenderInsert(InsertNode node)
        {
            // 语句级 WITH（V22）：输出在语句首（SQL Server / PG / SQLite 形态）。
            // 若插入源上的 WITH 没被 hoisting 提升、清空，这里就看不到它 ——
            // 而它会在下方 RenderSelect 时冒出来，变成 `INSERT INTO t (cols) WITH …`（位置非法）。
            if (node.With.Count > 0)
            {
                RenderWithClause(node.With);
            }

            // 测试方言走标准 INSERT INTO：(cols) VALUES (…), (…) —— 多行 VALUES 原生支持，
            // 不需要 Oracle 那种 INSERT ALL … SELECT FROM dual 改写。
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
            if (node.SelectSource != null)
            {
                // 兜底（与五家 provider 渲染器同款断言）：源上残留 WITH 时若照样内联，
                // 得到 `INSERT INTO t (cols) WITH … SELECT …` —— 位置非法。
                AssertSelectSourceWithoutWith(node.SelectSource);

                _sql.Append(' ');
                RenderSelect(node.SelectSource);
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
        }


        /// <summary>
        /// <b>UPSERT（D348）</b>—— 测试替身取标准 <c>INSERT … ON CONFLICT … DO UPDATE</c> 形态
        /// （PG / SQLite），不是 MERGE。
        /// <para>
        /// <b>为什么现在才加</b>：Core 层此前<b>从未渲染过 <c>UpsertNode</c></b> ——
        /// <c>UpsertTempDbCancellationTests</c> 的两条用例都走取消路径（在建表前 / 灌数后抛，
        /// 一次 MERGE 都没发）。于是任何「UseTempDB 的事务收尾形态」都测不了。
        /// </para>
        /// <para>
        /// ★ <b>只实现测试会用到的形态</b>：<c>SourceTable != null</c>（staging 通道）与
        /// <c>Rows</c>（多行 VALUES）两种源；赋值里的<b>哨兵列引用</b>
        /// （<c>\u0001upsert_source</c>）渲染成 <c>EXCLUDED.&lt;列名&gt;</c>。
        /// 遇到不认识的值表达式<b>直接抛</b> —— 渲染错比渲染不出更危险
        /// （D346 的教训：哨兵处理错时 SQL 是错的，而用例可能仍然绿）。
        /// </para>
        /// </summary>
        private void RenderUpsert(UpsertNode node)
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

            _sql.Append(") ");

            if (node.SourceTable != null)
            {
                // staging 通道：INSERT INTO t (…) SELECT 源列 FROM staging
                _sql.Append("SELECT ");
                for (int i = 0; i < node.Columns.Count; i++)
                {
                    if (i > 0)
                    {
                        _sql.Append(", ");
                    }

                    string sourceName = node.SourceColumnNames != null && node.SourceColumnNames[i] != null
                        ? node.SourceColumnNames[i]
                        : node.Columns[i].ColumnName;

                    _sql.Append(_dialect.QuoteIdentifier(sourceName));
                }

                _sql.Append(" FROM ");
                RenderTableSource(node.SourceTable);
            }
            else
            {
                // 多行 VALUES：每行一组，与 Columns 按位置对齐。
                _sql.Append("VALUES ");
                for (int r = 0; r < node.Rows.Count; r++)
                {
                    if (r > 0)
                    {
                        _sql.Append(", ");
                    }

                    _sql.Append("(");
                    IList<SqlNodeBase> row = node.Rows[r];
                    for (int c = 0; c < row.Count; c++)
                    {
                        if (c > 0)
                        {
                            _sql.Append(", ");
                        }

                        RenderExpression(row[c], PrecedenceLowest);
                    }

                    _sql.Append(")");
                }

                _sql.Append(" ");
            }

            _sql.Append("ON CONFLICT (");
            for (int i = 0; i < node.ConflictKeys.Count; i++)
            {
                if (i > 0)
                {
                    _sql.Append(", ");
                }

                _sql.Append(_dialect.QuoteIdentifier(node.ConflictKeys[i].ColumnName));
            }

            _sql.Append(") ");

            if (node.DoNothing)
            {
                _sql.Append("DO NOTHING");
                return;
            }

            _sql.Append("DO UPDATE SET ");
            for (int i = 0; i < node.UpdateAssignments.Count; i++)
            {
                if (i > 0)
                {
                    _sql.Append(", ");
                }

                SetAssignment assignment = node.UpdateAssignments[i];
                _sql.Append(_dialect.QuoteIdentifier(assignment.Column.ColumnName));
                _sql.Append(" = ");
                RenderUpsertAssignmentValue(assignment.Value);
            }
        }

        /// <summary>
        /// UPSERT 赋值右侧：哨兵列引用换成 <c>EXCLUDED.&lt;列名&gt;</c>；其他表达式按常规渲染。
        /// </summary>
        private void RenderUpsertAssignmentValue(SqlNodeBase value)
        {
            ColumnNode column = value as ColumnNode;

            if (column != null
                && string.Equals(column.Alias, UpsertNode.SourceColumnAlias, StringComparison.Ordinal))
            {
                _sql.Append("EXCLUDED.");
                _sql.Append(_dialect.QuoteIdentifier(column.ColumnName));
                return;
            }

            if (column != null
                && string.Equals(column.Alias, UpsertNode.TargetColumnAlias, StringComparison.Ordinal))
            {
                // 目标旧值：与「新值覆盖」的形态不冲突，但测试用不到 —— 显式抛，不糊弄。
                throw UnsupportedNode(column, "UPSERT 赋值里的目标旧值哨兵");
            }

            RenderExpression(value, PrecedenceLowest);
        }

        private void RenderUpdate(UpdateNode node)
        {
            // 语句级 WITH（V22）在语句首；多表 UPDATE 亦然。
            if (node.With.Count > 0)
            {
                RenderWithClause(node.With);
            }

            if (node.From != null)
            {
                RenderMultiTableUpdate(node);
                return;
            }

            // 单表 + 带别名：本替身取 SQL Server 形态 —— 目标位不认 `UPDATE t AS a`，
            // 只能写别名，真实表引用交给紧随其后的 FROM 段。
            // **V29 起已可达**（表位目标：db.Update<T>(db["t"]) / db.Update<T>(ctes["X", "c"])），
            // 不再是防御性分支；保留它同时兼作与真渲染器逐字节同形的保证。
            if (!string.IsNullOrEmpty(node.Target.Alias))
            {
                _sql.Append("UPDATE ").Append(_dialect.QuoteIdentifier(node.Target.Alias));
                _sql.Append(" SET ");

                RenderSetClause(node);

                RenderOutputClause(node.Output);

                _sql.Append(" FROM ");
                RenderTableSource(node.Target);

                if (node.Where != null)
                {
                    _sql.Append(" WHERE ");
                    RenderExpression(node.Where, PrecedenceLowest);
                }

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

                // 测试方言：SET 目标列带表（别名）限定；无别名时写裸列名。
                if (!string.IsNullOrEmpty(node.Target.Alias))
                {
                    _sql.Append(_dialect.QuoteIdentifier(node.Target.Alias)).Append('.');
                }

                _sql.Append(_dialect.QuoteIdentifier(assignment.Column.ColumnName));
                _sql.Append(" = ");
                RenderExpression(assignment.Value, PrecedenceLowest);
            }
        }

        /// <summary>
        /// 渲染多表 UPDATE（主计划 §5.2.2）。
        /// <para>
        /// 测试方言取 SQL Server 形态：
        /// <c>UPDATE o SET o.col = … FROM o [JOIN d ON … | , d] WHERE …</c>
        /// —— 目标位只写别名，真实表引用在 FROM 段（JOIN 树或逗号列表）。
        /// 本类只是测试替身，不参与各家真实形态的演进，但<b>骨架必须与真 SQL 同形</b>：
        /// 替身若复刻一条非法形状，金样就只是把渲染器的输出抄了一遍。
        /// </para>
        /// </summary>
        private void RenderMultiTableUpdate(UpdateNode node)
        {
            // 形态判定在 Core，与 provider 共用同一份规则；P66 起目标表可以是链上任意一张表。
            MultiTableShape shape = MultiTableShapeClassifier.Classify(node.From, node.Where, _dialect.Name);

            _sql.Append("UPDATE ");
            RenderDmlTargetName(node.Target);
            _sql.Append(" SET ");
            RenderSetClause(node);
            RenderOutputClause(node.Output);
            _sql.Append(" FROM ");
            RenderDmlFrom(node.From, shape);

            if (node.Where != null)
            {
                _sql.Append(" WHERE ");
                RenderExpression(node.Where, PrecedenceLowest);
            }
        }

        /// <summary>多表 DML 的目标位：有别名只写别名，无别名写裸表名。</summary>
        private void RenderDmlTargetName(FromNode target)
        {
            if (!string.IsNullOrEmpty(target.Alias))
            {
                _sql.Append(_dialect.QuoteIdentifier(target.Alias));
                return;
            }

            RenderTableSource(target);
        }

        /// <summary>
        /// 多表 DML 的 FROM 段：JOIN 形态接 JOIN 树，逗号形态出「链根, 表池其余表」。
        /// <para>
        /// P66：首项恒为链根（FROM 节点自己）—— 与五家 provider 渲染器同规。
        /// 目标表只决定语句头与 SET 限定，不参与首项选择
        /// （否则目标非链根时会渲染出别名重复的非法 SQL，P58 探针 T4 实测）。
        /// </para>
        /// </summary>
        private void RenderDmlFrom(FromNode from, MultiTableShape shape)
        {
            RenderTableSource(from);

            if (shape != MultiTableShape.CommaForm)
            {
                RenderJoins(from);
                return;
            }

            IList<FromTableRef> pool = from.DeclaredTables;
            for (int i = 0; i < pool.Count; i++)
            {
                if (!MultiTableShapeClassifier.ShouldRenderAsCommaTable(pool[i], from.Alias))
                {
                    continue;
                }

                _sql.Append(", ");
                RenderPoolTableSource(pool[i]);
            }
        }

        private void RenderDelete(DeleteNode node)
        {
            // 语句级 WITH（V22）在语句首；多表 DELETE 亦然。
            if (node.With.Count > 0)
            {
                RenderWithClause(node.With);
            }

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
        }

        /// <summary>
        /// 渲染多表 DELETE（主计划 §5.3.2）。
        /// <para>
        /// 测试方言取 SQL Server 形态：<c>DELETE o FROM o [JOIN d ON … | , d] WHERE …</c>
        /// —— DELETE 后写目标别名，FROM 段再写一次目标表并接 JOIN 树（或逗号列表），ON 原样保留。
        /// <c>OUTPUT</c> 在目标位之后、第二段 FROM 之前。
        /// 本类只是测试替身，不参与各家真实形态的演进。
        /// </para>
        /// </summary>
        private void RenderMultiTableDelete(DeleteNode node)
        {
            MultiTableShape shape = MultiTableShapeClassifier.Classify(node.From, node.Where, _dialect.Name);

            if (!string.IsNullOrEmpty(node.Target.Alias))
            {
                _sql.Append("DELETE ").Append(_dialect.QuoteIdentifier(node.Target.Alias));
            }
            else
            {
                _sql.Append("DELETE");
            }

            RenderOutputClause(node.Output);

            _sql.Append(" FROM ");
            RenderDmlFrom(node.From, shape);

            if (node.Where != null)
            {
                _sql.Append(" WHERE ");
                RenderExpression(node.Where, PrecedenceLowest);
            }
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
        /// 渲染 OUTPUT/RETURNING 子句（若投影列非空）。
        /// </summary>
        private void RenderOutputClause(IList<OutputColumn> output)
        {
            if (output == null || output.Count == 0)
            {
                return;
            }

            IOutputDialect outputDialect = _dialect as IOutputDialect;
            if (outputDialect == null)
            {
                throw new NotSupportedException(
                    "当前方言 " + _dialect.Name + " 不支持 OUTPUT/RETURNING。",
                    "OUTPUT",
                    _dialect.Name,
                    null);
            }

            // 方言返回的子句可能带前后空格，这里归一化：恰好一个前导空格，尾随空格由调用方处理。
            string clause = outputDialect.RenderOutputClause(output).Trim();
            _sql.Append(' ').Append(clause);
        }

        /// <summary>
        /// 渲染集合运算（UNION / UNION ALL / INTERSECT / EXCEPT）。
        /// 左右操作数是否需要括号由 <see cref="SetOperationParenthesisRules"/> 判定（V44）。
        /// </summary>
        private void RenderSetOperation(SetOperationNode node)
        {
            // ★ V86：WITH 只在 compound 头部输出一次，操作数自己的被抑制 ——
            //   否则两侧各带同一份定义时会产生中缀 `… UNION WITH …`（语法非法）。
            if (node.With.Count > 0 && !_suppressOperandWith && !_insideCteBody)
            {
                RenderWithClause(node.With);
            }

            bool previousSuppress = _suppressOperandWith;
            _suppressOperandWith = true;
            try
            {
                RenderSetOperand(node.Left, node.Operation, true);

                string keyword = GetSetOperationKeyword(node.Operation);

                // 集合运算：跟统一阈值走——超长才把关键字换到新行，上下都是完整 SQL 语句。
                _sql.Append(' ').Append(keyword).Append(' ');

                RenderSetOperand(node.Right, node.Operation, false);

                // ★ V84：compound 结尾的 ORDER BY / 分页直接挂在语句上（不再包 SELECT * FROM (…) "sq"）。
                RenderSetOperationTail(node);
            }
            finally
            {
                _suppressOperandWith = previousSuppress;
            }
        }

        /// <summary>
        /// 渲染集合运算 compound 的结尾排序与分页（V84）。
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

            RenderStatement(operand);

            if (needParentheses)
            {
                _sql.Append(')');
            }
        }

        /// <summary>
        /// 判断集合运算的操作数是否需要括号（V44：委托给方言感知的公共判据）。
        /// </summary>
        private bool NeedsSetOperandParentheses(SqlNodeBase operand, SetOperation parentOperation, bool isLeft)
        {
            SetOperationNode nested = operand as SetOperationNode;
            if (nested == null)
            {
                return false;
            }

            return SetOperationParenthesisRules.NeedParentheses(
                nested.Operation,
                parentOperation,
                isLeft,
                SetOperationParenthesisRules.ResolveModel(_dialect));
        }

        private string GetSetOperationKeyword(SetOperation operation)
        {
            switch (operation)
            {
                case SetOperation.Union: return "UNION";
                case SetOperation.UnionAll: return "UNION ALL";
                case SetOperation.Intersect: return "INTERSECT";
                case SetOperation.Except:
                    // 测试方言用 EXCEPT；Oracle 用 MINUS（主计划 §4.6.4），由它自己的渲染器决定。
                    return "EXCEPT";
                default:
                    throw new System.InvalidOperationException("未识别的集合运算符 " + operation + "。");
            }
        }

        /// <summary>
        /// 渲染 WITH 子句（主计划 §4.7）。
        /// <para>
        /// 测试方言<b>要求</b>显式写 RECURSIVE（与 PG / MySQL / SQLite 一致）：
        /// 列表里任一 CTE 递归，整列表前就加 <c>WITH RECURSIVE</c>。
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
        /// 断言 INSERT 的 SELECT 源上没有残留 WITH（V22 兜底）。
        /// <para>
        /// 与五家 provider 渲染器逐字节同形的守卫：源上的 WITH 必须已被 hoisting 提升进
        /// <see cref="InsertNode.With"/> 并清空；否则内联渲染会产出
        /// <c>INSERT INTO t (cols) WITH … SELECT …</c>，而 INSERT 列清单与 SELECT 之间
        /// <b>没有</b>合法的 WITH 位置。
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
            if (node.From == null)
            {
                // AllowNoFrom：存在性探测（Any → EXISTS）的最外层本就没有数据源。
                // 替身渲染器不模拟 Oracle 的 dual —— 它在这里代表「通用方言」。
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
            // 判定在 Core（MultiTableShapeClassifier），五家 provider 渲染器与本替身共用；
            // 这里只消费结果。多表 DML 不经过本方法，各自在渲染方法里就地判定。
            // ⚠ 形态判定必须是**局部变量**，不得存进实例字段：
            // 紧随其下的 RenderWithClause 会重入本方法（WITH → CTE 定义体 → RenderSelect），
            // 实例字段被内层覆盖后，外层 RenderFromByShape 读到的是陈旧值 ——
            // 外层单表 + 内层逗号形态会直接 NRE（外层 DeclaredTables == null），
            // 外层逗号 + 内层单表会静默少渲染表池成员。与 DML 侧写法保持一致。
            MultiTableShape shape = MultiTableShapeClassifier.Classify(node.From, node.Where, _dialect.Name);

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
                    // 本测试渲染器模仿"原生支持 NULLS FIRST|LAST"的通用方言；
                    // CASE WHEN 改写路径由 SQL Server / MySQL 的跨方言金样覆盖（Q32）。
                    OrderByNullsWriter.Write(_sql, item, true,
                        expression => RenderExpression(expression, PrecedenceLowest));
                }
            }

            RenderForUpdate(node);

            RenderPagination(node);
        }

        /// <summary>
        /// 美化模式下渲染 SELECT 列块：先各自渲染到临时缓冲量宽，再按 A2（跨行最宽项）对齐输出。
        /// <para>
        /// 之所以"先量后写"：对齐要求知道<b>整块</b>的最宽项，而渲染是流式的。
        /// 做法是把每列渲染到独立子缓冲拿到纯文本，再一次性排版，因此不需要二次遍历 AST。
        /// </para>
        /// </summary>
        private void RenderSelectItemsPretty(IList<SelectItem> items)
        {
            List<string> texts = new List<string>(items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                SelectItem item = items[i];
                texts.Add(RenderToTextOf(delegate { RenderSelectItem(item); }));
            }

            EmitColumnBlock(texts, "SELECT ");
        }

        /// <summary>
        /// 按 A2 对齐输出一个列块（供 SELECT 列表、INSERT 列名、CTE 列名复用）。
        /// </summary>
        /// <param name="texts">各项已渲染文本。</param>
        /// <param name="leading">行首关键字（仅第一行写；后续行靠缩进对齐）。</param>
        private void EmitColumnBlock(IList<string> texts, string leading)
        {
            if (texts == null || texts.Count == 0)
            {
                return;
            }

            // V68 方案 B：列块排版（换行/对齐）已由 SqlPostProcessor 的重排版引擎统一接管，
            // 渲染器只负责按逗号分隔直写单行，不再做任何分行/对齐。
            for (int i = 0; i < texts.Count; i++)
            {
                if (i > 0)
                {
                    _sql.Append(", ");
                }

                _sql.Append(texts[i]);
            }
        }


        /// <summary>
        /// 把一次渲染动作的结果取成纯文本（用独立子缓冲，避免污染主缓冲）。
        /// <para>
        /// 与 <see cref="RenderToText"/> 的区别：本方法接受"动作委托"而非节点，
        /// 因此可以给任意渲染片段（如一个 SelectItem）单独开子缓冲量宽。
        /// 参数照旧并入主参数集合，保证参数编号连续。
        /// </para>
        /// </summary>
        /// <param name="render">实际渲染动作（内部写的是子缓冲）。</param>
        private string RenderToTextOf(Action render)
        {
            SqlWriter sub = new SqlWriter(null);
            SqlWriter saved = _sql;
            List<ParameterSpec> savedParams = _parameters;
            List<ParameterSpec> subParams = new List<ParameterSpec>();

            _sql = sub;
            _parameters = subParams;

            try
            {
                render();

                for (int i = 0; i < subParams.Count; i++)
                {
                    savedParams.Add(subParams[i]);
                }

                return sub.ToString();
            }
            finally
            {
                _sql = saved;
                _parameters = savedParams;
            }
        }

        /// <summary>
        /// 渲染语句级 <c>FOR UPDATE</c> 子句（主计划 §4.15）。
        /// 仅 PG/MySQL/Oracle 用（SQL Server 走表级提示；SQLite 不实现本协议 ⇒ 不渲染）。
        /// </summary>
        private void RenderForUpdate(SelectNode node)
        {
            if (node.ForUpdateTargets.Count == 0)
            {
                return;
            }

            ILockDialect lockDialect = _dialect as ILockDialect;
            if (lockDialect == null)
            {
                // ★ V50B §4：不实现 ILockDialect 的方言 = 不支持锁 ⇒ 一律**不渲染**（不抛）。
                //   省略方向恒为「锁得更紧或不变」（SQLite 写事务锁整库、其余走 MVCC），故安全。
                return;
            }

            // ★ V52 A2：整条语句**一次**调用 —— 多目标由方言内部 join 成一条子句。
            //   此前是"逐别名各调一次、每次返回完整子句"，两个别名就产出
            //   「FOR UPDATE FOR UPDATE」（Oracle 直接 ORA-00933，PG/MySQL 同样非法）。
            // ★ V52 A3：Oracle 的 OF 需要列名，已在构建期解析并随 LockTarget 带入。
            string clause = lockDialect.RenderForUpdateClause(node.LockType, node.ForUpdateTargets);
            _sql.Append(clause);
        }

        private void RenderPagination(SelectNode node)
        {
            RenderPagination(node.Skip, node.Take);
        }

        /// <summary>
        /// 渲染分页子句。承接 <see cref="SelectNode"/> 与
        /// <see cref="SetOperationNode"/> 两个挂载点（V84）。
        /// </summary>
        private void RenderPagination(int? skip, int? take)
        {
            if (take.HasValue && skip.HasValue)
            {
                string clause = _dialect.SelectPagination(skip.Value, take.Value);
                _sql.Append(clause);
                return;
            }

            if (take.HasValue)
            {
                string clause = _dialect.SelectPagination(take.Value);
                _sql.Append(clause);
                return;
            }

            if (skip.HasValue)
            {
                // ⚠️ "只 Skip 不 Take" 的五库形态不统一（PG/SQLite 可裸 OFFSET，MySQL 需 LIMIT 极大值，
                //    SQL Server 需 OFFSET … FETCH 且必须有 ORDER BY）。
                //    形态分歧大且属罕见需求，M1 选择显式失败而非猜一种写法。
                //    ⚠️ 待拍板：是否补第二套分页模板（方言各出一个 "只 Skip" 模板）以支持该形态。
                throw new NotSupportedException(
                    "单用 Skip 而不给 Take 无法在五库上收敛成同一形态，已被显式否决。"
                    + "两条出路：① 补上 Take（Skip + Take 是五库一致的形态）；② 若确需「从第 N 行取到结尾」，"
                    + "走逃生舱（Db）手写该库的分页语句。",
                    "分页",
                    _dialect.Name,
                    null);
            }
        }

        private void RenderSelectItem(SelectItem item)
        {
            RenderExpression(item.Expression, PrecedenceLowest);

            if (string.IsNullOrEmpty(item.Alias))
            {
                return;
            }

            // 同名省略：纯列引用且别名与数据库列名 Ordinal 相等时省略 AS——
            // 结果集列名不变，物化不受影响。表达式列（函数/运算/窗口）与改名场景照常输出 AS。
            ColumnNode column = item.Expression as ColumnNode;
            if (column != null
                && string.Equals(column.ColumnName, item.Alias, StringComparison.Ordinal))
            {
                return;
            }

            _sql.Append(" AS ").Append(_dialect.QuoteIdentifier(item.Alias));
        }

        // ─────────────── 多表形态（要么全 JOIN，要么全逗号）───────────────
        // 判定与错误消息在 Core 的 MultiTableShapeClassifier.Classify：
        // 五家 provider 渲染器与本替身共用同一份，本类不再自带复制体。

        /// <summary>
        /// 按形态渲染 FROM。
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
                // 判据统一在 Core，与 provider 渲染器、DML 侧共用同一份。
                if (!MultiTableShapeClassifier.ShouldRenderAsCommaTable(pool[i], from.Alias))
                {
                    continue;
                }

                _sql.Append(", ");
                RenderPoolTableSource(pool[i]);
            }
        }

        /// <summary>
        /// 把表池成员渲染成 <c>schema.表名 AS 别名</c>，或派生表 <c>(SELECT …) AS 别名</c>。
        /// <para>
        /// 借道 <see cref="RenderTableSource(FromNode)"/> 是为了让<b>引号规则、schema 前缀规则
        /// 单点存在</b>——表池成员与 JOIN 右表在 SQL 里是同一种东西，必须逐字节同形。
        /// 派生表位（<c>DerivedSource != null</c>，由 WithSubQuery/WithApply 填充）改走子查询源渲染。
        /// </para>
        /// </summary>
        private void RenderPoolTableSource(FromTableRef table)
        {
            // CTE 表位（V29）：与 5 家 Provider 逐字同形 —— 借道 RenderTableSource 里既有的
            // CteName 分支。测试渲染器是**另一份实现**，漏掉这里会让「CTE 表位进表池」
            // 直接抛 NullReference（CteName 分支缺失 → 拿 null 当表名）。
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
        /// 渲染横向连接（主计划 §4.11）：<c>CROSS APPLY</c> / <c>OUTER APPLY</c>，无 ON 条件。
        /// <para>
        /// 测试方言取 SQL Server 形态。PG / MySQL 走 LATERAL，Oracle 走 APPLY，SQLite 直接抛 ——
        /// 各由自己的渲染器实现，本类只是测试替身。
        /// </para>
        /// </summary>
        private void RenderApply(JoinNode join)
        {
            bool cross = join.Type == JoinType.CrossApply;

            _sql.Append(cross ? " CROSS APPLY " : " OUTER APPLY ");
            RenderTableSource(join.Target);
        }

        private void RenderTableSource(FromNode node)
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

            if (!string.IsNullOrEmpty(node.Schema))
            {
                _sql.Append(_dialect.QuoteIdentifier(node.Schema)).Append('.');
            }

            _sql.Append(_dialect.QuoteIdentifier(node.TableName));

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

        private static string GetJoinKeyword(JoinType type)
        {
            switch (type)
            {
                case JoinType.Inner: return "INNER JOIN";
                case JoinType.Left: return "LEFT JOIN";
                case JoinType.Right: return "RIGHT JOIN";
                case JoinType.Full: return "FULL JOIN";
                case JoinType.Cross: return "CROSS JOIN";
                default:
                    throw new System.InvalidOperationException("未识别的 JOIN 类型 " + type + "。");
            }
        }

        // ─────────────────────────── 表达式 ───────────────────────────

        private void RenderExpression(SqlNodeBase node, int parentPrecedence)
        {
            if (node == null)
            {
                throw new ArgumentNullException("node");
            }

            // D141/D197：DEFAULT 是语句级关键字（只在 VALUES / SET 的值位合法），原样输出、不加括号。
            if (node is DefaultValueNode)
            {
                _sql.Append("DEFAULT");
                return;
            }

            ColumnNode column = node as ColumnNode;
            if (column != null)
            {
                RenderColumn(column);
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

            BinaryNode binary = node as BinaryNode;
            if (binary != null)
            {
                RenderBinary(binary, parentPrecedence);
                return;
            }

            // D186：(int) / (long) 的向零截断。替身统一出 TRUNC(…)，只服务核心层结构断言；
            // 真实方言的写法（ROUND / TRUNCATE / CAST）在各自 provider 的渲染器里。
            TruncateNode truncate = node as TruncateNode;
            if (truncate != null)
            {
                _sql.Append("TRUNC(");
                RenderExpression(truncate.Operand, PrecedenceLowest);
                _sql.Append(')');
                return;
            }

            // D190：精确字符串相等（替身统一出 `left = right`，方言写法在各自 provider）。
            ExactStringEqualsNode exact = node as ExactStringEqualsNode;
            if (exact != null)
            {
                RenderExpression(exact.Left, PrecedenceComparison);
                _sql.Append(" = ");
                RenderExpression(exact.Right, PrecedenceComparison);
                return;
            }

            UnaryNode unary = node as UnaryNode;
            if (unary != null)
            {
                RenderUnary(unary, parentPrecedence);
                return;
            }

            // D222：分组元素（ROLLUP / CUBE / GROUPING SETS）。替身只做标准形态
            // （Core 只验证「翻译出了什么结构」，方言差异由 Dialect.Tests 与真库覆盖）。
            GroupingElementNode groupingElement = node as GroupingElementNode;
            if (groupingElement != null)
            {
                RenderGroupingElementForTest(groupingElement);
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

        private void RenderExists(ExistsNode node)
        {
            _sql.Append(node.Negated ? "NOT EXISTS (" : "EXISTS (");
            RenderInlineSubQuery(node.SubQuery);
            _sql.Append(')');
        }

        private void RenderInSubquery(InSubqueryNode node)
        {
            RenderExpression(node.Operand, PrecedenceComparison);
            _sql.Append(node.Negated ? " NOT IN (" : " IN (");
            RenderInlineSubQuery(node.SubQuery);
            _sql.Append(')');
        }

        private void RenderScalarSubquery(ScalarSubqueryNode node)
        {
            _sql.Append('(');
            RenderInlineSubQuery(node.SubQuery);
            _sql.Append(')');
        }

        /// <summary>
        /// 渲染子查询体（作为 SELECT 语句内联到表达式中）。子查询的 FROM 可能引用外层别名，
        /// 这里直接复用 <see cref="RenderSelect"/>，参数编号由全局 <c>_nextParamIndex</c> 保证连续。
        /// </summary>
        private void RenderInlineSubQuery(SelectNode subQuery)
        {
            // EXISTS 子查询里 SELECT 1 与 SELECT * 等价且更省（各库优化器都把它当"存在性"看）。
            // 这里直接渲染子查询的既有投影（由翻译器构造为 SELECT 1）。
            RenderSelect(subQuery);
        }

        /// <summary>D222：替身的分组元素渲染（标准形态；MySQL 的后缀写法只在 Dialect.Tests 覆盖）。</summary>
        private void RenderGroupingElementForTest(GroupingElementNode node)
        {
            if (node.Kind == GroupingElementKind.GroupingSets)
            {
                _sql.Append("GROUPING SETS (");
                for (int i = 0; i < node.Sets.Count; i++)
                {
                    if (i > 0)
                    {
                        _sql.Append(", ");
                    }

                    _sql.Append("(");
                    for (int k = 0; k < node.Sets[i].Count; k++)
                    {
                        if (k > 0)
                        {
                            _sql.Append(", ");
                        }

                        RenderExpression(node.Sets[i][k], PrecedenceLowest);
                    }

                    _sql.Append(")");
                }

                _sql.Append(")");
                return;
            }

            bool isRollup = node.Kind == GroupingElementKind.Rollup;
            _sql.Append(isRollup ? "ROLLUP(" : "CUBE(");
            for (int i = 0; i < node.Columns.Count; i++)
            {
                if (i > 0)
                {
                    _sql.Append(", ");
                }

                RenderExpression(node.Columns[i], PrecedenceLowest);
            }

            _sql.Append(")");
        }

        private void RenderFunction(FunctionNode node)
        {
            IFunctionDialect functionDialect = _dialect as IFunctionDialect;
            if (functionDialect == null)
            {
                throw new NotSupportedException(
                    "当前方言 " + _dialect.Name + " 未实现 IFunctionDialect，无法翻译标量函数 "
                    + node.Function + "。这通常是 provider 漏实现自己宣称的能力。",
                    "标量函数",
                    _dialect.Name,
                    null);
            }

            List<string> arguments = new List<string>(node.Arguments.Count);
            for (int i = 0; i < node.Arguments.Count; i++)
            {
                arguments.Add(RenderToText(node.Arguments[i]));
            }

            _sql.Append(functionDialect.RenderFunction(node.Function, arguments, node.MetaArguments));
        }

        private void RenderCase(CaseNode node)
        {
            _sql.Append("CASE");

            // V39 §2：简单式的操作数落在 CASE 与首个 WHEN 之间（CASE col WHEN …）。
            // 搜索式 Operand == null ⇒ 与历史输出逐字节相同。
            if (node.Operand != null)
            {
                _sql.Append(" ");
                RenderExpression(node.Operand, PrecedenceLowest);
            }

            for (int i = 0; i < node.Whens.Count; i++)
            {
                CaseWhen when = node.Whens[i];
                _sql.Append(" WHEN ");
                RenderExpression(when.Condition, PrecedenceLowest);
                _sql.Append(" THEN ");
                RenderExpression(when.Result, PrecedenceLowest);
            }

            if (node.Else != null)
            {
                _sql.Append(" ELSE ");
                RenderExpression(node.Else, PrecedenceLowest);
            }

            _sql.Append(" END");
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

        private void RenderIn(InNode node)
        {
            RenderExpression(node.Operand, PrecedenceComparison);

            _sql.Append(node.Negated ? " NOT IN (" : " IN (");

            for (int i = 0; i < node.Values.Count; i++)
            {
                if (i > 0)
                {
                    _sql.Append(", ");
                }

                RenderExpression(node.Values[i], PrecedenceLowest);
            }

            _sql.Append(')');
        }

        private void RenderBetween(BetweenNode node)
        {
            RenderExpression(node.Operand, PrecedenceComparison);

            _sql.Append(node.Negated ? " NOT BETWEEN " : " BETWEEN ");
            RenderExpression(node.Low, PrecedenceAdditive);
            _sql.Append(" AND ");
            RenderExpression(node.High, PrecedenceAdditive);
        }

        private void RenderLike(LikeNode node)
        {
            RenderExpression(node.Operand, PrecedenceComparison);

            _sql.Append(node.Negated ? " NOT LIKE " : " LIKE ");
            RenderExpression(node.Pattern, PrecedenceComparison);

            _sql.Append(_dialect.LikeEscapeClause(node.EscapeChar));
        }

        private void RenderAggregate(AggregateNode node)
        {
            _sql.Append(GetAggregateName(node.Kind));
            _sql.Append('(');

            if (node.IsDistinct)
            {
                _sql.Append("DISTINCT ");
            }

            if (node.Argument == null)
            {
                // COUNT(*) 无参数形态。
                _sql.Append('*');
            }
            else
            {
                RenderExpression(node.Argument, PrecedenceLowest);
            }

            _sql.Append(')');
        }

        /// <summary>
        /// 渲染字符串聚合（V63）：本替身取 <c>STRING_AGG(x, s) [WITHIN GROUP (ORDER BY k)]</c> 形态
        /// （SQL Server / Oracle 一族；PG 的"参数列表内 ORDER BY"与 MySQL 的"SEPARATOR 之前"由各自
        /// provider 的跨方言金样覆盖）。本替身不消费能力位 ⇒ 排序段一律输出。
        /// </summary>
        private void RenderStringAgg(StringAggNode node)
        {
            _sql.Append("STRING_AGG(");
            RenderExpression(node.Argument, PrecedenceLowest);
            _sql.Append(", ");
            _sql.Append('\'').Append(node.Separator).Append('\'');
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

                    OrderByItem item = node.SortKeys[i];
                    OrderByNullsWriter.Write(_sql, item, true,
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
            // 测试方言支持窗口函数，无需能力门控。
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
                    // OVER(ORDER BY …) 同样走共享写手（原生形态）。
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

        /// <summary>
        /// 渲染 frame 子句：<c>ROWS BETWEEN start AND end</c>（或单边界 <c>ROWS start</c>）。
        /// 只覆盖 ROWS（§4.8.4，RANGE/GROUPS 不做）。
        /// </summary>
        private void RenderWindowFrame(WindowFrameSpec frame)
        {
            _sql.Append("ROWS ");

            if (frame.End == null)
            {
                // 单边界：ROWS <start>。
                RenderWindowFrameBound(frame.Start);
                return;
            }

            _sql.Append("BETWEEN ");
            RenderWindowFrameBound(frame.Start);
            _sql.Append(" AND ");
            RenderWindowFrameBound(frame.End);
        }

        private void RenderWindowFrameBound(WindowFrameBound bound)
        {
            switch (bound.Kind)
            {
                case WindowFrameBoundKind.UnboundedPreceding:
                    _sql.Append("UNBOUNDED PRECEDING");
                    return;

                case WindowFrameBoundKind.UnboundedFollowing:
                    _sql.Append("UNBOUNDED FOLLOWING");
                    return;

                case WindowFrameBoundKind.CurrentRow:
                    _sql.Append("CURRENT ROW");
                    return;

                case WindowFrameBoundKind.Preceding:
                    _sql.Append(bound.Offset.Value.ToString(CultureInfo.InvariantCulture)).Append(" PRECEDING");
                    return;

                case WindowFrameBoundKind.Following:
                    _sql.Append(bound.Offset.Value.ToString(CultureInfo.InvariantCulture)).Append(" FOLLOWING");
                    return;

                default:
                    throw new System.InvalidOperationException("未识别的 frame 边界 " + bound.Kind + "。");
            }
        }

        private static string GetWindowFunctionName(WindowFunctionKind kind)
        {
            switch (kind)
            {
                case WindowFunctionKind.RowNumber: return "ROW_NUMBER";
                case WindowFunctionKind.Rank: return "RANK";
                case WindowFunctionKind.DenseRank: return "DENSE_RANK";
                case WindowFunctionKind.Ntile: return "NTILE";
                case WindowFunctionKind.Sum: return "SUM";
                case WindowFunctionKind.Average: return "AVG";
                case WindowFunctionKind.Count: return "COUNT";
                case WindowFunctionKind.Min: return "MIN";
                case WindowFunctionKind.Max: return "MAX";
                case WindowFunctionKind.Lag: return "LAG";
                case WindowFunctionKind.Lead: return "LEAD";
                case WindowFunctionKind.FirstValue: return "FIRST_VALUE";
                case WindowFunctionKind.LastValue: return "LAST_VALUE";
                case WindowFunctionKind.NthValue: return "NTH_VALUE";
                case WindowFunctionKind.PercentRank: return "PERCENT_RANK";
                case WindowFunctionKind.CumeDist: return "CUME_DIST";
                default:
                    throw new System.InvalidOperationException("未识别的窗口函数 " + kind + "。");
            }
        }

        /// <summary>
        /// 把节点渲染为纯文本片段（不写入主输出），供函数参数等"子片段"场景复用。
        /// </summary>
        private string RenderToText(SqlNodeBase node)
        {
            // 用一个独立的 SqlWriter + 参数列表渲染子片段，
            // 渲染完后把子片段里产生的参数并入主参数集合（函数实参里的 ParamNode 一样要绑定）。
            //
            // ⚠️ 子片段必须压平在单行：COUNT(*)、ROW_NUMBER() OVER(...) 这类函数实参
            //    若内部换行会把括号结构拆碎、无法阅读。故进子缓冲前强制单行模式（EnterSingleLine），
            //    出来再恢复——这是美化功能下唯一需要跨缓冲区传递的状态。
            SqlWriter subSql = new SqlWriter(_format);
            List<ParameterSpec> subParams = new List<ParameterSpec>();

            SqlWriter savedSql = _sql;
            List<ParameterSpec> savedParams = _parameters;

            _sql = subSql;
            _parameters = subParams;

            try
            {
                RenderExpression(node, PrecedenceLowest);

                for (int i = 0; i < subParams.Count; i++)
                {
                    savedParams.Add(subParams[i]);
                }

                return subSql.ToString();
            }
            finally
            {
                _sql = savedSql;
                _parameters = savedParams;
            }
        }

        private static string GetAggregateName(AggregateKind kind)
        {
            switch (kind)
            {
                case AggregateKind.Count: return "COUNT";
                case AggregateKind.Sum: return "SUM";
                case AggregateKind.Average: return "AVG";
                case AggregateKind.Min: return "MIN";
                case AggregateKind.Max: return "MAX";
                default:
                    throw new System.InvalidOperationException("未识别的聚合函数 " + kind + "。");
            }
        }

        private void RenderColumn(ColumnNode node)
        {
            if (!string.IsNullOrEmpty(node.Alias))
            {
                _sql.Append(_dialect.QuoteIdentifier(node.Alias)).Append('.');
            }

            _sql.Append(_dialect.QuoteIdentifier(node.ColumnName));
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

        private void RenderLiteral(LiteralNode node)
        {
            if (node.Value == null)
            {
                throw new NotSupportedException(
                    "LiteralNode 不接受 null —— 它只承载**语法位置**的字面量（LIMIT / TOP 的行数等）。"
                    + "SQL 的 NULL 值请用参数表达：查询参数、Sql.Param 的值、闭包变量都会被参数化；"
                    + "确实要在 SQL 文本里写字面 NULL 时，用 Sql.Raw<T>(\"NULL\") 拼进去。",
                    "字面量",
                    _dialect.Name,
                    null);
            }

            Type type = node.Value.GetType();

            // 只支持数字：字面量仅用于语法位置（LIMIT/TOP 的行数等）。
            // 布尔没有跨库统一写法（SQL Server 1/0、PG true/false），故不受理。
            if (type == typeof(int)
                || type == typeof(long)
                || type == typeof(short)
                || type == typeof(byte))
            {
                _sql.Append(Convert.ToString(node.Value, CultureInfo.InvariantCulture));
                return;
            }

            if (type == typeof(decimal) || type == typeof(double) || type == typeof(float))
            {
                // 必须走不变文化：否则受 locale 影响会把 1.5 写成 1,5。
                _sql.Append(Convert.ToString(node.Value, CultureInfo.InvariantCulture));
                return;
            }

            throw new NotSupportedException(
                "字面量不支持类型 " + type.Name + "（只受理数字）。"
                + "两条出路：① 若这是「值位置」，改用参数化（ParamNode）——值位置一律参数化是铁律；"
                + "② 若确需该形态的语法字面量，请提出补充需求。",
                "字面量",
                _dialect.Name,
                null);
        }

        private void RenderBinary(BinaryNode node, int parentPrecedence)
        {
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
            RenderExpression(node.Right, RightOperandPrecedence(node.Operator, precedence));

            if (needParentheses)
            {
                _sql.Append(')');
            }
        }

        /// <summary>
        /// 最小括号化渲染（美化/去括号开关开启时走这条路）。
        /// <para>
        /// 规则（对应需求 S7 与三次追问的定案）：
        /// ① <b>AND 不背包</b>：AND 作为父节点时，AND 子节点直接平铺，
        ///    输出 <c>列1 = 值1 AND 列2 = 值2 AND 列3 = 值3</c>；
        /// ② <b>OR 侧判</b>：OR 的某一侧若顶层是 AND，则该侧加括号
        ///    （<c>列1 = 值1 OR (列2 = 值2 AND 列3 = 值3)</c>），单条件不加括号
        ///    （<c>列1 = 值1 OR 列2 = 值2</c>）；
        /// ③ 其余仍按优先级判背包，与历史行为一致，保证 <c>(a OR b) AND c</c> 不被误删。
        /// </para>
        /// </summary>
        private void RenderBinaryMinimal(BinaryNode node, int precedence, int parentPrecedence)
        {
            bool needParentheses = precedence < parentPrecedence;

            if (needParentheses)
            {
                _sql.Append('(');
            }

            if (node.Operator == BinaryOperator.Or)
            {
                // OR 两侧各自判断是否要因"顶层是 AND"而加括号。
                RenderOrOperand(node.Left);
                _sql.Append(" OR ");
                RenderOrOperand(node.Right);
            }
            else if (node.Operator == BinaryOperator.And)
            {
                // AND 平铺：子节点若是 AND，传 PrecedenceAnd 也不会背包（同级不背包），
                // 天然得到 `a AND b AND c` 的平铺形态。
                RenderExpression(node.Left, precedence);
                _sql.Append(" AND ");
                RenderExpression(node.Right, precedence);
            }
            else
            {
                RenderExpression(node.Left, precedence);
                _sql.Append(' ').Append(GetOperatorText(node.Operator)).Append(' ');
                RenderExpression(node.Right, RightOperandPrecedence(node.Operator, precedence));
            }

            if (needParentheses)
            {
                _sql.Append(')');
            }
        }

        /// <summary>
        /// 渲染 OR 的一侧：顶层是 AND 组合则加括号，单条件/原子则不加。
        /// <para>
        /// 判据是"顶层运算符是不是 AND"，与节点类型无关，因此<b>不需要给 SqlNode 加优先级字段</b>，
        /// 也不改动任何 SqlNode 定义。
        /// </para>
        /// </summary>
        private void RenderOrOperand(SqlNodeBase operand)
        {
            if (IsTopLevelAnd(operand))
            {
                _sql.Append('(');
                RenderExpression(operand, PrecedenceLowest);
                _sql.Append(')');
                return;
            }

            RenderExpression(operand, PrecedenceOr);
        }

        /// <summary>
        /// 判断节点的顶层运算符是否为 AND（即"多个条件的 AND 组合"）。
        /// </summary>
        private static bool IsTopLevelAnd(SqlNodeBase node)
        {
            BinaryNode binary = node as BinaryNode;
            return binary != null && binary.Operator == BinaryOperator.And;
        }

        /// <summary>
        /// 右操作数渲染时传的「父优先级」（结合性修正，D185）。
        /// <para>
        /// 与 <c>RendererBase.RightOperandPrecedence</c> 同口径：可结合的 <c>+</c> / <c>AND</c> / <c>OR</c>
        /// 保持原级（平铺），其余运算符抬一级 —— 同级右操作数必须背包，
        /// 否则 <c>a - (b + c)</c> 会渲染成 <c>a - b + c</c>（值 8 而非 2）。
        /// 本替身不继承 <c>RendererBase</c>（它活在测试程序集里），故复制同一判据。
        /// </para>
        /// </summary>
        private static int RightOperandPrecedence(BinaryOperator op, int precedence)
        {
            switch (op)
            {
                case BinaryOperator.Add:
                case BinaryOperator.And:
                case BinaryOperator.Or:
                    return precedence;

                default:
                    return precedence + 1;
            }
        }

        private void RenderUnary(UnaryNode node, int parentPrecedence)
        {
            switch (node.Operator)
            {
                case UnaryOperator.Not:
                    _sql.Append("NOT ");
                    // NOT 的操作数若是一元/二元表达式，显式加括号（NOT (a AND b)、NOT (a > b)），
                    // 避免「NOT a > b」这类可读性差、且不同库可能解析歧义的输出。
                    // 简单列引用/字面量（原子）不加括号：NOT "col"。
                    //
                    // 去括号开关开启时收紧为"只有组合条件才加括号"：
                    //   NOT 列            → NOT "col"（原子）
                    //   NOT 列 = 值        → NOT "col" = @p0（单条件，不加括号）
                    //   NOT (a AND b)     → NOT ("a" = @p0 AND "b" = @p1)（多条件，加括号）
                    if (NeedsNotParentheses(node.Operand))
                    {
                        _sql.Append('(');
                        RenderExpression(node.Operand, PrecedenceLowest);
                        _sql.Append(')');
                    }
                    else
                    {
                        RenderExpression(node.Operand, PrecedenceLowest);
                    }

                    return;

                case UnaryOperator.Negate:
                    _sql.Append('-');
                    RenderExpression(node.Operand, PrecedenceAtom);
                    return;

                case UnaryOperator.IsNull:
                    RenderExpression(node.Operand, PrecedenceAtom);
                    _sql.Append(" IS NULL");
                    return;

                case UnaryOperator.IsNotNull:
                    RenderExpression(node.Operand, PrecedenceAtom);
                    _sql.Append(" IS NOT NULL");
                    return;

                default:
                    throw new NotSupportedException(
                        "渲染器不认识一元运算符 " + node.Operator + "。",
                        "一元运算",
                        _dialect.Name,
                        null);
            }
        }

        // ─────────────────────────── 运算符表 ───────────────────────────

        /// <summary>
        /// NOT 的操作数是否需要括号。
        /// <para>
        /// 开关关闭时（机械形态）：一元/二元表达式一律加括号。
        /// 开关开启时（可读性形态）：<b>只有组合条件（AND/OR 或嵌套 NOT）才加括号</b>，
        /// 原子（列/字面量/参数）与<b>单条件比较</b>都不加 —— 后者对应需求定案
        /// 「NOT 原子不加括号」，输出 <c>NOT "col" = @p0</c> 而非 <c>NOT ("col" = @p0)</c>，
        /// 语义完全等价（NOT 的优先级低于比较运算符，五库一致）。
        /// </para>
        /// </summary>
        private bool NeedsNotParentheses(SqlNodeBase operand)
        {
            if (operand is UnaryNode)
            {
                return true;
            }

            BinaryNode binary = operand as BinaryNode;
            if (binary == null)
            {
                return false;
            }

            if (ShouldUseReadableParentheses)
            {
                // 只有 AND/OR 组合才需要括号；单条件比较不加。
                return binary.Operator == BinaryOperator.And || binary.Operator == BinaryOperator.Or;
            }

            return true;
        }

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

                // D189：按位运算低于比较级（`(a & b) == c` 要背包），`|` 再低于 `&`。
                case BinaryOperator.BitwiseOr:
                    return PrecedenceOr;

                case BinaryOperator.BitwiseAnd:
                    return PrecedenceAnd;

                default:
                    return PrecedenceComparison;
            }
        }

        private string GetOperatorText(BinaryOperator op)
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

        private NotSupportedException UnsupportedNode(SqlNodeBase node, string family)
        {
            return new NotSupportedException(
                "渲染器不认识" + family + "节点类型 " + node.GetType().FullName + "。"
                + "这通常意味着新增了 SqlNode 却没有在渲染器里补对应渲染分支。",
                "SqlNode 渲染",
                _dialect.Name,
                null);
        }
    }
}
