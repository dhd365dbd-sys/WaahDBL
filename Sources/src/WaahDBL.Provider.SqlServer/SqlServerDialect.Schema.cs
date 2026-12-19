using System.Collections.Generic;
using System.Text;
using WaahDBL.Ddl;
using WaahDBL.Dialect;

namespace WaahDBL.Providers.SqlServer
{
    /// <summary>
    /// SQL Server 的 Schema 只读能力（D366）：表存在性、手工索引目录、列类型等价判断。
    /// </summary>
    public sealed partial class SqlServerDialect
        : IDdlExistenceDialect, IDdlIndexIntrospectionDialect, IDdlColumnTypeDialect
    {
        /// <inheritdoc />
        public DdlIntrospectionPlan RenderTableExistsQuery(string schema, string table)
        {
            List<ParameterSpec> parameters = new List<ParameterSpec>();
            string schemaParam = DdlIntrospectionSql.AddSchemaParameter(ParameterPrefix, schema, parameters);
            string tableParam = DdlIntrospectionSql.AddTableParameter(ParameterPrefix, table, parameters);

            StringBuilder sql = new StringBuilder();
            sql.Append("SELECT 1 FROM sys.objects o\r\n")
               .Append("JOIN sys.schemas s ON s.schema_id = o.schema_id\r\n")
               .Append("WHERE o.type = 'U'\r\n")
               .Append("  AND s.name = COALESCE(").Append(schemaParam).Append(", SCHEMA_NAME())\r\n")
               .Append("  AND o.name = ").Append(tableParam);
            return new DdlIntrospectionPlan(sql.ToString(), parameters);
        }

        /// <inheritdoc />
        public DdlIntrospectionPlan RenderIndexQuery(string schema, IList<string> tableNames)
        {
            List<ParameterSpec> parameters = new List<ParameterSpec>();
            string schemaParam = DdlIntrospectionSql.AddSchemaParameter(ParameterPrefix, schema, parameters);

            StringBuilder sql = new StringBuilder();
            sql.Append(
                "SELECT s.name AS table_schema,\r\n"
                + "       o.name AS table_name,\r\n"
                + "       i.name AS index_name,\r\n"
                + "       CASE WHEN i.is_unique = 1 THEN 1 ELSE 0 END AS is_unique,\r\n"
                + "       ic.key_ordinal AS ordinal,\r\n"
                + "       c.name AS column_name,\r\n"
                + "       CASE WHEN ic.is_descending_key = 1 THEN 1 ELSE 0 END AS is_descending,\r\n"
                + "       i.filter_definition AS filter_expression,\r\n"
                // SQL Server 没有表达式索引（D381 构建期拒）；计算列索引按计算列名列键。
                + "       CAST(NULL AS nvarchar(4000)) AS expression,\r\n"
                + "       CAST(NULL AS int) AS prefix_length\r\n"
                + "FROM sys.indexes i\r\n"
                + "JOIN sys.objects o ON o.object_id = i.object_id\r\n"
                + "JOIN sys.schemas s ON s.schema_id = o.schema_id\r\n"
                + "JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id\r\n"
                + "JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id\r\n"
                + "WHERE o.type = 'U'\r\n"
                + "  AND i.is_primary_key = 0\r\n"
                + "  AND i.is_unique_constraint = 0\r\n"
                + "  AND i.is_hypothetical = 0\r\n"
                + "  AND i.is_disabled = 0\r\n"
                + "  AND i.type IN (1, 2)\r\n"
                + "  AND ic.is_included_column = 0\r\n"
                + "  AND ic.key_ordinal > 0\r\n"
                + "  AND s.name = COALESCE(").Append(schemaParam).Append(", SCHEMA_NAME())");

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilter(
                    sql, "o.name", ParameterPrefix, tableNames, parameters);
            }

            sql.Append("\r\nORDER BY s.name, o.name, i.name, ic.key_ordinal");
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
            string want = CanonicalSqlServerType(RenderDdlType(expected));
            string have = CanonicalSqlServerType(actual.DataType);
            if (string.Equals(want, have, System.StringComparison.Ordinal))
            {
                return true;
            }

            // 目录会把默认精度写全：datetime2 / time / datetimeoffset 的 (7) 与省略等价。
            return (want == "datetime2" || want == "time" || want == "datetimeoffset")
                && have == want + "(7)";
        }

        private static string CanonicalSqlServerType(string type)
        {
            string normalized = DdlTypeText.Normalize(type);
            string baseName = DdlTypeText.BaseName(normalized);
            string args = DdlTypeText.Arguments(normalized);

            if (baseName == "numeric")
            {
                baseName = "decimal";
            }

            return args == null ? baseName : baseName + "(" + args + ")";
        }
    }
}
