using System;
using System.Collections.Generic;
using WaahDBL.Dialect;

namespace WaahDBL.Ddl
{
    /// <summary>
    /// DDL 语句的<b>唯一构建路径</b>（D370）：能力门禁 → 结构校验 → 方言渲染。
    /// <para>
    /// <b>为什么要有这一层</b>：同一批 DDL 有两个出口 —— <c>db.Ddl</c>（生成 + 执行）与
    /// <c>db.Ddl.Script</c>（只生成、不执行）。校验与方言选择如果各写一遍，
    /// 就会重演 P-01「多出口只修一处」：脚本出口漏一条守卫，生成的 SQL 就绕过了构建期否决。
    /// </para>
    /// <para>
    /// <b>事务检查不在这里</b>：它只对「执行」成立，由 <see cref="DdlCapabilityGuard.EnsureUsable"/>
    /// 在门面里做；本层只做 <see cref="DdlCapabilityGuard.EnsureRenderable"/>（方言是否实现 DDL）。
    /// </para>
    /// </summary>
    internal static class DdlStatementBuilder
    {
        // ───────────────────────── 建表 ─────────────────────────

        internal static IList<string> CreateTable(
            IDdlDialect dialect, IDialect meta, DdlTable table, bool ifNotExists)
        {
            DdlDefinitionGuard.ValidateTable(table, meta.Name);
            EnsureTableCommentsSupported(meta, table);

            // 加列位置 / 转换表达式只在对应的操作里有意义（D386）：建表时列顺序就是声明顺序。
            for (int i = 0; i < table.Columns.Count; i++)
            {
                DdlDefinitionGuard.RejectColumnPosition(table.Columns[i], "建表");
                DdlDefinitionGuard.RejectConvertUsing(table.Columns[i], "建表");
            }

            return ifNotExists
                ? dialect.RenderCreateTableIfNotExists(table)
                : dialect.RenderCreateTable(table);
        }

        // ───────────────────────── 建表并灌数据 / 复制结构（D386） ─────────────────────────

        internal static string CreateTableAs(
            IDdlDialect dialect, string schema, string table, string selectSql, bool ifNotExists)
        {
            RequireTableName(table);
            string sql = DdlDefinitionGuard.ValidateSelectSql(selectSql);

            return dialect.RenderCreateTableAs(schema, table, sql, ifNotExists);
        }

        internal static string CreateTableLike(
            IDdlDialect dialect, string schema, string table, string sourceSchema, string sourceTable)
        {
            RequireTableName(table);
            RequireTableName(sourceTable);

            return dialect.RenderCreateTableLike(schema, table, sourceSchema, sourceTable);
        }

        // ───────────────────────── 删表 ─────────────────────────

        internal static string DropTable(
            IDdlDialect dialect, string schema, string table, bool ifExists)
        {
            RequireTableName(table);

            return ifExists
                ? dialect.RenderDropTableIfExists(schema, table)
                : dialect.RenderDropTable(schema, table);
        }

        // ───────────────────────── 列 ─────────────────────────

        internal static IList<string> AddColumn(
            IDdlDialect dialect, IDialect meta, string schema, string table, DdlColumn column)
        {
            RequireTableName(table);
            DdlDefinitionGuard.ValidateColumn(column, meta.Name);
            DdlDefinitionGuard.ValidateColumnPosition(column);
            DdlDefinitionGuard.RejectConvertUsing(column, "加列");

            if (column.IsPrimary || column.IsIdentity || column.IsUnique)
            {
                throw new WaahDBL.NotSupportedException(
                    "加列只支持普通列（类型 / 可空 / 默认值 / 注释）。"
                    + "主键 / 唯一 / 自增加列在各方言的语法差异大（有的要求同时带键，有的根本不允许），"
                    + "本库不做近似的静默改写；需要时请先建好表结构，或通过 db.Ado 发方言原句。",
                    "DDL.ADD COLUMN",
                    meta.Name,
                    null);
            }

            if (!string.IsNullOrEmpty(column.Comment))
            {
                DdlCapabilityGuard.EnsureCommentsSupported(meta, "列");
            }

            return dialect.RenderAddColumn(schema, table, column);
        }

        internal static string DropColumn(
            IDdlDialect dialect, string schema, string table, string column, bool cascade)
        {
            RequireTableName(table);
            RequireColumnName(column);
            return dialect.RenderDropColumn(schema, table, column, cascade);
        }

