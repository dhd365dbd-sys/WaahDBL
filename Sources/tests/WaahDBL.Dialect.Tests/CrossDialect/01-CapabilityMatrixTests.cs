using System.Reflection;
using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// 能力矩阵逐格断言：59 项 bool 标志 × 5 方言 = 295 格（另 2 项枚举能力位
    /// <c>InsertDefaultValuesForm</c> / <c>RecursionDepthLimit</c> 由各自专项用例断言）。
    /// <para>
    /// <b>矩阵即测试</b>——能力表是"构建期放行/否决"的唯一依据，
    /// 改一个布尔值就会改变某条 API 链的生死。把它整张写成断言，
    /// 好处是任何一处改动都会在这里显形，而不是等到某个方言上跑出奇怪 SQL 才发现。
    /// </para>
    /// <para>列序固定为主计划 §3.2 的顺序：SQL Server ｜ PostgreSQL ｜ MySQL ｜ Oracle ｜ SQLite。</para>
    /// </summary>
    public class CapabilityMatrixTests
    {
        private static IDialect[] All()
        {
            return new IDialect[]
            {
                new SqlServerDialect(),
                new PostgreSqlDialect(),
                new MySqlDialect(),
                new OracleDialect(),
                new SqliteDialect()
            };
        }

        [Fact]
        public void 能力表字段总数_必须是61()
        {
            // 这条是防漂移的闸门：新增/删除能力标志时，本矩阵必须同步更新。
            // 主计划 §3.1 口径 = 13 域能力 + 4 事务能力 + 2 锁能力；
            // V22 §9.7 追加 2 项连接能力（RIGHT / FULL JOIN）→ 21；
            // V22 S3 再追加 2 项 CTE × DML 组合能力（StatementWith / DmlOnCte）→ 23；
            // V29 §6.1 再追加 2 项递归 CTE 事实（RecursiveUnionDistinct /
            // SupportsMultipleRecursiveMembers，按方言配死、不给用户配置入口）→ 25；
            // V32 再追加 1 项存储过程能力（SupportsProcOutParameter）→ 26；
            // ★ P22 **删除** 1 项：SupportsExplicitBegin（事务）→ 25。
            //   它从设立起零消费，而「开事务」的权威是 DbConnection.BeginTransaction；
            //   方言侧不再翻译 BEGIN（那正是 Bug1 双开的来源）⇒ 没有 API 就不留位。
            // ★ V52 批次 B 再追加 1 项锁能力（SupportsForUpdateWithGrouping）→ 26。
            //   它**有 API**（`IFrom.Lock`）⇒ 不违反「能力矩阵必须等于实际能调到的 API」；
            //   语义 = 「FOR UPDATE 能否与 GROUP BY / HAVING / DISTINCT / 聚合同处一条语句」，
            //   PG / Oracle 为 false（PG 官方 "cannot be used with aggregation"；Oracle ORA-02014），
            //   由 Expressions/LockAggregationGuard 在构建期否决。
            // ★ V53 再追加 2 项锁能力（SupportsForUpdateWithSetOperation /
            //   SupportsForUpdateInSubquery）→ 28。两项同样**有 API**（`IFrom.Lock`），
            //   也各有真实消费点（Expressions/LockScopeGuard 的两个方法 + 五家渲染器的
            //   `RenderForUpdate` 深度判定）：
            //   ① 集合运算轴 = 「FOR UPDATE 能否与 UNION / INTERSECT / EXCEPT 同处一句」
            //      （PG / MySQL / Oracle 三家官方明文禁止）；
            //   ② 非顶层轴 = 「FOR UPDATE 能否落在 CTE 定义体 / 派生表 / 子查询里」
            //      （只有 Oracle 官方禁止，PG / MySQL 反而明文允许并阐述语义）。
            //   ★ 为什么是 2 项而不是 1 项：两条轴**互不重叠** —— MySQL 在分组轴宽松、
            //     在集合运算轴严格，合并必错一格（详见 DialectCapabilities 的逐项注释）。
            // ★ V63 再追加 1 项字符串聚合能力（SupportsStringAggOrderBy）→ 29。
            //   它**有 API**（Sql.StringAgg 的三参重载）+ **有真实消费点**
            //   （SqliteRenderer.RenderStringAgg）⇒ 不违反「能力矩阵必须等于实际能调到的 API」；
            //   语义 = 「字符串聚合能否带函数内 ORDER BY」。四家为 true，**只有 SQLite 为 false**
            //   （GROUP_CONCAT 的函数内 ORDER BY 要 3.44.0+，本项目基线 3.39）。
            // ★ V69 再追加 3 项 TRUNCATE 语义能力（TruncateImplicitCommit /
            //   TruncateRestartIdentity / TruncatePreserveIdentity）→ 32。
            //   三者**有 API**（db.Truncate<T>）+ **有真实消费点**（TruncateCapabilityGuard.Resolve
            //   的三步判定）⇒ 不违反「能力矩阵必须等于实际能调到的 API」。
            //   ★ 为什么从守卫里「硬编码方言名」收口到能力位：散落成字符串比较，加第六种方言必漏改
            //     （同 SupportsProcOutParameter V32 的收口理由）。
            // ★ V70 再追加 1 项 UPSERT 语义能力（SupportsUpsertSkipUnchanged）→ 33。
            //   它**有 API**（UpsertBuilder.OnlyUpdateWhenChanged）+ **有真实消费点**
            //   （UpsertCapabilityGuard.Resolve 的 skipUnchanged 裁决）⇒ 不违反「能力矩阵必须等于实际能调到的 API」。
            //   语义 = 「UPSERT 能否在 SQL 层表达『跳过无变化行』」。四家为 true，
            //   只有 MySQL 为 false（其 ODKU 无 WHERE 子句、无法在 SQL 层判断旧值是否变化）。
            // ★ V73 再追加 1 项批量事务能力（SupportsTransactionalBulk）→ 34。
            //   它**有 API**（IBulkInsertDialect.BulkInsert 的 DbTransaction 参数）+ **有真实消费点**
            //   （InsertBuilder.ExecuteBulk / ExecuteBulkInTransaction 的通道选择）⇒ 不违反「能力矩阵必须等于实际能调到的 API」。
            //   语义 = 「原生批量通道在传入事务时能否真正参与其原子性」。
            //   SQL Server（三参 SqlBulkCopy 显式挂事务）/ PostgreSQL（COPY 并入连接当前事务）/
            //   Oracle（命令绑 Transaction）为 true；MySQL（LOAD DATA LOCAL INFILE 隐式提交）/
            //   SQLite（无原生通道，恒走多行 VALUES）为 false。
            // ★ V74 再追加 2 项窗口帧能力（SupportsWindowRangeFrameOffset /
            //   SupportsWindowGroupsFrame）→ 36。两者**都有 API**（Sql.Frame.Range.* /
            //   Sql.Frame.Groups.*）+ **都有真实消费点**（SqlExpressionTranslator.ValidateWindowFrame
            //   的构建期否决）⇒ 不违反「能力矩阵必须等于实际能调到的 API」。
            //   依据是五库实测 + 官方文档：
            //   ① RANGE 带偏移：只有 SQL Server 不支持（"RANGE is only supported with
            //      UNBOUNDED and CURRENT ROW window frame delimiters"）；
            //   ② GROUPS：SQL Server（语法错）与 MySQL（"doesn't yet support 'GROUPS'"）不支持，
            //      MySQL 8.4 手册的 frame_units 确实只有 {ROWS | RANGE}。
            //   ★ 为什么不合并成一项「帧通用能力」：两条轴正交 —— MySQL 支持 RANGE 偏移却不支持 GROUPS，
            //     合并必错一格（与 V53 两项锁能力的拆分理由相同）。
            // ★ V80 再追加 1 项参数方向能力（SupportsReturnValueParameter）→ 38。
            //   它**有 API**（ParameterSpec.ReturnValue()）+ **有真实消费点**
            //   （ParameterDirectionGuard 的绑参阶段否决），且是真方言事实：
            //   实测只有 SQL Server 的 SqlCommand 会回填 RETURN 值；MySQL / PG / Oracle / SQLite
            //   都**接受**该方向、执行成功、值永远 null ⇒ 能力位为 false 时由守卫拦下。
            // ★ V75 再追加 1 项帧排除能力（SupportsWindowFrameExclude）→ 37。
            //   它**有 API**（SqlFrame.ExcludeCurrentRow/Group/Ties/NoOthers）+ **有真实消费点**
            //   （ValidateWindowFrame 的构建期否决）⇒ 不违反「能力矩阵必须等于实际能调到的 API」。
            //   PG / Oracle / SQLite 为 true；SQL Server（"Incorrect syntax near 'EXCLUDE'"）与
            //   MySQL（"doesn't yet support 'EXCLUDE'"）为 false —— 连 NO OTHERS 也语法错。
            // ★ D141 再追加 2 项「默认值」能力 → 40：
            //   ① SupportsSetDefault：`UPDATE … SET col = DEFAULT` 是否合法（SQLite 为 false）；
            //   ② InsertDefaultValuesForm：全默认行的写法类别（枚举，五家三种）。
            //   两项都**有 API**（SetDefault / DefaultValues）+ **有真实消费点**
            //   （DefaultValueGuard 的构建期否决、构建器的「要不要补列清单」）。
            // ★ D166 再追加 1 项异步能力（SupportsTrueAsyncExecution）→ 41。
            //   它**有 API**（ISetQuery / ITerminal 的 *Async 方法）+ **有真实消费点**
            //   （调用方自查；库本身不拦截也不模拟）⇒ 不违反「能力矩阵必须等于实际能调到的 API」。
            //   语义 = 「该驱动是否提供真正的异步 I/O」。四家为 true；
            //   **SQLite 为 false** —— Microsoft.Data.Sqlite 的 *Async 方法都是
            //   「同步执行 + 已完成 Task」（文件库没有网络往返可等），驱动如实如此。
            // ★ D178 再追加 1 项类型能力（SupportsBinaryEquality）→ 43。
            //   它**有 API**（任何 `byte[]` 列的 `==` / `!=`）+ **有真实消费点**
            //   （Expressions/BinaryComparisonGuard 在构建期否决 Oracle 上的按值比较）⇒
            //   不违反「能力矩阵必须等于实际能调到的 API」。
            // ★ D186 再加 2 项语义能力（IntegerDivisionTruncates / SupportsEmptyString）→ 45。
            //   两项都**有 API**（`/` 与字符串相等比较）且**有真实消费点**
            //   （五家渲染器的整数除法截断、Expressions/EmptyStringComparisonGuard 的构建期否决）。
            // ★ D212 再追加 1 项存储过程能力（SupportsStoredProcedure）→ 48。
            //   它**有 API**（`db.Ado.Proc(name)`）+ **有真实消费点**（ProcBuilder.ThrowIfUnsupported）
            //   ⇒ 不违反「能力矩阵必须等于实际能调到的 API」。
            //   语义 = 「该库有没有存储过程」；SQLite 为 false。此前这个事实是
            //   `Dialect.Name == "Sqlite"` 一句字符串比较（违反 D37），自定义方言会绕过。
            //   注意与 SupportsProcOutParameter 的分工：本项问「有没有过程」，
            //   那位问「取不取得到 OUT/INOUT」—— MySQL 是「有过程、取不回 OUT」。
            // ★ D222 再追加 4 项分组元素能力（SupportsRollup / SupportsCube / SupportsGroupingSets /
            //   SupportsRollupWithPlainColumns）→ 52。第 4 项来自真库实测：MySQL 的 WITH ROLLUP 只作用于
            //   全部列，「部分 ROLLUP」会多一行总计 ⇒ 语义不同，必须单独一位。
            //   三项都**有 API**（`GroupBy` 数组里的 Sql.Rollup / Sql.Cube / Sql.GroupingSet），
            //   也各有真实消费点（`SqlExpressionTranslator.EnsureGroupingElementSupported`）。
            //   注意这三项**不是写法差异、而是有没有**：本库不做 UNION ALL 模拟，缺就是构建期报错。
            //   SQLite 三项全 false；MySQL 只有 Rollup（后缀写法）。
            // ★ D235 再追加 1 项递归深度形态（RecursionDepthLimit，三值枚举）→ 53。
            //   它**有 API**（`ctes["x"].WithMaxRecursion(n)`）+ **有真实消费点**
            //   （`CteBody.WithMaxRecursion` 分三路处置；`SqlServerRenderer.AppendMaxRecursionOption`
            //   渲染 OPTION (MAXRECURSION n)）⇒ 不违反「能力矩阵必须等于实际能调到的 API」。
            //   为什么是枚举而不是 bool：要区分「有上限且可从 SQL 调（SS）」「有上限但只能按会话设
            //   （MySQL）」「根本没有上限（PG/Oracle/SQLite）」三种处置 —— 两个 bool 会多出一个
            //   无意义的组合，诱导二次判断。与 InsertDefaultValuesForm 同一理由。
            // ★ P37 再追加 1 项数值能力（SumOfIntegralOverflows）→ 54。
            //   它**有 API**（`Sum(Expression<Func<T, decimal>>)`）+ **有真实消费点**
            //   （ScalarAggregate 与 SqlExpressionTranslator 的聚合参数位各补一次 `* 1.0`）
            //   ⇒ 不违反「能力矩阵必须等于实际能调到的 API」。
            //   语义 = 「SUM(整型列) 返回整型、可能溢出」：SQL Server 为 true（两行各 15 亿即
            //   Arithmetic overflow），其余四家返回宽类型（bigint / DECIMAL / NUMBER / integer）。
            //   与 AverageOverIntegralTruncates 分成两位：一个是截断小数，一个是溢出，处置不同。
            // ★ D364 再追加 3 项 DDL 能力 → 57：
            //   ① DdlImplicitCommit：该库的 DDL 是否隐式提交当前事务（真库实测 2026-12-04：
            //      MySQL 每条 DDL 隐式提交、DDL 之后的 Rollback 静默无效；Oracle 之前的 DML 被提交）。
            //      DdlCapabilityGuard 据此在事务内拒绝 —— MySQL / Oracle 为 true，其余 false。
            //   ② SupportsAlterColumn：能否在 ALTER TABLE 里改列定义；SQLite 只能加列 / 删列 → false。
            //   ③ SupportsDdlComments：有没有表 / 列注释语法；SQLite 没有 → false。
            //   三项都**有 API**（db.Ddl）+ **有真实消费点**（DdlCapabilityGuard / DdlApi.BuildAlterColumn）。
            // ★ D369 再追加 2 项 DDL 能力 → 59：
            //   ① SupportsRename：能否改表名 / 列名；五家全 true（SQLite 的 RENAME COLUMN 需 3.25+，
            //      项目基线 3.41.2）。消费点 = DdlCapabilityGuard.EnsureRenameSupported + db.Ddl.Rename*。
            //   ② AltersColumnComment：能否**单独**改已有列的注释；MySQL / SQLite 为 false。
            //      它刻意不并入 SupportsDdlComments —— MySQL 建表时能写注释、事后改不了列注释，
            //      一个 bool 会把两件事捆死。消费点 = EnsureAlterColumnCommentSupported + db.Ddl.SetColumnComment。
            // ★ D372 再追加 1 项 DDL 能力 → 60：
            //   AltersConstraints：能否**事后**增删表级约束（当前消费点是主键）。
            //   SS / PG / MySQL / Oracle 为 true（都有 ALTER TABLE … ADD / DROP CONSTRAINT；
            //   MySQL 的删主键是 DROP PRIMARY KEY，语法不同但同样一句话）；
            //   **SQLite 为 false** —— 它没有任何 ALTER 增删约束的语句，官方做法是重建整表。
            //   刻意不并入 SupportsAlterColumn：改列与改约束是两个语法族，
            //   将来若有方言只能重建表改列却能加约束，一个 bool 会把两件事捆死。
            // ★ D392 再追加 1 项 DML 能力 → 61：
            //   SupportsKeylessConflictSkip：INSERT 能否用「无冲突目标」的写法跳过任意唯一冲突
            //   （InsertBuilder.IgnoreConflicts()）。PG / SQLite（ON CONFLICT DO NOTHING）/
            //   MySQL（ON DUPLICATE KEY UPDATE 同值空操作）为 true；SQL Server / Oracle 为 false
            //   （它们的冲突跳过只能走 MERGE … ON <键>，无键表达不了 ⇒ InsertConflictGuard 构建期拒）。
            PropertyInfo[] properties = typeof(DialectCapabilities).GetProperties();

            Assert.Equal(61, properties.Length);
        }

        [Fact]
        public void 能力矩阵_逐格断言()
        {
            // ⚠️ 注意第一行：主计划 §3.2 把 PG 的 SupportsOutput 标为「✅ (UPDATE/DELETE)」，
            //    但 PG 的 SupportsReturning 同样是 ✅ —— 两个标志在 PG 上语义重复了。
            //    本实现采用互斥语义：SupportsOutput = SQL Server 的 OUTPUT 专有形态，
            //    SupportsReturning = ANSI 的 RETURNING 子句。故 PG 为 (Output=false, Returning=true)。
            //    这是一处「实现与主计划矩阵的显式偏离」，已记入账本待拍板（D56）。
            // ★ P37 补齐（此前 45 行 vs 51 项 bool 能力位，闸门"53"名不副实）：
            //   这 6 项一直有实现、有消费点，却从没被逐格钉住 —— 改坏了没人发现。
            //   列序同下：SS｜PG｜MySQL｜Oracle｜SQLite。
            //   SupportsReturnValueParameter：只有 SQL Server 的过程能带 RETURN（其余靠 OUT）。
            AssertRow("SupportsReturnValueParameter", true, false, false, false, false);
            //   SupportsSetDefault：`SET c = DEFAULT`；SQLite 不支持该形态。
            AssertRow("SupportsSetDefault", true, true, true, true, false);
            //   ROLLUP / CUBE / GROUPING SETS：SQLite 全无；MySQL 只有 ROLLUP（无 CUBE、无 GROUPING SETS）。
            AssertRow("SupportsRollup", true, true, true, true, false);
            AssertRow("SupportsCube", true, true, false, true, false);
            AssertRow("SupportsGroupingSets", true, true, false, true, false);
            //   SupportsRollupWithPlainColumns：MySQL 的 WITH ROLLUP 只作用于全部列，
            //   「部分 ROLLUP」会多一行总计 ⇒ 语义不同（D222 真库实测）。
            AssertRow("SupportsRollupWithPlainColumns", true, true, false, true, false);

            AssertRow("SupportsOutput", true, false, false, false, false);
            AssertRow("SupportsReturning", false, true, false, false, true);
            AssertRow("SupportsIntersect", true, true, true, true, true);
            AssertRow("SupportsExcept", true, true, true, true, true);
            // Oracle 12c+ 的横向连接是 CROSS/OUTER APPLY（无 LATERAL 关键字）—— V89 B0 订正。
            AssertRow("SupportsLateral", true, true, true, false, false);
            AssertRow("SupportsApply", true, false, false, true, false);
            AssertRow("SupportsMultiTableUpdate", true, true, true, false, true);
            AssertRow("SupportsMultiTableDelete", true, true, true, false, false);
            AssertRow("SupportsCte", true, true, true, true, true);
            AssertRow("SupportsRecursiveWith", true, true, true, true, true);
            AssertRow("SupportsWindowFunction", true, true, true, true, true);
            AssertRow("SupportsWindowRangeFrameOffset", false, true, true, true, true);
            AssertRow("SupportsWindowGroupsFrame", false, true, false, true, true);
            AssertRow("SupportsWindowFrameExclude", false, true, false, true, true);
            AssertRow("SupportsUpsert", true, true, true, true, true);
            AssertRow("SupportsTruncate", true, true, true, true, false);
            // ★ V69 新增三项 TRUNCATE 语义能力（守卫 TruncateCapabilityGuard 的依据，列序 SS｜PG｜MySQL｜Oracle｜SQLite）。
            //   ① TruncateImplicitCommit：TRUNCATE 是否隐式提交事务 —— MySQL / Oracle 是 DDL（true），
            //      SS / PG 可回滚（false）；SQLite 无 TRUNCATE（false）。
            //   ② TruncateRestartIdentity：能否重置自增 —— 只有 Oracle 不回收 SEQUENCE（false）。
            //   ③ TruncatePreserveIdentity：能否保留自增 —— SS / MySQL 原生就重置（false）。
            //   ★ ②③ 是两条互不重叠的轴（Oracle Restart✗/Preserve✓ 与 MySQL Restart✓/Preserve✗ 恰好相反），
            //     合成一位无法表达这两格 —— 同 SupportsRightJoin / SupportsFullJoin 的分位理由。
            AssertRow("TruncateImplicitCommit", false, false, true, true, false);
            AssertRow("TruncateRestartIdentity", true, true, true, false, false);
            AssertRow("TruncatePreserveIdentity", false, true, false, true, false);

            // V22 新增的连接能力。RIGHT 五家齐备（SQLite 自 3.39.0 起，本项目基线即该版本）；
            // FULL 独缺 MySQL —— 它**语法层面就没有** FULL [OUTER] JOIN，
            // 故标 false 并由 JoinCapabilityGuard 构建期否决（不自动改写成 LEFT ∪ RIGHT 的 UNION）。
            AssertRow("SupportsRightJoin", true, true, true, true, true);
            AssertRow("SupportsFullJoin", true, true, false, true, true);

            // V22 S3 新增的 CTE × DML 组合能力。
            // 第一项只问"能否承载"，五家齐备 —— 位置差异（MySQL 的 INSERT 在列清单后、
            // Oracle 的全部形态靠"下沉"）属渲染器实现细节，不上升为能力位，否则 Oracle 会被误判。
            // 第二项对应主计划 §四 档三"直接对 CTE 做 DML"，只有 SQL Server 的 CTE 可更新；
            // S3 只落位，消费者是 S4 的 UpdateBuilder / DeleteBuilder.OnCte。
            AssertRow("SupportsDmlStatementWith", true, true, true, true, true);
            AssertRow("SupportsDmlOnCte", true, false, false, false, false);
            // V29：递归 CTE 的两条方言事实（SS / PG / MySQL / Oracle / SQLite）。
            // ★ V42 订正：SupportsMultipleRecursiveMembers 的 MySQL / SQLite 由 false 改 true
            //   （官方实证：MySQL「Each SELECT part can itself be a union of multiple SELECT
            //   statements.」；SQLite「more than one of each is allowed」，3.34.0+）。
            AssertRow("RecursiveUnionDistinct", false, true, true, false, true);
            AssertRow("SupportsMultipleRecursiveMembers", true, false, true, false, true);

            // P22（Bug1 甲案）：原 SupportsExplicitBegin 能力位已删除 —— 它从设立起零消费，
            // 且「开事务」的权威是 DbConnection.BeginTransaction，方言侧不需要这个位。
            AssertRow("SupportsSavepoint", true, true, true, true, true);
            AssertRow("SupportsRollbackToSavepoint", true, true, true, true, true);
            AssertRow("SupportsReleaseSavepoint", false, true, true, false, true);
            // ★ V73 新增：原生批量通道能否在传入事务时真正参与其原子性（列序 SS｜PG｜MySQL｜Oracle｜SQLite）。
            AssertRow("SupportsTransactionalBulk", true, true, false, true, false);
            AssertRow("SupportsForUpdate", true, true, true, true, false);
            AssertRow("SupportsNoLock", true, false, false, false, false);
            // ★ V52 批次 B 新增：FOR UPDATE 能否与 GroupBy / Having / Distinct / 聚合同处一句。
            //   PG / Oracle = false（官方明文互斥），
            //   SQL Server = true（UPDLOCK 是表级提示）、MySQL = true（官方未设限）、
            //   SQLite = true（本就不渲染 FOR UPDATE）。
            AssertRow("SupportsForUpdateWithGrouping", true, false, true, false, true);
            // ★ V53 新增两项锁能力 —— 两条**互不重叠**的轴，故必须分列两行：
            //   ① 集合运算轴：PG / MySQL / Oracle 三家官方明文禁止 FOR UPDATE 与
            //      UNION / INTERSECT / EXCEPT 同句（P55 探针实测三家都会"渲染成功"，
            //      送到库才报错）⇒ 只有 SQL Server（表级提示）与 SQLite（不渲染）为 true。
            //   ② 非顶层轴：只有 Oracle 官方禁止（"only in a top-level SELECT statement,
            //      not in subqueries"）；PG / MySQL 官方反而**明文允许**并阐述了语义
            //      （PG 还**推荐**把锁写进 CTE 内部）⇒ 只有 Oracle 为 false。
            //   ★ MySQL 那一格 (分组=true, 集合运算=false) 就是「不能合并成一位」的活证据。
            AssertRow("SupportsForUpdateWithSetOperation", true, false, false, false, true);
            AssertRow("SupportsForUpdateInSubquery", true, true, true, false, true);

            // V32 新增的存储过程能力。
            // ⚠️ 不要与 SupportsOutput 混：那一位说的是语句级 OUTPUT/RETURNING 子句
            //    （SS=true、PG/SQLite=false 走 RETURNING —— 互斥语义，见 D56）；
            //    本项说的是**存储过程 OUT/INOUT 参数**（ProcBuilder.Out<T> +
            //    ExecuteWithOutput<T>）。两者名字像、语义无关，V32 前本项是
            //    ProcBuilder 的私有属性、靠硬编码方言名判定。
            // MySQL = false：它的 CALL 取 OUT 要「三条语句 + 会话变量」，
            // 而 ExecuteWithOutput<T> 只发一次 ExecuteNonQuery，装不下。
            // SQLite = false：无存储过程（ProcBuilder.ThrowIfUnsupported 更早拦掉），
            // 标 false 只为让矩阵是完整的一张表。
            AssertRow("SupportsProcOutParameter", true, true, false, true, false);
            // ★ D212：五家里只有 SQLite 没有存储过程（MySQL 有 CALL，只是取不回 OUT）。
            AssertRow("SupportsStoredProcedure", true, true, true, true, false);

            // V63 新增：字符串聚合（Sql.StringAgg）能否带函数内 ORDER BY。
            // 四家齐备（SS 的 WITHIN GROUP / PG 的参数列表内 / MySQL 的 SEPARATOR 之前 /
            // Oracle 的 WITHIN GROUP），只有 SQLite 为 false ——
            // 它的 GROUP_CONCAT 函数内 ORDER BY 要 3.44.0+（本项目基线 3.39），
            // 由 SqliteRenderer.RenderStringAgg 在渲染期否决（默认抛，给选项可降级为「丢排序」）。
            AssertRow("SupportsStringAggOrderBy", true, true, true, true, false);

            // V70 新增：UPSERT 能否在 SQL 层表达「跳过无变化行」（OnlyUpdateWhenChanged）。
            // 四家为 true（SS/Oracle 的 MERGE WHEN MATCHED AND (…)；PG 的 ON CONFLICT DO UPDATE WHERE … IS DISTINCT FROM；
            // SQLite 的 … WHERE … IS NOT EXCLUDED.col），只有 MySQL 为 false ——
            // 其 ON DUPLICATE KEY UPDATE 无 WHERE 子句，无法在 SQL 层判断旧值是否变化，
            // 由 UpsertCapabilityGuard.Resolve 在构建期裁决（默认抛、可 Fallback 降级）。
            AssertRow("SupportsUpsertSkipUnchanged", true, true, false, true, true);

            // ★ D392 新增：INSERT 能否「无键冲突即跳过」（InsertBuilder.IgnoreConflicts()）。
            //   PG / SQLite：ON CONFLICT DO NOTHING（无冲突目标 ⇒ 任意唯一约束冲突都跳过）；
            //   MySQL：ON DUPLICATE KEY UPDATE 列 = 表.列（同值空操作，不用 INSERT IGNORE）；
            //   SQL Server / Oracle：MERGE 的 ON 必须有键 ⇒ 无键表达不了，构建期拒并引导到 Upsert.DoNothing()。
            AssertRow("SupportsKeylessConflictSkip", false, true, true, false, true);

            // D166 新增：驱动是否有真异步 I/O。只有 SQLite 为 false ——
            // Microsoft.Data.Sqlite 的 ExecuteReaderAsync / ExecuteScalarAsync 等
            // 都是「同步执行 + 已完成 Task」，所以 await 会同步阻塞调用线程。
            // 库不拦截、不模拟（拦截会让单机上位机白写异步 API，模拟则是静默降级），
            // 只如实标注这一位供调用方自查。
            AssertRow("SupportsTrueAsyncExecution", true, true, true, true, false);

            // ★ V90 再追加 1 项数值能力（AverageOverIntegralTruncates）→ 42。
            //   **有 API**（Average 是本库公开终态）+ **有真实消费点**（ScalarAggregate 里
            //   决定要不要补 `* 1.0`）⇒ 不违反「能力矩阵必须等于实际能调到的 API」。
            //   语义 = 「AVG(整型列) 是否返回整型（截断小数）」。实测五库 AVG(1,2)：
            //   SQL Server 返回 1，其余四家 1.5 / 1.500000 / 1.5000。
            //   仅 SQL Server 为 true —— 为 true 时 Average 会在整型列上补 `* 1.0`。
            AssertRow("AverageOverIntegralTruncates", true, false, false, false, false);
            // P37：SUM(整型列) 返回整型并可能溢出 —— 只有 SQL Server；其余四家返回宽类型
            // （PG: bigint / MySQL: DECIMAL / Oracle: NUMBER / SQLite: integer）。
            AssertRow("SumOfIntegralOverflows", true, false, false, false, false);

            // ★ D178 追加 1 项类型能力（SupportsBinaryEquality）→ 43。
            //   语义 = 「二进制列能否按值比较（= / <> / 大小比较）」。
            //   真库实测（2026-11-08）：SS varbinary(max) / PG bytea / MySQL longblob / SQLite BLOB
            //   都能直接 =；**Oracle 的 BLOB 会 ORA-00932**（LOB 没有可比较的值语义）。
            //   为 false 时 Expressions/BinaryComparisonGuard 构建期否决（判空仍走 IS NULL，不受影响）。
            AssertRow("SupportsBinaryEquality", true, true, true, false, true);

            // ★ D186 追加 1 项数值能力（IntegerDivisionTruncates）→ 44。
            //   语义 = 「整型相除是否天然向零截断」（C# 的 int/int 语义）。
            //   真库实测（2026-11-09，7/2、-7/2、10/3、7/-2）：SS / PG / SQLite 给 3/-3/3/-3（= C#）；
            //   **MySQL / Oracle 是精确除法**（3.5/-3.5/3.33/-3.5，列类型为小数）——
            //   投影读回被 Convert 按银行家舍入（7/2 → 4），谓词 `a/b = 3` 直接查不到行。
            //   为 false 时渲染器补一层截断：Oracle `TRUNC(a / b)`、MySQL `TRUNCATE(a / b, 0)`
            //   （都朝零，实测 ±1.5 → ±1；不能换成 CAST —— PG/Oracle 的 CAST 是四舍五入）。
            AssertRow("IntegerDivisionTruncates", true, true, false, false, true);

            // ★ D186 追加 1 项字符串能力（SupportsEmptyString）→ 45。
            //   语义 = 「该方言有没有空字符串这个概念」。Oracle 把 '' 当作 NULL：
            //   写入空串读回是 NULL，而 `= ''` 等价于 `= NULL` 恒 UNKNOWN ——
            //   实测 `S == ""` 与 `S != ""` 都返回 0 行（后者本该命中全部非空行）。
            //   为 false 时 Expressions/EmptyStringComparisonGuard 在构建期否决，
            //   并给出 == null / != null 的等价写法（不自动改写：两者在 Oracle 里本就不可区分）。
            AssertRow("SupportsEmptyString", true, true, true, false, true);

            // ★ D188 追加 1 项排序语义能力（NullsSortAsSmallest）→ 46。
            //   语义 = 「默认 ORDER BY 里 NULL 是否算最小值」。
            //   真库实测（2026-11-09）：SS / MySQL / SQLite 的 NULL 在升序最前（与 C# 的
            //   Comparer<T>.Default 一致）；**PG / Oracle 在最后**（把 NULL 当最大值）。
            //   为 false 时翻译期给可空排序键补 NULLS FIRST/LAST，分页才不会漏行/重行。
            AssertRow("NullsSortAsSmallest", true, false, true, false, true);

            // ★ D192 追加 1 项参数预算能力（InListLimitIsPerList）→ 47。
            //   语义 = 「IN 上限限的是『一个列表里的表达式个数』，还是『整条语句的参数总数』」。
            //   真库实测（2026-11-09，同一批参数、只是分不分段）：
            //     Oracle 1001 个 → ORA-01795；拆成 500+501（参数总数仍 1001）**通过**、10×100 也通过
            //       ⇒ per-list，拆段有效（翻译期自动做，仍是同一条 SQL）。
            //     SQL Server 2099 个 → too many parameters；拆成 1049+1050（总数仍 2099）**仍然失败**
            //       ⇒ 整语句参数总数，拆了无效，只能构建期否决。
            //   SQLite / MySQL / PG 同属「整语句」那一类（MySQL·PG 的 32767 本来就是政策值）。
            AssertRow("InListLimitIsPerList", false, false, false, true, false);

            // ★ D364 追加三项 DDL 能力（列序 SS｜PG｜MySQL｜Oracle｜SQLite）。
            //   DdlImplicitCommit 是**fail-closed 的默认值**：未配置的自定义方言也按 true 拒绝事务内 DDL，
            //   避免「没声明就静默隐式提交」。真库实测见 D364：MySQL 的 DDL 提交后 Rollback 无效果。
            AssertRow("DdlImplicitCommit", false, false, true, true, false);
            AssertRow("SupportsAlterColumn", true, true, true, true, false);
            AssertRow("SupportsDdlComments", true, true, true, true, false);

            // ★ D372 追加一项 DDL 能力（列序 SS｜PG｜MySQL｜Oracle｜SQLite）。
            //   语义 = 「能不能事后 ALTER TABLE ADD / DROP CONSTRAINT」。
            //   SQLite 没有任何这种语句（官方要求重建整表）⇒ false，由
            //   DdlCapabilityGuard.EnsureConstraintsAlterable 构建期否决。
            AssertRow("AltersConstraints", true, true, true, true, false);
        }

        [Fact]
        public void 参数前缀矩阵()
        {
            // 列序：SQL Server ｜ PostgreSQL ｜ MySQL ｜ Oracle ｜ SQLite
            string[] expected = { "@", "@", "@", ":", "@" };
            IDialect[] dialects = All();

            for (int i = 0; i < dialects.Length; i++)
            {
                Assert.True(
                    expected[i] == dialects[i].ParameterPrefix,
                    dialects[i].Name + " 的参数前缀期望 " + expected[i] + " 实际 " + dialects[i].ParameterPrefix);
            }
        }

        [Fact]
        public void 分页模板矩阵_只取N行()
        {
            // 列序：SQL Server ｜ PostgreSQL ｜ MySQL ｜ Oracle ｜ SQLite
            string[] expected =
            {
                " OFFSET 0 ROWS FETCH NEXT 3 ROWS ONLY",
                " LIMIT 3",
                " LIMIT 3",
                " FETCH FIRST 3 ROWS ONLY",
                " LIMIT 3"
            };

            IDialect[] dialects = All();
            for (int i = 0; i < dialects.Length; i++)
            {
                Assert.True(
                    expected[i] == dialects[i].SelectPagination(3),
                    dialects[i].Name + " 的只取 N 行模板期望 [" + expected[i] + "] 实际 [" + dialects[i].SelectPagination(3) + "]");
            }
        }

        [Fact]
        public void 分页模板矩阵_跳行加取行()
        {
            // 列序：SQL Server ｜ PostgreSQL ｜ MySQL ｜ Oracle ｜ SQLite
            string[] expected =
            {
                " OFFSET 5 ROWS FETCH NEXT 3 ROWS ONLY",
                " LIMIT 3 OFFSET 5",
                " LIMIT 3 OFFSET 5",
                " OFFSET 5 ROWS FETCH NEXT 3 ROWS ONLY",
                " LIMIT 3 OFFSET 5"
            };

            IDialect[] dialects = All();
            for (int i = 0; i < dialects.Length; i++)
            {
                Assert.True(
                    expected[i] == dialects[i].SelectPagination(5, 3),
                    dialects[i].Name + " 的跳行模板期望 [" + expected[i] + "] 实际 [" + dialects[i].SelectPagination(5, 3) + "]");
            }
        }

        [Fact]
        public void 标识符引用矩阵()
        {
            // 列序：SQL Server ｜ PostgreSQL ｜ MySQL ｜ Oracle ｜ SQLite
            string[] expected = { "[col]", "\"col\"", "`col`", "\"col\"", "\"col\"" };

            IDialect[] dialects = All();
            for (int i = 0; i < dialects.Length; i++)
            {
                Assert.True(
                    expected[i] == dialects[i].QuoteIdentifier("col"),
                    dialects[i].Name + " 的标识符引用期望 " + expected[i] + " 实际 " + dialects[i].QuoteIdentifier("col"));
            }
        }

        /// <summary>
        /// <b>D235：递归深度形态的逐格断言</b>（列序 SS｜PG｜MySQL｜Oracle｜SQLite）。
        /// <para>
        /// 五家真库实测（<c>.probe/recursion-limits.txt</c>）：SS 默认上限 100
        /// （<c>OPTION (MAXRECURSION n)</c> 可调）；MySQL 默认 1000 但只有会话变量
        /// <c>@@cte_max_recursion_depth</c>；其余三家 1200 层直接通过 ⇒ 无上限。
        /// </para>
        /// <para>
        /// ★ 这三格决定 <c>WithMaxRecursion</c> 的三种结局：渲染 / 构建期否决 / 无操作。
        /// 任何一格改错，都会让某个方言上的调用变成「静默不生效」或「误杀合法调用」。
        /// </para>
        /// </summary>
        [Fact]
        public void 递归深度形态_五方言逐格断言()
        {
            IDialect[] dialects = All();

            Assert.Equal(RecursionDepthLimitForm.StatementHint, dialects[0].Capabilities.RecursionDepthLimit);
            Assert.Equal(RecursionDepthLimitForm.None, dialects[1].Capabilities.RecursionDepthLimit);
            Assert.Equal(RecursionDepthLimitForm.SessionOnly, dialects[2].Capabilities.RecursionDepthLimit);
            Assert.Equal(RecursionDepthLimitForm.None, dialects[3].Capabilities.RecursionDepthLimit);
            Assert.Equal(RecursionDepthLimitForm.None, dialects[4].Capabilities.RecursionDepthLimit);
        }

        private static void AssertRow(string propertyName, params bool[] expected)
        {
            IDialect[] dialects = All();
            PropertyInfo property = typeof(DialectCapabilities).GetProperty(propertyName);

            Assert.NotNull(property);
            Assert.Equal(dialects.Length, expected.Length);

            for (int i = 0; i < dialects.Length; i++)
            {
                bool actual = (bool)property.GetValue(dialects[i].Capabilities, null);

                Assert.True(
                    expected[i] == actual,
                    dialects[i].Name + " 的 " + propertyName + " 期望 " + expected[i] + "，实际 " + actual);
            }
        }

    }
}
