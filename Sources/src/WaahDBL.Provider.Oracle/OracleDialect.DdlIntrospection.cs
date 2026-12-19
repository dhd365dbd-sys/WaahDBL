using System.Collections.Generic;
using System.Data.Common;
using System.Text;
using Oracle.ManagedDataAccess.Client;
using WaahDBL.Dialect;

namespace WaahDBL.Providers.Oracle
{
    /// <summary>
    /// Oracle 的表结构读取（D365）：<c>ALL_OBJECTS / ALL_TAB_COLUMNS</c> +
    /// <c>ALL_TAB_COMMENTS / ALL_COL_COMMENTS</c>；约束来自 <c>ALL_CONSTRAINTS / ALL_CONS_COLUMNS</c>，
    /// 另补<b>约束之外</b>的唯一索引。
    /// <para>
    /// <c>DATA_DEFAULT</c> 是 <c>LONG</c>：只能<b>原样选出</b>，不能在 SQL 里对它做函数 / 比较。
    /// 类型文本在 SQL 里拼（字符长度按 <c>CHAR_LENGTH</c>），<c>DATA_DEFAULT</c> 保持目录原文。
    /// </para>
    /// <para>
    /// schema 已由核心层折叠：Oracle 折叠布局下这里收到的 <c>schema</c> 恒为 <c>null</c>，
    /// 查询按 <c>CURRENT_SCHEMA</c> 取当前用户。
    /// </para>
    /// </summary>
    public sealed partial class OracleDialect : IDdlIntrospectionDialect
    {
        /// <summary>
        /// <c>DATA_DEFAULT</c> 是 <c>LONG</c>：ODP.NET 默认 <c>InitialLONGFetchSize = 0</c>，
        /// 读出来是<b>空串而不是 NULL</b>（不报错、静默错值）。必须设 <c>-1</c> 才整段取回。
        /// 转型用显式形式：命令不是 <see cref="OracleCommand"/> 时当场失败，
        /// 而不是「没设上、默认值全是空串」这种静默降级。
        /// </summary>
        private static readonly System.Action<DbCommand> ConfigureLongFetch = delegate(DbCommand command)
        {
            ((OracleCommand)command).InitialLONGFetchSize = -1;
        };

        /// <inheritdoc />
        public DdlIntrospectionPlan RenderTableQuery(
            string schema, IList<string> tableNames, bool includeTables, bool includeViews)
        {
            List<ParameterSpec> parameters = new List<ParameterSpec>();
            string schemaParam = DdlIntrospectionSql.AddSchemaParameter(ParameterPrefix, schema, parameters);

            StringBuilder sql = new StringBuilder();
            sql.Append(
                "SELECT o.OWNER AS table_schema,\r\n"
                + "       o.OBJECT_NAME AS table_name,\r\n"
                + "       CASE WHEN o.OBJECT_TYPE = 'VIEW' THEN 1 ELSE 0 END AS is_view,\r\n"
                + "       tc.COMMENTS AS table_comment,\r\n"
                + "       c.COLUMN_NAME AS column_name,\r\n"
                + "       c.COLUMN_ID AS ordinal,\r\n"
                + "       c.DATA_TYPE AS type_name,\r\n"
                + "       CASE\r\n"
                + "           WHEN c.DATA_TYPE IN ('VARCHAR2', 'NVARCHAR2', 'CHAR', 'NCHAR')\r\n"
                + "               THEN c.DATA_TYPE || '(' || c.CHAR_LENGTH || ')'\r\n"
                + "           WHEN c.DATA_TYPE = 'NUMBER' AND c.DATA_PRECISION IS NOT NULL\r\n"
                + "               THEN 'NUMBER(' || c.DATA_PRECISION || ',' || NVL(c.DATA_SCALE, 0) || ')'\r\n"
                + "           ELSE c.DATA_TYPE\r\n"
                + "       END AS data_type,\r\n"
                + "       CASE\r\n"
                + "           WHEN c.DATA_TYPE IN ('VARCHAR2', 'NVARCHAR2', 'CHAR', 'NCHAR') THEN c.CHAR_LENGTH\r\n"
                + "           WHEN c.DATA_TYPE IN ('RAW', 'BLOB', 'CLOB') THEN c.DATA_LENGTH\r\n"
                + "           ELSE NULL\r\n"
                + "       END AS length,\r\n"
                + "       CASE WHEN c.DATA_TYPE = 'NUMBER' THEN c.DATA_PRECISION ELSE NULL END AS precision,\r\n"
                + "       CASE WHEN c.DATA_TYPE = 'NUMBER' THEN c.DATA_SCALE ELSE NULL END AS scale,\r\n"
                + "       CASE WHEN c.NULLABLE = 'Y' THEN 1 ELSE 0 END AS is_nullable,\r\n"
                + "       CASE WHEN c.IDENTITY_COLUMN = 'YES' THEN 1 ELSE 0 END AS is_identity,\r\n"
                + "       c.DATA_DEFAULT AS default_value,\r\n"
                + "       cc.COMMENTS AS column_comment\r\n"
                + "FROM ALL_OBJECTS o\r\n"
                + "JOIN ALL_TAB_COLUMNS c ON c.OWNER = o.OWNER AND c.TABLE_NAME = o.OBJECT_NAME\r\n"
                + "LEFT JOIN ALL_TAB_COMMENTS tc ON tc.OWNER = o.OWNER AND tc.TABLE_NAME = o.OBJECT_NAME\r\n"
                + "LEFT JOIN ALL_COL_COMMENTS cc\r\n"
                + "       ON cc.OWNER = o.OWNER AND cc.TABLE_NAME = o.OBJECT_NAME AND cc.COLUMN_NAME = c.COLUMN_NAME\r\n"
                + "WHERE ");

            AppendKindFilter(sql, includeTables, includeViews);
            sql.Append("\r\n  AND o.SUBOBJECT_NAME IS NULL");
            sql.Append("\r\n  AND o.OBJECT_NAME NOT LIKE 'BIN$%'");
            sql.Append("\r\n  AND o.OWNER = COALESCE(")
               .Append(schemaParam)
               .Append(", SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA'))");

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilter(
                    sql, "o.OBJECT_NAME", ParameterPrefix, tableNames, parameters);
            }

