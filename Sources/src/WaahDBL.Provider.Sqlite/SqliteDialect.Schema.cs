using System;
using System.Collections.Generic;
using System.Text;
using WaahDBL.Ddl;
using WaahDBL.Dialect;

namespace WaahDBL.Providers.Sqlite
{
    /// <summary>
    /// SQLite 的 Schema 只读能力（D366）：表存在性、手工索引目录、列类型等价判断。
    /// <para>
    /// SQLite 不做类型约束，所以类型比较按<b>亲和性</b>（INTEGER / REAL / TEXT / BLOB / NUMERIC），
    /// 不按声明文本。声明文本里的 <c>VARCHAR(50)</c> 与 <c>TEXT</c> 都是 TEXT 亲和性，
    /// 对 SQLite 而言是同一类存储。
    /// </para>
    /// <para>
    /// 索引取 <c>origin = 'c'</c>（<c>CREATE INDEX</c> 建的），排除主键（<c>pk</c>）与
    /// 唯一约束（<c>u</c>），包含部分索引与表达式索引（D376 / D390）；
    /// 表达式键（<c>pragma_index_xinfo</c> 的 <c>cid = -2</c>）给 <c>column_name = NULL</c>，
    /// 表达式原文只在 <c>sqlite_master.sql</c> 里，本库不解析 DDL 文本 ⇒ <c>expression</c> 恒 NULL。
    /// </para>
    /// </summary>
    public sealed partial class SqliteDialect
        : IDdlExistenceDialect, IDdlIndexIntrospectionDialect, IDdlColumnTypeDialect
    {
        /// <inheritdoc />
        public DdlIntrospectionPlan RenderTableExistsQuery(string schema, string table)
        {
            RequireMainSchema(schema);

            List<ParameterSpec> parameters = new List<ParameterSpec>();
            string tableParam = DdlIntrospectionSql.AddTableParameter(ParameterPrefix, table, parameters);

            StringBuilder sql = new StringBuilder();
            sql.Append("SELECT 1 FROM sqlite_master\r\n")
               .Append("WHERE type = 'table'\r\n")
               .Append("  AND name = ").Append(tableParam).Append("\r\n")
               .Append("  AND substr(name, 1, 7) <> 'sqlite_'");
            return new DdlIntrospectionPlan(sql.ToString(), parameters);
        }

        /// <inheritdoc />
        public DdlIntrospectionPlan RenderIndexQuery(string schema, IList<string> tableNames)
        {
            RequireMainSchema(schema);

            List<ParameterSpec> parameters = new List<ParameterSpec>();
            StringBuilder sql = new StringBuilder();
            sql.Append(
                "SELECT 'main' AS table_schema,\r\n"
                + "       m.name AS table_name,\r\n"
                + "       il.name AS index_name,\r\n"
                + "       CASE WHEN il.\"unique\" = 1 THEN 1 ELSE 0 END AS is_unique,\r\n"
                + "       ix.seqno + 1 AS ordinal,\r\n"
                + "       ix.name AS column_name,\r\n"
                + "       CASE WHEN ix.\"desc\" = 1 THEN 1 ELSE 0 END AS is_descending,\r\n"
                + "       CAST(NULL AS TEXT) AS filter_expression,\r\n"
                // SQLite 表达式键：cid = -2、name 为 NULL；原文只存在 sqlite_master.sql，读不回。
                + "       CAST(NULL AS TEXT) AS expression,\r\n"
                + "       CAST(NULL AS INTEGER) AS prefix_length\r\n"
                + "FROM sqlite_master m\r\n"
                + "CROSS JOIN pragma_index_list(m.name) il\r\n"
                + "CROSS JOIN pragma_index_xinfo(il.name) ix\r\n"
                + "WHERE m.type = 'table'\r\n"
                + "  AND il.origin = 'c'\r\n"
                + "  AND ix.\"key\" = 1");

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilter(
                    sql, "m.name", ParameterPrefix, tableNames, parameters);
            }

            sql.Append("\r\nORDER BY m.name, il.name, ix.seqno");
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
                Affinity(RenderDdlType(expected)),
                Affinity(actual.DataType),
                StringComparison.Ordinal);
        }

        private static string Affinity(string type)
        {
            string baseName = DdlTypeText.BaseName(type);
            if (baseName.IndexOf("int", StringComparison.Ordinal) >= 0)
            {
                return "INTEGER";
            }

            if (baseName.IndexOf("char", StringComparison.Ordinal) >= 0
                || baseName.IndexOf("clob", StringComparison.Ordinal) >= 0
                || baseName.IndexOf("text", StringComparison.Ordinal) >= 0)
            {
                return "TEXT";
            }

            if (baseName.Length == 0 || baseName.IndexOf("blob", StringComparison.Ordinal) >= 0)
            {
                return "BLOB";
            }

            if (baseName.IndexOf("real", StringComparison.Ordinal) >= 0
                || baseName.IndexOf("floa", StringComparison.Ordinal) >= 0
                || baseName.IndexOf("doub", StringComparison.Ordinal) >= 0)
            {
                return "REAL";
            }

            return "NUMERIC";
        }
    }
}
