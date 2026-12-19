using System;
using System.Collections.Generic;
using System.Text;
using WaahDBL.Dialect;

namespace WaahDBL.Providers.Sqlite
{
    /// <summary>
    /// SQLite 的表结构读取（D365）：<c>sqlite_master</c> + 表值 <c>pragma_table_info</c>；
    /// 约束来自 <c>pragma_table_info(pk)</c> 与 <c>pragma_index_list / pragma_index_info</c>。
    /// <para>
    /// <b>声明类型是自由文本</b>（SQLite 不做类型约束），<c>length / precision / scale</c>
    /// 由 <c>type</c> 里的括号<b>尽力解析</b>：没有括号就是 <c>null</c>，不做「按类型名猜」。
    /// </para>
    /// <para>
    /// SQLite 没有 schema 层：只接受 <c>null</c> 或 <c>main</c>；其他 schema 构建期拒绝，
    /// 不静默当作 <c>main</c>。
    /// </para>
    /// </summary>
    public sealed partial class SqliteDialect : IDdlIntrospectionDialect
    {
        /// <inheritdoc />
        public DdlIntrospectionPlan RenderTableQuery(
            string schema, IList<string> tableNames, bool includeTables, bool includeViews)
        {
            RequireMainSchema(schema);

            List<ParameterSpec> parameters = new List<ParameterSpec>();
            StringBuilder sql = new StringBuilder();
            sql.Append(
                "SELECT 'main' AS table_schema,\r\n"
                + "       m.name AS table_name,\r\n"
                + "       CASE WHEN m.type = 'view' THEN 1 ELSE 0 END AS is_view,\r\n"
                + "       CAST(NULL AS TEXT) AS table_comment,\r\n"
                + "       p.name AS column_name,\r\n"
                + "       p.cid + 1 AS ordinal,\r\n"
                + "       CASE WHEN instr(p.type, '(') > 0\r\n"
                + "            THEN trim(substr(p.type, 1, instr(p.type, '(') - 1))\r\n"
                + "            ELSE trim(p.type) END AS type_name,\r\n"
                + "       p.type AS data_type,\r\n"
                + "       CASE WHEN instr(p.type, '(') > 0 AND instr(p.type, ')') > 0\r\n"
                + "                  AND instr(p.type, ',') = 0\r\n"
                + "            THEN CAST(substr(p.type, instr(p.type, '(') + 1,\r\n"
                + "                 instr(p.type, ')') - instr(p.type, '(') - 1) AS INTEGER)\r\n"
                + "            ELSE NULL END AS length,\r\n"
                + "       CASE WHEN instr(p.type, '(') > 0 AND instr(p.type, ')') > 0\r\n"
                + "                  AND instr(p.type, ',') > 0\r\n"
                + "            THEN CAST(substr(p.type, instr(p.type, '(') + 1,\r\n"
                + "                 instr(p.type, ',') - instr(p.type, '(') - 1) AS INTEGER)\r\n"
                + "            ELSE NULL END AS precision,\r\n"
                + "       CASE WHEN instr(p.type, '(') > 0 AND instr(p.type, ')') > 0\r\n"
                + "                  AND instr(p.type, ',') > 0\r\n"
                + "            THEN CAST(substr(p.type, instr(p.type, ',') + 1,\r\n"
                + "                 instr(p.type, ')') - instr(p.type, ',') - 1) AS INTEGER)\r\n"
                + "            ELSE NULL END AS scale,\r\n"
                // INTEGER PRIMARY KEY 是 rowid 别名：pragma 的 notnull 为 0，但 NULL 实际不可插入。
                + "       CASE WHEN p.\"notnull\" = 0 AND p.pk = 0 THEN 1 ELSE 0 END AS is_nullable,\r\n"
                + "       CASE WHEN m.type = 'table' AND p.pk = 1\r\n"
                + "                  AND lower(trim(p.type)) = 'integer'\r\n"
                + "                  AND (SELECT COUNT(*) FROM pragma_table_info(m.name) WHERE pk > 0) = 1\r\n"
                + "            THEN 1 ELSE 0 END AS is_identity,\r\n"
                + "       p.dflt_value AS default_value,\r\n"
                + "       CAST(NULL AS TEXT) AS column_comment\r\n"
                + "FROM sqlite_master m\r\n"
                + "CROSS JOIN pragma_table_info(m.name) p\r\n"
                + "WHERE ");

            AppendKindFilter(sql, includeTables, includeViews);
            sql.Append("\r\n  AND substr(m.name, 1, 7) <> 'sqlite_'");

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilter(
                    sql, "m.name", ParameterPrefix, tableNames, parameters);
            }