            sql.Append("\r\nORDER BY o.OWNER, o.OBJECT_NAME, c.COLUMN_ID");
            return new DdlIntrospectionPlan(sql.ToString(), parameters, ConfigureLongFetch);
        }

        /// <inheritdoc />
        public DdlIntrospectionPlan RenderConstraintQuery(
            string schema, IList<string> tableNames, bool includeTables, bool includeViews)
        {
            List<ParameterSpec> parameters = new List<ParameterSpec>();
            string schemaParam = DdlIntrospectionSql.AddSchemaParameter(ParameterPrefix, schema, parameters);

            StringBuilder sql = new StringBuilder();
            sql.Append(
                "SELECT c.OWNER AS table_schema,\r\n"
                + "       c.TABLE_NAME AS table_name,\r\n"
                + "       c.CONSTRAINT_NAME AS constraint_name,\r\n"
                + "       CASE WHEN c.CONSTRAINT_TYPE = 'P' THEN 'P' ELSE 'U' END AS constraint_type,\r\n"
                + "       cc.COLUMN_NAME AS column_name,\r\n"
                + "       cc.POSITION AS ordinal\r\n"
                + "FROM ALL_CONSTRAINTS c\r\n"
                + "JOIN ALL_CONS_COLUMNS cc\r\n"
                + "       ON cc.OWNER = c.OWNER AND cc.CONSTRAINT_NAME = c.CONSTRAINT_NAME\r\n"
                + "      AND cc.TABLE_NAME = c.TABLE_NAME\r\n"
                + "WHERE c.CONSTRAINT_TYPE IN ('P', 'U')\r\n"
                + "  AND c.OWNER = COALESCE(")
               .Append(schemaParam)
               .Append(", SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA'))");

            if (!includeTables)
            {
                sql.Append("\r\n  AND 1 = 0");
            }

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilter(
                    sql, "c.TABLE_NAME", ParameterPrefix, tableNames, parameters);
            }

