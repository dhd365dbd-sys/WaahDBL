using System.Collections.Generic;
using System.Text;
using WaahDBL.Dialect;

namespace WaahDBL.Providers.PostgreSql
{
    /// <summary>
    /// PostgreSQL 的表结构读取（D365）：<c>pg_class / pg_attribute / pg_type / pg_attrdef</c>，
    /// 类型文本走 <c>format_type</c>；约束来自 <c>pg_constraint</c>，另补<b>约束之外</b>的唯一索引。
    /// <para>
    /// <c>atttypmod</c> 的编码：字符类型是「长度 + 4」，<c>numeric</c> 是
    /// 「((precision &lt;&lt; 16) | scale) + 4」—— 这里按公式拆回，不做字符串解析。
    /// </para>
    /// </summary>
    public sealed partial class PostgreSqlDialect : IDdlIntrospectionDialect
    {
        /// <inheritdoc />
        public DdlIntrospectionPlan RenderTableQuery(
            string schema, IList<string> tableNames, bool includeTables, bool includeViews)
        {
            List<ParameterSpec> parameters = new List<ParameterSpec>();
            string schemaParam = DdlIntrospectionSql.AddSchemaParameter(ParameterPrefix, schema, parameters);

            StringBuilder sql = new StringBuilder();
            sql.Append(
                "SELECT n.nspname AS table_schema,\r\n"
                + "       c.relname AS table_name,\r\n"
                + "       CASE WHEN c.relkind IN ('v', 'm') THEN 1 ELSE 0 END AS is_view,\r\n"
                + "       obj_description(c.oid, 'pg_class') AS table_comment,\r\n"
                + "       a.attname AS column_name,\r\n"
                + "       a.attnum AS ordinal,\r\n"
                + "       t.typname AS type_name,\r\n"
                + "       format_type(a.atttypid, a.atttypmod) AS data_type,\r\n"
                + "       CASE WHEN t.typname IN ('varchar', 'bpchar') AND a.atttypmod <> -1\r\n"
                + "            THEN a.atttypmod - 4 ELSE NULL END AS length,\r\n"
                + "       CASE WHEN t.typname = 'numeric' AND a.atttypmod <> -1\r\n"
                + "            THEN ((a.atttypmod - 4) >> 16) & 65535 ELSE NULL END AS precision,\r\n"
                + "       CASE WHEN t.typname = 'numeric' AND a.atttypmod <> -1\r\n"
                + "            THEN (a.atttypmod - 4) & 65535 ELSE NULL END AS scale,\r\n"
                + "       CASE WHEN a.attnotnull THEN 0 ELSE 1 END AS is_nullable,\r\n"
                + "       CASE WHEN a.attidentity IN ('a', 'd')\r\n"
                + "                  OR (ad.adbin IS NOT NULL AND pg_get_expr(ad.adbin, ad.adrelid) LIKE 'nextval(%')\r\n"
                + "            THEN 1 ELSE 0 END AS is_identity,\r\n"
                + "       pg_get_expr(ad.adbin, ad.adrelid) AS default_value,\r\n"
                + "       col_description(c.oid, a.attnum) AS column_comment\r\n"
                + "FROM pg_class c\r\n"
                + "JOIN pg_namespace n ON n.oid = c.relnamespace\r\n"
                + "JOIN pg_attribute a ON a.attrelid = c.oid\r\n"
                + "JOIN pg_type t ON t.oid = a.atttypid\r\n"
                + "LEFT JOIN pg_attrdef ad ON ad.adrelid = c.oid AND ad.adnum = a.attnum\r\n"
                + "WHERE ");

            AppendKindFilter(sql, includeTables, includeViews);
            sql.Append("\r\n  AND a.attnum > 0 AND NOT a.attisdropped");
            sql.Append("\r\n  AND n.nspname = COALESCE(").Append(schemaParam).Append(", current_schema())");

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilter(
                    sql, "c.relname", ParameterPrefix, tableNames, parameters);
            }

