using System;
using System.Collections.Generic;
using System.Text;
using WaahDBL.Ddl;
using WaahDBL.Dialect;

namespace WaahDBL.Providers.MySql
{
    /// <summary>
    /// MySQL 的 Schema 只读能力（D366）：表存在性、手工索引目录、列类型等价判断。
    /// <para>
    /// MySQL 的 <c>index</c> / <c>type</c> 同义，且整数类型在目录里带显示宽度（<c>int(11)</c>）。
    /// 类型等价按「基础类型 + 括号参数」判：整数只看宽度以外的部分，<c>unsigned</c> /
    /// <c>zerofill</c> 这类修饰符必须两边一致。
    /// </para>
    /// <para>
    /// 唯一约束在 MySQL 里就是一个唯一索引，目录无法区分；因此读到的唯一索引可能来自约束。
    /// </para>
    /// </summary>
    public sealed partial class MySqlDialect
        : IDdlExistenceDialect, IDdlIndexIntrospectionDialect, IDdlColumnTypeDialect
    {
        /// <inheritdoc />
        public DdlIntrospectionPlan RenderTableExistsQuery(string schema, string table)
        {
            List<ParameterSpec> parameters = new List<ParameterSpec>();
            string schemaParam = DdlIntrospectionSql.AddSchemaParameter(ParameterPrefix, schema, parameters);
            string tableParam = DdlIntrospectionSql.AddTableParameter(ParameterPrefix, table, parameters);

            StringBuilder sql = new StringBuilder();
            sql.Append("SELECT 1 FROM information_schema.TABLES\r\n")
               .Append("WHERE TABLE_TYPE = 'BASE TABLE'\r\n")
               .Append("  AND TABLE_SCHEMA = COALESCE(").Append(schemaParam).Append(", DATABASE())\r\n")
               .Append("  AND TABLE_NAME = ").Append(tableParam);
            return new DdlIntrospectionPlan(sql.ToString(), parameters);
        }

        /// <inheritdoc />
        public DdlIntrospectionPlan RenderIndexQuery(string schema, IList<string> tableNames)
        {
            List<ParameterSpec> parameters = new List<ParameterSpec>();
            string schemaParam = DdlIntrospectionSql.AddSchemaParameter(ParameterPrefix, schema, parameters);

            StringBuilder sql = new StringBuilder();
            sql.Append(
                "SELECT t.TABLE_SCHEMA AS table_schema,\r\n"
                + "       t.TABLE_NAME AS table_name,\r\n"
                + "       t.INDEX_NAME AS index_name,\r\n"
                + "       CASE WHEN t.NON_UNIQUE = 0 THEN 1 ELSE 0 END AS is_unique,\r\n"
                + "       t.SEQ_IN_INDEX AS ordinal,\r\n"
                + "       t.COLUMN_NAME AS column_name,\r\n"
                + "       CASE WHEN t.COLLATION = 'D' THEN 1 ELSE 0 END AS is_descending,\r\n"
                + "       CAST(NULL AS CHAR) AS filter_expression,\r\n"
                // D390：函数索引的 EXPRESSION 非空（COLUMN_NAME 为 NULL）；前缀索引给 SUB_PART。
                // 注意 EXPRESSION 列是 MySQL 8.0.13+ 才有的（低版本这条查询会报列不存在）。
                + "       t.EXPRESSION AS expression,\r\n"
                + "       t.SUB_PART AS prefix_length\r\n"
                + "FROM information_schema.STATISTICS t\r\n"
                + "JOIN information_schema.TABLES tb\r\n"
                + "       ON tb.TABLE_SCHEMA = t.TABLE_SCHEMA AND tb.TABLE_NAME = t.TABLE_NAME\r\n"
                + "      AND tb.TABLE_TYPE = 'BASE TABLE'\r\n"
                + "WHERE t.INDEX_NAME <> 'PRIMARY'\r\n"
                + "  AND (t.COLUMN_NAME IS NOT NULL OR t.EXPRESSION IS NOT NULL)\r\n"
                + "  AND t.INDEX_TYPE NOT IN ('FULLTEXT', 'SPATIAL')\r\n"
                + "  AND t.TABLE_SCHEMA = COALESCE(").Append(schemaParam).Append(", DATABASE())");

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilter(
                    sql, "t.TABLE_NAME", ParameterPrefix, tableNames, parameters);
            }

            sql.Append("\r\nORDER BY t.TABLE_SCHEMA, t.TABLE_NAME, t.INDEX_NAME, t.SEQ_IN_INDEX");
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
            string want = RenderDdlType(expected);
            string have = actual.DataType;

            if (HasModifier(want, "unsigned") != HasModifier(have, "unsigned")
                || HasModifier(want, "zerofill") != HasModifier(have, "zerofill"))
            {
                return false;
            }

            return string.Equals(
                CanonicalMySqlType(want), CanonicalMySqlType(have), StringComparison.Ordinal);
        }

        private static bool HasModifier(string type, string modifier)
        {
            return DdlTypeText.Normalize(type).IndexOf(modifier, StringComparison.Ordinal) >= 0;
        }

        private static string CanonicalMySqlType(string type)
        {
            string normalized = DdlTypeText.Normalize(type)
                .Replace("unsigned", string.Empty)
                .Replace("zerofill", string.Empty);
            string baseName = DdlTypeText.BaseName(normalized);
            string args = DdlTypeText.Arguments(normalized);

            if (baseName == "integer")
            {
                baseName = "int";
            }
            else if (baseName == "numeric" || baseName == "dec" || baseName == "fixed")
            {
                baseName = "decimal";
            }

            // MySQL 5.7 的整数类型带显示宽度：int(11) 与 int 是同一类型。
            if (args != null && IsIntegerWithDisplayWidth(baseName))
            {
                int width;
                if (int.TryParse(args, out width))
                {
                    return baseName;
                }
            }

            return args == null ? baseName : baseName + "(" + args + ")";
        }

        private static bool IsIntegerWithDisplayWidth(string baseName)
        {
            return baseName == "int"
                || baseName == "bigint"
                || baseName == "smallint"
                || baseName == "mediumint";
        }
    }
}
