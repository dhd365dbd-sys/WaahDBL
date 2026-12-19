using System;
using System.Collections.Generic;
using System.Text;
using WaahDBL.Ddl;
using WaahDBL.Dialect;

namespace WaahDBL.Providers.PostgreSql
{
    /// <summary>
    /// PostgreSQL 的 Schema 只读能力（D366）：表存在性、手工索引目录、列类型等价判断。
    /// <para>
    /// 索引查询依赖 <c>pg_index.indnkeyatts</c>（PostgreSQL 11+）来排除 <c>INCLUDE</c> 列；
    /// 本库的 DDL 本身也不生成 <c>INCLUDE</c> 索引。
    /// </para>
    /// </summary>
    public sealed partial class PostgreSqlDialect
        : IDdlExistenceDialect, IDdlIndexIntrospectionDialect, IDdlColumnTypeDialect
    {
        /// <inheritdoc />
        public DdlIntrospectionPlan RenderTableExistsQuery(string schema, string table)
        {
            List<ParameterSpec> parameters = new List<ParameterSpec>();
            string schemaParam = DdlIntrospectionSql.AddSchemaParameter(ParameterPrefix, schema, parameters);
            string tableParam = DdlIntrospectionSql.AddTableParameter(ParameterPrefix, table, parameters);

            StringBuilder sql = new StringBuilder();
            sql.Append("SELECT 1 FROM pg_class c\r\n")
               .Append("JOIN pg_namespace n ON n.oid = c.relnamespace\r\n")
               .Append("WHERE c.relkind IN ('r', 'p')\r\n")
               .Append("  AND n.nspname = COALESCE(").Append(schemaParam).Append(", current_schema())\r\n")
               .Append("  AND c.relname = ").Append(tableParam);
            return new DdlIntrospectionPlan(sql.ToString(), parameters);
        }

        /// <inheritdoc />
        public DdlIntrospectionPlan RenderIndexQuery(string schema, IList<string> tableNames)
        {
            List<ParameterSpec> parameters = new List<ParameterSpec>();
            string schemaParam = DdlIntrospectionSql.AddSchemaParameter(ParameterPrefix, schema, parameters);

            StringBuilder sql = new StringBuilder();
            sql.Append(
                "SELECT n.nspname AS table_schema,\r\n"
                + "       c.relname AS table_name,\r\n"
                + "       ic.relname AS index_name,\r\n"
                + "       CASE WHEN i.indisunique THEN 1 ELSE 0 END AS is_unique,\r\n"
                + "       k.ord AS ordinal,\r\n"
                + "       a.attname AS column_name,\r\n"
                + "       CASE WHEN (o.opt & 1) = 1 THEN 1 ELSE 0 END AS is_descending,\r\n"
                + "       pg_get_expr(i.indpred, i.indrelid) AS filter_expression,\r\n"
                // D390：表达式位的 attnum = 0，用 pg_get_indexdef 取该键位的表达式原文。
                + "       CASE WHEN k.attnum = 0\r\n"
                + "            THEN pg_get_indexdef(i.indexrelid, k.ord::int, true)\r\n"
                + "            ELSE NULL END AS expression,\r\n"
                + "       CAST(NULL AS integer) AS prefix_length\r\n"
                + "FROM pg_index i\r\n"
                + "JOIN pg_class c ON c.oid = i.indrelid\r\n"
                + "JOIN pg_namespace n ON n.oid = c.relnamespace\r\n"
                + "JOIN pg_class ic ON ic.oid = i.indexrelid\r\n"
                + "JOIN LATERAL unnest(i.indkey::int2[]) WITH ORDINALITY AS k(attnum, ord) ON TRUE\r\n"
                + "JOIN LATERAL unnest(i.indoption::int2[]) WITH ORDINALITY AS o(opt, ord) ON o.ord = k.ord\r\n"
                // 表达式位的 attnum = 0 在 pg_attribute 里没有行：必须 LEFT JOIN，否则整条索引被丢掉。
                + "LEFT JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum = k.attnum\r\n"
                + "WHERE NOT i.indisprimary\r\n"
                + "  AND i.indisvalid\r\n"
                + "  AND k.ord <= i.indnkeyatts\r\n"
                + "  AND NOT EXISTS (SELECT 1 FROM pg_constraint con WHERE con.conindid = i.indexrelid)\r\n"
                + "  AND n.nspname = COALESCE(").Append(schemaParam).Append(", current_schema())");

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilter(
                    sql, "c.relname", ParameterPrefix, tableNames, parameters);
            }

            sql.Append("\r\nORDER BY n.nspname, c.relname, ic.relname, k.ord");
            return new DdlIntrospectionPlan(sql.ToString(), parameters);
        }

        /// <inheritdoc />
        string IDdlColumnTypeDialect.RenderColumnType(DdlColumn column)
        {
            return RenderDdlType(column);
        }

        /// <inheritdoc />
        bool IDdlColumnTypeDialect.ColumnTypeMatches(DdlColumn expected, TableColumnDefinition actual)
        {
            return string.Equals(
                CanonicalPgType(RenderDdlType(expected)),
                CanonicalPgType(actual.DataType),
                StringComparison.Ordinal);
        }

        private static string CanonicalPgType(string type)
        {
            string normalized = DdlTypeText.Normalize(type);
            string baseName = DdlTypeText.BaseName(normalized);
            string args = DdlTypeText.Arguments(normalized);

            switch (baseName)
            {
                case "varchar":
                case "charactervarying":
                    baseName = "charactervarying";
                    break;
                case "char":
                case "character":
                    baseName = "character";
                    break;
                case "timestamp":
                case "timestampwithouttimezone":
                    baseName = "timestampwithouttimezone";
                    break;
                case "timestamptz":
                case "timestampwithtimezone":
                    baseName = "timestampwithtimezone";
                    break;
                case "time":
                case "timewithouttimezone":
                    baseName = "timewithouttimezone";
                    break;
                case "timetz":
                case "timewithtimezone":
                    baseName = "timewithtimezone";
                    break;
                case "bool":
                case "boolean":
                    baseName = "boolean";
                    break;
                case "int":
                case "int4":
                case "integer":
                    baseName = "integer";
                    break;
                case "int8":
                case "bigint":
                    baseName = "bigint";
                    break;
                case "int2":
                case "smallint":
                    baseName = "smallint";
                    break;
                case "float4":
                case "real":
                    baseName = "real";
                    break;
                case "float8":
                case "doubleprecision":
                    baseName = "doubleprecision";
                    break;
                case "decimal":
                case "numeric":
                    baseName = "numeric";
                    break;
            }

            return args == null ? baseName : baseName + "(" + args + ")";
        }
    }
}
