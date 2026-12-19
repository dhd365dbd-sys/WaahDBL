using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using WaahDBL.Dialect;
using WaahDBL.SqlNode;

namespace WaahDBL.Providers.MySql
{
    /// <summary>
    /// MySQL 语句渲染器：吃 <see cref="SqlNodeBase"/> 树，出 MySQL 形态的 SQL 文本。
    /// <para>
    /// <b>SQL 语句怎么拼、词序怎么排，由本类自己决定</b>——
    /// Core 只通过 <see cref="IQueryRenderer"/> 调用它，不关心里面如何拼装。
    /// </para>
    /// <para>
    /// <b>已去公共化</b>：原先由 <c>_dialect.Switches</c> / <c>_dialect.Capabilities</c>
    /// 驱动的分流已<b>全部就地展开</b>成 MySQL 的固定写法，本类不再读任何"通用渲染开关"：
    /// <list type="bullet">
    /// <item>多表 UPDATE 是 <c>UPDATE o JOIN d ON … SET o.col = …</c>（JOIN 在 SET 之前，MySQL 独有序）</item>
    /// <item>多表 DELETE 是 <c>DELETE o FROM o JOIN d ON …</c></item>
    /// <item>SET 目标列<b>带</b>表限定（<c>SET o.col = …</c>）</item>
    /// <item>集合运算差集用 <c>EXCEPT</c>（不是 Oracle 的 <c>MINUS</c>）</item>
    /// <item>递归 CTE 必须显式写 <c>WITH RECURSIVE</c></item>
    /// <item>横向连接用 <c>INNER / LEFT JOIN LATERAL</c>（不是 <c>APPLY</c>）</item>
    /// <item>多行插入走原生多组 <c>VALUES</c>（不是 Oracle 的 <c>INSERT ALL</c>）</item>
    /// </list>
    /// MySQL 不支持 OUTPUT/RETURNING，<c>RenderOutputClause</c> 会按契约抛错（不静默丢弃）。
    /// 其余四家各有自己的渲染器，与本类互不干扰。
    /// </para>
    /// <para>
    /// 不为节点实现 Accept/Visitor：渲染路径唯一，多态分派没有收益；
    /// 漏处理某类节点的风险由显式分派链末端的兜底分支承担（抛出而非静默跳过）。
    /// </para>
    /// </summary>
    internal sealed class MySqlRenderer : RendererBase, IQueryRenderer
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
        /// <param name="dialect">目标方言（MySQL）。</param>
        public MySqlRenderer(IDialect dialect)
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

