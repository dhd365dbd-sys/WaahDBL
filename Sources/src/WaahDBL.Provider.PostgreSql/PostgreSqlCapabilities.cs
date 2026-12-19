using WaahDBL.Dialect;

namespace WaahDBL.Providers.PostgreSql
{
    /// <summary>
    /// PostgreSQL 方言能力表。逐项依据见 <see cref="DialectCapabilities"/> 与
    /// <c>CrossDialect/01-CapabilityMatrixTests</c>（项数以那里的闸门为准）。
    /// <para>
    /// 版本基线：8.4 起（矩阵各格已按更早版本标注处见 D21 版本基线表）。
    /// </para>
    /// </summary>
    internal static class PostgreSqlCapabilities
    {
        internal static readonly DialectCapabilities Instance = new DialectCapabilities
        {
            // PG 没有 OUTPUT 子句，它有 RETURNING——这是 ANSI 形态，语义干净。
            SupportsOutput = false,
            SupportsReturning = true,

            SupportsIntersect = true,
            SupportsExcept = true,

            SupportsLateral = true,

            // APPLY 是 SQL Server 专有语法；PG 走 LATERAL，属等价改写而非能力缺失。
            SupportsApply = false,

            // PG 是"多表 UPDATE FROM / DELETE USING"这一派的代表，
            // SQLite 与（23ai 后的）Oracle 都归此派。
            SupportsMultiTableUpdate = true,
            SupportsMultiTableDelete = true,

            SupportsCte = true,

            // 需要显式 RECURSIVE 关键字。
            SupportsRecursiveWith = true,

            SupportsWindowFunction = true,
            SupportsWindowRangeFrameOffset = true,
            SupportsWindowGroupsFrame = true,
            SupportsWindowFrameExclude = true,

            // Upsert 走 ON CONFLICT（这也是 conflict target 元数据的消费方）。
            // ★ D222：分组元素只在部分数据库存在 —— 本库**不做 UNION ALL 模拟**，缺就是构建期报错。
            //   PostgreSQL：ROLLUP ✓，CUBE ✓，GROUPING SETS ✓
            SupportsRollup = true,
            SupportsCube = true,
            SupportsGroupingSets = true,
            SupportsRollupWithPlainColumns = true,

            SupportsUpsert = true,
            // V70：ON CONFLICT … DO UPDATE SET … WHERE … IS DISTINCT FROM … 可跳过无变化行。
            SupportsUpsertSkipUnchanged = true,
            SupportsKeylessConflictSkip = true,
            SupportsTruncate = true,

            // V69：TRUNCATE 可回滚、不隐式提交事务；RESTART IDENTITY 可重置、
            //   默认即保留自增（可 Preserve）。
            TruncateImplicitCommit = false,
            TruncateRestartIdentity = true,
            TruncatePreserveIdentity = true,

            // V22：RIGHT / FULL JOIN 语法齐备（PG 从 6.x 起就有）。
            SupportsRightJoin = true,
            SupportsFullJoin = true,

            // V22 S3：三种 DML 的语句级 WITH 都在语句首；CTE 是临时结果集，不能作 DML 目标。
            SupportsDmlStatementWith = true,
            SupportsDmlOnCte = false,


            // V29：递归 CTE 的两条方言事实（配死，不给用户配置入口）。
            RecursiveUnionDistinct = true,
            SupportsMultipleRecursiveMembers = false,
            // D235：无递归深度上限（实测 1200 层直接通过）。
            RecursionDepthLimit = RecursionDepthLimitForm.None,
            SupportsSavepoint = true,
            SupportsRollbackToSavepoint = true,
            SupportsReleaseSavepoint = true,

            // V73：COPY（NpgsqlBinaryImporter）并入连接当前事务；BulkInsert 已加事务归属断言兜底，可参与原子性。
            SupportsTransactionalBulk = true,

            SupportsForUpdate = true,

            // ⚠️ 主计划 §3.2 把 PG 的 NOLOCK 标为"降级普通读 + 警告"（三态中的中间一档）。
            //    能力标志是二态的，这里取 false；"是否允许降级"取决于 D15 分界清单，
            //    拍板前 PG provider 不得声称支持 NoLock。
            SupportsNoLock = false,

            // V52：官方「The locking clauses cannot be used in contexts where returned
            //    rows cannot be clearly identified with individual table rows; for example
            //    they cannot be used with aggregation.」（DISTINCT 同属此类）。
            SupportsForUpdateWithGrouping = false,

            // V53：集合运算轴 —— 官方 SELECT 页原文「FOR NO KEY UPDATE, FOR UPDATE, FOR SHARE
            //    and FOR KEY SHARE cannot be specified either for a UNION result or for any input
            //    of a UNION」（INTERSECT / EXCEPT 同），报「FOR UPDATE is not allowed with
            //    UNION/INTERSECT/EXCEPT」⇒ false。
            SupportsForUpdateWithSetOperation = false,

            // V53：非顶层轴 —— PG 官方**明文允许**且阐述语义：「When a locking clause appears in
            //    a sub-SELECT, the rows locked are those returned to the outer query by the
            //    sub-query.」，并给出 SELECT * FROM (SELECT * FROM mytable FOR UPDATE) ss
            //    WHERE col1 = 5;。对 WITH 更反过来**推荐**把锁写在 CTE 里：「these clauses do not
            //    apply to WITH queries referenced by the primary query. If you want row locking to
            //    occur within a WITH query, specify a locking clause within the WITH query.」
            //    ⇒ true（本库 V49 的 WithSubQuery 恰好渲染成后者那个形状）。
            SupportsForUpdateInSubquery = true,

            // V32：存储过程 OUT/INOUT 参数（PG 11+ 的 CALL 支持 OUT 参数）。
            SupportsProcOutParameter = true,
            // D212：有存储过程 / 函数（`db.Ado.Proc` 可用）。
            SupportsStoredProcedure = true,
            // V80：Npgsql 接受 ReturnValue 方向但不回填（PG 的过程没有返回值概念）。
            SupportsReturnValueParameter = false,

            // V63：string_agg(x, s ORDER BY k) ⇒ ORDER BY 写在参数列表内、所有参数之后 ⇒ 支持函数内排序。
            SupportsStringAggOrderBy = true,
            // D141：`UPDATE … SET col = DEFAULT` 合法；额外实测：它是唯一接受 `= (DEFAULT)` 括号形态的方言。
            SupportsSetDefault = true,

            // D141：全默认行用 `INSERT INTO t DEFAULT VALUES`（RETURNING 排在它之后）。
            InsertDefaultValuesForm = InsertDefaultValuesForm.OmitColumns,

            // D178：bytea 能直接 = 比较（真库实测）。
            SupportsBinaryEquality = true,

            // D186：PostgreSQL 的 int/int 截断（真库实测 7/2 = 3）⇒ 不补截断。
            IntegerDivisionTruncates = true,

            // D188：PG 把 NULL 当最大值（ORDER BY 升序时 NULL 在最后），与 C# 的 Comparer<T>.Default 相反
            //   ⇒ 排序键是可空类型时要补 NULLS FIRST/LAST。
            NullsSortAsSmallest = false,

            // D364：DDL 语义。PostgreSQL 的 DDL 受事务保护（官方语义；本机 pg_hba 暂不允许
            //   测试客户端直连，真库验证见 D364 的待办）；支持 ALTER COLUMN；注释走 COMMENT ON。
            DdlImplicitCommit = false,
            SupportsAlterColumn = true,
            SupportsDdlComments = true,

            // D369：ALTER TABLE … RENAME TO / RENAME COLUMN；注释用 COMMENT ON 覆盖式赋值
            //   （不存在的注释直接写入，不需要先判断存在）⇒ 可单独改列注释。
            SupportsRename = true,
            AltersColumnComment = true,

            // D372：事后增删主键。ALTER TABLE … ADD / DROP CONSTRAINT 都支持；
            //   加主键同样要求列已 NOT NULL（PG 不会替你补）。
            AltersConstraints = true
        };
    }
}
