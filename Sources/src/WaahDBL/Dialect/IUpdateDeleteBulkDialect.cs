using System.Collections.Generic;
using System.Data.Common;
using WaahDBL.Metadata;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 批量 Update / Delete 的「临时表 + 单次 JOIN/MERGE」方言钩子（V75，与
    /// <see cref="IUpsertBulkDialect"/> 同构，但服务于 <c>UpdateBuilder/DeleteBuilder.Values(rows)</c> 的
    /// 海量路径 L3）。
    /// <para>
    /// 核心层只负责编排「建临时表 → 灌数 → 渲染落目标 SQL → 删临时表」四步，
    /// 把「灌数据」这步（驱动专有，核心层 0 驱动依赖 D37 碰不得）与「临时表建/删 DDL」
    /// 与「落目标 SQL 形态」（各库语法不同）全部收口到方言。
    /// </para>
    /// <para>
    /// <b>临时表是「窄表」，不是「目标表的全结构复制」</b>（V75 真库验证后的关键修正）：
    /// 窄表只含「键列 ∪ Set 列」，列类型由 provider 从 <see cref="ColumnInfo"/> 显式推导，
    /// <b>不复制</b> IDENTITY / 主键索引 / NOT NULL 约束。这样才不踩四个库各自的坑——
    /// SQL Server 的 <c>SELECT INTO</c> 复制 IDENTITY（灌主键被覆盖）、PG 的 <c>LIKE</c> 复制
    /// NOT NULL（窄灌数让未灌列变 NULL）、Oracle 的 <c>AS SELECT</c> 复制主键索引
    /// （ORA-14452）、MySQL 的临时表未限库（No database selected）。
    /// </para>
    /// <para>
    /// <b>只有支持 L3 的方言实现本接口</b>：
    /// SQL Server（SqlBulkCopy 灌 #tmp + MERGE / UPDATE FROM）、
    /// PostgreSQL（COPY 灌 TEMP TABLE + UPDATE FROM）、
    /// MySQL（多行 VALUES 灌 TEMPORARY TABLE + UPDATE JOIN）、
    /// Oracle（数组绑定灌全局临时表 + MERGE）。
    /// SQLite 无临时表批量通道，<b>不实现</b>本接口 —— 核心层据此回退 L2。
    /// </para>
    /// </summary>
    public interface IUpdateDeleteBulkDialect
    {
        /// <summary>
        /// 该方言「建临时表」的 DDL 是否<b>隐式提交当前事务</b>（V75）。
        /// <para>
        /// SQL Server（<c>SELECT INTO #tmp</c> 非 DDL）、PG（<c>CREATE TEMP TABLE</c> 事务安全）、
        /// MySQL（<c>CREATE TEMPORARY TABLE</c> 不隐式提交）= <c>false</c>；
        /// Oracle（<c>CREATE GLOBAL TEMPORARY TABLE</c> 是 DDL，隐式提交）= <c>true</c>。
        /// </para>
        /// <para>
        /// 核心层据此裁决：该位为 true 且存在活动事务时，L3 会破坏外层事务原子性，
        /// 须在构建期回退 L2（<see cref="DmlBulkStrategy.Auto"/> 下静默回退，
        /// <see cref="DmlBulkStrategy.ForceTempTable"/> 下抛错）。
        /// </para>
        /// </summary>
        bool StagingDdlImplicitCommit { get; }

        /// <summary>
        /// 生成本次批量唯一的临时表<b>裸名</b>（未加引用符）。
        /// <para>
        /// 每次调用返回新名，保证并发 / 复用连接下不撞名。各库形态：
        /// SQL Server <c>#upd_staging_a1b2c3</c>（<c>#</c> 是名字一部分）；
        /// PG / Oracle <c>upd_staging_a1b2c3</c>；
        /// MySQL <c>dbo.upd_staging_a1b2c3</c>（<b>已含库限定</b>，避免连接串无默认库时报
        /// 「No database selected」—— MySQL 临时表建在目标表同 schema）。
        /// </para>
        /// <para>
        /// 返回值由核心层<b>只取一次</b>并贯穿「建表 / 灌数 / 落目标 / 删表」四步复用，
        /// 保证四步引用的是同一张临时表。各方法内部按需自行引用（<see cref="IDialect.QuoteIdentifier"/>；
        /// MySQL 对含库裸名拆成「库.表」分别引用）。
        /// </para>
        /// </summary>
        /// <param name="targetSchema">目标表 schema（可为 null）。MySQL 用它限定临时表所在库。</param>
        string NewStagingTableName(string targetSchema);

        /// <summary>
        /// 渲染「建窄临时表」的 DDL（显式列定义，<b>不含</b> IDENTITY / 主键索引 / NOT NULL 约束）。
        /// <para>
        /// 各库形态：
        /// SQL Server <c>CREATE TABLE [#t] ([id] int, [lot_no] nvarchar(50))</c>；
        /// PG <c>CREATE TEMP TABLE "t" ("id" int, "lot_no" varchar(50)) ON COMMIT DROP</c>；
        /// MySQL <c>CREATE TEMPORARY TABLE `dbo`.`t` (`id` int, `lot_no` varchar(50))</c>；
        /// Oracle <c>CREATE GLOBAL TEMPORARY TABLE "t" ("id" NUMBER, "lot_no" VARCHAR2(50)) ON COMMIT PRESERVE ROWS</c>。
        /// </para>
        /// </summary>
        /// <param name="tempTableName">临时表裸名（<see cref="NewStagingTableName"/> 的返回值）。</param>
        /// <param name="columns">窄表列清单（键列 ∪ Set 列，非空）。列类型由 provider 从 <see cref="ColumnInfo"/> 推导。</param>
        /// <returns>建临时表的 DDL。</returns>
        string RenderCreateStagingTable(string tempTableName, IList<ColumnInfo> columns);

        /// <summary>
        /// 渲染「删临时表」的 DDL。
        /// <para>
        /// 各库形态：SQL Server / PG / MySQL 是 <c>DROP TABLE IF EXISTS #t / t</c>；
        /// Oracle 的全局临时表（会话级 schema 对象）用 <c>DROP TABLE t</c> 清理。
        /// </para>
        /// </summary>
        /// <param name="tempTableName">临时表裸名。</param>
        /// <returns>删临时表的 DDL（可为空串，表示「无需清理」）。</returns>
        string RenderDropStagingTable(string tempTableName);

        /// <summary>
        /// 把实体集合灌进一张<b>已存在</b>的临时表。
        /// <para>
        /// 建表 DDL 由核心层负责生成并执行；本方法只负责「把实体数据高效写进临时表」
        /// （SQL Server = SqlBulkCopy、PG = COPY、Oracle = 数组绑定；MySQL 因 LOAD DATA 隐式提交，
        /// 在事务安全路径下走多行 VALUES）。
        /// </para>
        /// <para>
        /// <b>分阶段错误约定（对齐 <see cref="IBulkInsertDialect"/>）</b>：零数据写入前的启动期失败
        /// 抛 <see cref="BulkHandshakeException"/>（可降级），执行期失败直接抛底层异常（不降级）。
        /// </para>
        /// </summary>
        /// <param name="connection">已打开的底层连接（复用 Context 的连接，不另开、不关闭）。</param>
        /// <param name="transaction">Context 当前的活动事务（可为 null）。有事务时实现必须把
        /// 驱动 API 显式挂到该事务上，保证灌数参与外层事务原子性。</param>
        /// <param name="tempTableName">临时表裸名。</param>
        /// <param name="columns">要灌的列（与实体属性对齐，列名 = 临时表列名）。</param>
        /// <param name="entities">实体集合（非空）。</param>
        void BulkLoad(
            DbConnection connection,
            DbTransaction transaction,
            string tempTableName,
            IList<ColumnInfo> columns,
            IList<object> entities);

        /// <summary>
        /// 渲染「用临时表批量更新目标表」的 SQL 文本（含参数化）。
        /// <para>
        /// 语义：目标表 t 与临时表 tmp 按主键/键列匹配，把 tmp 里的值写到 t 的指定列。
        /// 各库形态：
        /// SQL Server / PG <c>UPDATE t SET c = tmp.c, … FROM tmp WHERE t.pk = tmp.pk</c>；
        /// MySQL <c>UPDATE t JOIN tmp ON t.pk = tmp.pk SET t.c = tmp.c, …</c>；
        /// Oracle <c>MERGE INTO t USING tmp ON (t.pk = tmp.pk) WHEN MATCHED THEN UPDATE SET c = tmp.c, …</c>。
        /// </para>
        /// </summary>
        /// <param name="targetSchema">目标表 schema（可为 null）。</param>
        /// <param name="targetTable">目标表名（裸名）。</param>
        /// <param name="tempTableName">临时表裸名。</param>
        /// <param name="keys">匹配键列（主键列，非空）。</param>
        /// <param name="setColumns">要更新的列（值从临时表对应列取）。</param>
        /// <returns>SQL 文本 + 参数清单（本形态通常无参数，键/值都来自临时表列）。</returns>
        RenderedSql RenderUpdateFromStaging(
            string targetSchema,
            string targetTable,
            string tempTableName,
            IList<ColumnInfo> keys,
            IList<ColumnInfo> setColumns);

        /// <summary>
        /// 渲染「用临时表批量删除目标表」的 SQL 文本（含参数化）。
        /// <para>
        /// 语义：目标表 t 与临时表 tmp 按主键/键列匹配，删除 t 中命中的行。
        /// 各库形态：
        /// SQL Server <c>DELETE t FROM t JOIN tmp ON t.pk = tmp.pk</c>；
        /// PG <c>DELETE FROM t USING tmp WHERE t.pk = tmp.pk</c>；
        /// MySQL <c>DELETE t FROM t JOIN tmp ON t.pk = tmp.pk</c>；
        /// Oracle <c>MERGE INTO t USING tmp ON (t.pk = tmp.pk) WHEN MATCHED THEN DELETE</c>。
        /// </para>
        /// </summary>
        /// <param name="targetSchema">目标表 schema（可为 null）。</param>
        /// <param name="targetTable">目标表名（裸名）。</param>
        /// <param name="tempTableName">临时表裸名。</param>
        /// <param name="keys">匹配键列（主键列，非空）。</param>
        /// <returns>SQL 文本 + 参数清单（本形态通常无参数）。</returns>
        RenderedSql RenderDeleteFromStaging(
            string targetSchema,
            string targetTable,
            string tempTableName,
            IList<ColumnInfo> keys);

        /// <summary>
        /// 渲染「用临时表批量<b>读回</b>目标表」的 SQL（D361，供 <c>db.BulkRead</c> 用）。
        /// <para>
        /// 语义：以 <paramref name="keys"/> 等值匹配，把目标表里命中的行<b>整行选出</b>
        /// （<paramref name="columns"/> 是投影列，通常就是 <c>TableInfo.Columns</c>）。
        /// 与 UPDATE/DELETE 那两个方法<b>共用同一张窄临时表</b>和同一套键匹配规则 ——
        /// 唯一区别是落目标那一步是 <c>SELECT</c> 而不是写入。
        /// </para>
        /// <para>
        /// 各库形态（差异只在<b>临时表怎么引用</b>与<b>表别名能不能写 AS</b>）：
        /// SQL Server / PG / MySQL <c>FROM target AS t INNER JOIN tmp AS s ON t.k = s.k</c>；
        /// <b>Oracle 的表别名不能写 AS</b> ⇒ <c>FROM target t INNER JOIN tmp s ON …</c>。
        /// </para>
        /// <para>
        /// ★ <b>返回顺序不保证</b>：JOIN 的物理顺序可随执行计划变化，方言不得声称有序。
        /// 调用方要顺序就自己 <c>OrderBy</c>。
        /// </para>
        /// </summary>
        /// <param name="targetSchema">目标表 schema（可为 null）。</param>
        /// <param name="targetTable">目标表名（裸名）。</param>
        /// <param name="tempTableName">临时表裸名。</param>
        /// <param name="keys">匹配键列（主键列，非空）。</param>
        /// <param name="columns">要选出的列（非空）。</param>
        /// <returns>SQL 文本 + 参数清单（本形态无参数）。</returns>
        RenderedSql RenderSelectFromStaging(
            string targetSchema,
            string targetTable,
            string tempTableName,
            IList<ColumnInfo> keys,
            IList<ColumnInfo> columns);
    }
}
