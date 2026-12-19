using WaahDBL.Dialect;

namespace WaahDBL.Providers.Oracle
{
    /// <summary>
    /// Oracle 方言能力表。逐项依据见 <see cref="DialectCapabilities"/> 与
    /// <c>CrossDialect/01-CapabilityMatrixTests</c>（项数以那里的闸门为准）。
    /// <para>
    /// <b>版本基线：19c</b>。矩阵中若干项按版本二态表达（D20/D21）——
    /// 基线内取保守值，并在注释里写明升级后会变的那一档。
    /// </para>
    /// </summary>
    internal static class OracleCapabilities
    {
        internal static readonly DialectCapabilities Instance = new DialectCapabilities
        {
            // Oracle 无 OUTPUT；RETURNING INTO 是 PL/SQL 里把值取回绑定变量，
            // 直到 23c 才支持像 PG 那样直接返回结果集——故基线内为 false。
            SupportsOutput = false,
            SupportsReturning = false,

            SupportsIntersect = true,

            // Oracle 用 MINUS 而非 EXCEPT。这是关键字不同、语义完全等价，
            // 属主计划 §3.3 里的"真正等价降级"，可自动改写。
            SupportsExcept = true,

            // ⚠️ 12c+ 的横向连接是 CROSS APPLY / OUTER APPLY —— Oracle **没有 LATERAL 关键字**。
            //    ★ V89 B0 订正：此前这两位写反了（Lateral=true / Apply=false），
            //      渲染器于是照抄 PG 的 `INNER JOIN LATERAL`，在 Oracle 上必然 ORA-00933。
            SupportsApply = true,

            SupportsLateral = false,

            // ⭐ D20 改判"版本二态"：23ai 起 Oracle 支持原生多表 UPDATE/DELETE（与 PG 同形），
            //    23ai 之前不支持。基线 19c → false。
            //    降级路径：多表 DELETE 有通用 EXISTS/IN 改写（D22）；多表 UPDATE 无等价改写，
            //    只能构建期抛或走子查询改写（行为等价但性能特征不同）。
            SupportsMultiTableUpdate = false,
            SupportsMultiTableDelete = false,

            SupportsCte = true,
            SupportsRecursiveWith = true,
            SupportsWindowFunction = true,
            SupportsWindowRangeFrameOffset = true,
            SupportsWindowGroupsFrame = true,
            SupportsWindowFrameExclude = true,

            // Upsert 走 MERGE（Oracle 是 MERGE 语义最干净的实现）。
            // ★ D222：分组元素只在部分数据库存在 —— 本库**不做 UNION ALL 模拟**，缺就是构建期报错。
            //   Oracle：ROLLUP ✓，CUBE ✓，GROUPING SETS ✓
            SupportsRollup = true,
            SupportsCube = true,
            SupportsGroupingSets = true,
            SupportsRollupWithPlainColumns = true,

            SupportsUpsert = true,
            // V70：MERGE 的 WHEN MATCHED 可加条件跳过无变化行。
            SupportsUpsertSkipUnchanged = true,
            // 无键冲突跳过只能走 MERGE … ON <键>，必须有匹配键 ⇒ 构建期拒（见 DialectCapabilities 注释）。
            SupportsKeylessConflictSkip = false,

            SupportsTruncate = true,

            // V69：TRUNCATE 是 DDL，隐式提交事务；不回收 SEQUENCE 当前值（无法重置自增）、
            //   默认即保留自增（可 Preserve）。
            TruncateImplicitCommit = true,
            TruncateRestartIdentity = false,
            TruncatePreserveIdentity = true,

            // V22：RIGHT / FULL JOIN 语法齐备（9i 起支持 ANSI 连接）。
            SupportsRightJoin = true,
            SupportsFullJoin = true,

            // V22 S3：Oracle 没有语句首 WITH —— INSERT 挂"列清单之后、SELECT 之前"，
            // UPDATE / DELETE 下沉进 SET / WHERE 的子查询；CTE 也不是合法的 DML 目标。
            SupportsDmlStatementWith = true,
            SupportsDmlOnCte = false,


            // V29：递归 CTE 的两条方言事实（配死，不给用户配置入口）。
            RecursiveUnionDistinct = false,
            SupportsMultipleRecursiveMembers = false,
            // D235：无递归深度上限（实测 1200 层直接通过）。
            RecursionDepthLimit = RecursionDepthLimitForm.None,
            // ⭐ Oracle 没有 BEGIN TRAN：事务由第一条 DML 隐式开启（更准确地说，
            //    由驱动在 BeginTransaction 时开始），COMMIT/ROLLBACK 结束。
            //    P22 起这一点不再需要能力位表达 —— 「开事务」统一交给
            //    DbConnection.BeginTransaction（ADO.NET 权威），方言侧不翻译 BEGIN。

            SupportsSavepoint = true,
            SupportsRollbackToSavepoint = true,

            // Oracle 的 SAVEPOINT 只能被 ROLLBACK TO 隐式释放，无显式 RELEASE 语法。
            SupportsReleaseSavepoint = false,

            // V73：数组绑定命令 command.Transaction = (OracleTransaction)tx 显式绑定，可参与原子性。
            SupportsTransactionalBulk = true,

            SupportsForUpdate = true,   // FOR UPDATE OF 列

            SupportsNoLock = false,

            // V52：FOR UPDATE 与 DISTINCT / group_by_clause / 聚合互斥
            //    （ORA-02014；官方 RESTRICTIONS 明文）。
            SupportsForUpdateWithGrouping = false,

            // V53：集合运算轴 —— 官方 SELECT 页 RESTRICTIONS 原文「You cannot also specify the
            //    for_update_clause with the set operators.」⇒ false。
            SupportsForUpdateWithSetOperation = false,

            // V53：非顶层轴 —— 官方 SELECT 页原文「You can specify this clause only in a
            //    top-level SELECT statement, not in subqueries.」⇒ false。
            //    ★ 这一位只有**官方文档**支撑（本机无 Oracle 真库，口径：文档优先）。
            //      它正是 ④ 那条「Oracle 只能顶层」的落点：CTE 定义体、LeftJoinSub / Apply 的
            //      派生表都会把 FOR UPDATE 带进非顶层位置。
            SupportsForUpdateInSubquery = false,

            // V32：存储过程 OUT/INOUT 参数（PL/SQL 的 OUT 参数 + ADO.NET 绑定）。
            SupportsProcOutParameter = true,
            // D212：有存储过程 / 包（`db.Ado.Proc` 可用）。
            SupportsStoredProcedure = true,
            // V80：ODP.NET 接受 ReturnValue 方向但不回填（Oracle 的 RETURN 属于函数，不属于过程）。
            SupportsReturnValueParameter = false,

            // V63：LISTAGG(x, s) WITHIN GROUP (ORDER BY k) ⇒ WITHIN GROUP 与 ORDER BY 同进同退 ⇒ 支持函数内排序。
            SupportsStringAggOrderBy = true,
            // D141：`UPDATE … SET col = DEFAULT` 合法。
            SupportsSetDefault = true,

            // D141：`DEFAULT VALUES` 与 `() VALUES ()` 都语法错（ORA-00926 / ORA-00928），
            //   只能逐列列出再给 DEFAULT ⇒ 构建器负责补列清单（并跳过自增列）。
            InsertDefaultValuesForm = InsertDefaultValuesForm.EnumerateColumns,

            // ★ D178：Oracle 的 BLOB **不能**按值比较（ORA-00932: 应为 -, 但却获得 BLOB）。
            //   真库实测 2026-11-08：Where(x => x.Payload == bytes) 直接报错。
            //   显式写 false（默认值同为 false，这里写出来是为了让「为什么」留在原地）：
            //   构建期由 BinaryComparisonGuard 否决并给出 DBMS_LOB.COMPARE 的绕法。
            SupportsBinaryEquality = false,

            // D186：Oracle 的 `/` 同样是精确除法（真库实测 7/2 → 3.5），补 TRUNC(a / b) ——
            //   不用 CAST(… AS NUMBER(10,0))：它是四舍五入（实测 1.5 → 2）。
            IntegerDivisionTruncates = false,

            // D186：Oracle 没有空字符串（'' 就是 NULL）⇒ 与空串的比较恒为 UNKNOWN，构建期否决。
            SupportsEmptyString = false,

            // D188：Oracle 同样把 NULL 当最大值（升序时 NULL 在最后）⇒ 可空排序键要补排位。
            NullsSortAsSmallest = false,

            // D192：Oracle 的 1000 是**单个 IN 列表里的表达式个数**（ORA-01795），
            //   与整条语句的绑定参数总数（65535）是两个约束。真库实测：1001 个元素直接抛，
            //   而「500+501 两段 OR」（参数总数仍 1001）通过 ⇒ 拆段有效，翻译期自动做。
            InListLimitIsPerList = true,

            // D364：DDL 语义。Oracle 的 DDL 隐式提交（实测 DDL 之前的 DML 被提交，
            //   之后的 DML 才回滚 —— 静默的半截事务）⇒ 事务内调用由守卫拒绝。
            //   19c 支持 ALTER TABLE … MODIFY 与 GENERATED AS IDENTITY；注释走 COMMENT ON。
            DdlImplicitCommit = true,
            SupportsAlterColumn = true,
            SupportsDdlComments = true,

            // D369：ALTER TABLE … RENAME TO / RENAME COLUMN；注释走 COMMENT ON
            //   （覆盖式赋值，不存在的注释直接写入）⇒ 可单独改列注释。
            SupportsRename = true,
            AltersColumnComment = true,

            // D372：事后增删主键。ALTER TABLE … ADD / DROP CONSTRAINT 都支持。
            //   删主键时若被外键引用会报 ORA-02273 —— 数据库事实，不预检。
            AltersConstraints = true
        };
    }
}
