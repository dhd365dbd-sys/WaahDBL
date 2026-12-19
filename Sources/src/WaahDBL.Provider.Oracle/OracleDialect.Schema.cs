using System;
using System.Collections.Generic;
using System.Text;
using WaahDBL.Ddl;
using WaahDBL.Dialect;

namespace WaahDBL.Providers.Oracle
{
    /// <summary>
    /// Oracle 的 Schema 只读能力（D366）：表存在性、手工索引目录、列类型等价判断。
    /// <para>
    /// 索引只取 <c>NORMAL</c> 类型且 <c>VALID</c> 的索引，排除约束背书索引、
    /// 位图 / 函数索引 / 域索引 / LOB 索引。
    /// </para>
    /// </summary>
    public sealed partial class OracleDialect
        : IDdlExistenceDialect, IDdlIndexIntrospectionDialect, IDdlColumnTypeDialect
    {
        /// <inheritdoc />
        public DdlIntrospectionPlan RenderTableExistsQuery(string schema, string table)
        {
            List<ParameterSpec> parameters = new List<ParameterSpec>();
            string schemaParam = DdlIntrospectionSql.AddSchemaParameter(ParameterPrefix, schema, parameters);
            string tableParam = DdlIntrospectionSql.AddTableParameter(ParameterPrefix, table, parameters);

            StringBuilder sql = new StringBuilder();
            sql.Append("SELECT 1 FROM ALL_OBJECTS\r\n")
               .Append("WHERE OBJECT_TYPE = 'TABLE'\r\n")
               .Append("  AND SUBOBJECT_NAME IS NULL\r\n")
               .Append("  AND OBJECT_NAME NOT LIKE 'BIN$%'\r\n")
               .Append("  AND OWNER = COALESCE(").Append(schemaParam)
               .Append(", SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA'))\r\n")
               .Append("  AND OBJECT_NAME = ").Append(tableParam);
            return new DdlIntrospectionPlan(sql.ToString(), parameters);
        }

        /// <inheritdoc />
        public DdlIntrospectionPlan RenderIndexQuery(string schema, IList<string> tableNames)
        {
            List<ParameterSpec> parameters = new List<ParameterSpec>();
            string schemaParam = DdlIntrospectionSql.AddSchemaParameter(ParameterPrefix, schema, parameters);

            StringBuilder sql = new StringBuilder();
            sql.Append(
                "SELECT i.OWNER AS table_schema,\r\n"
                + "       i.TABLE_NAME AS table_name,\r\n"
                + "       i.INDEX_NAME AS index_name,\r\n"
                + "       CASE WHEN i.UNIQUENESS = 'UNIQUE' THEN 1 ELSE 0 END AS is_unique,\r\n"
                + "       ic.COLUMN_POSITION AS ordinal,\r\n"
                // 函数索引 / DESC 索引的列名是 SYS_NC… 隐藏列：交给 expression 表达，列名置 NULL。
                + "       CASE WHEN i.INDEX_TYPE = 'NORMAL' THEN ic.COLUMN_NAME\r\n"
                + "            ELSE CAST(NULL AS VARCHAR2(128)) END AS column_name,\r\n"
                + "       CASE WHEN ic.DESCEND = 'DESC' THEN 1 ELSE 0 END AS is_descending,\r\n"
                + "       CAST(NULL AS VARCHAR2(4000)) AS filter_expression,\r\n"
                // ALL_IND_EXPRESSIONS.COLUMN_EXPRESSION 是 LONG（必须 ConfigureLongFetch）。
                // 普通列为 NULL；函数索引给表达式；DESC 索引给 "列名"（核心层还原成列键）。
                + "       ie.COLUMN_EXPRESSION AS expression,\r\n"
                + "       CAST(NULL AS NUMBER) AS prefix_length\r\n"
                + "FROM ALL_INDEXES i\r\n"
                + "JOIN ALL_IND_COLUMNS ic\r\n"
                + "       ON ic.INDEX_OWNER = i.OWNER AND ic.INDEX_NAME = i.INDEX_NAME\r\n"
                + "      AND ic.TABLE_NAME = i.TABLE_NAME\r\n"
                + "LEFT JOIN ALL_IND_EXPRESSIONS ie\r\n"
                + "       ON ie.INDEX_OWNER = i.OWNER AND ie.INDEX_NAME = i.INDEX_NAME\r\n"
                + "      AND ie.TABLE_NAME = i.TABLE_NAME AND ie.COLUMN_POSITION = ic.COLUMN_POSITION\r\n"
                + "WHERE i.INDEX_TYPE IN ('NORMAL', 'FUNCTION-BASED NORMAL')\r\n"
                + "  AND i.STATUS = 'VALID'\r\n"
                + "  AND ic.COLUMN_NAME IS NOT NULL\r\n"
                + "  AND NOT EXISTS (SELECT 1 FROM ALL_CONSTRAINTS c2\r\n"
                + "                   WHERE c2.OWNER = i.OWNER AND c2.INDEX_NAME = i.INDEX_NAME\r\n"
                + "                     AND c2.TABLE_NAME = i.TABLE_NAME)\r\n"
                + "  AND i.OWNER = COALESCE(").Append(schemaParam)
                .Append(", SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA'))");

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilter(
                    sql, "i.TABLE_NAME", ParameterPrefix, tableNames, parameters);
            }

            sql.Append("\r\nORDER BY i.OWNER, i.TABLE_NAME, i.INDEX_NAME, ic.COLUMN_POSITION");
            return new DdlIntrospectionPlan(sql.ToString(), parameters, ConfigureLongFetch);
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
                CanonicalOracleType(RenderDdlType(expected)),
                CanonicalOracleType(actual.DataType),
                StringComparison.Ordinal);
        }

        private static string CanonicalOracleType(string type)
        {
            string normalized = DdlTypeText.Normalize(type);
            string baseName = DdlTypeText.BaseName(normalized);
            string args = DdlTypeText.Arguments(normalized);

            if (baseName == "number" && args != null && args.IndexOf(',') < 0)
            {
                return "number(" + args + ",0)";
            }

            if (normalized.StartsWith("timestamp", StringComparison.Ordinal))
            {
                int scale = TimestampScale(normalized);
                if (normalized.IndexOf("withlocaltimezone", StringComparison.Ordinal) >= 0)
                {
                    return "timestampwithlocaltimezone(" + scale + ")";
                }

                if (normalized.IndexOf("withtimezone", StringComparison.Ordinal) >= 0)
                {
                    return "timestampwithtimezone(" + scale + ")";
                }

                return "timestamp(" + scale + ")";
            }

            return normalized;
        }

        /// <summary>TIMESTAMP 的默认小数秒精度是 6；目录可能省略也可能写全。</summary>
        private static int TimestampScale(string normalized)
        {
            int open = normalized.IndexOf("timestamp(", StringComparison.Ordinal);
            if (open < 0)
            {
                return 6;
            }

            int start = open + "timestamp(".Length;
            int close = normalized.IndexOf(')', start);
            if (close < 0)
            {
                return 6;
            }

            int scale;
            return int.TryParse(normalized.Substring(start, close - start), out scale) ? scale : 6;
        }
    }
}