            sql.Append("\r\nORDER BY n.nspname, c.relname, a.attnum");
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
                "SELECT n.nspname AS table_schema,\r\n"
                + "       c.relname AS table_name,\r\n"
                + "       con.conname AS constraint_name,\r\n"
                + "       CASE WHEN con.contype = 'p' THEN 'P' ELSE 'U' END AS constraint_type,\r\n"
                + "       a.attname AS column_name,\r\n"
                + "       k.ord AS ordinal\r\n"
                + "FROM pg_constraint con\r\n"
                + "JOIN pg_class c ON c.oid = con.conrelid\r\n"
                + "JOIN pg_namespace n ON n.oid = c.relnamespace\r\n"
                + "JOIN LATERAL unnest(con.conkey) WITH ORDINALITY AS k(attnum, ord) ON TRUE\r\n"
                + "JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum = k.attnum\r\n"
                + "WHERE con.contype IN ('p', 'u')\r\n"
                + "  AND n.nspname = COALESCE(").Append(schemaParam).Append(", current_schema())");

            if (!includeTables)
            {
                sql.Append("\r\n  AND 1 = 0");
            }

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilter(
                    sql, "c.relname", ParameterPrefix, tableNames, parameters);
            }

            // 约束之外的唯一索引（CREATE UNIQUE INDEX）：约束已经覆盖的不重复列出。
            sql.Append("\r\nUNION ALL\r\n"
                + "SELECT n.nspname AS table_schema,\r\n"
                + "       c.relname AS table_name,\r\n"
                + "       ic.relname AS constraint_name,\r\n"
                + "       'U' AS constraint_type,\r\n"
                + "       a.attname AS column_name,\r\n"
                + "       k.ord AS ordinal\r\n"
                + "FROM pg_index i\r\n"
                + "JOIN pg_class c ON c.oid = i.indrelid\r\n"
                + "JOIN pg_namespace n ON n.oid = c.relnamespace\r\n"
                + "JOIN pg_class ic ON ic.oid = i.indexrelid\r\n"
                + "JOIN LATERAL unnest(i.indkey::int2[]) WITH ORDINALITY AS k(attnum, ord) ON TRUE\r\n"
                + "JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum = k.attnum\r\n"
                + "WHERE i.indisunique AND NOT i.indisprimary AND i.indisvalid\r\n"
                + "  AND i.indpred IS NULL\r\n"
                + "  AND NOT EXISTS (SELECT 1 FROM pg_constraint con2 WHERE con2.conindid = i.indexrelid)\r\n"
                + "  AND n.nspname = COALESCE(").Append(schemaParam).Append(", current_schema())");

            if (!includeTables)
            {
                sql.Append("\r\n  AND 1 = 0");
            }

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilterPlaceholders(
                    sql, "c.relname", ParameterPrefix, tableNames);
            }

            sql.Append("\r\nORDER BY table_schema, table_name, constraint_name, ordinal");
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
                "SELECT n.nspname AS table_schema,\r\n"
                + "       c.relname AS table_name,\r\n"
                + "       con.conname AS constraint_name,\r\n"
                + "       a.attname AS column_name,\r\n"
                + "       k.ord AS ordinal,\r\n"
                + "       rn.nspname AS ref_schema,\r\n"
                + "       rc.relname AS ref_table,\r\n"
                + "       ra.attname AS ref_column,\r\n"
                // confdeltype / confupdtype：a=NO ACTION r=RESTRICT c=CASCADE n=SET NULL d=SET DEFAULT
                + "       CASE con.confdeltype\r\n"
                + "           WHEN 'c' THEN 'CASCADE'\r\n"
                + "           WHEN 'n' THEN 'SET NULL'\r\n"
                + "           ELSE NULL END AS on_delete,\r\n"
                // 级联更新是另一列（confupdtype），拿 confdeltype 顶上去会读成「都支持/都不支持」。
                + "       CASE con.confupdtype\r\n"
                + "           WHEN 'c' THEN 'CASCADE'\r\n"
                + "           WHEN 'n' THEN 'SET NULL'\r\n"
                + "           ELSE NULL END AS update_rule,\r\n"
                // D390：condeferrable=false 是不可延迟；可延迟时 condeferred 区分 INITIALLY DEFERRED / IMMEDIATE。
                + "       CASE WHEN NOT con.condeferrable THEN NULL\r\n"
                + "            WHEN con.condeferred THEN 'DEFERRED'\r\n"
                + "            ELSE 'IMMEDIATE' END AS deferral\r\n"
                + "FROM pg_constraint con\r\n"
                + "JOIN pg_class c ON c.oid = con.conrelid\r\n"
                + "JOIN pg_namespace n ON n.oid = c.relnamespace\r\n"
                // conkey 与 confkey 是位置配对的两个数组：按 ord 对齐，而不是按列名猜。
                + "JOIN LATERAL unnest(con.conkey) WITH ORDINALITY AS k(attnum, ord) ON TRUE\r\n"
                + "JOIN LATERAL unnest(con.confkey) WITH ORDINALITY AS r(attnum, ord) ON r.ord = k.ord\r\n"
                + "JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum = k.attnum\r\n"
                + "JOIN pg_class rc ON rc.oid = con.confrelid\r\n"
                + "JOIN pg_namespace rn ON rn.oid = rc.relnamespace\r\n"
                + "JOIN pg_attribute ra ON ra.attrelid = rc.oid AND ra.attnum = r.attnum\r\n"
                + "WHERE con.contype = 'f'\r\n"
                + "  AND n.nspname = COALESCE(").Append(schemaParam).Append(", current_schema())");

            if (!includeTables)
            {
                sql.Append("\r\n  AND 1 = 0");
            }

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilter(
                    sql, "c.relname", ParameterPrefix, tableNames, parameters);
            }

            sql.Append("\r\nORDER BY n.nspname, c.relname, con.conname, k.ord");
            return new DdlIntrospectionPlan(sql.ToString(), parameters);
        }

        /// <inheritdoc />
        public bool ReadsCheckConstraints
        {
            get { return true; }
        }

        /// <inheritdoc />
        public DdlIntrospectionPlan RenderCheckQuery(
            string schema, IList<string> tableNames, bool includeTables, bool includeViews)
        {
            List<ParameterSpec> parameters = new List<ParameterSpec>();
            string schemaParam = DdlIntrospectionSql.AddSchemaParameter(ParameterPrefix, schema, parameters);

            StringBuilder sql = new StringBuilder();
            sql.Append(
                "SELECT n.nspname AS table_schema,\r\n"
                + "       c.relname AS table_name,\r\n"
                + "       con.conname AS constraint_name,\r\n"
                // conbin 是节点树，只有 pg_get_expr 才能还原成可读文本。
                + "       pg_get_expr(con.conbin, con.conrelid) AS check_expression\r\n"
                + "FROM pg_constraint con\r\n"
                + "JOIN pg_class c ON c.oid = con.conrelid\r\n"
                + "JOIN pg_namespace n ON n.oid = c.relnamespace\r\n"
                + "WHERE con.contype = 'c'\r\n"
                + "  AND n.nspname = COALESCE(").Append(schemaParam).Append(", current_schema())");

            if (!includeTables)
            {
                sql.Append("\r\n  AND 1 = 0");
            }

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilter(
                    sql, "c.relname", ParameterPrefix, tableNames, parameters);
            }

            sql.Append("\r\nORDER BY n.nspname, c.relname, con.conname");
            return new DdlIntrospectionPlan(sql.ToString(), parameters);
        }

        private static void AppendKindFilter(StringBuilder sql, bool includeTables, bool includeViews)
        {
            if (includeTables && includeViews)
            {
                sql.Append("c.relkind IN ('r', 'p', 'v', 'm')");
            }
            else if (includeTables)
            {
                sql.Append("c.relkind IN ('r', 'p')");
            }
            else
            {
                sql.Append("c.relkind IN ('v', 'm')");
            }
        }
    }
}
