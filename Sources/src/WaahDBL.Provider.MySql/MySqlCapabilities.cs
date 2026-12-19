using WaahDBL.Dialect;

namespace WaahDBL.Providers.MySql
{
    /// <summary>
    /// MySQL 方言能力表。逐项依据见 <see cref="DialectCapabilities"/> 与
    /// <c>CrossDialect/01-CapabilityMatrixTests</c>（项数以那里的闸门为准）。
    /// <para>
    /// <b>版本基线：8.0.19</b>（D8 拍板）——避开已废弃的 <c>VALUES(col)</c> 写法，
    /// 只用 <c>INSERT … AS new … ON DUPLICATE KEY UPDATE</c> 形态。
    /// 注意矩阵中若干格依赖更高版本（见下方逐项标注）。
    /// </para>
    /// </summary>
    internal static class MySqlCapabilities
    {
        internal static readonly DialectCapabilities Instance = new DialectCapabilities
        {
            // MySQL 既无 OUTPUT 也无 RETURNING，自增回填只能靠 LAST_INSERT_ID()——
            // 而它与 OUTPUT 语义不同（只给最后一行），所以不是等价降级。
            SupportsOutput = false,
            SupportsReturning = false,

            // ⚠️ 需 8.0.31+；低于该版本应构建期抛（主计划 §3.3 例 2）。
            SupportsIntersect = true,
            SupportsExcept = true,

            // ⚠️ 需 8.0.14+。
            SupportsLateral = true,

            SupportsApply = false,

            SupportsMultiTableUpdate = true,
            SupportsMultiTableDelete = true,

            // ⚠️ 需 8.0+（CTE 与窗口函数同批引入）。
            SupportsCte = true,
            SupportsRecursiveWith = true,
            SupportsWindowFunction = true,
            SupportsWindowRangeFrameOffset = true,
            SupportsWindowGroupsFrame = false,
            SupportsWindowFrameExclude = false,

            // Upsert 走 ON DUPLICATE KEY UPDATE。
            // ⚠️ 它命中"任意"唯一键——表上有多个唯一约束时必须构建期抛（D5），
            //    这是 MySQL 独有的语义坑，其他四方言无此问题。
            // ★ D222：分组元素只在部分数据库存在 —— 本库**不做 UNION ALL 模拟**，缺就是构建期报错。
            //   MySQL：ROLLUP ✓，CUBE ✗，GROUPING SETS ✗
            SupportsRollup = true,
            SupportsCube = false,
            SupportsGroupingSets = false,
            SupportsRollupWithPlainColumns = false,

            SupportsUpsert = true,
            // V70：ON DUPLICATE KEY UPDATE 无 WHERE 过滤，无法在 SQL 层跳过无变化行 → false，
            //   由 UpsertCapabilityGuard 按 UnsupportedUpsertBehavior 处置（默认抛，可显式降级）。
            SupportsUpsertSkipUnchanged = false,
            SupportsKeylessConflictSkip = true,

            SupportsTruncate = true,

            // V69：TRUNCATE 是 DDL，隐式提交事务；原生就重置自增、无法保留。
            TruncateImplicitCommit = true,
            TruncateRestartIdentity = true,
            TruncatePreserveIdentity = false,

            // ⭐ V22：MySQL **语法层面就没有** FULL [OUTER] JOIN（只有 INNER / LEFT / RIGHT / CROSS），
            //    渲染出来必然报语法错，故 Full = false 并在构建期否决（JoinCapabilityGuard）。
            //    RIGHT JOIN 是有的 —— 两位必须分开表达，合成一位就写不出这一格。
            SupportsRightJoin = true,
            SupportsFullJoin = false,

            // V22 S3：UPDATE / DELETE 在语句首，INSERT 在"列清单后、SELECT 前"；
            // CTE 不能作 DML 目标（DML 目标必须是表或视图）。
            SupportsDmlStatementWith = true,
            SupportsDmlOnCte = false,


            // V29：递归 CTE 的两条方言事实（配死，不给用户配置入口）。
            RecursiveUnionDistinct = true,
            // ★ V42 订正（原 false）：MySQL 8.0 允许**多个递归成员**。官方 15.2.20 原文
            //   「Each `SELECT` part can itself be a union of multiple `SELECT` statements.」
            //   「If the recursive part has multiple query blocks, iterations of each query block
            //   are scheduled in unspecified order…」。旧判据引的「must reference the CTE only
            //   once」是**按 query block（每个递归 SELECT）**说的，误读了作用域 ⇒ 位值应为 true。
            SupportsMultipleRecursiveMembers = true,
            // D235：上限是会话变量 @@cte_max_recursion_depth（默认 1000），没有语句级写法。
            RecursionDepthLimit = RecursionDepthLimitForm.SessionOnly,
            SupportsSavepoint = true,
            SupportsRollbackToSavepoint = true,
            SupportsReleaseSavepoint = true,

            // V73：LOAD DATA LOCAL INFILE 在事务内隐式提交，原生通道不可用（经 SupportsTransactionalBulk 拦截）。
            SupportsTransactionalBulk = false,

            // ⚠️ FOR UPDATE … OF 列形态需 8.0+。
            SupportsForUpdate = true,

            SupportsNoLock = false,

            // V52：官方 SELECT 页对 FOR UPDATE 的限制只涉及 OF tbl_name 与
            //    CREATE TABLE … SELECT，未列出分组 / 去重限制（= 未设限）。
            SupportsForUpdateWithGrouping = true,

            // V53：集合运算轴 —— 官方 UNION 页原文「Locking clauses (FOR UPDATE, LOCK IN SHARE
            //    MODE) are allowed only in non-UNION queries… This statement is no longer accepted
            //    as valid: SELECT 1 FOR UPDATE UNION SELECT 1 FOR UPDATE;」（报文 ER_WRONG_USAGE
            //    1221；worklog WL#8083 承认该组合原是被"误允许"的）⇒ false。
            //    ★ 与上一行并存恰好证明这两条轴**互不重叠**：MySQL 在「分组」轴宽松（官方未设限）、
            //      在「集合运算」轴严格 ⇒ 合并成一位必然错一格。
            SupportsForUpdateWithSetOperation = false,

            // V53：非顶层轴 —— 官方锁读页原文「A locking read clause in an outer statement does
            //    not lock the rows of a table in a nested subquery unless a locking read clause is
            //    also specified in the subquery.」，并给出 SELECT * FROM t1
            //    WHERE c1 = (SELECT c1 FROM t2 FOR UPDATE) FOR UPDATE; ⇒ **允许**（且是推荐做法）
            //    ⇒ true。
            SupportsForUpdateInSubquery = true,

            // V32：存储过程 OUT/INOUT 参数 —— MySQL ✗。
            //    它的 CALL 取 OUT 要「三条语句 + 会话变量」（CALL …; SELECT @var），
            //    而 ExecuteWithOutput<T> 只发一次 ExecuteNonQuery，语义装不下。
            SupportsProcOutParameter = false,
            // D212：**有**存储过程（`CALL` 可用）；只是取不回 OUT 参数 —— 与上一位是两件事。
            SupportsStoredProcedure = true,

            // V80：MySqlConnector 接受 ReturnValue 方向但**不回填**（静默给 null）
            //    ⇒ 由 ParameterDirectionGuard 在绑参阶段否决。
            SupportsReturnValueParameter = false,

            // V63：GROUP_CONCAT(x ORDER BY k SEPARATOR s) ⇒ ORDER BY 在 SEPARATOR 之前 ⇒ 支持函数内排序。
            SupportsStringAggOrderBy = true,
            // D141：`UPDATE … SET col = DEFAULT` 合法。
            SupportsSetDefault = true,

            // D141：MySQL 不认 `DEFAULT VALUES`（语法错），全默认行只能写空列清单 `() VALUES ()`。
            InsertDefaultValuesForm = InsertDefaultValuesForm.EmptyParens,

            // D178：blob / longblob 能直接 = 比较（真库实测）。
            SupportsBinaryEquality = true,

            // D186：MySQL 的 `/` 是**精确除法**（真库实测 7/2 → 3.5000，列类型 decimal），
            //   而 C# 的 int/int 向零截断 ⇒ 渲染器要补 TRUNCATE(a / b, 0)。
            IntegerDivisionTruncates = false,

            // D364：DDL 语义。MySQL 的每条 DDL 都隐式提交当前事务（实测 DDL 之后的 DML
            //   再 Rollback 也不回滚、不报错）⇒ 事务内调用由守卫拒绝。
            //   支持 ALTER/MODIFY COLUMN；注释内联在列定义 / 表尾。
            DdlImplicitCommit = true,
            SupportsAlterColumn = true,
            SupportsDdlComments = true,

            // D369：RENAME TABLE / ALTER TABLE … RENAME COLUMN 都支持。
            //   AltersColumnComment 刻意保持 false：MySQL 改列注释只能走 MODIFY COLUMN，
            //   而 MODIFY 强制重写完整列定义 —— 只传注释会静默丢掉类型 / 可空 / 默认值 / 自增。
            //   「建表时能写注释」和「事后能单独改注释」是两件事，不能共用一个能力位。
            SupportsRename = true,
            AltersColumnComment = false,

            // D372：事后增删主键。加主键是 ALTER TABLE … ADD [CONSTRAINT x] PRIMARY KEY；
            //   删主键是 ALTER TABLE … DROP PRIMARY KEY —— **不接受约束名**（MySQL 的主键名
            //   永远是 PRIMARY），所以加的时候给的 symbol 只是装饰，删的时候根本用不到它。
            //   这就是 MySQL 上这一族「能用但名字不兑现」，与 AltersColumnComment 是两类问题。
            AltersConstraints = true,
        };
    }
}
