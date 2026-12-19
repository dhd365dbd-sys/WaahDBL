using System.Collections.Generic;
using System.Text;
using WaahDBL.Dialect;

namespace WaahDBL.Providers.MySql
{
    /// <summary>
    /// MySQL 的表结构读取（D365）：<c>information_schema.TABLES / COLUMNS</c>；
    /// 约束来自 <c>information_schema.STATISTICS</c>（主键 + 唯一索引）。
    /// <para>
    /// <c>COLUMN_TYPE</c> 本身就是带长度的完整类型（<c>varchar(20)</c> / <c>decimal(18,2)</c>），
    /// 直接作为 <c>data_type</c>；<c>DATA_TYPE</c> 作基础类型名。
    /// </para>
    /// </summary>
    public sealed partial class MySqlDialect : IDdlIntrospectionDialect
    {
        /// <inheritdoc />
        public DdlIntrospectionPlan RenderTableQuery(
            string schema, IList<string> tableNames, bool includeTables, bool includeViews)
        {
            List<ParameterSpec> parameters = new List<ParameterSpec>();
            string schemaParam = DdlIntrospectionSql.AddSchemaParameter(ParameterPrefix, schema, parameters);

            StringBuilder sql = new StringBuilder();
            sql.Append(
                "SELECT t.TABLE_SCHEMA AS table_schema,\r\n"
                + "       t.TABLE_NAME AS table_name,\r\n"
                + "       CASE WHEN t.TABLE_TYPE = 'VIEW' THEN 1 ELSE 0 END AS is_view,\r\n"
                + "       t.TABLE_COMMENT AS table_comment,\r\n"
                + "       c.COLUMN_NAME AS column_name,\r\n"
                + "       c.ORDINAL_POSITION AS ordinal,\r\n"
                + "       c.DATA_TYPE AS type_name,\r\n"
                + "       c.COLUMN_TYPE AS data_type,\r\n"
                + "       CASE WHEN c.CHARACTER_MAXIMUM_LENGTH IS NULL THEN NULL\r\n"
                + "            WHEN c.CHARACTER_MAXIMUM_LENGTH > 2147483647 THEN -1\r\n"
                + "            ELSE c.CHARACTER_MAXIMUM_LENGTH END AS `length`,\r\n"
                + "       CASE WHEN c.DATA_TYPE IN ('decimal', 'numeric') THEN c.NUMERIC_PRECISION ELSE NULL END AS `precision`,\r\n"
                + "       CASE WHEN c.DATA_TYPE IN ('decimal', 'numeric') THEN c.NUMERIC_SCALE ELSE NULL END AS `scale`,\r\n"
                + "       CASE WHEN c.IS_NULLABLE = 'YES' THEN 1 ELSE 0 END AS is_nullable,\r\n"
                + "       CASE WHEN c.EXTRA LIKE '%auto_increment%' THEN 1 ELSE 0 END AS is_identity,\r\n"
                + "       c.COLUMN_DEFAULT AS default_value,\r\n"
                + "       c.COLUMN_COMMENT AS column_comment\r\n"
                + "FROM information_schema.TABLES t\r\n"
                + "JOIN information_schema.COLUMNS c\r\n"
                + "       ON c.TABLE_SCHEMA = t.TABLE_SCHEMA AND c.TABLE_NAME = t.TABLE_NAME\r\n"
                + "WHERE ");

            AppendKindFilter(sql, includeTables, includeViews);
            sql.Append("\r\n  AND t.TABLE_SCHEMA = COALESCE(").Append(schemaParam).Append(", DATABASE())");

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilter(
                    sql, "t.TABLE_NAME", ParameterPrefix, tableNames, parameters);
            }

            sql.Append("\r\nORDER BY t.TABLE_SCHEMA, t.TABLE_NAME, c.ORDINAL_POSITION");
            return new DdlIntrospectionPlan(sql.ToString(), parameters);
        }

