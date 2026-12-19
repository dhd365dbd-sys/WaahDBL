using WaahDBL.Dialect;

namespace WaahDBL.Providers.Sqlite
{
    /// <summary>
    /// SQLite 方言能力表。逐项依据见 <see cref="DialectCapabilities"/> 与
    /// <c>CrossDialect/01-CapabilityMatrixTests</c>（项数以那里的闸门为准）。
    /// <para>
    /// 逐项依据主计划 §3.2 能力矩阵的 SQLite 列；与 V13 勘误相关处单独标注。
    /// 能力表是"构建期否决或放行"的唯一依据，改动必须同时改 Golden 断言。
    /// </para>
    /// </summary>
    internal static class SqliteCapabilities
    {
        internal static readonly DialectCapabilities Instance = new DialectCapabilities
        {
            // SQLite 没有 OUTPUT 子句，但它有 RETURNING（3.35.0+）——
            // 两者在 WaahDBL 里语义不同：OUTPUT 是 SQL Server 形态、RETURNING 是 ANSI 形态。
            SupportsOutput = false,
            SupportsReturning = true,

            SupportsIntersect = true,
            SupportsExcept = true,

            // 无 LATERAL，因此也没有 APPLY 的等价改写目标。
            SupportsLateral = false,
            SupportsApply = false,

            // V13 勘误：SQLite 的多表 UPDATE 属 PG 派（UPDATE … FROM），需 3.33.0+，
            //          不可按"MySQL 派"标注。
            SupportsMultiTableUpdate = true,

            // V13 勘误：SQLite **没有**多表 DELETE（主计划曾误标 ✅，属纯事实错）。
            SupportsMultiTableDelete = false,

            SupportsCte = true,

            // 有 WITH RECURSIVE，且必须显式写 RECURSIVE 关键字。
            SupportsRecursiveWith = true,

            // 窗口函数自 3.25.0 起支持。
            SupportsWindowFunction = true,
            SupportsWindowRangeFrameOffset = true,
            SupportsWindowGroupsFrame = true,
            SupportsWindowFrameExclude = true,

            // Upsert 走 ON CONFLICT DO UPDATE（3.24.0+）。
            // ★ D222：分组元素只在部分数据库存在 —— SQLite 三种都没有（实机 3.41 实测：
            //   no such function: ROLLUP / CUBE / GROUPING、near "SETS"），本库**不做 UNION ALL 模拟**，
            //   因此一律构建期报错。将来若实现模拟，再把这里改成 true（并同时解决嵌套 / 投影 / 参数翻倍）。
            SupportsRollup = false,
            SupportsCube = false,
            SupportsGroupingSets = false,
            SupportsRollupWithPlainColumns = false,

            SupportsUpsert = true,
            // V80：SQLite 无存储过程，更谈不上 RETURN 值。
            SupportsReturnValueParameter = false,

            // ★ D166：Microsoft.Data.Sqlite 的 Async 方法都是「同步执行 + 已完成 Task」——
            //   文件库没有网络往返可等，驱动如实如此，不是 BUG。
            //   ⇒ 本库的 *Async 在 SQLite 上会同步阻塞调用线程；这里如实标注，不拦截、不模拟。
            //   上位机单机程序多用 SQLite，真需要 async 的宿主应注意这一点。
            SupportsTrueAsyncExecution = false,
            // V70：ON CONFLICT … DO UPDATE SET … WHERE … IS NOT … 可跳过无变化行。
            SupportsUpsertSkipUnchanged = true,
            SupportsKeylessConflictSkip = true,

            // D212：SQLite **没有存储过程**（连 CREATE PROCEDURE 语法都没有）。
            //   此前这个事实是 `ProcBuilder` 里的一句 `Dialect.Name == "Sqlite"`（违反 D37），
            //   改成能力位后，自定义/包装方言也能被正确拦下。
            SupportsStoredProcedure = false,

            // SQLite **没有 TRUNCATE 语句**。DELETE FROM t 与之不等价
            // （不重置自增、不加锁语义、事务日志行为不同），故为 false，不得降级。
            SupportsTruncate = false,

            // V69：无 TRUNCATE 语句，下面三个语义位无意义 —— 守卫在 SupportsTruncate=false
            //   处更早拦下，根本读不到这三格。标 false 只为让能力矩阵是完整的一张表
            //   （同 SupportsProcOutParameter 的「矩阵完整」原则）。
            TruncateImplicitCommit = false,
            TruncateRestartIdentity = false,
            TruncatePreserveIdentity = false,

            // V22：SQLite 的 RIGHT / FULL JOIN 自 **3.39.0**（2022-06）起才支持。
            //      本项目既有特性注释散标 3.24 / 3.25 / 3.33 / 3.35，本项要求最高 →
            //      统一把 SQLite 基线定为 3.39.0，故两项均为 true。
            //      注意：能力表是**编译期声明**，运行时探测不到宿主的 SQLite 版本；
            //      若实际链接低于 3.39.0 的 SQLite，需自行在业务侧回避这两类 JOIN。
            SupportsRightJoin = true,
            SupportsFullJoin = true,

            // V22 S3：三种 DML 的语句级 WITH 都在语句首；CTE 不能作 DML 目标。
            SupportsDmlStatementWith = true,
            SupportsDmlOnCte = false,


            // V29：递归 CTE 的两条方言事实（配死，不给用户配置入口）。
            RecursiveUnionDistinct = true,
            // ★ V42 订正（原 false）：SQLite 官方 lang_with §3 原文「The most common case is
            //   for there to be exactly one initial-select and exactly one recursive-select but
            //   more than one of each is allowed」⇒ 多个递归成员合法。复合 recursive-select
            //   自 **3.34.0**（2020-12-01）起支持；本项目 SQLite 基线 3.39.0 已满足。
            SupportsMultipleRecursiveMembers = true,
            // D235：无递归深度上限（实测 1200 层直接通过）。
            RecursionDepthLimit = RecursionDepthLimitForm.None,
            SupportsSavepoint = true,
            SupportsRollbackToSavepoint = true,
            SupportsReleaseSavepoint = true,

            // V73：SQLite 无原生批量通道，恒走多行 VALUES（事务安全但非原生），按 ✗ 处理。
            SupportsTransactionalBulk = false,

            // 无行级锁语法；SQLite 靠整库/表级锁，不存在 FOR UPDATE。
            SupportsForUpdate = false,

            // 无 NOLOCK 提示语法。
            SupportsNoLock = false,

            // V52：本就不实现 ILockDialect、FOR UPDATE 一律不渲染 ⇒ 无冲突。
            SupportsForUpdateWithGrouping = true,

            // V53：集合运算轴 —— 本就不实现 ILockDialect、FOR UPDATE 一律不渲染 ⇒ 无冲突 ⇒ true。
            SupportsForUpdateWithSetOperation = true,

            // V53：非顶层轴 —— 同上，不渲染 FOR UPDATE ⇒ 无冲突 ⇒ true。
            SupportsForUpdateInSubquery = true,

            // V32：SQLite 没有存储过程。本项对它无意义 —— ProcBuilder 的
            //    ThrowIfUnsupported 在更前面就拦掉了（用 Sqlite 调存储过程根本走不到这里）。
            //    标 false 只为让能力矩阵是完整的一张表，不代表「降级可用」。
            SupportsProcOutParameter = false,

            // V63：GROUP_CONCAT 的函数内 ORDER BY 要 3.44.0+（本机 3.41.2 真库实测报
            //   near "ORDER": syntax error），本项目 SQLite 基线取 3.39.0 ⇒ ✗。
            //   默认构建期否决，不静默丢排序（SQLite 官方不保证 GROUP_CONCAT 顺序）。
            SupportsStringAggOrderBy = false,
            // D141：SQLite 的 UPDATE **不支持** `SET col = DEFAULT`（真库实测 near "DEFAULT": syntax error），
            //   唯一出路是显式写默认值本身 ⇒ 构建期否决，不静默改成别的语义。
            SupportsSetDefault = false,

            // D141：全默认行用 `INSERT INTO t DEFAULT VALUES`（唯独它的 VALUES 里不许出现 DEFAULT 关键字）。
            InsertDefaultValuesForm = InsertDefaultValuesForm.OmitColumns,

            // D178：BLOB 能直接 = 比较（真库实测）。
            SupportsBinaryEquality = true,

            // D186：SQLite 的整数相除截断（真库实测 7/2 = 3）⇒ 不补截断。
            IntegerDivisionTruncates = true,

            // D364：DDL 语义。SQLite 的 DDL 受事务保护（实测建/删表可回滚）；
            //   没有 ALTER COLUMN（改列只能重建表）；没有表/列注释语法 ⇒ 两项均 false。
            DdlImplicitCommit = false,
            SupportsAlterColumn = false,
            SupportsDdlComments = false,

            // D369：RENAME COLUMN 需要 SQLite 3.25.0+（项目基线 3.41.2，SqliteDialect.cs 有实测记录）；
            //   RENAME TO 的 ALTER TABLE 形态则一直都有。
            //   AltersColumnComment 保持 false —— SQLite 根本没有注释语法，与 MySQL 的理由不同，
            //   这里连"会丢定义"的语法都不存在。
            SupportsRename = true,
            AltersColumnComment = false,

            // D372：SQLite **没有**任何 ALTER 增删约束的语句（ADD CONSTRAINT / DROP CONSTRAINT
            //   都不存在）。官方指定的是「建新表 → 灌数据 → 删旧表 → 改名」重建流程，
            //   而那是另一个特性（整表重建），不能在这里假装一句话就能加主键。
            //   保持 false ⇒ db.Ddl.AddPrimaryKey / DropPrimaryKey 在 SQLite 上构建期否决。
            AltersConstraints = false
        };
    }
}
