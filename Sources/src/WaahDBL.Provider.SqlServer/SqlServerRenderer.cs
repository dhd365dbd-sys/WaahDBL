using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using WaahDBL.Dialect;
using WaahDBL.SqlNode;

namespace WaahDBL.Providers.SqlServer
{
    /// <summary>
    /// SQL Server 语句渲染器：吃 <see cref="SqlNodeBase"/> 树，出 SQL Server 形态的 SQL 文本。
    /// <para>
    /// <b>SQL 语句怎么拼、词序怎么排，由本类自己决定</b>——
    /// Core 只通过 <see cref="IQueryRenderer"/> 调用它，不关心里面如何拼装。
    /// </para>
    /// <para>
    /// <b>已去公共化</b>：原先由 <c>_dialect.Switches</c> / <c>_dialect.Capabilities</c>
    /// 驱动的分流已<b>全部就地展开</b>成 SQL Server 的固定写法，本类不再读任何"通用渲染开关"：
    /// <list type="bullet">
    /// <item><c>OUTPUT</c> 排在 <c>VALUES</c> / <c>SELECT</c> 源之前（SQL Server 语法）</item>
    /// <item>多表 UPDATE / DELETE 是 <c>UPDATE o SET … FROM o JOIN d ON …</c> / <c>DELETE o FROM o JOIN d ON …</c></item>
    /// <item>集合运算差集用 <c>EXCEPT</c>（不是 Oracle 的 <c>MINUS</c>）</item>
    /// <item>递归 CTE 不写 <c>RECURSIVE</c> 关键字</item>
    /// <item>横向连接用 <c>CROSS / OUTER APPLY</c>（不是 <c>LATERAL</c>）</item>
    /// <item>多行插入走原生多组 <c>VALUES</c>（不是 Oracle 的 <c>INSERT ALL</c>）</item>
    /// </list>
    /// 其余四家各有自己的渲染器，与本类互不干扰。
    /// </para>
    /// <para>
    /// 不为节点实现 Accept/Visitor：渲染路径唯一，多态分派没有收益；
    /// 漏处理某类节点的风险由显式分派链末端的兜底分支承担（抛出而非静默跳过）。
    /// </para>
    /// </summary>
    internal sealed class SqlServerRenderer : RendererBase, IQueryRenderer
    {
        // 运算符优先级：数字越大结合越紧。仅用于判断子表达式是否需要括号。
        /// <summary>
        /// 前缀式 <c>TOP (n)</c> 的能力出口（V85）；<c>null</c> = 本方言没有前缀形态。
        /// <para>
        /// 取一次存下来而不是每次 <c>as</c>：它只在「<c>SELECT </c> 之后」与「尾部要不要再写分页」
        /// 两处用，而这两处必须<b>用同一个判据</b> —— 一处判「有 TOP」、另一处判「没有」，
        /// 分开各查一次容易在将来改错一边（前者出 TOP、后者又补 OFFSET，同一条 SQL 里两个分页子句）。
        /// </para>
        /// </summary>
        private readonly IPaginationTopDialect _top;

        /// <summary>
        /// 是否正在渲染集合运算的操作数（V86）：为 <c>true</c> 时抑制该操作数自己的 WITH ——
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
        /// <param name="dialect">目标方言（SqlServer）。</param>
        public SqlServerRenderer(IDialect dialect)
            : base(dialect)
        {
            if (dialect == null)
            {
                throw new ArgumentNullException("dialect");
            }
            _top = dialect as IPaginationTopDialect;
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

            // D235：递归深度上限（OPTION (MAXRECURSION n)）—— 必须紧跟语句本体，
            // 且是**整条语句**的最后一段（在 SqlPostProcessor 之前追加，让它一起过格式化/关键字大小写）。
            AppendMaxRecursionOption(node);

            string sqlText = SqlPostProcessor.Apply(_sql.ToString(), _format);

            return new RenderedSql(sqlText, _parameters);
        }

