using System;
using System.Collections.Generic;
using System.Text;
using WaahDBL.Dialect;

namespace WaahDBL.Providers.SqlServer
{
    /// <summary>
    /// SQL Server 的表结构读取（D365）：<c>sys.objects / sys.columns / sys.types</c> +
    /// 默认约束 + 扩展属性；约束来自 <c>sys.indexes / sys.index_columns</c>。
    /// <para>
    /// <b>只读唯一索引也算「唯一」</b>（<c>is_unique = 1</c>）：本库的 <c>CreateIndex(IsUnique)</c>
    /// 会建出它，读结构时就要能看见。过滤条件（<c>has_filter = 1</c>）不算 —— 它只对部分行唯一，
    /// 当整列唯一会误导调用方。
    /// </para>
    /// </summary>
    public sealed partial class SqlServerDialect : IDdlIntrospectionDialect
    {
        /// <inheritdoc />
        public DdlIntrospectionPlan RenderTableQuery(
            string schema, IList<string> tableNames, bool includeTables, bool includeViews)
        {
            List<ParameterSpec> parameters = new List<ParameterSpec>();
            string schemaParam = DdlIntrospectionSql.AddSchemaParameter(ParameterPrefix, schema, parameters);

            StringBuilder sql = new StringBuilder();
            sql.Append(
                "SELECT s.name AS table_schema,\r\n"
                + "       o.name AS table_name,\r\n"
                + "       CASE WHEN o.type = 'V' THEN 1 ELSE 0 END AS is_view,\r\n"
                + "       CONVERT(nvarchar(4000), ep.value) AS table_comment,\r\n"
                + "       c.name AS column_name,\r\n"
                + "       c.column_id AS ordinal,\r\n"
                + "       ty.name AS type_name,\r\n"
                + "       CASE\r\n"
                + "           WHEN ty.name IN (N'nvarchar', N'nchar', N'varchar', N'char', N'varbinary', N'binary')\r\n"
                + "               THEN ty.name + CASE WHEN c.max_length = -1 THEN N'(max)'\r\n"
                + "                    ELSE N'(' + CONVERT(nvarchar(11), CASE WHEN ty.name IN (N'nvarchar', N'nchar')\r\n"
                + "                         THEN c.max_length / 2 ELSE c.max_length END) + N')' END\r\n"
                + "           WHEN ty.name IN (N'decimal', N'numeric')\r\n"
                + "               THEN ty.name + N'(' + CONVERT(nvarchar(11), c.precision) + N','\r\n"
                + "                    + CONVERT(nvarchar(11), c.scale) + N')'\r\n"
                + "           WHEN ty.name IN (N'datetime2', N'time', N'datetimeoffset')\r\n"
                + "               THEN ty.name + N'(' + CONVERT(nvarchar(11), c.scale) + N')'\r\n"
                + "           ELSE ty.name\r\n"
                + "       END AS data_type,\r\n"
                + "       CASE\r\n"
                + "           WHEN ty.name IN (N'nvarchar', N'nchar') AND c.max_length = -1 THEN -1\r\n"
                + "           WHEN ty.name IN (N'nvarchar', N'nchar') THEN c.max_length / 2\r\n"
                + "           WHEN ty.name IN (N'varchar', N'char', N'varbinary', N'binary') THEN c.max_length\r\n"
                + "           ELSE NULL\r\n"
                + "       END AS [length],\r\n"
                + "       CASE WHEN ty.name IN (N'decimal', N'numeric') THEN c.precision ELSE NULL END AS [precision],\r\n"
                + "       CASE WHEN ty.name IN (N'decimal', N'numeric', N'datetime2', N'time', N'datetimeoffset')\r\n"
                + "            THEN c.scale ELSE NULL END AS [scale],\r\n"
                + "       CASE WHEN c.is_nullable = 1 THEN 1 ELSE 0 END AS is_nullable,\r\n"
                + "       CASE WHEN c.is_identity = 1 THEN 1 ELSE 0 END AS is_identity,\r\n"
                + "       dc.definition AS default_value,\r\n"
                + "       CONVERT(nvarchar(4000), cep.value) AS column_comment\r\n"
                + "FROM sys.objects o\r\n"
                + "JOIN sys.schemas s ON s.schema_id = o.schema_id\r\n"
                + "JOIN sys.columns c ON c.object_id = o.object_id\r\n"
                + "JOIN sys.types ty ON ty.user_type_id = c.user_type_id\r\n"
                + "LEFT JOIN sys.default_constraints dc\r\n"
                + "       ON dc.parent_object_id = o.object_id AND dc.parent_column_id = c.column_id\r\n"
                + "LEFT JOIN sys.extended_properties ep\r\n"
                + "       ON ep.class = 1 AND ep.major_id = o.object_id AND ep.minor_id = 0\r\n"
                + "      AND ep.name = N'MS_Description'\r\n"
                + "LEFT JOIN sys.extended_properties cep\r\n"
                + "       ON cep.class = 1 AND cep.major_id = o.object_id AND cep.minor_id = c.column_id\r\n"
                + "      AND cep.name = N'MS_Description'\r\n"
                + "WHERE ");

            AppendKindFilter(sql, includeTables, includeViews);
            sql.Append("\r\n  AND s.name = COALESCE(").Append(schemaParam).Append(", SCHEMA_NAME())");

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilter(
                    sql, "o.name", ParameterPrefix, tableNames, parameters);
            }