        private void RenderInsert(InsertNode node)
        {
            // 语句级 WITH（V22 S3）：MySQL 的 INSERT 是五家里唯一"WITH 不在语句首"的形态 ——
            // WITH 是 SELECT 语句自己的子句，故位置只能是"列清单之后、SELECT 之前"：
            // `INSERT INTO t (cols) WITH c AS (…) SELECT …`（见下方 SELECT 源分支）。
            //
            // ⚠️ 无 SELECT 源时（`INSERT … VALUES`）WITH 无处安放，按拍板口径**静默降级丢弃**
            // 定义继续渲染（计划 §十二 口径 B）。该降级会产出引用不存在 CTE 的 SQL（Err 1146），
            // 属已知取舍。

            // MySQL 走标准 INSERT INTO：(cols) VALUES (…), (…) —— 多行 VALUES 原生支持，
            // 不需要 Oracle 那种 INSERT ALL … SELECT FROM dual 改写。
            _sql.Append("INSERT INTO ");
            RenderTableSource(node.Target);

            // D141：全默认行 —— MySQL **不认** `DEFAULT VALUES`（真库实测语法错），
            // 空列清单是它的专有写法：`INSERT INTO t () VALUES ()`。
            if (node.DefaultValues)
            {
                _sql.Append(" () VALUES ()");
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
            // 语句级 WITH 插在这里 —— 紧贴 SELECT 之前，是 MySQL 唯一的合法位置。
            if (node.SelectSource != null)
            {
                // MySQL 的合法位置恰好就在这儿，于是"语句上的定义"与"源上残留的定义"会落在同一处，
                // 双双非空就连写成 `WITH a AS (…) WITH b AS (…)`（非法）。
                // 正常路径下构建层 hoisting 已把源的 WITH 提升进 node.With 并清空源，这里是最后一道防线。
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

                // D392：冲突即跳过 —— INSERT…SELECT 形态的冲突子句同样在整条语句末尾。
                RenderInsertConflictSkip(node);
                return;
            }

            // 走到这里就是 `INSERT … VALUES` 形态：WITH 没有挂载点，静默降级丢弃（口径 B）。
            // 若将来要改成"拒绝渲染"，只需在下面加一条 if (node.With.Count > 0) throw。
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

            // D392：冲突即跳过 —— VALUES 形态末尾追加同值 ODKU。
            RenderInsertConflictSkip(node);
        }

        /// <summary>
        /// INSERT 的「冲突即跳过」（D392）：MySQL 没有 <c>DO NOTHING</c> / <c>ON CONFLICT</c>，
        /// 用 <c>ON DUPLICATE KEY UPDATE 首列 = 表.首列</c>（值不变的空操作 UPDATE）。
        /// <para>
        /// <b>不用 <c>INSERT IGNORE</c></b>（D136 真库实测）：IGNORE 会把「数据过长」等错误
        /// 降级成 warning 并<b>真的写入截断行</b>（主键都被改写）—— 静默坏数据比多一次同值 UPDATE 更糟。
        /// 代价是冲突行仍算一次 UPDATE：UPDATE 触发器会触发、自增照耗。
        /// </para>
        /// <para>
        /// <b>空操作列取 <c>node.Columns[0]</c></b>：它一定在插入列清单里，对任何唯一索引都成立。
        /// 右侧<b>必须带表名限定</b>（与 Upsert 的 ODKU 同因）：INSERT…SELECT 形态里源查询的列名
        /// 可能与目标列同名，裸列名会让 MySQL 报 "Column … in field list is ambiguous"。
        /// 限定名走 <see cref="QualifiedTableName.Render"/>（与建表/查询同一份规则）。
        /// </para>
        /// </summary>
        private void RenderInsertConflictSkip(InsertNode node)
        {
            if (!node.IgnoreConflicts)
            {
                return;
            }

            string noopColumn = node.Columns[0].ColumnName;

            _sql.Append(" ON DUPLICATE KEY UPDATE ");
            _sql.Append(_dialect.QuoteIdentifier(noopColumn));
            _sql.Append(" = ");
            _sql.Append(QualifiedTableName.Render(_dialect, node.Target.Schema, node.Target.TableName));
            _sql.Append('.');
            _sql.Append(_dialect.QuoteIdentifier(noopColumn));
        }

        /// <summary>
        /// 渲染 UPSERT（V70）。
        /// <para>
        /// <b>MySQL 形态</b>：<c>INSERT INTO t (cols) VALUES (…) AS new ON DUPLICATE KEY UPDATE col = new.col, …</c>
        /// —— 行别名 <c>AS new</c>（8.0.19+）引用新值，目标旧值用裸列名（MySQL ODKU 里 SET 左侧裸列即目标列）。
        /// </para>
        /// </summary>
        private void RenderUpsert(UpsertNode node)
        {
            const string newAlias = "new";

            // 冲突即跳过（D136）：MySQL <b>没有</b> DO NOTHING / ON CONFLICT。这里<b>不用 INSERT IGNORE</b> ——
            // 真库实测（2026-11-06）：往 varchar(50) 主键列插 300 字符时，IGNORE 把「数据过长」降级成 warning
            // 并且<b>真的写进去</b>（值被截断，主键都被改写），普通 INSERT 则明确报错。
            // 「静默写入坏数据」比「多一次同值 UPDATE」糟糕得多，故取 ON DUPLICATE KEY UPDATE 列 = 列：
            // 值一个字节都不变，但确实是一次 UPDATE（触发器会触发、自增照耗）—— 这是 MySQL 的方言限制，
            // 已在 DoNothing 的 XML 注释与决策 D136 里写明。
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
                // ★ 临时表批量路径（Upsert L3）：SELECT 源 = 临时表，数据已由 BulkLoad 灌入。
                //   MySQL 支持「INSERT … SELECT … ON DUPLICATE KEY UPDATE col = 别名.col」<b>单条</b>完成，
                //   不需要 RepoDb 那种「UPDATE JOIN + INSERT anti-join」两段式
                //   （实测 2026-11-04：单条形态在 MySQL 上通过，且是一次往返、天然原子）。
                _sql.Append(" SELECT ");
                for (int i = 0; i < node.Columns.Count; i++)
                {
                    if (i > 0)
                    {
                        _sql.Append(", ");
                    }

                    _sql.Append(_dialect.QuoteIdentifier(newAlias)).Append('.')
                        .Append(_dialect.QuoteIdentifier(node.SourceColumnNames != null ? node.SourceColumnNames[i] : node.Columns[i].ColumnName));
                }

                _sql.Append(" FROM ");
                RenderTableSource(node.SourceTable);
                _sql.Append(" AS ").Append(_dialect.QuoteIdentifier(newAlias));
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

                // 行别名 AS new（8.0.19+）：ON DUPLICATE KEY UPDATE 里以 new.col 引用新值。
                _sql.Append(" AS ").Append(_dialect.QuoteIdentifier(newAlias));
            }

            // 冲突即跳过：写一个「列 = 列」的空操作 —— 值不变，但语句形态仍是 UPDATE（见方法头的说明）。
            // 选第一个冲突键列：它一定存在（守卫保证冲突键非空），且对任何唯一索引都成立。
            if (node.DoNothing)
            {
                string noopColumn = node.ConflictKeys.Count > 0
                    ? node.ConflictKeys[0].ColumnName
                    : node.Columns[0].ColumnName;

                // ⚠️ 右侧<b>必须带表名限定</b>：VALUES 分支会给行加别名 AS `new`，
                //    裸写 `col = col` 会让 MySQL 报 "Column 'col' in field list is ambiguous"
                //    （实测 2026-11-06：无别名的裸写合法，一加别名就歧义）。
                _sql.Append(" ON DUPLICATE KEY UPDATE ");
                _sql.Append(_dialect.QuoteIdentifier(noopColumn));
                _sql.Append(" = ");
                if (!string.IsNullOrEmpty(node.Target.Schema))
                {
                    _sql.Append(_dialect.QuoteIdentifier(node.Target.Schema)).Append('.');
                }

                _sql.Append(_dialect.QuoteIdentifier(node.Target.TableName)).Append('.');
                _sql.Append(_dialect.QuoteIdentifier(noopColumn));
                return;
            }

            _sql.Append(" ON DUPLICATE KEY UPDATE ");

            // ★ existing 也要带表名限定（D252）：裸列名在与源别名混用时 MySQL 报
            //   <c>Column 'qty' in field list is ambiguous</c> —— 输入是「赋值表达式同时引用
            //   existing 和 incoming」（如 <c>e.Qty + i.Qty</c>）。
            //   早先只用裸列名，是因为「SET 左侧即目标列」这个形态下没问题；
            //   但右侧一旦混用两个来源就撞名。
            string targetQualifier = string.Empty;
            if (!string.IsNullOrEmpty(node.Target.Schema))
            {
                targetQualifier = _dialect.QuoteIdentifier(node.Target.Schema) + ".";
            }

            targetQualifier += _dialect.QuoteIdentifier(node.Target.TableName) + ".";

            _upsertTargetAlias = targetQualifier;
            _upsertSourceAlias = _dialect.QuoteIdentifier(newAlias) + ".";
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

        private void RenderUpdate(UpdateNode node)
        {
            // 语句级 WITH（V22 S3）：MySQL 8.0 支持 `WITH … UPDATE`（含多表形态），
            // 故与 SQL Server / PG / SQLite 同族 —— 定义直接落在**语句首**。
            // 必须在多表分流之前调用，否则多表 UPDATE 会静默丢掉定义。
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

                // MySQL：SET 目标列<b>要</b>带表限定 —— 多表 UPDATE 时 <c>SET t.col = …</c> 是必需的，
                // 单表时带上也合法，故统一带（无别名时写裸列名）。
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
        /// <b>MySQL 形态</b>：<c>UPDATE o [JOIN d ON … | , d] SET o.col = … WHERE …</c>
        /// —— 表引用列表（JOIN 树或逗号列表）<b>排在 SET 之前</b>（这是 MySQL 独有的语序），
        /// ON 条件原样保留在表引用列表里。
        /// SQL Server（<c>UPDATE o SET … FROM o JOIN d ON …</c>）与 PG / SQLite
        /// （关联表进 FROM 逗号列表、ON 平移进 WHERE）是另外两种骨架，各由自己的渲染器实现。
        /// </para>
        /// <para>
        /// 目标位可以带 <c>AS 别名</c>（MySQL 允许，与 SQL Server 相反），故沿用
        /// <see cref="RenderTableSource(FromNode)"/> 原样输出。
        /// </para>
        /// </summary>
        private void RenderMultiTableUpdate(UpdateNode node)
        {
            MultiTableShape shape = MultiTableShapeClassifier.Classify(node.From, node.Where, _dialect.Name);

            // 表引用（链根 + JOIN 树 / 表池其余表）写在 SET 之前（MySQL 语序）。
            // ★ P66：首项恒为链根 node.From；目标表 node.Target 只决定语句头与 SET 限定 ——
            //   否则目标表非链根时会渲染出「UPDATE 目标表 JOIN 目标表」这类别名重复的非法 SQL。
            _sql.Append("UPDATE ");
            RenderTableSource(node.From);
            RenderDmlTableRefs(node.From, shape);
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
        /// 多表 DML 的<b>表引用列表</b>（MySQL 语序：排在 SET 之前）：
        /// JOIN 形态接 JOIN 树，逗号形态出「, 表池其余表」。
        /// <para>
        /// 调用方已渲染首项（链根 = <paramref name="from"/>），这里只渲染<b>其余</b>成员，
        /// 故跳过判据用链根别名 <c>from.Alias</c>。
        /// </para>
        /// </summary>
        /// <param name="from">FROM 节点（链根 + JOIN 树 + 表池）。</param>
        /// <param name="shape">已判定的形态。</param>
        private void RenderDmlTableRefs(FromNode from, MultiTableShape shape)
        {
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
            // 语句级 WITH（V22 S3）：MySQL 8.0 支持 `WITH … DELETE`，与三家同族 —— 语句首。
            // 同样必须在多表分流之前调用。
            TryConsumeStatementWith(node);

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
        /// <b>MySQL 形态</b>：<c>DELETE o FROM o [JOIN d ON … | , d] WHERE …</c>
        /// —— DELETE 后写目标别名，FROM 段再写一次目标表并接 JOIN 树（或逗号列表），ON 原样保留。
        /// PG / SQLite 走 <c>DELETE FROM o USING d WHERE …</c>（关联表进 USING 逗号列表、
        /// ON 平移进 WHERE），是另一种骨架，由各自的渲染器实现。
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

            _sql.Append(" FROM ");
            RenderTableSource(node.From);
            RenderDmlTableRefs(node.From, shape);

            RenderOutputClause(node.Output);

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

            // ★ V84：compound 结尾的 ORDER BY / 分页直接挂在语句上。
            RenderSetOperationTail(node);
        }

        /// <summary>
        /// 渲染集合运算 compound 的结尾排序与分页（V84）。
        /// <para>
        /// 与成员级的 top-N 是两件事：成员自己的 <c>ORDER BY/LIMIT</c> 留在成员 query block 内，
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
                    // MySQL 至今无 NULLS FIRST|LAST 关键字 ⇒ 走 CASE WHEN 精确改写（Q32）。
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
                    // MySQL 8.0.31+ 支持 EXCEPT；Oracle 用 MINUS（主计划 §4.6.4），由它自己的渲染器决定。
                    return "EXCEPT";
                default:
                    throw new System.InvalidOperationException("未识别的集合运算符 " + operation + "。");
            }
        }

        /// <summary>
        /// 渲染 WITH 子句（主计划 §4.7）。
        /// <para>
        /// <b>MySQL 要求显式写 RECURSIVE</b>：列表里任一 CTE 递归，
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
        /// 把语句级 WITH 定义输出到**语句首**（V22 S3），供 UPDATE / DELETE 使用。
        /// <para>
        /// MySQL 8.0 起 <c>WITH … UPDATE</c> / <c>WITH … DELETE</c> 合法（含多表形态），
        /// 故与 SQL Server / PG / SQLite 采用同一种位置策略 —— 本方法即那三家的同名方法。
        /// </para>
        /// <para>
        /// INSERT 不走这里：MySQL 的 INSERT 是"列清单之后、SELECT 之前"（见
        /// <see cref="RenderInsert"/>），这是本方言唯一的位置分歧。
        /// </para>
        /// </summary>
        /// <param name="node">语句节点。</param>
        /// <returns>是否输出了 WITH 子句。</returns>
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

                // ★ D222：MySQL 的 ROLLUP 是**整条子句的后缀**（GROUP BY a, b WITH ROLLUP），
                //   而 GROUPING SETS / CUBE 在 MySQL 上根本没有 —— 已在构建期按能力位否决。
                //   翻译器保证分组元素只能是最后一个键，故这里只看末尾。
                if (node.GroupBy.Count > 0)
                {
                    GroupingElementNode tail = node.GroupBy[node.GroupBy.Count - 1] as GroupingElementNode;
                    if (tail != null)
                    {
                        _sql.Append(" WITH ROLLUP");
                    }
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
                    // MySQL 至今无 NULLS FIRST|LAST 关键字 ⇒ 走 CASE WHEN 精确改写（Q32）。
                    OrderByNullsWriter.Write(_sql, item, false,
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
        /// 渲染横向连接（主计划 §4.11）：<c>INNER JOIN LATERAL</c> / <c>LEFT JOIN LATERAL … ON TRUE</c>。
        /// <para>
        /// MySQL 没有 APPLY，横向连接走 LATERAL（只有 SQL Server 用 CROSS / OUTER APPLY）。
        /// LATERAL 要求 ON 子句；相关列已写进子查询内部，故 <c>ON TRUE</c> 是纯语法占位。
        /// SQLite 连 LATERAL 都没有 → 构建期就抛（silent fallback 禁令，不静默降级）。
        /// </para>
        /// </summary>
        private void RenderApply(JoinNode join)
        {
            bool cross = join.Type == JoinType.CrossApply;

            _sql.Append(cross ? " INNER JOIN LATERAL " : " LEFT JOIN LATERAL ");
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

            // ★ 收口到 <see cref="QualifiedTableName.Render"/>（P49）：与方言的 TRUNCATE /
            //   BulkInsert 目标名用同一份折叠规则。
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

            // ★ D222：MySQL 没有 ROLLUP(...) / CUBE(...) 元素语法。
            //   Rollup 只渲染**列清单**，`WITH ROLLUP` 由 GROUP BY 子句末尾补；
            //   其余种类在构建期已被能力位否决，走不到这里。
            GroupingElementNode groupingElement = node as GroupingElementNode;
            if (groupingElement != null)
            {
                GroupingElementWriter.WriteWithRollupColumns(_sql, groupingElement,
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
        /// 渲染字符串聚合（V63）：<c>GROUP_CONCAT(expr SEPARATOR s)</c>；带排序时
        /// <b>ORDER BY 在 SEPARATOR 之前</b> —— <c>GROUP_CONCAT(expr ORDER BY k SEPARATOR s)</c>。
        /// <para>
        /// ★ MySQL 的 <c>SEPARATOR</c> 语法<b>只接受字符串字面量</b> ⇒ 分隔符内联（构建期已保证是常量）。
        /// 且 MySQL 默认把反斜杠当字符串转义引导符 ⇒ 额外双写（见 <see cref="SqlStringLiteral"/>）。
        /// MySQL 无 <c>NULLS FIRST|LAST</c> 关键字 ⇒ 排序键的 NULL 排位走 <c>CASE WHEN</c> 精确改写。
        /// </para>
        /// </summary>
        private void RenderStringAgg(StringAggNode node)
        {
            _sql.Append("GROUP_CONCAT(");
            RenderExpression(node.Argument, PrecedenceLowest);

            if (node.HasSortKeys)
            {
                _sql.Append(" ORDER BY ");
                for (int i = 0; i < node.SortKeys.Count; i++)
                {
                    if (i > 0)
                    {
                        _sql.Append(", ");
                    }

                    OrderByNullsWriter.Write(_sql, node.SortKeys[i], false,
                        expression => RenderExpression(expression, PrecedenceLowest));
                }
            }

            _sql.Append(" SEPARATOR ");
            SqlStringLiteral.Append(_sql, node.Separator, true);
            _sql.Append(')');
        }

        /// <summary>
        /// 渲染窗口函数（主计划 §4.8）：<c>fn(args) OVER (PARTITION BY … ORDER BY … [ROWS …])</c>。
        /// 五库语法一致，无需方言分支。
        /// </summary>
        private void RenderWindow(WindowNode node)
        {
            // 本项目以 MySQL 8.0+ 为目标（8.0 起原生支持窗口函数），无需能力门控。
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
        /// 渲染 MySQL 的按位运算：<c>CAST(a &amp; b AS SIGNED)</c> / <c>CAST(a | b AS SIGNED)</c>。
        /// <para>
        /// <b>为什么必须 CAST</b>：MySQL 的位运算结果类型是 <c>BIGINT UNSIGNED</c> ——
        /// 负数参与时会得到一个接近 2<sup>64</sup> 的巨值（实测 <c>-6 | 3</c> →
        /// <c>18446744073709551613</c>），读回 <c>int</c> 直接抛 <c>OverflowException</c>。
        /// 转成 <c>SIGNED</c> 后与 C# 的补码语义一致（<c>-6 | 3 = -5</c>）。
        /// </para>
        /// <para>与 Oracle 的展开式不同，这里<b>不重复</b>操作数文本，参数天然只出现一次。</para>
        /// </summary>
        private void RenderBitwise(BinaryNode node, int parentPrecedence)
        {
            int precedence = GetPrecedence(node.Operator);
            bool needParentheses = precedence < parentPrecedence;

            if (needParentheses)
            {
                _sql.Append('(');
            }

            _sql.Append("CAST(");
            RenderExpression(node.Left, PrecedenceComparison);
            _sql.Append(' ').Append(GetOperatorText(node.Operator)).Append(' ');
            RenderExpression(node.Right, RightOperandPrecedence(node.Operator, PrecedenceComparison));
            _sql.Append(" AS SIGNED)");

            if (needParentheses)
            {
                _sql.Append(')');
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
        /// <para>MySql 的写法见 <c>ExactStringEqualsNode</c> 的说明。</para>
        /// </summary>
        private void RenderExactEquals(ExactStringEqualsNode node)
        {
            _sql.Append("BINARY ");
            RenderExpression(node.Left, PrecedenceComparison);
            _sql.Append(" = BINARY ");
            RenderExpression(node.Right, PrecedenceComparison);
        }

        private void RenderTruncatedDivision(BinaryNode node)
        {
            _sql.Append("TRUNCATE(");
            RenderExpression(node.Left, PrecedenceMultiplicative);
            _sql.Append(" / ");
            RenderExpression(node.Right, RightOperandPrecedence(BinaryOperator.Divide, PrecedenceMultiplicative));
            _sql.Append(", 0)");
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
            _sql.Append("TRUNCATE(");
            RenderExpression(node.Operand, PrecedenceLowest);
            _sql.Append(", 0)");
        }

        private void RenderBinary(BinaryNode node, int parentPrecedence)
        {
            // ★ D189：MySQL 的位运算**返回无符号 64 位** —— `-6 | 3` 得到 18446744073709551613，
            //   读回 int 直接 OverflowException（真库实测）。外面套 CAST(… AS SIGNED) 才与 C# 的补码语义一致。
            if (node.Operator == BinaryOperator.BitwiseAnd || node.Operator == BinaryOperator.BitwiseOr)
            {
                RenderBitwise(node, parentPrecedence);
                return;
            }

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
                // D189：本方言的位运算整体被 CAST(… AS SIGNED) 包住（见 RenderBitwise），
                //   对外就是原子节点。
                case BinaryOperator.BitwiseOr:
                    return PrecedenceAtom;

                case BinaryOperator.BitwiseAnd:
                    return PrecedenceAtom;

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