            // 约束之外的唯一索引（CREATE UNIQUE INDEX）。
            sql.Append("\r\nUNION ALL\r\n"
                + "SELECT i.OWNER AS table_schema,\r\n"
                + "       i.TABLE_NAME AS table_name,\r\n"
                + "       i.INDEX_NAME AS constraint_name,\r\n"
                + "       'U' AS constraint_type,\r\n"
                + "       ic.COLUMN_NAME AS column_name,\r\n"
                + "       ic.COLUMN_POSITION AS ordinal\r\n"
                + "FROM ALL_INDEXES i\r\n"
                + "JOIN ALL_IND_COLUMNS ic\r\n"
                + "       ON ic.INDEX_OWNER = i.OWNER AND ic.INDEX_NAME = i.INDEX_NAME\r\n"
                + "      AND ic.TABLE_NAME = i.TABLE_NAME\r\n"
                + "WHERE i.UNIQUENESS = 'UNIQUE'\r\n"
                + "  AND ic.COLUMN_NAME IS NOT NULL\r\n"
                + "  AND NOT EXISTS (SELECT 1 FROM ALL_CONSTRAINTS c2\r\n"
                + "                   WHERE c2.OWNER = i.OWNER AND c2.INDEX_NAME = i.INDEX_NAME\r\n"
                + "                     AND c2.TABLE_NAME = i.TABLE_NAME)\r\n"
                + "  AND i.OWNER = COALESCE(")
               .Append(schemaParam)
               .Append(", SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA'))");