        /// <inheritdoc />
        public DdlIntrospectionPlan RenderConstraintQuery(
            string schema, IList<string> tableNames, bool includeTables, bool includeViews)
        {
            List<ParameterSpec> parameters = new List<ParameterSpec>();
            string schemaParam = DdlIntrospectionSql.AddSchemaParameter(ParameterPrefix, schema, parameters);

            StringBuilder sql = new StringBuilder();
            sql.Append(
                "SELECT t.TABLE_SCHEMA AS table_schema,\r\n"
                + "       t.TABLE_NAME AS table_name,\r\n"
                + "       t.INDEX_NAME AS constraint_name,\r\n"
                + "       CASE WHEN t.INDEX_NAME = 'PRIMARY' THEN 'P' ELSE 'U' END AS constraint_type,\r\n"
                + "       t.COLUMN_NAME AS column_name,\r\n"
                + "       t.SEQ_IN_INDEX AS ordinal\r\n"
                + "FROM information_schema.STATISTICS t\r\n"
                + "JOIN information_schema.TABLES tb\r\n"
                + "       ON tb.TABLE_SCHEMA = t.TABLE_SCHEMA AND tb.TABLE_NAME = t.TABLE_NAME\r\n"
                + "      AND tb.TABLE_TYPE = 'BASE TABLE'\r\n"
                + "WHERE t.NON_UNIQUE = 0\r\n"
                + "  AND t.COLUMN_NAME IS NOT NULL\r\n"
                + "  AND t.TABLE_SCHEMA = COALESCE(").Append(schemaParam).Append(", DATABASE())");

            if (!includeTables)
            {
                sql.Append("\r\n  AND 1 = 0");
            }

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilter(
                    sql, "t.TABLE_NAME", ParameterPrefix, tableNames, parameters);
            }