            sql.Append("\r\nORDER BY m.name, p.cid");
            return new DdlIntrospectionPlan(sql.ToString(), parameters);
        }

        /// <inheritdoc />
        public DdlIntrospectionPlan RenderConstraintQuery(
            string schema, IList<string> tableNames, bool includeTables, bool includeViews)
        {
            RequireMainSchema(schema);

            List<ParameterSpec> parameters = new List<ParameterSpec>();
            StringBuilder sql = new StringBuilder();
            sql.Append(
                "SELECT 'main' AS table_schema,\r\n"
                + "       m.name AS table_name,\r\n"
                + "       'PRIMARY' AS constraint_name,\r\n"
                + "       'P' AS constraint_type,\r\n"
                + "       p.name AS column_name,\r\n"
                + "       p.pk AS ordinal\r\n"
                + "FROM sqlite_master m\r\n"
                + "CROSS JOIN pragma_table_info(m.name) p\r\n"
                + "WHERE m.type = 'table' AND p.pk > 0");

            if (!includeTables)
            {
                sql.Append("\r\n  AND 1 = 0");
            }

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilter(
                    sql, "m.name", ParameterPrefix, tableNames, parameters);
            }

            sql.Append("\r\nUNION ALL\r\n"
                + "SELECT 'main' AS table_schema,\r\n"
                + "       m.name AS table_name,\r\n"
                + "       il.name AS constraint_name,\r\n"
                + "       'U' AS constraint_type,\r\n"
                + "       ii.name AS column_name,\r\n"
                + "       ii.seqno + 1 AS ordinal\r\n"
                + "FROM sqlite_master m\r\n"
                + "CROSS JOIN pragma_index_list(m.name) il\r\n"
                + "CROSS JOIN pragma_index_info(il.name) ii\r\n"
                + "WHERE m.type = 'table' AND il.\"unique\" = 1 AND il.origin <> 'pk' AND il.partial = 0\r\n"
                + "  AND ii.name IS NOT NULL");