        internal static string AddIdentity(
            IDdlDialect dialect, string schema, string table, string column, long? seed, long? increment)
        {
            RequireTableName(table);
            RequireColumnName(column);

            if (seed.HasValue && increment.HasValue && increment.Value == 0)
            {
                throw new ArgumentException(
                    "列 \"" + column + "\" 的自增步长不能为 0。", "increment");
            }

            return dialect.RenderAddIdentity(schema, table, column, seed, increment);
        }

        internal static string DropIdentity(IDdlDialect dialect, string schema, string table, string column)
        {
            RequireTableName(table);
            RequireColumnName(column);
            return dialect.RenderDropIdentity(schema, table, column);
        }

        internal static string SetColumnUnused(IDdlDialect dialect, string schema, string table, string column)
        {
            RequireTableName(table);
            RequireColumnName(column);
            return dialect.RenderSetColumnUnused(schema, table, column);
        }

        internal static IList<string> AlterColumn(
            IDdlDialect dialect, IDialect meta, string schema, string table, DdlColumn column)
        {
            RequireTableName(table);
            DdlDefinitionGuard.ValidateColumn(column, meta.Name);
            DdlDefinitionGuard.ValidateConvertUsing(column);
            DdlDefinitionGuard.RejectColumnPosition(column, "改列");
            DdlCapabilityGuard.EnsureAlterColumnSupported(meta);

            if (column.IsPrimary || column.IsIdentity || column.IsUnique)
            {
                throw new WaahDBL.NotSupportedException(
                    "改列只处理类型 / 可空 / 默认值，不改主键 / 唯一 / 自增。"
                    + "这些标记如果被静默忽略，调用方会以为约束改了而实际没改；"
                    + "需要改约束请用 db.Ado 发方言原句。",
                    "DDL.ALTER COLUMN",
                    meta.Name,
                    null);
            }

            if (!string.IsNullOrEmpty(column.Comment))
            {
                throw new WaahDBL.NotSupportedException(
                    "改列（ALTER COLUMN）不支持同时修改注释：注释在各库是独立语句，改注释请单独用 db.Ado 发"
                    + "（MySQL 是 MODIFY 里的 COMMENT，其余三家是 COMMENT ON / 扩展属性）。",
                    "DDL.ALTER COLUMN",
                    meta.Name,
                    null);
            }

            return dialect.RenderAlterColumn(schema, table, column);
        }

        // ───────────────────────── 索引 ─────────────────────────

        internal static string CreateIndex(
            IDdlDialect dialect, IDialect meta, string schema, string table, DdlIndex index, bool ifNotExists)
        {
            RequireTableName(table);
            DdlDefinitionGuard.ValidateIndex(index, meta.Name);

            return ifNotExists
                ? dialect.RenderCreateIndexIfNotExists(schema, table, index)
                : dialect.RenderCreateIndex(schema, table, index);
        }

        /// <summary>
        /// 删索引（D380 加幂等出口）。<b>两个出口共用一个校验 + 一个分派</b> ——
        /// 「索引名不能为空」「表名不能为空」只写一遍，避免 P-01（只修被指出的那个出口）。
        /// </summary>
        internal static string DropIndex(
            IDdlDialect dialect, string schema, string table, string indexName, bool ifExists)
        {
            RequireTableName(table);

            if (string.IsNullOrEmpty(indexName))
            {
                throw new ArgumentException("DDL 索引名不能为空。", "indexName");
            }

            return ifExists
                ? dialect.RenderDropIndexIfExists(schema, table, indexName)
                : dialect.RenderDropIndex(schema, table, indexName);
        }

        /// <summary>
        /// 索引改名（D376）。<b>不在这里判方言能力</b>：SQLite 没有这个语法，
        /// 而「有没有这个语法」是方言自己的事实（与 D375 约束改名同一处理）——
        /// 在渲染器里抛，报文才能说清那家为什么不行。
        /// </summary>
        internal static string RenameIndex(
            IDdlDialect dialect, string schema, string table, string indexName, string newName)
        {
            RequireTableName(table);
            DdlDefinitionGuard.ValidateIndexRename(indexName, newName);
            return dialect.RenderRenameIndex(schema, table, indexName, newName);
        }