            if (!includeTables)
            {
                sql.Append("\r\n  AND 1 = 0");
            }

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilterPlaceholders(
                    sql, "i.TABLE_NAME", ParameterPrefix, tableNames);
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
                "SELECT c.OWNER AS table_schema,\r\n"
                + "       c.TABLE_NAME AS table_name,\r\n"
                + "       c.CONSTRAINT_NAME AS constraint_name,\r\n"
                + "       cc.COLUMN_NAME AS column_name,\r\n"
                + "       cc.POSITION AS ordinal,\r\n"
                + "       rc.OWNER AS ref_schema,\r\n"
                + "       rc.TABLE_NAME AS ref_table,\r\n"
                + "       rcc.COLUMN_NAME AS ref_column,\r\n"
                + "       CASE c.DELETE_RULE\r\n"
                + "           WHEN 'CASCADE' THEN 'CASCADE'\r\n"
                + "           WHEN 'SET NULL' THEN 'SET NULL'\r\n"
                + "           ELSE NULL END AS on_delete,\r\n"
                // Oracle 没有 ON UPDATE（D377）：恒给 NULL，不是「读不到」而是「这库没有这项」。
                + "       CAST(NULL AS VARCHAR2(30)) AS update_rule,\r\n"
                // D390：DEFERRABLE 为 NOT DEFERRABLE 时不可延迟；可延迟时 DEFERRED 区分 INITIALLY DEFERRED / IMMEDIATE。
                + "       CASE WHEN c.DEFERRABLE = 'DEFERRABLE'\r\n"
                + "            THEN CASE WHEN c.DEFERRED = 'DEFERRED' THEN 'DEFERRED' ELSE 'IMMEDIATE' END\r\n"
                + "            ELSE NULL END AS deferral\r\n"
                + "FROM ALL_CONSTRAINTS c\r\n"
                + "JOIN ALL_CONS_COLUMNS cc\r\n"
                + "       ON cc.OWNER = c.OWNER AND cc.CONSTRAINT_NAME = c.CONSTRAINT_NAME\r\n"
                + "      AND cc.TABLE_NAME = c.TABLE_NAME\r\n"
                // R_CONSTRAINT_NAME 指向父表那边的「主键 / 唯一」约束；子列与父列按 POSITION 配对。
                + "JOIN ALL_CONSTRAINTS rc\r\n"
                + "       ON rc.OWNER = c.R_OWNER AND rc.CONSTRAINT_NAME = c.R_CONSTRAINT_NAME\r\n"
                + "JOIN ALL_CONS_COLUMNS rcc\r\n"
                + "       ON rcc.OWNER = rc.OWNER AND rcc.CONSTRAINT_NAME = rc.CONSTRAINT_NAME\r\n"
                + "      AND rcc.TABLE_NAME = rc.TABLE_NAME AND rcc.POSITION = cc.POSITION\r\n"
                + "WHERE c.CONSTRAINT_TYPE = 'R'\r\n"
                + "  AND c.OWNER = COALESCE(")
               .Append(schemaParam)
               .Append(", SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA'))");

            if (!includeTables)
            {
                sql.Append("\r\n  AND 1 = 0");
            }

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilter(
                    sql, "c.TABLE_NAME", ParameterPrefix, tableNames, parameters);
            }

            sql.Append("\r\nORDER BY c.OWNER, c.TABLE_NAME, c.CONSTRAINT_NAME, cc.POSITION");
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
                "SELECT c.OWNER AS table_schema,\r\n"
                + "       c.TABLE_NAME AS table_name,\r\n"
                + "       c.CONSTRAINT_NAME AS constraint_name,\r\n"
                // SEARCH_CONDITION 是 LONG：只能原样选出，不能比较 / 套函数；
                //   SEARCH_CONDITION_VC 是同一份文本的 VARCHAR2(4000) 版本（12.1+），
                //   本查询只在下面的 NOT NULL 判据里用它。
                + "       c.SEARCH_CONDITION AS check_expression\r\n"
                + "FROM ALL_CONSTRAINTS c\r\n"
                + "WHERE c.CONSTRAINT_TYPE = 'C'\r\n"
                // ★ Oracle 把每个 NOT NULL 列也记成一条 type='C' 的约束（21c 实测：
                //   名字 SYS_C…、条件 '"COL" IS NOT NULL'、ALL_CONS_COLUMNS 里同样有一列行），
                //   不过滤就会让每个 NOT NULL 列都变成一条「CHECK」。
                //   判据三层，全部成立才丢：① 只引用一列；② 那一列确实声明为 NOT NULL；
                //   ③ 条件文本<b>恰好</b>是「那一列 IS NOT NULL」。
                //   ★ 文本比对做大小写 / 空白归一，并同时接受带引号与不带引号两种写法 ——
                //     列的存储名大小写取决于建表时有没有加引号，影子文本会跟着变。
                //   用户自己写的 CHECK (qty IS NOT NULL) 只有在列本来就 NOT NULL 时才会命中，
                //   那种情况下它与 NOT NULL 声明完全重复，丢掉不损失语义。
                + "  AND NOT EXISTS (SELECT 1\r\n"
                + "                    FROM ALL_CONS_COLUMNS cc2\r\n"
                + "                    JOIN ALL_TAB_COLUMNS tc2\r\n"
                + "                      ON tc2.OWNER = cc2.OWNER AND tc2.TABLE_NAME = cc2.TABLE_NAME\r\n"
                + "                     AND tc2.COLUMN_NAME = cc2.COLUMN_NAME\r\n"
                + "                   WHERE cc2.OWNER = c.OWNER AND cc2.CONSTRAINT_NAME = c.CONSTRAINT_NAME\r\n"
                + "                     AND cc2.TABLE_NAME = c.TABLE_NAME\r\n"
                + "                     AND tc2.NULLABLE = 'N'\r\n"
                + "                     AND UPPER(TRIM(c.SEARCH_CONDITION_VC)) IN (\r\n"
                + "                           '\"' || UPPER(cc2.COLUMN_NAME) || '\" IS NOT NULL',\r\n"
                + "                           UPPER(cc2.COLUMN_NAME) || ' IS NOT NULL')\r\n"
                + "                     AND (SELECT COUNT(*) FROM ALL_CONS_COLUMNS cc3\r\n"
                + "                           WHERE cc3.OWNER = c.OWNER\r\n"
                + "                             AND cc3.CONSTRAINT_NAME = c.CONSTRAINT_NAME\r\n"
                + "                             AND cc3.TABLE_NAME = c.TABLE_NAME) = 1)\r\n"
                + "  AND c.OWNER = COALESCE(")
               .Append(schemaParam)
               .Append(", SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA'))");

            if (!includeTables)
            {
                sql.Append("\r\n  AND 1 = 0");
            }

            if (tableNames != null)
            {
                DdlIntrospectionSql.AppendNameFilter(
                    sql, "c.TABLE_NAME", ParameterPrefix, tableNames, parameters);
            }

            sql.Append("\r\nORDER BY c.OWNER, c.TABLE_NAME, c.CONSTRAINT_NAME");
            return new DdlIntrospectionPlan(sql.ToString(), parameters, ConfigureLongFetch);
        }

        private static void AppendKindFilter(StringBuilder sql, bool includeTables, bool includeViews)
        {
            if (includeTables && includeViews)
            {
                sql.Append("o.OBJECT_TYPE IN ('TABLE', 'VIEW')");
            }
            else if (includeTables)
            {
                sql.Append("o.OBJECT_TYPE = 'TABLE'");
            }
            else
            {
                sql.Append("o.OBJECT_TYPE = 'VIEW'");
            }
        }
    }
}
