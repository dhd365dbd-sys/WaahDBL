using WaahDBL.Dialect;

namespace WaahDBL.Providers.SqlServer
{
    /// <summary>
    /// SQL Server 方言能力表。逐项依据见 <see cref="DialectCapabilities"/> 与
    /// <c>CrossDialect/01-CapabilityMatrixTests</c>（项数以那里的闸门为准）。
    /// <para>
    /// 版本基线：2012+（<c>OFFSET … FETCH</c> 与 <c>CONCAT</c> 的下限）。
    /// </para>
    /// </summary>
    internal static class SqlServerCapabilities
    {
        internal static readonly DialectCapabilities Instance = new DialectCapabilities
        {
            // OUTPUT 是 SQL Server 的独门形态：它是行级触发器式的返回，
            // 与 PG/SQLite 的 RETURNING 语义相近但不等价，故两个标志分开表达。
            SupportsOutput = true,
            SupportsReturning = false,

            SupportsIntersect = true,
            SupportsExcept = true,

            // LATERAL 在 SQL Server 里的等价物就是 APPLY，两者同时为 true。
            SupportsLateral = true,
            SupportsApply = true,

            SupportsMultiTableUpdate = true,
            SupportsMultiTableDelete = true,

            SupportsCte = true,

            // 与 PG/MySQL/SQLite 不同：SQL Server 的递归 CTE **不写** RECURSIVE 关键字。
            SupportsRecursiveWith = true,

            SupportsWindowFunction = true,
            SupportsWindowRangeFrameOffset = false,
            SupportsWindowGroupsFrame = false,
            SupportsWindowFrameExclude = false,

            // V11 立项：默认走两段式（UPDATE … WITH (UPDLOCK, HOLDLOCK) + @@ROWCOUNT 判断），
            // MERGE 降为显式可选策略且强制 HOLDLOCK（D16）。
            // ★ D222：分组元素只在部分数据库存在 —— 本库**不做 UNION ALL 模拟**，缺就是构建期报错。
            //   SqlServer：ROLLUP ✓，CUBE ✓，GROUPING SETS ✓
            SupportsRollup = true,
            SupportsCube = true,
            SupportsGroupingSets = true,
            SupportsRollupWithPlainColumns = true,

            SupportsUpsert = true,
            // V70：Upsert 能否在 SQL 层跳过无变化行 —— MERGE 的 WHEN MATCHED AND 条件可表达。
            SupportsUpsertSkipUnchanged = true,
            // 无键冲突跳过只能走 MERGE … ON <键>，必须有匹配键 ⇒ 构建期拒（见 DialectCapabilities 注释）。
            SupportsKeylessConflictSkip = false,
            SupportsTruncate = true,

            // V69：TRUNCATE 的语义事实（守卫 TruncateCapabilityGuard 的依据）。
            //   可回滚、不隐式提交事务；原生就重置自增、无法保留。
            TruncateImplicitCommit = false,
            TruncateRestartIdentity = true,
            TruncatePreserveIdentity = false,

            // V22：RIGHT / FULL JOIN 语法齐备。
            SupportsRightJoin = true,
            SupportsFullJoin = true,

            // V22 S3：三种 DML 的语句级 WITH 都落在语句首；且可更新 CTE → 能直接对 CTE 做 DML。
            SupportsDmlStatementWith = true,
            SupportsDmlOnCte = true,


            // V29：递归 CTE 的两条方言事实（配死，不给用户配置入口）。
            RecursiveUnionDistinct = false,
            SupportsMultipleRecursiveMembers = true,
            // D235：OPTION (MAXRECURSION n)，默认 100，允许 0–32767（0 = 无上限）。
            RecursionDepthLimit = RecursionDepthLimitForm.StatementHint,
            SupportsSavepoint = true,            // SAVE TRAN
            SupportsRollbackToSavepoint = true,  // ROLLBACK TRAN
            SupportsReleaseSavepoint = false,    // 无 RELEASE SAVEPOINT 语法

            // V73：三参 SqlBulkCopy(conn, SqlBulkCopyOptions.Default, (SqlTransaction)tx) 显式挂事务，可参与原子性。
            SupportsTransactionalBulk = true,

            SupportsForUpdate = true,            // 表级提示（UPDLOCK, ROWLOCK）；★ V51 删 HOLDLOCK（≡ SERIALIZABLE，过严 ≠ 等价）
            SupportsNoLock = true,               // 唯一原生支持 NOLOCK 的方言

            // V52：UPDLOCK 是表级提示，与分组 / 去重 / 聚合无互斥关系。
            SupportsForUpdateWithGrouping = true,

            // V53：集合运算轴 —— SQL Server 走**表级提示** WITH (UPDLOCK, ROWLOCK)，
            //    与 UNION / INTERSECT / EXCEPT 无互斥关系（T-SQL 未设此类限制）⇒ true。
            SupportsForUpdateWithSetOperation = true,

            // V53：非顶层轴 —— 表级提示不受「只能顶层 SELECT」约束 ⇒ true。
            SupportsForUpdateInSubquery = true,

            // V32：存储过程 OUT/INOUT 参数（ProcBuilder.Out<T> + ExecuteWithOutput<T>）。
            SupportsProcOutParameter = true,
            // D212：有存储过程（`db.Ado.Proc` 可用）。
            SupportsStoredProcedure = true,
            // V80：SqlCommand 会把 RETURN 写进 Direction=ReturnValue 的参数。
            SupportsReturnValueParameter = true,

            // ★ V90：SQL Server 的 AVG 返回**输入类型** —— AVG(int 列) 直接截断小数。
            //   实测 AVG(1,2) = 1（其余四家都是 1.5）。Average 在整型列上会补 `* 1.0`。
            AverageOverIntegralTruncates = true,

            // SUM(int) 在 SQL Server 上返回 int：两行各 15 亿相加就 Arithmetic overflow
            // （PG 返回 bigint / MySQL 返回 DECIMAL / Oracle NUMBER / SQLite integer）。
            // 为真时 Sum 在整型源列上补 `* 1.0`，让库侧按小数求和 —— 与签名 decimal 一致。
            SumOfIntegralOverflows = true,

            // V63：STRING_AGG(x, s) WITHIN GROUP (ORDER BY k)（SQL Server 2017+）⇒ 支持函数内排序。
            SupportsStringAggOrderBy = true,
            // D141：`UPDATE … SET col = DEFAULT` 合法（真库实测：列回到默认值）。
            SupportsSetDefault = true,

            // D141：全默认行用 `INSERT INTO t DEFAULT VALUES`（实测可带 OUTPUT：`… OUTPUT inserted.id DEFAULT VALUES`）。
            InsertDefaultValuesForm = InsertDefaultValuesForm.OmitColumns,

            // D178：varbinary / image 都能直接 = 比较（真库实测）。
            SupportsBinaryEquality = true,

            // D186：SQL Server 的 int/int 截断（真库实测 7/2 = 3）⇒ 不补截断。
            IntegerDivisionTruncates = true,

            // D364：DDL 语义。SQL Server 的 DDL 受事务保护（实测建/删表与 DML 一起回滚）；
            //   支持 ALTER COLUMN；注释走 sys.sp_addextendedproperty。
            DdlImplicitCommit = false,
            SupportsAlterColumn = true,
            SupportsDdlComments = true,

            // D369：改名走 sys.sp_rename（@objtype 必须显式给 'OBJECT' / 'COLUMN'）。
            //   改列注释走扩属性 sp_updateextendedproperty（属性不存在时回退 add）—— 能单独改，不重写列定义。
            SupportsRename = true,
            AltersColumnComment = true,

            // D372：事后增删主键。SQL Server 有 ALTER TABLE … ADD / DROP CONSTRAINT。
            //   ★ 加主键要求目标列已是 NOT NULL、表上没有第二个主键 —— 那是数据库的事实，
            //   本库不预检（预检要读目录 + 行数，且与执行之间仍有窗口），交给数据库报错。
            AltersConstraints = true
        };
    }
}