        // ───────────────── 事后增删主键（D372） ─────────────────

        internal static string AddPrimaryKey(
            IDdlDialect dialect, IDialect meta, string schema, string table,
            IList<string> columns, string constraintName)
        {
            RequireTableName(table);
            DdlDefinitionGuard.ValidatePrimaryKeyColumns(columns, table);
            string name = DdlDefinitionGuard.ResolvePrimaryKeyName(table, constraintName);
            DdlCapabilityGuard.EnsureConstraintsAlterable(meta, "加主键");
            return dialect.RenderAddPrimaryKey(schema, table, columns, name);
        }

        internal static string DropPrimaryKey(
            IDdlDialect dialect, IDialect meta, string schema, string table, string constraintName)
        {
            RequireTableName(table);
            string name = DdlDefinitionGuard.ResolvePrimaryKeyName(table, constraintName);
            DdlCapabilityGuard.EnsureConstraintsAlterable(meta, "删主键");
            return dialect.RenderDropPrimaryKey(schema, table, name);
        }

        // ───────────────── 事后增删其他约束（D373） ─────────────────

        internal static string AddUniqueConstraint(
            IDdlDialect dialect, IDialect meta, string schema, string table,
            IList<string> columns, string constraintName)
        {
            RequireTableName(table);
            DdlDefinitionGuard.ValidateConstraintColumns(columns, table, "加唯一约束");
            string name = DdlDefinitionGuard.ResolveUniqueConstraintName(table, columns, constraintName);
            DdlCapabilityGuard.EnsureConstraintsAlterable(meta, "加唯一约束");
            return dialect.RenderAddUniqueConstraint(schema, table, columns, name);
        }

        internal static string DropUniqueConstraint(
            IDdlDialect dialect, IDialect meta, string schema, string table, string constraintName)
        {
            RequireTableName(table);
            string name = DdlDefinitionGuard.RequireConstraintName(constraintName, "唯一约束", "constraintName");
            DdlCapabilityGuard.EnsureConstraintsAlterable(meta, "删唯一约束");
            return dialect.RenderDropUniqueConstraint(schema, table, name);
        }

        internal static string AddForeignKey(
            IDdlDialect dialect, IDialect meta, string schema, string table, DdlForeignKey foreignKey)
        {
            RequireTableName(table);
            DdlDefinitionGuard.ValidateForeignKey(foreignKey);
            DdlDefinitionGuard.ValidateConstraintColumns(foreignKey.Columns, table, "加外键");
            DdlDefinitionGuard.ValidateConstraintColumns(
                foreignKey.ReferencedColumns, foreignKey.ReferencedTable, "加外键（被引用列）");

            // 名字在这里先校验一次（含 '.' 判据 + 默认名能否拼出）；
            //   解析结果不进这里 —— 方言拿的是定义对象，它会用同一个 helper 算出同一个名字。
            //   两处调用的是同一个纯函数，不会分歧；留着这一句是为了让脚本出口也能在
            //   「方言是第三方实现」时先撞上门禁，而不是把坏名字交给它。
            DdlDefinitionGuard.ResolveForeignKeyName(table, foreignKey.Columns, foreignKey.Name);

            DdlCapabilityGuard.EnsureConstraintsAlterable(meta, "加外键");
            return dialect.RenderAddForeignKey(schema, table, foreignKey);
        }

        internal static string DropForeignKey(
            IDdlDialect dialect, IDialect meta, string schema, string table, string constraintName)
        {
            RequireTableName(table);
            string name = DdlDefinitionGuard.RequireConstraintName(constraintName, "外键", "constraintName");
            DdlCapabilityGuard.EnsureConstraintsAlterable(meta, "删外键");
            return dialect.RenderDropForeignKey(schema, table, name);
        }

        internal static string AddCheckConstraint(
            IDdlDialect dialect, IDialect meta, string schema, string table,
            string checkExpression, string constraintName)
        {
            RequireTableName(table);
            DdlDefinitionGuard.ValidateCheckExpression(checkExpression, "checkExpression");
            string name = DdlDefinitionGuard.ResolveCheckConstraintName(table, constraintName);
            DdlCapabilityGuard.EnsureConstraintsAlterable(meta, "加检查约束");
            return dialect.RenderAddCheckConstraint(schema, table, checkExpression, name);
        }