            sql.Append("\r\nORDER BY s.name, o.name, c.column_id");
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
                "SELECT s.name AS table_schema,\r\n"
                + "       o.name AS table_name,\r\n"
                + "       i.name AS constraint_name,\r\n"
                + "       CASE WHEN i.is_primary_key = 1 THEN 'P' ELSE 'U' END AS constraint_type,\r\n"
                + "       c.name AS column_name,\r\n"
                + "       ic.key_ordinal AS ordinal\r\n"
                + "FROM sys.indexes i\r\n"
                + "JOIN sys.objects o ON o.object_id = i.object_id\r\n"
                + "JOIN sys.schemas s ON s.schema_id = o.schema_id\r\n"
                + "JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id\r\n"
                + "JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id\r\n"
                + "WHERE o.type = 'U'\r\n"
                + "  AND i.is_unique = 1\r\n"
                + "  AND i.is_hypothetical = 0\r\n"
                + "  AND i.has_filter = 0\r\n"
                + "  AND ic.key_ordinal > 0\r\n"
                + "  AND s.name = COALESCE(").Append(schemaParam).Append(", SCHEMA_NAME())");

            if (!includeTables)
            {
                sql.Append("\r\n  AND 1 = 0");
            }

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilter(
                    sql, "o.name", ParameterPrefix, tableNames, parameters);
            }

            sql.Append("\r\nORDER BY s.name, o.name, i.name, ic.key_ordinal");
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
                "SELECT s.name AS table_schema,\r\n"
                + "       o.name AS table_name,\r\n"
                + "       fk.name AS constraint_name,\r\n"
                + "       pc.name AS column_name,\r\n"
                + "       fkc.constraint_column_id AS ordinal,\r\n"
                + "       rs.name AS ref_schema,\r\n"
                + "       ro.name AS ref_table,\r\n"
                + "       rc.name AS ref_column,\r\n"
                // 目录给的是 NO_ACTION / CASCADE / SET_NULL / SET_DEFAULT；
                // 本库只认三种引用动作（D364），其余归一成 NULL。
                + "       CASE fk.delete_referential_action_desc\r\n"
                + "           WHEN 'CASCADE' THEN 'CASCADE'\r\n"
                + "           WHEN 'SET_NULL' THEN 'SET NULL'\r\n"
                + "           ELSE NULL END AS on_delete,\r\n"
                // ON UPDATE 与 ON DELETE 是两列不同的目录字段（D377），别拿一列顶两处。
                + "       CASE fk.update_referential_action_desc\r\n"
                + "           WHEN 'CASCADE' THEN 'CASCADE'\r\n"
                + "           WHEN 'SET_NULL' THEN 'SET NULL'\r\n"
                + "           ELSE NULL END AS update_rule,\r\n"
                // SQL Server 没有 DEFERRABLE 语法（D389 探针 102）：恒不可延迟。
                + "       CAST(NULL AS nvarchar(20)) AS deferral\r\n"
                + "FROM sys.foreign_keys fk\r\n"
                + "JOIN sys.objects o ON o.object_id = fk.parent_object_id\r\n"
                + "JOIN sys.schemas s ON s.schema_id = o.schema_id\r\n"
                + "JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id\r\n"
                + "JOIN sys.columns pc\r\n"
                + "       ON pc.object_id = fkc.parent_object_id AND pc.column_id = fkc.parent_column_id\r\n"
                + "JOIN sys.objects ro ON ro.object_id = fk.referenced_object_id\r\n"
                + "JOIN sys.schemas rs ON rs.schema_id = ro.schema_id\r\n"
                + "JOIN sys.columns rc\r\n"
                + "       ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id\r\n"
                + "WHERE s.name = COALESCE(").Append(schemaParam).Append(", SCHEMA_NAME())");

            if (!includeTables)
            {
                sql.Append("\r\n  AND 1 = 0");
            }

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilter(
                    sql, "o.name", ParameterPrefix, tableNames, parameters);
            }

            sql.Append("\r\nORDER BY s.name, o.name, fk.name, fkc.constraint_column_id");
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
                "SELECT s.name AS table_schema,\r\n"
                + "       o.name AS table_name,\r\n"
                + "       cc.name AS constraint_name,\r\n"
                + "       cc.definition AS check_expression\r\n"
                + "FROM sys.check_constraints cc\r\n"
                + "JOIN sys.objects o ON o.object_id = cc.parent_object_id\r\n"
                + "JOIN sys.schemas s ON s.schema_id = o.schema_id\r\n"
                + "WHERE s.name = COALESCE(").Append(schemaParam).Append(", SCHEMA_NAME())");

            if (!includeTables)
            {
                sql.Append("\r\n  AND 1 = 0");
            }

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilter(
                    sql, "o.name", ParameterPrefix, tableNames, parameters);
            }

            sql.Append("\r\nORDER BY s.name, o.name, cc.name");
            return new DdlIntrospectionPlan(sql.ToString(), parameters);
        }

        private static void AppendKindFilter(StringBuilder sql, bool includeTables, bool includeViews)
        {
            if (includeTables && includeViews)
            {
                sql.Append("o.type IN ('U', 'V')");
            }
            else if (includeTables)
            {
                sql.Append("o.type = 'U'");
            }
            else
            {
                sql.Append("o.type = 'V'");
            }
        }
    }
}