        /// <summary>
        /// 追加 <c>OPTION (MAXRECURSION n)</c>（D235）—— <b>语句级</b>子句，只能出现在最外层语句末尾。
        /// <para>
        /// <b>为什么在渲染器收尾处做，而不是在 CTE 定义处</b>：<c>OPTION</c> 属于整条语句、
        /// 一条语句只允许一个；而「哪个 CTE 要多少」是<b>定义级</b>的信息。两处分离，
        /// 这里是唯一的合流点（<c>CteNode.MaxRecursion</c> 只是意图的载体）。
        /// </para>
        /// <para>
        /// <b>多个 CTE 各设不同值 ⇒ 取最大值</b>：<c>OPTION</c> 只能有一个数字。取最大是
        /// 「最宽松」的方向 —— 放松上限不改变结果正确性，只降低失控递归的保护强度；
        /// 取最小值则会静默截掉别人明确要求的深度（那才是错误）。
        /// </para>
        /// <para>
        /// ★ 只在<b>本方言</b>（<see cref="RecursionDepthLimitForm.StatementHint"/>）存在这条语法；
        /// 其余四家的渲染器<b>没有</b>这段代码 —— 它们在构建期就分完了（无上限 = 无操作，
        /// 仅会话级 = 构建期否决），见 <c>CteBody.WithMaxRecursion</c>。
        /// </para>
        /// </summary>
        /// <param name="node">本次渲染的语句根节点。</param>
        private void AppendMaxRecursionOption(SqlNodeBase node)
        {
            IWithStatement statement = node as IWithStatement;
            if (statement == null || statement.With == null)
            {
                return;
            }

            int? maxRecursion = null;
            for (int i = 0; i < statement.With.Count; i++)
            {
                int? value = statement.With[i].MaxRecursion;
                if (value.HasValue && (!maxRecursion.HasValue || value.Value > maxRecursion.Value))
                {
                    maxRecursion = value;
                }
            }

            if (!maxRecursion.HasValue)
            {
                return;
            }

            if (IsPretty)
            {
                _sql.Append("\n");
            }
            else
            {
                _sql.Append(" ");
            }

            _sql.Append("OPTION (MAXRECURSION ")
                .Append(maxRecursion.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Append(")");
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

        private void RenderInsert(InsertNode node)
        {
            // 语句级 WITH（V22）：SQL Server 与 PG / SQLite 同形 —— WITH 在<b>语句首</b>
            // （`WITH c AS (…) INSERT INTO t (cols) SELECT …`），故必须是本方法的第一个动作、
            // 且必须排在目标表之前。若挪到列清单之后会得到 `INSERT INTO t (cols) WITH …`，
            // 位置非法（MySQL / Oracle 的 INSERT 才是那个形态，由各自的渲染器实现）。
            TryConsumeStatementWith(node);

            // SQL Server 走标准 INSERT INTO：(cols) [OUTPUT …] VALUES (…), (…)。
            // 多行 VALUES 是原生支持的，不需要 Oracle 那种 INSERT ALL … SELECT FROM dual 改写。
            _sql.Append("INSERT INTO ");
            RenderTableSource(node.Target);

            // D141：全默认行 —— 没有列清单，`INSERT INTO t DEFAULT VALUES`。
            // OUTPUT 仍排在它之前（真库实测：`INSERT INTO t OUTPUT inserted.id DEFAULT VALUES` 合法）。
            if (node.DefaultValues)
            {
                RenderOutputClause(node.Output);
                _sql.Append(" DEFAULT VALUES");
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

            RenderOutputClause(node.Output);

            // INSERT INTO SELECT（主计划 §5.1.3）：列已声明，随后是 SELECT 源。
            if (node.SelectSource != null)
            {
                // 兜底（构建层 hoisting 已保证常规路径不触发）：源上残留 WITH 时若照样内联，
                // 生成的是 `INSERT INTO t (cols) WITH … SELECT …` —— 位置非法。
                // 渲染器是最后一道防线：宁可在这里炸，也不把非法 SQL 放出去。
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

        private void RenderUpdate(UpdateNode node)
        {
            // 语句级 WITH（V22）：语句首。必须在任何分支分流之前 —— 多表 UPDATE 也走同一语句首。
            TryConsumeStatementWith(node);

            if (node.From != null)
            {
                RenderMultiTableUpdate(node);
                return;
            }

            // 单表 + 带别名：**V29 起已可达** —— 表位目标（db.Update<T>(db["t"]) /
            // db.Update<T>(ctes["X", "c"])）都以「别名非空」的目标构造（表位 = 名字 + 别名两件套），
            // 而 CTE 作写目标（仅 SQL Server，见 DmlCapabilityGuard）正落在这一支：
            //   WITH [X] AS (…) UPDATE [c] SET [c].[col] = @p1 FROM [X] AS [c]
            // 无别名的那一支留给既有的 db.Update<T>()（表名取自 [Table]、目标位直接写表名）。
            // 为什么必须补 FROM：T-SQL 的目标位<b>不认</b> `UPDATE t AS a` —— 目标位语法是
            // { table_alias | <object> | rowset_function_limited | @table_variable }，
            // 别名只能由 FROM 段定义；写成 `UPDATE dbo.t_order AS o` 会直接报
            // Msg 156 Incorrect syntax near the keyword 'AS'（五家里只有 SQL Server 如此）。
            // 故与多表同形：目标位只写别名，真实表引用交给紧接其后的 FROM 段
            // （官方示例 L：`UPDATE sr SET sr.Name += '…' FROM … AS sr`）。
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

                // SQL Server：SET 目标列恒定带表（别名）限定；无别名时写裸列名。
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
        /// <b>SQL Server 形态</b>：<c>UPDATE o SET o.col = … FROM o [JOIN d ON … | , d] WHERE …</c>
        /// —— 目标位<b>只写别名</b>（无别名时写裸表名），真实表引用写进 FROM 段并接 JOIN 树
        /// （或逗号列表）；JOIN 的 ON 条件<b>原样保留</b>在 FROM 段。
        /// </para>
        /// <para>
        /// ⚠️ 目标位<b>绝不能</b>写成 <c>UPDATE dbo.t_order AS o</c>：T-SQL 的目标位语法是
        /// <c>{ table_alias | &lt;object&gt; | rowset_function_limited | @table_variable }</c>，
        /// 别名只能由 FROM 段定义，把带 <c>AS</c> 的表引用放到目标位会直接报 Msg 156 ——
        /// 五家里只有 SQL Server 有这个限制（PG / MySQL / SQLite 都允许目标位带 <c>AS 别名</c>）。
        /// </para>
        /// <para>
        /// 这与 MySQL（JOIN 在 SET 之前、目标位可带别名）、PG / SQLite
        /// （无 JOIN，关联表进 FROM 逗号列表、ON 平移进 WHERE）是三种彼此不同的语句骨架，
        /// 各由自己的渲染器实现。
        /// </para>
        /// <para>
        /// ⚠️ <c>OUTPUT</c> 的位置是 <c>SET</c> 之后、<c>FROM</c> <b>之前</b>
        /// （T-SQL synopsis：<c>SET … [&lt;OUTPUT Clause&gt;] [FROM …] [WHERE …]</c>）。
        /// </para>
        /// </summary>
        private void RenderMultiTableUpdate(UpdateNode node)
        {
            // 多表时目标表是主表（Target），关联表在 node.From.Joins 或表池里。
            // 形态判定是方言无关的（Core 的单点实现），这里只消费结果。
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

        /// <summary>
        /// 多表 DML 的目标位：有别名只写别名（T-SQL 只认这个），无别名写裸表名。
        /// </summary>
        /// <param name="target">目标表节点。</param>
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
        /// <b>首项恒为链根</b>（FROM 节点自己）—— JOIN 树的左端就是它，逗号形态也以它打头。
        /// 目标表（<c>UpdateNode.Target</c> / <c>DeleteNode.Target</c>，P66 起可以是链上任意一张表）
        /// 只决定语句头与 SET 限定，<b>不</b>参与 FROM 段的首项选择：否则目标表非链根时
        /// 会渲染出「FROM 目标表 JOIN 目标表」这类别名重复的非法 SQL（P58 探针 T4 实测）。
        /// </para>
        /// <para>
        /// 与 <see cref="RenderFromByShape"/> 的差别：DML 的主表源就是 FROM 节点本身，
        /// 且<b>有意</b>不带上 FROM 上的锁提示。
        /// </para>
        /// </summary>
        /// <param name="from">FROM 节点（链根 + JOIN 树 + 表池）。</param>
        /// <param name="shape">已判定的形态。</param>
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
            // 语句级 WITH（V22）：语句首，同样先于分支分流。
            TryConsumeStatementWith(node);

            if (node.From != null)
            {
                RenderMultiTableDelete(node);
                return;
            }

            // ── 单表 DELETE ──
            // T-SQL 的 DELETE <b>不接受</b>目标位带 `AS` 别名：`DELETE FROM t AS o` 是语法错
            // （合法形态是 `DELETE o FROM t AS o`，别名由第二段 FROM 定义）。这与 UPDATE 不同 ——
            // T-SQL 的 UPDATE 目标位同样不认 `AS`，但 UPDATE 走的是 `FROM` 段别名（见 RenderUpdate）。
            // 因此：带别名的单表 DELETE 必须改写为 `DELETE o [OUTPUT] FROM t AS o`；
            // 不带别名则维持 `DELETE FROM t`（五库通用形态）。
            if (!string.IsNullOrEmpty(node.Target.Alias))
            {
                _sql.Append("DELETE ").Append(_dialect.QuoteIdentifier(node.Target.Alias));

                RenderOutputClause(node.Output);

                _sql.Append(" FROM ");
                RenderTableSource(node.Target);
            }
            else
            {
                _sql.Append("DELETE FROM ");
                RenderTableSource(node.Target);

                RenderOutputClause(node.Output);
            }

            if (node.Where != null)
            {
                _sql.Append(" WHERE ");
                RenderExpression(node.Where, PrecedenceLowest);
            }
        }

        /// <summary>
        /// 渲染 UPSERT（V70）为 SQL Server 的 <c>MERGE … WITH (HOLDLOCK)</c> 形态。
        /// <para>
        /// <b>为什么是 MERGE + HOLDLOCK 而不是两段式（UPDATE + @@ROWCOUNT）</b>：两段式在并发下
        /// 会主键冲突（社区公认反模式，Michael J. Swart 经典文章 / Cratis.Arc 的 EF Core 实现均
        /// 收敛到 <c>MERGE … WITH (HOLDLOCK)</c>），<c>HOLDLOCK</c> 保证并发插入同一键的原子性。
        /// </para>
        /// <para>
        /// 形态：<c>MERGE INTO t WITH (HOLDLOCK) AS target USING (VALUES …) AS source (cols)
        /// ON (键) WHEN MATCHED [AND 跳过无变化] THEN UPDATE SET … WHEN NOT MATCHED THEN INSERT …</c>。
        /// <c>existing.X</c> → <c>target.X</c>，<c>incoming.X</c> → <c>source.X</c>。
        /// </para>
        /// </summary>
        private void RenderUpsert(UpsertNode node)
        {
            const string targetAlias = "target";
            const string sourceAlias = "source";

            _sql.Append("MERGE INTO ");
            RenderTableSource(node.Target);
            _sql.Append(" WITH (HOLDLOCK) AS ").Append(_dialect.QuoteIdentifier(targetAlias));

            if (node.SourceTable != null)
            {
                // V70 临时表批量路径：USING 直接引用源表（#tmp），数据已由外部 BulkCopy 灌入。
                // ⚠️ SQL Server 的 MERGE USING 表引用<b>不支持列别名列表</b>（那列列表是 FROM 子句
                // 与派生表/行集函数的特性），USING 表时直接引用表的列名即可，多写列表 → Incorrect syntax。
                _sql.Append(" USING ");
                RenderTableSource(node.SourceTable);
                _sql.Append(" AS ").Append(_dialect.QuoteIdentifier(sourceAlias));
            }
            else
            {
                // 常规路径：USING (VALUES (...), (...)) AS source (col1, col2)
                _sql.Append(" USING (VALUES ");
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

                _sql.Append(") AS ").Append(_dialect.QuoteIdentifier(sourceAlias)).Append(" (");
                for (int i = 0; i < node.Columns.Count; i++)
                {
                    if (i > 0)
                    {
                        _sql.Append(", ");
                    }

                    _sql.Append(_dialect.QuoteIdentifier(node.Columns[i].ColumnName));
                }

                _sql.Append(')');
            }

            // ON（冲突键）：target.key = source.key AND ...
            _sql.Append(" ON ");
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

            // 冲突即跳过（D136）：SQL Server 的 MERGE <b>没有</b> DO NOTHING 子句 ——
            // 「跳过」的表达方式就是<b>不写 WHEN MATCHED</b>（真库实测：只留 WHEN NOT MATCHED 合法且
            // 匹配行不被改写）。故这里整段省略，而不是写一个空 SET。
            if (!node.DoNothing)
            {
                // WHEN MATCHED [AND 跳过无变化] THEN UPDATE SET ...
                _sql.Append(" WHEN MATCHED");
                if (node.SkipUnchanged)
                {
                    // 跳过无变化：任一更新列新值 ≠ 旧值才写。
                    _sql.Append(" AND (");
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

                    _sql.Append(')');
                }

                _sql.Append(" THEN UPDATE SET ");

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

            // ★ OUTPUT（D261）：MERGE 的 OUTPUT 必须放在**所有 WHEN 之后、语句分号之前**，
            //   而且**在 INSERT 的 VALUES (...) 括号之外**。
            //   第一版插在 `");"` 之前 ⇒ 变成 `VALUES ([source].[x] OUTPUT inserted.x);`，
            //   SQL Server 报 `Incorrect syntax near 'OUTPUT'`。
            _sql.Append(')');

            RenderOutputClause(node.Output);

            _sql.Append(';');
        }

        /// <summary>
        /// 渲染多表 DELETE（主计划 §5.3.2）。
        /// <para>
        /// <b>SQL Server 形态</b>：<c>DELETE o FROM o [JOIN d ON … | , d] WHERE …</c>
        /// —— DELETE 后写目标别名，FROM 段再写一次目标表并接 JOIN 树（或逗号列表），ON 原样保留。
        /// PG / SQLite 是另一种骨架（<c>DELETE FROM o USING d WHERE …</c>：关联表进 USING 逗号列表、
        /// ON 平移进 WHERE），由各自的渲染器实现。
        /// </para>
        /// <para>
        /// ⚠️ <c>OUTPUT</c> 的位置是目标位之后、<b>第二段 FROM 之前</b>
        /// （T-SQL synopsis：<c>{ table_alias | &lt;object&gt; } [&lt;OUTPUT Clause&gt;] [FROM table_source] [WHERE …]</c>）；
        /// 文档示例 J 即 <c>DELETE t OUTPUT DELETED.col, p.col INTO @v FROM t AS ph JOIN p ON … WHERE …</c>。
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
        /// 渲染集合运算（UNION / UNION ALL / INTERSECT / EXCEPT）。
        /// 左右操作数是否需要括号由 <see cref="SetOperationParenthesisRules"/> 判定（V44）。
        /// </summary>
        private void RenderSetOperation(SetOperationNode node)
        {
            // ★ V86：compound 是<b>语句级</b>节点，WITH 只在它头部输出一次。
            //   操作数各自可能带同一份 WITH（例如两半都 <c>db.From&lt;T&gt;(ctes[…])</c>），
            //   若让它们各自输出，就会得到中缀 <c>… UNION WITH …</c>（语法非法，实测）。
            //   抑制只作用于「操作数」这一层，嵌套 compound 的 WITH 已被外层收集，一并抑制。
            if (!_insideCteBody)
            {
                TryConsumeStatementWith(node);
            }

            bool previousSuppress = _suppressOperandWith;
            _suppressOperandWith = true;
            try
            {
                // ★ Take(0)：T-SQL 的 <c>FETCH NEXT 0 ROWS</c> 是<b>非法</b>的
                //   （实测报 "The number of rows provided for a FETCH clause must be greater then zero"），
                //   而「取 0 行」在其余四家用 <c>LIMIT 0</c> 是合法的，本库也明确承诺
                //   <c>Take(0)</c> 是合法请求（见 <c>PageRange</c> 与 PagingScalarTests 的反向断言）。
                //   ⇒ 用 <c>SELECT TOP 0 * FROM (…) AS [sq]</c> 表达同一语义。
                //   ORDER BY 一并丢弃：结果是空集，排序无意义；且 T-SQL 的子查询里不允许裸 ORDER BY
                //   （必须配 TOP/OFFSET），留着会让包装后的 SQL 直接报错。
                bool emptyByTake = node.Take.HasValue && node.Take.Value == 0;
                if (emptyByTake)
                {
                    _sql.Append("SELECT TOP 0 * FROM (");
                }

                RenderSetOperand(node.Left, node.Operation, true);

                string keyword = GetSetOperationKeyword(node.Operation);

                // 集合运算：跟统一阈值走——超长才把关键字换到新行，上下都是完整 SQL 语句。
                _sql.Append(' ').Append(keyword).Append(' ');

                RenderSetOperand(node.Right, node.Operation, false);

                if (emptyByTake)
                {
                    _sql.Append(") AS ").Append(_dialect.QuoteIdentifier("sq"));
                    return;
                }

                // ★ V84：compound 结尾的 ORDER BY / 分页直接挂在语句上。
                //   分页走 OFFSET/FETCH（TOP 只能跟单条 SELECT，不能跟 compound）。
                RenderSetOperationTail(node);
            }
            finally
            {
                _suppressOperandWith = previousSuppress;
            }
        }

        /// <summary>
        /// 渲染集合运算 compound 的结尾排序与分页（V84）。
        /// <para>
        /// 与成员级的 top-N 是两件事：成员自己的 <c>ORDER BY/LIMIT</c> 留在成员 query block 内
        /// （SQL Server 上还必须包派生表 —— 括号化成员内部不允许 ORDER BY），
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
                    // T-SQL 无 NULLS FIRST|LAST 关键字 ⇒ 走 CASE WHEN 精确改写（Q32）。
                    OrderByNullsWriter.Write(_sql, item, false,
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
        private string GetSetOperationKeyword(SetOperation operation)
        {
            switch (operation)
            {
                case SetOperation.Union: return "UNION";
                case SetOperation.UnionAll: return "UNION ALL";
                case SetOperation.Intersect: return "INTERSECT";
                case SetOperation.Except:
                    // SQL Server 用 EXCEPT；Oracle 用 MINUS（主计划 §4.6.4），由它自己的渲染器决定。
                    return "EXCEPT";
                default:
                    throw new System.InvalidOperationException("未识别的集合运算符 " + operation + "。");
            }
        }

        /// <summary>
        /// 渲染 WITH 子句（主计划 §4.7）。
        /// <para>
        /// <b>SQL Server 不写 RECURSIVE 关键字</b>：递归 CTE 直接 <c>WITH cte AS (…)</c> 就成立。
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
        /// <b>调用位置即输出位置</b>：SQL Server / PG / SQLite 的语句级 WITH 都在<b>语句首</b>，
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
            //   不加这个开关，两半各带同一份 WITH 时会渲染出中缀 `UNION WITH`。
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

            // ★ V85：只取 N 行、不带 Skip ⇒ 前缀式 TOP (n)，它不依附 ORDER BY。
            //   T-SQL 词序是 SELECT [ALL|DISTINCT] [TOP (n)] select_list，所以必须落在
            //   DISTINCT 之后、投影列表之前。带 Skip 的走尾部 OFFSET … FETCH —— TOP 表达不了
            //   「跳过 N 行」，那条路径仍要求 ORDER BY（见 PaginationOrderByGuard）。
            //
            // ★ B33 / D323：<b>Skip + Take(0) 也走 TOP (0)</b>。
            //   T-SQL 的 <c>FETCH NEXT 0 ROWS ONLY</c> 是<b>非法</b>的（实测报
            //   "The number of rows provided for a FETCH clause must be greater then zero"），
            //   而「跳过 n 行再取 0 行」的结果<b>必为空集</b> —— <c>TOP (0)</c> 表达同一语义，
            //   且不依附 ORDER BY（TOP 0 下顶层 ORDER BY 仍合法）。
            //   ⚠️ 判据必须与 <see cref="RenderPagination(SelectNode)"/> 里那条让开判据**完全一致**
            //   （两处都读 <c>IsEmptyByTake</c>），否则会同时出现 TOP 和 OFFSET … FETCH，
            //   而 T-SQL 不允许二者共存。
            if (_top != null && node.Take.HasValue && (!node.Skip.HasValue || IsEmptyByTake(node)))
            {
                _sql.Append(_top.SelectTopPrefix(node.Take.Value));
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
                    // T-SQL 无 NULLS FIRST|LAST 关键字 ⇒ 走 CASE WHEN 精确改写（Q32）。
                    OrderByNullsWriter.Write(_sql, item, false,
                        expression => RenderExpression(expression, PrecedenceLowest));
                }
            }

            RenderForUpdate(node);

            RenderPagination(node);
        }
     private void RenderPagination(SelectNode node)
        {
            // ★ V85：只取 N 行且不带 Skip 时，分页已由 <c>SELECT TOP (n)</c> 在语句头部消费。
            //   这里必须让开，否则同一条 SQL 会同时带 TOP 和 OFFSET … FETCH
            //   （T-SQL 不允许二者共存）。判据与 RenderSelectCore 里插 TOP 的那处**同源**
            //   （都是 _top + Take 有值 + Skip 无值），改一处必须改另一处。
            //
            // ★ B33 / D323：<c>Skip + Take(0)</c> 现在也由顶部 <c>TOP (0)</c> 消费 ⇒ 这里必须让开。
            //   让不开就会渲染出非法的 <c>OFFSET n ROWS FETCH NEXT 0 ROWS ONLY</c>
            //   （T-SQL：「The number of rows provided for a FETCH clause must be greater then zero」）。
            if (_top != null && node.Take.HasValue && (!node.Skip.HasValue || IsEmptyByTake(node)))
            {
                return;
            }

            RenderPagination(node.Skip, node.Take);
        }

        /// <summary>
        /// 「<c>Take(0)</c> 让结果必为空集」—— 顶部 <c>TOP (0)</c> 与尾部 <c>RenderPagination</c>
        /// <b>共用这一条判据</b>（B33 / D323）。
        /// <para>
        /// 抽成方法而不是在两处各写一次 <c>node.Take.Value == 0</c>：
        /// 这已经是「同一不变式的第二个出口」（集合运算路径里还有一份 <c>emptyByTake</c>），
        /// 第三次再各写一遍必然再漂。
        /// </para>
        /// </summary>
        private static bool IsEmptyByTake(SelectNode node)
        {
            return node.Take.HasValue && node.Take.Value == 0;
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
        /// 把表池成员渲染成 <c>schema.表名 AS 别名</c>，或派生表 <c>(SELECT …) AS 别名</c>。
        /// <para>
        /// 借道 <see cref="RenderTableSource(FromNode)"/> 是为了让<b>引号规则、schema 前缀规则
        /// 单点存在</b>——表池成员与 JOIN 右表在 SQL 里是同一种东西，必须逐字节同形。
        /// 派生表位（<c>DerivedSource != null</c>，由 WithSubQuery/WithApply 填充）改走子查询源渲染。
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
        /// 渲染 APPLY（主计划 §4.11）：<c>CROSS APPLY</c> / <c>OUTER APPLY</c>，无 ON 条件。
        /// <para>
        /// 这是 SQL Server 的原生写法。PG / MySQL / Oracle 没有 APPLY，走
        /// <c>INNER / LEFT JOIN LATERAL</c>（OUTER 补 <c>ON TRUE</c>）；SQLite 两者皆无，
        /// 构建期就抛（silent fallback 禁令，不静默降级）—— 各由自己的渲染器实现。
        /// </para>
        /// </summary>
        private void RenderApply(JoinNode join)
        {
            bool cross = join.Type == JoinType.CrossApply;

            _sql.Append(cross ? " CROSS APPLY " : " OUTER APPLY ");
            RenderTableSource(join.Target);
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
        /// 渲染字符串聚合（V63）：<c>STRING_AGG(expr, sep)</c>（SQL Server 2017+）；
        /// 带排序时 <c>STRING_AGG(expr, sep) WITHIN GROUP (ORDER BY k)</c>。
        /// <para>
        /// 无 DISTINCT：SQL Server 的 <c>STRING_AGG</c> 根本不支持 <c>DISTINCT</c>（故本库不做，见 StringAggNode）。
        /// 分隔符是编译期常量，内联为字面量（T-SQL 的 delimiter 是表达式位，字面量同样合法）。
        /// T-SQL 无 <c>NULLS FIRST|LAST</c> 关键字 ⇒ 排序键的 NULL 排位走
        /// <see cref="OrderByNullsWriter"/> 的 <c>CASE WHEN</c> 精确改写（与 SELECT 的 ORDER BY 同款）。
        /// </para>
        /// </summary>
        private void RenderStringAgg(StringAggNode node)
        {
            _sql.Append("STRING_AGG(");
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

                    OrderByNullsWriter.Write(_sql, node.SortKeys[i], false,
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
            // SQL Server 2005+ 原生支持窗口函数，无需能力门控。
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
                    // OVER(ORDER BY …) 同样没有 NULLS 关键字 ⇒ 同一套改写。
                    OrderByNullsWriter.Write(_sql, item, false,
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
        /// <para>SQL Server 的写法见 <c>ExactStringEqualsNode</c> 的说明。</para>
        /// </summary>
        private void RenderExactEquals(ExactStringEqualsNode node)
        {
            // 右侧与左侧各出现两次 ⇒ 文本只取一次，参数占位符只分配一次
            // （与 Oracle 的取模/按位展开同一手法）。
            string left = RenderToText(node.Left);
            string right = RenderToText(node.Right);

            _sql.Append(left).Append(" COLLATE Latin1_General_BIN2 = ")
                .Append(right).Append(" COLLATE Latin1_General_BIN2 AND DATALENGTH(")
                .Append(left).Append(") = DATALENGTH(").Append(right).Append(')');
        }

        private void RenderTruncatedDivision(BinaryNode node)
        {
            _sql.Append("ROUND(");
            RenderExpression(node.Left, PrecedenceMultiplicative);
            _sql.Append(" / ");
            RenderExpression(node.Right, RightOperandPrecedence(BinaryOperator.Divide, PrecedenceMultiplicative));
            _sql.Append(", 0, 1)");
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
            _sql.Append("ROUND(");
            RenderExpression(node.Operand, PrecedenceLowest);
            _sql.Append(", 0, 1)");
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