            if (!includeTables)
            {
                sql.Append("\r\n  AND 1 = 0");
            }

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilterPlaceholders(
                    sql, "m.name", ParameterPrefix, tableNames);
            }

            sql.Append("\r\nORDER BY table_schema, table_name, constraint_name, ordinal");
            return new DdlIntrospectionPlan(sql.ToString(), parameters);
        }

        /// <inheritdoc />
        /// <remarks>
        /// SQLite <b>不保存外键名</b>（<c>PRAGMA foreign_key_list</c> 只给 id / seq），
        /// 所以 <c>constraint_name</c> 恒为 <c>NULL</c> —— 不编假名（编了之后按名删除会失败）。
        /// </remarks>
        public DdlIntrospectionPlan RenderForeignKeyQuery(
            string schema, IList<string> tableNames, bool includeTables, bool includeViews)
        {
            RequireMainSchema(schema);

            List<ParameterSpec> parameters = new List<ParameterSpec>();
            StringBuilder sql = new StringBuilder();
            sql.Append(
                "SELECT 'main' AS table_schema,\r\n"
                + "       m.name AS table_name,\r\n"
                + "       CAST(NULL AS TEXT) AS constraint_name,\r\n"
                + "       f.\"from\" AS column_name,\r\n"
                + "       f.seq + 1 AS ordinal,\r\n"
                + "       'main' AS ref_schema,\r\n"
                + "       f.\"table\" AS ref_table,\r\n"
                // REFERENCES 省了列清单时 to 是 NULL，语义是「父表的主键」——
                // 按父表 pragma 的 pk 顺序补出来，这不是猜，是 SQLite 明文定义的语义。
                + "       COALESCE(f.\"to\",\r\n"
                + "           (SELECT p.name FROM pragma_table_info(f.\"table\") p WHERE p.pk = f.seq + 1))\r\n"
                + "           AS ref_column,\r\n"
                + "       CASE f.on_delete\r\n"
                + "           WHEN 'CASCADE' THEN 'CASCADE'\r\n"
                + "           WHEN 'SET NULL' THEN 'SET NULL'\r\n"
                + "           ELSE NULL END AS on_delete,\r\n"
                // pragma 的 on_update 是独立一列（D377）；SQLite 两个动作都支持。
                + "       CASE f.on_update\r\n"
                + "           WHEN 'CASCADE' THEN 'CASCADE'\r\n"
                + "           WHEN 'SET NULL' THEN 'SET NULL'\r\n"
                + "           ELSE NULL END AS update_rule,\r\n"
                // D390：pragma_foreign_key_list 不报延迟属性（只存 sqlite_master.sql 原文）；恒 NULL。
                + "       CAST(NULL AS TEXT) AS deferral\r\n"
                + "FROM sqlite_master m\r\n"
                + "CROSS JOIN pragma_foreign_key_list(m.name) f\r\n"
                + "WHERE m.type = 'table'");

            if (!includeTables)
            {
                sql.Append("\r\n  AND 1 = 0");
            }

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilter(
                    sql, "m.name", ParameterPrefix, tableNames, parameters);
            }

            // id 是 SQLite 给每个外键编号的顺序（seq 是外键内部的列序号）：
            // 按 (id, seq) 输出，核心层才能靠「ordinal 回退」把匿名外键切成一条条。
            sql.Append("\r\nORDER BY m.name, f.id, f.seq");
            return new DdlIntrospectionPlan(sql.ToString(), parameters);
        }

        /// <inheritdoc />
        public bool ReadsCheckConstraints
        {
            // CHECK 只存在 sqlite_master.sql 的建表文本里，没有结构化目录。
            get { return false; }
        }

        /// <inheritdoc />
        /// <exception cref="WaahDBL.NotSupportedException">恒抛出（本方言 <c>ReadsCheckConstraints</c> 为 false）。</exception>
        public DdlIntrospectionPlan RenderCheckQuery(
            string schema, IList<string> tableNames, bool includeTables, bool includeViews)
        {
            throw new WaahDBL.NotSupportedException(
                "SQLite 读不到 CHECK 约束：它没有结构化目录，CHECK 只存在 sqlite_master.sql 的建表文本里。"
                + "本库不解析 DDL 文本（按文本猜语法会给出错的结构）。"
                + "需要时请自己读 sqlite_master.sql 解析。"
                + "注意 TableDefinition.CheckConstraints 在 SQLite 上恒为空 —— 空不等于没有。",
                "DDL.INTROSPECT",
                Name,
                null);
        }

        private static void AppendKindFilter(StringBuilder sql, bool includeTables, bool includeViews)
        {
            if (includeTables && includeViews)
            {
                sql.Append("m.type IN ('table', 'view')");
            }
            else if (includeTables)
            {
                sql.Append("m.type = 'table'");
            }
            else
            {
                sql.Append("m.type = 'view'");
            }
        }

        private void RequireMainSchema(string schema)
        {
            if (string.IsNullOrEmpty(schema)
                || string.Equals(schema, "main", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            throw new WaahDBL.NotSupportedException(
                "SQLite 没有 schema 层，表结构读取只接受 schema = null 或 \"main\"，收到的是 \""
                + schema + "\"。折叠布局下 schema 会并进表名，由 GetTablesIn(schema, …) 处理。",
                "DDL.INTROSPECT",
                Name,
                null);
        }
    }
}