            sql.Append("\r\nORDER BY t.TABLE_SCHEMA, t.TABLE_NAME, t.INDEX_NAME, t.SEQ_IN_INDEX");
            return new DdlIntrospectionPlan(sql.ToString(), parameters);
        }

        /// <inheritdoc />
        public DdlIntrospectionPlan RenderForeignKeyQuery(
            string schema, IList<string> tableNames, bool includeTables, bool includeViews)
        {
            List<ParameterSpec> parameters = new List<ParameterSpec>();
            string schemaParam = DdlIntrospectionSql.AddSchemaParameter(ParameterPrefix, schema, parameters);

            StringBuilder sql = new StringBuilder();
            sql.Append(
                "SELECT k.TABLE_SCHEMA AS table_schema,\r\n"
                + "       k.TABLE_NAME AS table_name,\r\n"
                + "       k.CONSTRAINT_NAME AS constraint_name,\r\n"
                + "       k.COLUMN_NAME AS column_name,\r\n"
                + "       k.ORDINAL_POSITION AS ordinal,\r\n"
                + "       k.REFERENCED_TABLE_SCHEMA AS ref_schema,\r\n"
                + "       k.REFERENCED_TABLE_NAME AS ref_table,\r\n"
                + "       k.REFERENCED_COLUMN_NAME AS ref_column,\r\n"
                + "       CASE r.DELETE_RULE\r\n"
                + "           WHEN 'CASCADE' THEN 'CASCADE'\r\n"
                + "           WHEN 'SET NULL' THEN 'SET NULL'\r\n"
                + "           ELSE NULL END AS on_delete,\r\n"
                // UPDATE_RULE 是同一行里的另一列（D377）；未写时 MySQL 报 RESTRICT / NO ACTION。
                + "       CASE r.UPDATE_RULE\r\n"
                + "           WHEN 'CASCADE' THEN 'CASCADE'\r\n"
                + "           WHEN 'SET NULL' THEN 'SET NULL'\r\n"
                + "           ELSE NULL END AS update_rule,\r\n"
                // MySQL 没有 DEFERRABLE 语法（D389 探针 1064）：恒不可延迟。
                + "       CAST(NULL AS CHAR) AS deferral\r\n"
                + "FROM information_schema.KEY_COLUMN_USAGE k\r\n"
                + "JOIN information_schema.TABLES tb\r\n"
                + "       ON tb.TABLE_SCHEMA = k.TABLE_SCHEMA AND tb.TABLE_NAME = k.TABLE_NAME\r\n"
                + "      AND tb.TABLE_TYPE = 'BASE TABLE'\r\n"
                + "LEFT JOIN information_schema.REFERENTIAL_CONSTRAINTS r\r\n"
                + "       ON r.CONSTRAINT_SCHEMA = k.CONSTRAINT_SCHEMA\r\n"
                + "      AND r.CONSTRAINT_NAME = k.CONSTRAINT_NAME AND r.TABLE_NAME = k.TABLE_NAME\r\n"
                + "WHERE k.REFERENCED_TABLE_NAME IS NOT NULL\r\n"
                + "  AND k.TABLE_SCHEMA = COALESCE(").Append(schemaParam).Append(", DATABASE())");

            if (!includeTables)
            {
                sql.Append("\r\n  AND 1 = 0");
            }

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilter(
                    sql, "k.TABLE_NAME", ParameterPrefix, tableNames, parameters);
            }

            sql.Append("\r\nORDER BY k.TABLE_SCHEMA, k.TABLE_NAME, k.CONSTRAINT_NAME, k.ORDINAL_POSITION");
            return new DdlIntrospectionPlan(sql.ToString(), parameters);
        }

        /// <inheritdoc />
        public bool ReadsCheckConstraints
        {
            get { return true; }
        }

        /// <inheritdoc />
        /// <remarks>
        /// <b>版本前提</b>：<c>information_schema.CHECK_CONSTRAINTS</c> 是 <b>8.0.16</b> 才有的视图，
        /// 更早的 8.0.x / 5.7 上这条查询会直接报「表不存在」。CHECK 的表达式只有这一处能拿到，
        /// 没有可降级的等价来源 —— 所以低版本上表结构读取会整体失败，而不是静默给出「没有 CHECK」。
        /// </remarks>
        public DdlIntrospectionPlan RenderCheckQuery(
            string schema, IList<string> tableNames, bool includeTables, bool includeViews)
        {
            List<ParameterSpec> parameters = new List<ParameterSpec>();
            string schemaParam = DdlIntrospectionSql.AddSchemaParameter(ParameterPrefix, schema, parameters);

            StringBuilder sql = new StringBuilder();
            sql.Append(
                "SELECT tc.TABLE_SCHEMA AS table_schema,\r\n"
                + "       tc.TABLE_NAME AS table_name,\r\n"
                + "       cc.CONSTRAINT_NAME AS constraint_name,\r\n"
                + "       cc.CHECK_CLAUSE AS check_expression\r\n"
                + "FROM information_schema.CHECK_CONSTRAINTS cc\r\n"
                // CHECK_CONSTRAINTS 只有 schema + 约束名，表名得从 TABLE_CONSTRAINTS 补。
                + "JOIN information_schema.TABLE_CONSTRAINTS tc\r\n"
                + "       ON tc.CONSTRAINT_SCHEMA = cc.CONSTRAINT_SCHEMA\r\n"
                + "      AND tc.CONSTRAINT_NAME = cc.CONSTRAINT_NAME\r\n"
                + "WHERE tc.CONSTRAINT_TYPE = 'CHECK'\r\n"
                + "  AND tc.TABLE_SCHEMA = COALESCE(").Append(schemaParam).Append(", DATABASE())");

            if (!includeTables)
            {
                sql.Append("\r\n  AND 1 = 0");
            }

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilter(
                    sql, "tc.TABLE_NAME", ParameterPrefix, tableNames, parameters);
            }

            sql.Append("\r\nORDER BY tc.TABLE_SCHEMA, tc.TABLE_NAME, cc.CONSTRAINT_NAME");
            return new DdlIntrospectionPlan(sql.ToString(), parameters);
        }

        private static void AppendKindFilter(StringBuilder sql, bool includeTables, bool includeViews)
        {
            if (includeTables && includeViews)
            {
                sql.Append("t.TABLE_TYPE IN ('BASE TABLE', 'VIEW')");
            }
            else if (includeTables)
            {
                sql.Append("t.TABLE_TYPE = 'BASE TABLE'");
            }
            else
            {
                sql.Append("t.TABLE_TYPE = 'VIEW'");
            }
        }
    }
}