        internal static string DropCheckConstraint(
            IDdlDialect dialect, IDialect meta, string schema, string table, string constraintName)
        {
            RequireTableName(table);
            string name = DdlDefinitionGuard.RequireConstraintName(constraintName, "检查约束", "constraintName");
            DdlCapabilityGuard.EnsureConstraintsAlterable(meta, "删检查约束");
            return dialect.RenderDropCheckConstraint(schema, table, name);
        }

        // ───────────────── 约束改名（D375） ─────────────────

        internal static string RenameConstraint(
            IDdlDialect dialect, string schema, string table, string constraintName, string newName)
        {
            RequireTableName(table);
            DdlDefinitionGuard.ValidateConstraintRename(constraintName, newName);

            // 不在这里判能力位：MySQL / SQLite 没有约束改名语法，而「有没有这个语法」
            //   是每个方言自己的事实（与 D370 的 CreateIndexIfNotExists 同一处理）——
            //   在渲染器里抛，报文才能说清「这家为什么不行」，也避免把 AltersConstraints
            //   （能增删约束）误当成「能改名」。
            return dialect.RenderRenameConstraint(schema, table, constraintName, newName);
        }

        // ───────────────── 改 / 删默认值（D379） ─────────────────

        internal static string SetColumnDefault(
            IDdlDialect dialect, IDialect meta, string schema, string table,
            string column, string defaultSql, string constraintName)
        {
            RequireTableName(table);
            RequireColumnName(column);
            DdlDefinitionGuard.ValidateColumnDefault(defaultSql, constraintName);

            // SQLite 没有 ALTER COLUMN，改默认值只能重建表 —— 与 AlterColumn 共用同一个能力位。
            DdlCapabilityGuard.EnsureAlterColumnSupported(meta);

            return dialect.RenderSetColumnDefault(schema, table, column, defaultSql, constraintName);
        }

        internal static string DropColumnDefault(
            IDdlDialect dialect, IDialect meta, string schema, string table,
            string column, string constraintName)
        {
            RequireTableName(table);
            RequireColumnName(column);
            DdlDefinitionGuard.ValidateDefaultConstraintNameFormat(constraintName);
            DdlCapabilityGuard.EnsureAlterColumnSupported(meta);

            return dialect.RenderDropColumnDefault(schema, table, column, constraintName);
        }

        // ───────────────── 改名 / 改注释（D369） ─────────────────

        internal static string RenameTable(
            IDdlDialect dialect, IDialect meta, string schema, string table, string newName)
        {
            RequireTableName(table);
            DdlDefinitionGuard.ValidateRenameTarget(newName, "newName");
            DdlCapabilityGuard.EnsureRenameSupported(meta, "表改名");
            return dialect.RenderRenameTable(schema, table, newName);
        }

        internal static string RenameColumn(
            IDdlDialect dialect, IDialect meta, string schema, string table, string column, string newName)
        {
            RequireTableName(table);
            RequireColumnName(column);
            DdlDefinitionGuard.ValidateRenameTarget(newName, "newName");
            DdlCapabilityGuard.EnsureRenameSupported(meta, "列改名");
            return dialect.RenderRenameColumn(schema, table, column, newName);
        }

        /// <summary>
        /// 把表移到另一个 schema（D391）。两个门面（执行 / 脚本）共用这一份校验。
        /// <para>
        /// <b>源与目标同名在构建期拒绝</b>：SQL Server 与 PostgreSQL 会静默成功（表原地不动），
        /// MySQL 的 <c>RENAME TABLE</c> 却报「表已存在」—— 同一调用跨方言一边静默成功一边报错，
        /// 不留给调用方猜。只在 <paramref name="schema"/> 已知且与目标<b>字面完全相同</b>时拦
        /// （<paramref name="schema"/> 为 null 时可能是当前默认 schema，无法在构建期确定）。
        /// </para>
        /// <para>
        /// <b>不在这里判方言</b>：Oracle / SQLite 的拒绝在各自渲染器里（<c>DDL.SCHEMA</c>），
        /// 报文才能说清「为什么做不到、替代路径是什么」。
        /// </para>
        /// </summary>
        /// <param name="dialect">方言实现。</param>
        /// <param name="schema">源 schema（可空）。</param>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="newSchema">目标 schema（裸名）。</param>
        /// <returns>一条迁移语句。</returns>
        internal static string SetTableSchema(
            IDdlDialect dialect, string schema, string table, string newSchema)
        {
            RequireTableName(table);
            DdlDefinitionGuard.ValidateSchemaName(newSchema, "newSchema");
            if (!string.IsNullOrEmpty(schema)
                && string.Equals(schema, newSchema, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    "源 schema 与目标 schema 相同（" + newSchema + "），不需要迁移。"
                    + "SQL Server / PostgreSQL 会把这条语句当成功（表原地不动），"
                    + "MySQL 的 RENAME TABLE 却会报「表已存在」—— 本库在构建期统一拒绝，"
                    + "避免同一调用跨方言一边静默成功一边报错。",
                    "newSchema");
            }

            return dialect.RenderSetTableSchema(schema, table, newSchema);
        }

