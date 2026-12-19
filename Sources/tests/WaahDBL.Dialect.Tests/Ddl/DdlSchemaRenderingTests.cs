using System;
using System.Collections.Generic;
using WaahDBL.Ddl;
using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.Ddl
{
    /// <summary>
    /// Schema 只读能力的渲染契约（D366）：存在性查询、索引目录查询、列类型等价判断。
    /// <para>
    /// 这里不连库：断言 provider 去哪个目录、给什么别名、名字是否走参数，
    /// 以及类型等价在方言别名 / 默认精度上的口径。真库取值由
    /// <c>58-Ddl/03-SchemaTests.cs</c> 覆盖。
    /// </para>
    /// </summary>
    public class DdlSchemaRenderingTests
    {
        private static readonly string[] IndexAliases =
        {
            "table_schema", "table_name", "index_name", "is_unique",
            "ordinal", "column_name", "is_descending", "filter_expression",
            "expression", "prefix_length"
        };

        [Fact]
        public void 五方言都实现Schema只读三项能力()
        {
            IDialect[] dialects = Dialects();
            for (int i = 0; i < dialects.Length; i++)
            {
                Assert.IsAssignableFrom<IDdlExistenceDialect>(dialects[i]);
                Assert.IsAssignableFrom<IDdlIndexIntrospectionDialect>(dialects[i]);
                Assert.IsAssignableFrom<IDdlColumnTypeDialect>(dialects[i]);
            }
        }

        [Fact]
        public void 存在性查询_结果只有一行且表名走参数()
        {
            IDialect[] dialects = Dialects();
            for (int i = 0; i < dialects.Length; i++)
            {
                IDdlExistenceDialect existence = (IDdlExistenceDialect)dialects[i];
                DdlIntrospectionPlan plan = existence.RenderTableExistsQuery(null, "t_exists");

                Assert.DoesNotContain("t_exists", plan.Sql);
                Assert.Contains(dialects[i].ParameterPrefix + "ddl_table", plan.Sql);
                Assert.Contains("ddl_table", FindParameter(plan.Parameters, "ddl_table").Name);

                // SQLite 只有 main 一个 schema，查询里没有 schema 参数。
                if (dialects[i] is SqliteDialect)
                {
                    Assert.DoesNotContain("ddl_schema", plan.Sql);
                }
                else
                {
                    Assert.Contains("ddl_schema", FindParameter(plan.Parameters, "ddl_schema").Name);
                }
            }
        }

        [Fact]
        public void 索引查询_结果列名固定_表名走参数()
        {
            IDialect[] dialects = Dialects();
            IList<string> names = new List<string> { "t_indexed" };

            for (int i = 0; i < dialects.Length; i++)
            {
                IDdlIndexIntrospectionDialect indexes = (IDdlIndexIntrospectionDialect)dialects[i];
                DdlIntrospectionPlan plan = indexes.RenderIndexQuery(null, names);

                for (int a = 0; a < IndexAliases.Length; a++)
                {
                    Assert.True(
                        plan.Sql.IndexOf(IndexAliases[a], StringComparison.OrdinalIgnoreCase) >= 0,
                        dialects[i].Name + " 的索引查询缺少结果列 " + IndexAliases[a]);
                }

                Assert.DoesNotContain("t_indexed", plan.Sql);
                Assert.Contains(dialects[i].ParameterPrefix + "ddl_n0", plan.Sql);
                Assert.Equal("t_indexed", FindParameter(plan.Parameters, "ddl_n0").Value);
            }
        }

        /// <summary>
        /// 五方言的索引查询各去各的目录，排除主键 / 唯一约束背书索引，
        /// <b>但必须包含部分索引（D376）与表达式 / 前缀索引（D390）</b>。
        /// <para>
        /// D376 起断言 <c>has_filter = 0</c> / <c>indpred IS NULL</c> / <c>partial = 0</c>
        /// 这些过滤<b>不在</b>；D390 起 <c>indexprs IS NULL</c> / <c>SUB_PART IS NULL</c> /
        /// <c>ix.cid &gt;= 0</c> 等表达式过滤也必须<b>不在</b>，并断言读表达式 / 前缀的目录源。
        /// </para>
        /// </summary>
        [Fact]
        public void 索引查询_去各方言的目录_排除主键但含部分与表达式索引()
        {
            DdlIntrospectionPlan sqlServer = new SqlServerDialect().RenderIndexQuery(null, null);
            AssertSqlContains(sqlServer,
                "sys.indexes", "is_primary_key = 0", "is_unique_constraint = 0",
                "is_included_column = 0", "is_descending_key", "filter_definition",
                "CAST(NULL AS nvarchar(4000)) AS expression", "CAST(NULL AS int) AS prefix_length");
            Assert.DoesNotContain("has_filter", sqlServer.Sql);

            DdlIntrospectionPlan postgreSql = new PostgreSqlDialect().RenderIndexQuery(null, null);
            AssertSqlContains(postgreSql,
                "pg_index", "NOT i.indisprimary", "LEFT JOIN pg_attribute",
                "pg_get_indexdef", "AS expression", "CAST(NULL AS integer) AS prefix_length",
                "pg_get_expr(i.indpred", "i.indnkeyatts");
            Assert.DoesNotContain("indexprs IS NULL", postgreSql.Sql);
            Assert.DoesNotContain("indpred IS NULL", postgreSql.Sql);

            AssertSqlContains(new MySqlDialect().RenderIndexQuery(null, null),
                "information_schema.STATISTICS", "INDEX_NAME <> 'PRIMARY'",
                "t.EXPRESSION AS expression", "t.SUB_PART AS prefix_length",
                "COLUMN_NAME IS NOT NULL OR t.EXPRESSION IS NOT NULL",
                "FULLTEXT", "CAST(NULL AS CHAR) AS filter_expression");
            Assert.DoesNotContain("SUB_PART IS NULL", new MySqlDialect().RenderIndexQuery(null, null).Sql);

            AssertSqlContains(new OracleDialect().RenderIndexQuery(null, null),
                "ALL_INDEXES", "INDEX_TYPE IN ('NORMAL', 'FUNCTION-BASED NORMAL')",
                "ALL_IND_EXPRESSIONS", "COLUMN_EXPRESSION AS expression",
                "CAST(NULL AS NUMBER) AS prefix_length", "NOT EXISTS", "DESCEND",
                "CAST(NULL AS VARCHAR2(4000)) AS filter_expression");

            DdlIntrospectionPlan sqlite = new SqliteDialect().RenderIndexQuery(null, null);
            AssertSqlContains(sqlite,
                "pragma_index_list", "pragma_index_xinfo", "il.origin = 'c'",
                "CAST(NULL AS TEXT) AS expression", "CAST(NULL AS INTEGER) AS prefix_length");
            Assert.DoesNotContain("il.partial = 0", sqlite.Sql);
            Assert.DoesNotContain("ix.cid >= 0", sqlite.Sql);
            Assert.DoesNotContain("ix.name IS NOT NULL", sqlite.Sql);
        }

        [Fact]
        public void SQLite拒绝非main的schema_存在性与索引同样拒绝()
        {
            SqliteDialect dialect = new SqliteDialect();

            WaahDBL.NotSupportedException exists = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { ((IDdlExistenceDialect)dialect).RenderTableExistsQuery("other", "t"); });
            Assert.Equal("DDL.INTROSPECT", exists.Feature);

            WaahDBL.NotSupportedException indexes = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { ((IDdlIndexIntrospectionDialect)dialect).RenderIndexQuery("other", null); });
            Assert.Equal("DDL.INTROSPECT", indexes.Feature);

            // main 是合法输入。
            Assert.NotNull(((IDdlExistenceDialect)dialect).RenderTableExistsQuery("main", "t"));
            Assert.NotNull(((IDdlIndexIntrospectionDialect)dialect).RenderIndexQuery("main", null));
        }

        [Fact]
        public void SQLServer类型等价_默认精度与numeric别名()
        {
            IDdlColumnTypeDialect types = new SqlServerDialect();

            Assert.True(types.ColumnTypeMatches(Column(typeof(DateTime), null, 0), Actual("datetime2(7)")));
            Assert.True(types.ColumnTypeMatches(Column(typeof(TimeOnly), null, 0), Actual("time(7)")));
            Assert.True(types.ColumnTypeMatches(Column(typeof(DateTimeOffset), null, 0), Actual("datetimeoffset(7)")));
            Assert.True(types.ColumnTypeMatches(
                Column(typeof(decimal), null, 0, 18, 6), Actual("numeric(18,6)")));
            Assert.True(types.ColumnTypeMatches(Column(typeof(string), null, 50), Actual("nvarchar(50)")));
            Assert.False(types.ColumnTypeMatches(Column(typeof(string), null, 50), Actual("nvarchar(100)")));
            Assert.False(types.ColumnTypeMatches(Column(typeof(string), null, 50), Actual("varchar(50)")));
        }

        [Fact]
        public void PostgreSQL类型等价_别名与默认精度()
        {
            IDdlColumnTypeDialect types = new PostgreSqlDialect();

            Assert.True(types.ColumnTypeMatches(Column(typeof(string), null, 50), Actual("character varying(50)")));
            Assert.True(types.ColumnTypeMatches(Column(typeof(DateTime), null, 0), Actual("timestamp without time zone")));
            Assert.True(types.ColumnTypeMatches(Column(typeof(DateTimeOffset), null, 0), Actual("timestamp with time zone")));
            Assert.True(types.ColumnTypeMatches(Column(typeof(TimeOnly), null, 0), Actual("time without time zone")));
            Assert.True(types.ColumnTypeMatches(Column(typeof(int), null, 0), Actual("integer")));
            Assert.True(types.ColumnTypeMatches(Column(typeof(double), null, 0), Actual("double precision")));
            Assert.True(types.ColumnTypeMatches(Column(typeof(bool), null, 0), Actual("boolean")));
            Assert.False(types.ColumnTypeMatches(Column(typeof(string), null, 50), Actual("character varying(100)")));
        }

        [Fact]
        public void MySQL类型等价_整数显示宽度与unsigned()
        {
            IDdlColumnTypeDialect types = new MySqlDialect();

            Assert.True(types.ColumnTypeMatches(Column(typeof(int), null, 0), Actual("int(11)")));
            Assert.True(types.ColumnTypeMatches(Column(typeof(long), null, 0), Actual("bigint(20)")));
            Assert.True(types.ColumnTypeMatches(Column(typeof(bool), null, 0), Actual("tinyint(1)")));
            Assert.True(types.ColumnTypeMatches(Column(typeof(decimal), null, 0, 18, 6), Actual("decimal(18,6)")));
            Assert.True(types.ColumnTypeMatches(Column(typeof(string), null, 50), Actual("varchar(50)")));

            // unsigned / zerofill 不在本库的映射里：不能因为宽度相同就判等价。
            Assert.False(types.ColumnTypeMatches(Column(typeof(int), null, 0), Actual("int(10) unsigned")));
            Assert.False(types.ColumnTypeMatches(Column(typeof(string), null, 50), Actual("varchar(100)")));
        }

        [Fact]
        public void Oracle类型等价_NUMBER精度与TIMESTAMP默认小数秒()
        {
            IDdlColumnTypeDialect types = new OracleDialect();

            Assert.True(types.ColumnTypeMatches(Column(typeof(int), null, 0), Actual("NUMBER(10,0)")));
            Assert.True(types.ColumnTypeMatches(Column(typeof(long), null, 0), Actual("NUMBER(19,0)")));
            Assert.True(types.ColumnTypeMatches(Column(typeof(decimal), null, 0, 18, 6), Actual("NUMBER(18,6)")));
            Assert.True(types.ColumnTypeMatches(Column(typeof(DateTime), null, 0), Actual("TIMESTAMP(6)")));
            Assert.True(types.ColumnTypeMatches(
                Column(typeof(DateTimeOffset), null, 0), Actual("TIMESTAMP(6) WITH TIME ZONE")));
            Assert.True(types.ColumnTypeMatches(Column(typeof(string), null, 50), Actual("VARCHAR2(50)")));

            Assert.False(types.ColumnTypeMatches(Column(typeof(int), null, 0), Actual("NUMBER(19,0)")));
            Assert.False(types.ColumnTypeMatches(Column(typeof(string), null, 50), Actual("VARCHAR2(100)")));
        }

        [Fact]
        public void SQLite类型等价_按亲和性而不是声明文本()
        {
            IDdlColumnTypeDialect types = new SqliteDialect();

            Assert.True(types.ColumnTypeMatches(Column(typeof(string), null, 50), Actual("VARCHAR(50)")));
            Assert.True(types.ColumnTypeMatches(Column(typeof(string), null, 50), Actual("TEXT")));
            Assert.True(types.ColumnTypeMatches(Column(typeof(int), null, 0), Actual("INT")));
            Assert.True(types.ColumnTypeMatches(Column(typeof(decimal), null, 0, 18, 6), Actual("REAL")));

            // NUMERIC 与 REAL 是不同亲和性；无声明类型是 BLOB 亲和性。
            Assert.False(types.ColumnTypeMatches(Column(typeof(decimal), null, 0, 18, 6), Actual("NUMERIC(18,6)")));
            Assert.False(types.ColumnTypeMatches(Column(typeof(string), null, 0), Actual("")));
        }

        private static DdlColumn Column(
            Type clrType, string dbType, int length,
            int precision = 0, int scale = 0)
        {
            DdlColumn column = new DdlColumn();
            column.Name = "c";
            column.ClrType = clrType;
            column.DbType = dbType;
            column.Length = length;
            column.Precision = precision;
            column.Scale = scale;
            return column;
        }

        private static TableColumnDefinition Actual(string dataType)
        {
            return new TableColumnDefinition(
                "c", 1, dataType, dataType, null, null, null,
                true, false, false, false, null, null);
        }

        private static void AssertSqlContains(DdlIntrospectionPlan plan, params string[] markers)
        {
            for (int i = 0; i < markers.Length; i++)
            {
                Assert.True(
                    plan.Sql.IndexOf(markers[i], StringComparison.OrdinalIgnoreCase) >= 0,
                    "索引查询里没有出现 " + markers[i]);
            }
        }

        private static ParameterSpec FindParameter(IList<ParameterSpec> parameters, string bareName)
        {
            for (int i = 0; i < parameters.Count; i++)
            {
                if (parameters[i].Name.EndsWith(bareName, StringComparison.Ordinal))
                {
                    return parameters[i];
                }
            }

            Assert.Fail("参数列表里没有 " + bareName);
            return null;
        }

        private static IDialect[] Dialects()
        {
            return new IDialect[]
            {
                new SqlServerDialect(),
                new PostgreSqlDialect(),
                new MySqlDialect(),
                new OracleDialect(),
                new SqliteDialect()
            };
        }
    }
}
