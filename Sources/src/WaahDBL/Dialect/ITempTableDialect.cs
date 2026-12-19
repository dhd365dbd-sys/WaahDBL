using System.Collections.Generic;
using System.Data.Common;
using WaahDBL.Metadata;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// <b>临时表能力</b>（可选接口）：方言能否建会话级临时表、怎么命名、怎么建、怎么幂等删。
    /// <para>
    /// 五个方言都实现本接口（实测全部支持临时表），但差异极大 ——
    /// 名字规则（SQL Server 必须 <c>#</c>、MySQL 必须带库名、Oracle 用 GTT）、
    /// 事务语义（Oracle 的建/删表是 DDL，会隐式提交）、
    /// 自增列（SQL Server 显式插值需 <c>SET IDENTITY_INSERT</c>）。
    /// 把这些差异收口到本接口，核心层只按能力裁决，不硬编码方言名。
    /// </para>
    /// </summary>
    public interface ITempTableDialect
    {
        /// <summary>
        /// 建 / 删临时表是否<b>隐式提交</b>当前事务。
        /// <para>
        /// <c>true</c> 只有 Oracle：它的 <c>CREATE</c> / <c>TRUNCATE</c> / <c>DROP</c> 都是 DDL。
        /// 核心层据此<b>拒绝</b>在活动事务里建表/释放（否则会静默提交用户事务）。
        /// </para>
        /// </summary>
        bool TempTableDdlImplicitCommit { get; }

        /// <summary>
        /// 显式写入自增列时，是否需要 <c>SET IDENTITY_INSERT ... ON/OFF</c> 包裹。
        /// <para><c>true</c> 只有 SQL Server（实测：不包裹会抛 "Cannot insert explicit value for identity column"）。</para>
        /// </summary>
        bool NeedsIdentityInsertWrap { get; }

        /// <summary>
        /// 把用户给的<b>逻辑名</b>映射成方言要求的<b>裸名</b>（未加引用符）。
        /// <para>
        /// 例：SQL Server 加 <c>#</c> 前缀；Oracle 转大写；MySQL / PG / SQLite 原样返回。
        /// </para>
        /// </summary>
        /// <param name="logicalName">用户给的名字（已通过标识符白名单校验）。</param>
        string MapTempTableName(string logicalName);

        /// <summary>
        /// 决定临时表的 <b>schema 限定</b>（可为 null）。
        /// <para>
        /// 实测结论：SQL Server 的 <c>#t</c> <b>不能</b>带 schema（带了报对象名无效）⇒ 返回 null；
        /// MySQL 的临时表<b>必须</b>带库名（连接无默认库时 <c>No database selected</c>）⇒ 返回实体 schema；
        /// PG / SQLite / Oracle 的临时表天然在当前 schema ⇒ null。
        /// </para>
        /// </summary>
        /// <param name="entitySchema">实体 <c>[Table]</c> 声明的 schema。</param>
        string MapTempTableSchema(string entitySchema);

        /// <summary>
        /// 渲染「表引用」（含 schema 限定与引用符），用于 CREATE / INDEX / DROP 里的表名位置。
        /// <para>
        /// SQL Server <b>不能用</b> schema 限定（<c>#t</c> 带 schema 会报对象名无效）；
        /// MySQL <b>必须</b>带库名（连接无默认库时报 <c>No database selected</c>）。
        /// </para>
        /// </summary>
        /// <param name="mappedName">映射后的裸名。</param>
        /// <param name="schema">schema（可为 null；由核心层按方言给出）。</param>
        string FormatTempTableRef(string mappedName, string schema);

        /// <summary>
        /// 建表 DDL（含自增属性、主键与唯一约束，按列元数据）。
        /// <para>
        /// <b>唯一不复制的是 NOT NULL</b>（有意）：临时表是工作区，最常见的用法是「只填需要的几列」
        /// （<c>CreateFrom</c> 的模式 B 就依赖这一点），若照抄实体的非空约束，那些用法会被数据库
        /// 直接拒绝。宁可宽松：临时表不替你校验非空。
        /// </para>
        /// </summary>
        /// <param name="mappedName">映射后的裸名。</param>
        /// <param name="schema">schema（可为 null）。</param>
        /// <param name="columns">列元数据（含 <c>IsIdentity</c> / <c>IsPrimary</c> / 类型与长度）。</param>
        /// <param name="uniqueConstraints">
        /// 唯一约束组（每组 = 一组列；空集合表示实体没声明唯一键）。
        /// <para>
        /// <b>为什么临时表也要建唯一约束</b>：它不是「表结构的装饰」——
        /// <c>UPSERT</c> 的冲突键推断、以及 PG / SQLite 的 <c>ON CONFLICT (col)</c>
        /// 都<b>要求库里真的存在</b>唯一约束或唯一索引，否则分别报 <c>42P10</c> /
        /// <c>no unique or exclusion constraint matching</c>；
        /// MySQL 更隐蔽：没有唯一键时 <c>ON DUPLICATE KEY UPDATE</c> 不会触发 duplicate，
        /// 而是<b>静默插入第二行</b>（不报错、数据错）。
        /// </para>
        /// <para>
        /// 约束一律<b>匿名</b>（<c>UNIQUE (col, col)</c> 而非 <c>CONSTRAINT uq_x ...</c>）：
        /// 具名约束在 SQL Server 的 tempdb 里跨会话共享名字，并发时必撞。
        /// </para>
        /// </param>
        string RenderCreateTempTable(
            string mappedName, string schema, IReadOnlyList<ColumnInfo> columns,
            IList<IList<ColumnInfo>> uniqueConstraints);

        /// <summary>
        /// 建索引 DDL。
        /// <para>
        /// <b>Oracle 必须紧接建表、在任何数据写入之前</b>执行 —— 表里有数据后建索引会报
        /// <c>ORA-14452</c>（实测）。核心层因此把「建表 + 建索引」放在同一个创建步骤里。
        /// </para>
        /// </summary>
        /// <param name="mappedName">映射后的裸名。</param>
        /// <param name="schema">schema（可为 null）。</param>
        /// <param name="indexName">索引名（裸名）。</param>
        /// <param name="columns">索引列。</param>
        string RenderCreateTempIndex(string mappedName, string schema, string indexName, IReadOnlyList<ColumnInfo> columns);

        /// <summary>
        /// <b>幂等</b>删除 DDL：表不存在时不报错。
        /// <para>
        /// 为什么必须幂等（实测五家的朴素 DROP 在表不存在时<b>全部报错</b>）：
        /// 释放可能发生在「建表失败」「事务回滚已把表弄没」「用户自己删过」之后，
        /// 此时再抛异常会<b>掩盖原始异常</b>（Dispose 在 finally 里）。
        /// </para>
        /// <para>
        /// Oracle 走「查 <c>user_tables</c> → TRUNCATE → DROP」三步：
        /// 它没有 <c>IF EXISTS</c>，而 TRUNCATE 是解除 <c>ORA-14452</c>（临时表正被使用）的必要步骤。
        /// </para>
        /// </summary>
        /// <param name="mappedName">映射后的裸名。</param>
        /// <param name="schema">schema（可为 null）。</param>
        string RenderDropTempTable(string mappedName, string schema);

        /// <summary>
        /// <b>向数据库确认这张临时表仍然存在</b>（只读，不改任何数据/结构）。
        /// <para>
        /// <b>为什么需要它</b>：表位里只存了一个名字。MySQL / PostgreSQL / SQLite 上临时表
        /// <b>遮蔽</b>同名实体表 —— 临时表一旦被外部删掉（人工 DROP、别的工具清理、
        /// 上一次异常残留被清），同一个名字就落到业务表上：查询<b>不报错</b>，只是数据换了张表。
        /// 「我们自己的 Drop」有 <c>IsDropped</c> 守着，但<b>外部删除</b>它看不见，
        /// 只能回数据库问一句。
        /// </para>
        /// <para>
        /// <b>为什么是方法而不是一条 SQL 字符串</b>：五家判定方式不同，且 MySQL 无法用
        /// 单条 <c>SELECT</c> 区分「临时表」与「同名实体表」（它的临时表不进
        /// <c>information_schema.tables</c>）。MySQL 唯一的只读判据是
        /// <c>SHOW CREATE TABLE</c> 的输出里带不带 <c>TEMPORARY</c> —— 要读结果并解析，
        /// 所以必须是「拿连接、自己发命令」的方法，与 <c>IUpdateDeleteBulkDialect</c> 同样的形态。
        /// </para>
        /// <para>
        /// <b>实现要求在表不存在时返回 <c>false</c>，不抛异常</b>；只有真正的连接/权限故障才允许抛。
        /// </para>
        /// </summary>
        /// <param name="connection">已打开的连接（调用方保证）。</param>
        /// <param name="mappedName">映射后的裸名（如 <c>#hot</c> / <c>TMP_HOT_1A2B3C4D</c>）。</param>
        /// <param name="schema">schema（可为 null；与建表时同一份值）。</param>
        /// <returns>表仍然存在 ⇒ <c>true</c>；已不存在 ⇒ <c>false</c>。</returns>
        bool TempTableExists(DbConnection connection, string mappedName, string schema);
    }
}