        internal static string SetTableComment(
            IDdlDialect dialect, IDialect meta, string schema, string table, string comment)
        {
            RequireTableName(table);
            DdlCapabilityGuard.EnsureCommentsSupported(meta, "表");
            return dialect.RenderSetTableComment(schema, table, comment);
        }

        internal static string SetColumnComment(
            IDdlDialect dialect, IDialect meta, string schema, string table, string column, string comment)
        {
            RequireTableName(table);
            RequireColumnName(column);
            DdlCapabilityGuard.EnsureAlterColumnCommentSupported(meta);
            return dialect.RenderSetColumnComment(schema, table, column, comment);
        }

        /// <summary>
        /// 重建索引（D383）。<b>两个门面（执行 / 脚本）与同步 / 异步共用这一份校验</b>：
        /// 「表名 / 索引名不能为空」写一遍，避免 P-01（只修被指出的那个出口）。
        /// <para>
        /// <b>为什么校验表名</b>：SQL Server 的 <c>ALTER INDEX … ON &lt;表&gt; REBUILD</c> 里
        /// 表名是必填的，空表名渲染出 <c>ON  REBUILD</c> —— 数据库报的是语法错误，
        /// 报文指不出是漏了表名。其余方言忽略表名，但同一份入口不该因方言不同而校验不同
        /// （那样「换个方言就从能跑变构建期抛」）。
        /// </para>
        /// </summary>
        /// <param name="dialect">方言实现。</param>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="indexName">索引名（必填）。</param>
        /// <returns>一条重建语句。</returns>
        internal static string RebuildIndex(
            IDdlDialect dialect, string schema, string table, string indexName)
        {
            RequireTableName(table);
            RequireIndexName(indexName);
            return dialect.RenderRebuildIndex(schema, table, indexName);
        }

        /// <summary>
        /// 设置索引注释（D383）。<c>comment</c> 为 null / 空 = 清除。
        /// <para>
        /// 与 <see cref="RebuildIndex"/> 同构：校验只写一份，两个门面 × 同步异步共用。
        /// 注释文本不做长度 / 字符校验 —— 那是数据库的限制（Oracle 4000、SS 7500 等），
        /// 各家不同且都是执行期报错，本库不猜。
        /// </para>
        /// </summary>
        /// <param name="dialect">方言实现。</param>
        /// <param name="meta">方言元信息（用于判「本方言有没有注释」这一层）。</param>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="table">表名（裸名）。</param>
        /// <param name="indexName">索引名（必填）。</param>
        /// <param name="comment">注释文本；null / 空 = 清除。</param>
        /// <returns>一条注释语句。</returns>
        internal static string SetIndexComment(
            IDdlDialect dialect, IDialect meta, string schema, string table, string indexName, string comment)
        {
            RequireTableName(table);
            RequireIndexName(indexName);

            // 先判「有没有注释」这一层（SQLite 为 false），报错口径与表 / 列注释一致：
            //   直接说「本方言不支持 DDL 注释」，而不是让人看到「索引注释不像…… 」的错位报文。
            // Oracle / MySQL 这一位是 true（表 / 列能注释），它们由渲染器给出各自的具体理由。
            DdlCapabilityGuard.EnsureCommentsSupported(meta, "索引");
            return dialect.RenderSetIndexComment(schema, table, indexName, comment);
        }

        /// <summary>
        /// 索引名必填（D383）：它是语句里唯一能定位目标的东西，没有默认值可推断。
        /// </summary>
        /// <param name="indexName">索引名。</param>
        private static void RequireIndexName(string indexName)
        {
            if (string.IsNullOrEmpty(indexName))
            {
                throw new ArgumentException(
                    "DDL 索引名不能为空 —— 重建 / 注释都靠它定位目标，没有默认值可推断。"
                    + "请先用 db.Schema.ReadDefinitions 读出表的 Indexes 清单，或显式传名字。",
                    "indexName");
            }
        }

        // ───────────────────────── 序列（D384） ─────────────────────────

        /// <summary>
        /// 建序列。校验写在这一份：两个门面（执行 / 只生成）× 同步异步共用。
        /// <para>
        /// <b>不在这里判方言</b>：MySQL / SQLite 的拒绝在它们自己的渲染器里
        /// （<c>DDL.SEQUENCE</c>）—— 写两处就会有一处先抛、报文不同。
        /// </para>
        /// </summary>
        /// <param name="dialect">方言实现。</param>
        /// <param name="sequence">序列定义。</param>
        /// <returns>一条建序列语句。</returns>
        internal static string CreateSequence(IDdlDialect dialect, DdlSequence sequence)
        {
            DdlDefinitionGuard.ValidateSequence(sequence);
            return dialect.RenderCreateSequence(sequence);
        }

        /// <summary>
        /// 改序列。返回 1–3 条语句（<c>RESTART</c> / <c>INCREMENT BY</c> / <c>CACHE</c> 各一条）。
        /// </summary>
        /// <param name="dialect">方言实现。</param>
        /// <param name="alter">改序列定义（至少一项）。</param>
        /// <returns>按执行顺序排好的语句列表。</returns>
        internal static IList<string> AlterSequence(IDdlDialect dialect, DdlSequenceAlter alter)
        {
            DdlDefinitionGuard.ValidateSequenceAlter(alter);
            return dialect.RenderAlterSequence(alter);
        }

        /// <summary>
        /// 删序列。
        /// <para>
        /// <b>没有 <c>IF EXISTS</c> 变体</b>：三家的写法虽然都有，但幂等删的判据
        /// （Oracle 匿名块只吞 <c>ORA-02289</c>、PG / SS 原生）属于另一件事，
        /// 没做就别留一个「看起来幂等」的入口。
        /// </para>
        /// </summary>
        /// <param name="dialect">方言实现。</param>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="sequenceName">序列名（必填）。</param>
        /// <returns>一条删序列语句。</returns>
        internal static string DropSequence(IDdlDialect dialect, string schema, string sequenceName)
        {
            RequireSequenceName(sequenceName);
            return dialect.RenderDropSequence(schema, sequenceName);
        }

        /// <summary>
        /// 取序列下一个值。返回的是<b>查询</b>（不是 DDL），但由核心层按
        /// <c>SqlStatementKind.Ddl</c> 发出去 —— 它推进序列，是写。
        /// </summary>
        /// <param name="dialect">方言实现。</param>
        /// <param name="schema">schema（可空）。</param>
        /// <param name="sequenceName">序列名（必填）。</param>
        /// <returns>一条取值查询。</returns>
        internal static string SequenceNextValue(IDdlDialect dialect, string schema, string sequenceName)
        {
            RequireSequenceName(sequenceName);
            return dialect.RenderSequenceNextValue(schema, sequenceName);
        }

        private static void RequireSequenceName(string sequenceName)
        {
            if (string.IsNullOrEmpty(sequenceName))
            {
                throw new ArgumentException(
                    "DDL 序列名不能为空 —— 取值 / 修改 / 删除都靠它定位，没有默认值可推断。"
                    + "请显式传序列名。",
                    "sequenceName");
            }
        }

        // ───────────────── 库 / schema 作用域（D387） ─────────────────

        /// <summary>
        /// 建 schema。两个门面（执行 / 只生成）共用这一份校验 —— 名字写错在两边都是同一个报错。
        /// <para>
        /// <b>不在这里判方言</b>：Oracle / SQLite / MySQL（仅删侧）的拒绝在各自渲染器里，
        /// 报文才能说清「这家为什么不行、替代路径是什么」。
        /// </para>
        /// </summary>
        /// <param name="dialect">方言实现。</param>
        /// <param name="name">schema 名（裸名）。</param>
        /// <returns>一条建 schema 语句。</returns>
        internal static string CreateSchema(IDdlDialect dialect, string name)
        {
            DdlDefinitionGuard.ValidateSchemaName(name);
            return dialect.RenderCreateSchema(name);
        }

        /// <summary>删 schema。校验与 <see cref="CreateSchema"/> 同一份。</summary>
        /// <param name="dialect">方言实现。</param>
        /// <param name="name">schema 名（裸名）。</param>
        /// <returns>一条删 schema 语句。</returns>
        internal static string DropSchema(IDdlDialect dialect, string name)
        {
            DdlDefinitionGuard.ValidateSchemaName(name);
            return dialect.RenderDropSchema(name);
        }

        /// <summary>建数据库。校验与 schema 共用 <see cref="DdlDefinitionGuard.ValidateDatabaseName"/>。</summary>
        /// <param name="dialect">方言实现。</param>
        /// <param name="name">库名（裸名）。</param>
        /// <returns>一条建库语句。</returns>
        internal static string CreateDatabase(IDdlDialect dialect, string name)
        {
            DdlDefinitionGuard.ValidateDatabaseName(name);
            return dialect.RenderCreateDatabase(name);
        }

        /// <summary>删数据库。校验与 <see cref="CreateDatabase"/> 同一份。</summary>
        /// <param name="dialect">方言实现。</param>
        /// <param name="name">库名（裸名）。</param>
        /// <returns>一条删库语句。</returns>
        internal static string DropDatabase(IDdlDialect dialect, string name)
        {
            DdlDefinitionGuard.ValidateDatabaseName(name);
            return dialect.RenderDropDatabase(name);
        }

        // ───────────────── 外键检查开关（D388） ─────────────────

        /// <summary>表级关闭外键检查（只关该表上的外键约束；SQL Server / Oracle 兑现，其余抛 <c>DDL.FK_CHECK</c>）。</summary>
        internal static string DisableTableForeignKeyChecks(IDdlDialect dialect, string schema, string table)
        {
            RequireTableName(table);
            return dialect.RenderDisableTableForeignKeyChecks(schema, table);
        }

        /// <summary>表级恢复外键检查（<paramref name="validateExisting"/> = false 时不复验已有行）。</summary>
        internal static string EnableTableForeignKeyChecks(
            IDdlDialect dialect, string schema, string table, bool validateExisting)
        {
            RequireTableName(table);
            return dialect.RenderEnableTableForeignKeyChecks(schema, table, validateExisting);
        }

        /// <summary>
        /// 会话级外键检查开关（PostgreSQL / MySQL / SQLite 兑现，其余抛 <c>DDL.FK_CHECK</c>）。
        /// <para>
        /// <b>先渲染、再判事务外</b>（同 D387 的顺序判据）：方言不支持时先报 <c>DDL.FK_CHECK</c>，
        /// 而不是「不能在事务内执行」—— 后者会让人以为提交事务就好了。
        /// </para>
        /// </summary>
        internal static string SessionForeignKeyChecks(
            IDdlDialect dialect, IDialect meta, bool inTransaction, bool enabled)
        {
            string sql = dialect.RenderSessionForeignKeyChecks(enabled);
            DdlCapabilityGuard.EnsureSessionForeignKeyToggleUsable(
                meta, inTransaction, enabled ? "开启会话外键检查" : "关闭会话外键检查");
            return sql;
        }

        // ───────────────────────── 共用 ─────────────────────────

        private static void EnsureTableCommentsSupported(IDialect meta, DdlTable table)
        {
            bool hasComments = !string.IsNullOrEmpty(table.Comment);
            if (!hasComments && table.Columns != null)
            {
                for (int i = 0; i < table.Columns.Count; i++)
                {
                    if (table.Columns[i] != null && !string.IsNullOrEmpty(table.Columns[i].Comment))
                    {
                        hasComments = true;
                        break;
                    }
                }
            }

            if (hasComments)
            {
                DdlCapabilityGuard.EnsureCommentsSupported(meta, "表 / 列");
            }
        }

        private static void RequireTableName(string table)
        {
            if (string.IsNullOrEmpty(table))
            {
                throw new ArgumentException("DDL 表名不能为空。", "table");
            }
        }

        private static void RequireColumnName(string column)
        {
            if (string.IsNullOrEmpty(column))
            {
                throw new ArgumentException("DDL 列名不能为空。", "column");
            }
        }
    }
}
