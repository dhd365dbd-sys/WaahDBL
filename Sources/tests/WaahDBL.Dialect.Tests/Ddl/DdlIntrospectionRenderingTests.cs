using System;
using System.Collections.Generic;
using Oracle.ManagedDataAccess.Client;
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
    /// 表结构读取的<b>渲染契约</b>（D365）：五个方言都必须实现
    /// <see cref="IDdlIntrospectionDialect"/>，结果列名固定，表名走参数。
    /// <para>
    /// 这里不连库：断言的是「provider 会去哪个目录、给什么别名」，
    /// 真库上的取值正确性由 <c>58-Ddl/02-DdlIntrospectionTests.cs</c> 覆盖。
    /// </para>
    /// </summary>
    public class DdlIntrospectionRenderingTests
    {
        private static readonly string[] TableAliases =
        {
            "table_schema", "table_name", "is_view", "table_comment", "column_name",
            "ordinal", "type_name", "data_type", "length", "precision", "scale",
            "is_nullable", "is_identity", "default_value", "column_comment"
        };

        private static readonly string[] ConstraintAliases =
        {
            "table_schema", "table_name", "constraint_name", "constraint_type",
            "column_name", "ordinal"
        };

        private static readonly string[] ForeignKeyAliases =
        {
            "table_schema", "table_name", "constraint_name", "column_name", "ordinal",
            "ref_schema", "ref_table", "ref_column", "on_delete", "update_rule", "deferral"
        };

        private static readonly string[] CheckAliases =
        {
            "table_schema", "table_name", "constraint_name", "check_expression"
        };

        [Fact]
        public void 五方言都实现表结构读取()
        {
            IDdlIntrospectionDialect[] dialects = Renderers();
            Assert.Equal(5, dialects.Length);
        }

        [Fact]
        public void 表查询_结果列名固定()
        {
            IDdlIntrospectionDialect[] dialects = Renderers();
            for (int i = 0; i < dialects.Length; i++)
            {
                DdlIntrospectionPlan plan = dialects[i].RenderTableQuery(null, null, true, true);
                for (int a = 0; a < TableAliases.Length; a++)
                {
                    Assert.True(
                        plan.Sql.IndexOf(TableAliases[a], StringComparison.OrdinalIgnoreCase) >= 0,
                        DialectName(dialects[i]) + " 的表查询缺少结果列 " + TableAliases[a]);
                }
            }
        }

        [Fact]
        public void 约束查询_结果列名固定()
        {
            IDdlIntrospectionDialect[] dialects = Renderers();
            for (int i = 0; i < dialects.Length; i++)
            {
                DdlIntrospectionPlan plan = dialects[i].RenderConstraintQuery(null, null, true, true);
                for (int a = 0; a < ConstraintAliases.Length; a++)
                {
                    Assert.True(
                        plan.Sql.IndexOf(ConstraintAliases[a], StringComparison.OrdinalIgnoreCase) >= 0,
                        DialectName(dialects[i]) + " 的约束查询缺少结果列 " + ConstraintAliases[a]);
                }
            }
        }

        [Fact]
        public void 外键查询_结果列名固定()
        {
            IDdlIntrospectionDialect[] dialects = Renderers();
            for (int i = 0; i < dialects.Length; i++)
            {
                DdlIntrospectionPlan plan = dialects[i].RenderForeignKeyQuery(null, null, true, true);
                for (int a = 0; a < ForeignKeyAliases.Length; a++)
                {
                    Assert.True(
                        plan.Sql.IndexOf(ForeignKeyAliases[a], StringComparison.OrdinalIgnoreCase) >= 0,
                        DialectName(dialects[i]) + " 的外键查询缺少结果列 " + ForeignKeyAliases[a]);
                }
            }
        }

        [Fact]
        public void CHECK查询_结果列名固定_且SQLite声明读不到()
        {
            IDdlIntrospectionDialect[] dialects = Renderers();
            int checkedDialects = 0;

            for (int i = 0; i < dialects.Length; i++)
            {
                if (!dialects[i].ReadsCheckConstraints)
                {
                    // 读不到就必须**明说**：属性为 false，直接调则抛（不是返回空结果集）。
                    WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                        delegate { dialects[i].RenderCheckQuery(null, null, true, true); });
                    Assert.Equal("DDL.INTROSPECT", ex.Feature);
                    continue;
                }

                checkedDialects++;
                DdlIntrospectionPlan plan = dialects[i].RenderCheckQuery(null, null, true, true);
                for (int a = 0; a < CheckAliases.Length; a++)
                {
                    Assert.True(
                        plan.Sql.IndexOf(CheckAliases[a], StringComparison.OrdinalIgnoreCase) >= 0,
                        DialectName(dialects[i]) + " 的 CHECK 查询缺少结果列 " + CheckAliases[a]);
                }
            }

            // 四家读得到、只有 SQLite 读不到；少一家说明有人把能力位悄悄关掉了。
            Assert.Equal(4, checkedDialects);
        }

        [Fact]
        public void 外键延迟列_两家从目录读回_三家恒空()
        {
            DdlIntrospectionPlan pg = new PostgreSqlDialect().RenderForeignKeyQuery(null, null, true, true);
            Assert.Contains("condeferrable", pg.Sql);
            Assert.Contains("condeferred", pg.Sql);
            Assert.Contains("AS deferral", pg.Sql);

            DdlIntrospectionPlan oracle = new OracleDialect().RenderForeignKeyQuery(null, null, true, true);
            Assert.Contains("DEFERRABLE", oracle.Sql);
            Assert.Contains("DEFERRED", oracle.Sql);
            Assert.Contains("AS deferral", oracle.Sql);

            IDdlIntrospectionDialect[] nullDialects =
            {
                new SqlServerDialect(), new MySqlDialect(), new SqliteDialect()
            };
            for (int i = 0; i < nullDialects.Length; i++)
            {
                DdlIntrospectionPlan plan = nullDialects[i].RenderForeignKeyQuery(null, null, true, true);
                Assert.Contains("CAST(NULL AS", plan.Sql);
                Assert.Contains("AS deferral", plan.Sql);
            }
        }

        [Fact]
        public void 名字过滤_一律走参数_不拼字面量()
        {
            IDdlIntrospectionDialect[] dialects = Renderers();
            IList<string> names = new List<string> { "t_one", "t_two" };

            for (int i = 0; i < dialects.Length; i++)
            {
                DdlIntrospectionPlan plan = dialects[i].RenderTableQuery(null, names, true, true);

                Assert.DoesNotContain("t_one", plan.Sql);
                Assert.DoesNotContain("t_two", plan.Sql);

                ParameterSpec first = FindParameter(plan.Parameters, "ddl_n0");
                ParameterSpec second = FindParameter(plan.Parameters, "ddl_n1");
                Assert.Equal("t_one", first.Value);
                Assert.Equal("t_two", second.Value);

                // SQL 里的占位符前缀必须与参数名逐字一致（Oracle 是冒号，其余是 @）。
                IDialect dialect = (IDialect)dialects[i];
                Assert.Contains(dialect.ParameterPrefix + "ddl_n0", plan.Sql);
                Assert.Contains(dialect.ParameterPrefix + "ddl_n1", plan.Sql);
            }
        }

        [Fact]
        public void 全部表_不带名字参数()
        {
            IDdlIntrospectionDialect[] dialects = Renderers();
            for (int i = 0; i < dialects.Length; i++)
            {
                DdlIntrospectionPlan plan = dialects[i].RenderTableQuery(null, null, true, false);
                Assert.DoesNotContain("ddl_n0", plan.Sql);

                for (int p = 0; p < plan.Parameters.Count; p++)
                {
                    Assert.DoesNotContain("ddl_n", plan.Parameters[p].Name);
                }
            }
        }

        [Fact]
        public void 各方言去各自的目录()
        {
            // 锁住「目录事实」：改错库名 / 视图名会直接红。
            AssertSqlContains(new SqlServerDialect(), "sys.objects", "sys.columns", "sys.indexes",
                "sys.foreign_keys", "sys.check_constraints");
            AssertSqlContains(new PostgreSqlDialect(), "pg_class", "pg_attribute", "pg_constraint",
                "contype = 'f'", "contype = 'c'");
            AssertSqlContains(new MySqlDialect(), "information_schema.TABLES", "information_schema.COLUMNS",
                "information_schema.STATISTICS", "KEY_COLUMN_USAGE", "CHECK_CONSTRAINTS");
            AssertSqlContains(new OracleDialect(), "ALL_TAB_COLUMNS", "ALL_CONSTRAINTS", "ALL_IND_COLUMNS",
                "R_CONSTRAINT_NAME", "SEARCH_CONDITION");
            AssertSqlContains(new SqliteDialect(), "sqlite_master", "pragma_table_info", "pragma_index_list",
                "pragma_foreign_key_list");
        }

        [Fact]
        public void 只要视图时_外键查询没有行()
        {
            IDdlIntrospectionDialect[] dialects = Renderers();
            for (int i = 0; i < dialects.Length; i++)
            {
                DdlIntrospectionPlan plan = dialects[i].RenderForeignKeyQuery(null, null, false, true);
                Assert.Contains("1 = 0", plan.Sql);

                if (dialects[i].ReadsCheckConstraints)
                {
                    Assert.Contains("1 = 0", dialects[i].RenderCheckQuery(null, null, false, true).Sql);
                }
            }
        }

        [Fact]
        public void 外键与CHECK查询_名字过滤也走参数()
        {
            IDdlIntrospectionDialect[] dialects = Renderers();
            IList<string> names = new List<string> { "t_one", "t_two" };

            for (int i = 0; i < dialects.Length; i++)
            {
                IDialect dialect = (IDialect)dialects[i];
                DdlIntrospectionPlan fk = dialects[i].RenderForeignKeyQuery(null, names, true, true);
                Assert.DoesNotContain("t_one", fk.Sql);
                Assert.Contains(dialect.ParameterPrefix + "ddl_n1", fk.Sql);

                if (!dialects[i].ReadsCheckConstraints)
                {
                    continue;
                }

                DdlIntrospectionPlan check = dialects[i].RenderCheckQuery(null, names, true, true);
                Assert.DoesNotContain("t_one", check.Sql);
                Assert.Contains(dialect.ParameterPrefix + "ddl_n1", check.Sql);
            }
        }

        [Fact]
        public void 只要视图时_约束查询没有行()
        {
            IDdlIntrospectionDialect[] dialects = Renderers();
            for (int i = 0; i < dialects.Length; i++)
            {
                DdlIntrospectionPlan plan = dialects[i].RenderConstraintQuery(null, null, false, true);
                Assert.Contains("1 = 0", plan.Sql);
            }
        }

        [Fact]
        public void Oracle的LONG列_必须在命令上打开整段取回()
        {
            // DATA_DEFAULT 是 LONG；ODP.NET 默认 InitialLONGFetchSize = 0 会读成空串而不是 NULL。
            DdlIntrospectionPlan oracle = new OracleDialect().RenderTableQuery(null, null, true, true);
            Assert.NotNull(oracle.ConfigureCommand);

            using (OracleCommand command = new OracleCommand())
            {
                oracle.ConfigureCommand(command);
                Assert.Equal(-1, command.InitialLONGFetchSize);
            }

            // 其余方言没有 LONG 坑：一旦有人复制这段配置，说明他误以为别人也需要。
            IDdlIntrospectionDialect[] others =
            {
                new SqlServerDialect(), new PostgreSqlDialect(), new MySqlDialect(), new SqliteDialect()
            };
            for (int i = 0; i < others.Length; i++)
            {
                Assert.Null(others[i].RenderTableQuery(null, null, true, true).ConfigureCommand);
                Assert.Null(((IDdlIndexIntrospectionDialect)others[i]).RenderIndexQuery(null, null).ConfigureCommand);
            }

            // D390：Oracle 索引查询取 ALL_IND_EXPRESSIONS.COLUMN_EXPRESSION（LONG），同样要打开整段取回。
            DdlIntrospectionPlan oracleIndex = new OracleDialect().RenderIndexQuery(null, null);
            Assert.NotNull(oracleIndex.ConfigureCommand);
            using (OracleCommand indexCommand = new OracleCommand())
            {
                oracleIndex.ConfigureCommand(indexCommand);
                Assert.Equal(-1, indexCommand.InitialLONGFetchSize);
            }
        }

        [Fact]
        public void SQLite拒绝非main的schema()
        {
            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { new SqliteDialect().RenderTableQuery("other", null, true, true); });
            Assert.Equal("DDL.INTROSPECT", ex.Feature);

            // main 是合法输入。
            DdlIntrospectionPlan plan = new SqliteDialect().RenderTableQuery("main", null, true, true);
            Assert.NotNull(plan);
        }

        private static void AssertSqlContains(IDdlIntrospectionDialect dialect, params string[] markers)
        {
            string sql = dialect.RenderTableQuery(null, null, true, true).Sql
                + "\n" + dialect.RenderConstraintQuery(null, null, true, true).Sql
                + "\n" + dialect.RenderForeignKeyQuery(null, null, true, true).Sql;

            if (dialect.ReadsCheckConstraints)
            {
                sql += "\n" + dialect.RenderCheckQuery(null, null, true, true).Sql;
            }

            for (int i = 0; i < markers.Length; i++)
            {
                Assert.True(
                    sql.IndexOf(markers[i], StringComparison.OrdinalIgnoreCase) >= 0,
                    DialectName(dialect) + " 的目录查询里没有出现 " + markers[i]);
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

        private static string DialectName(IDdlIntrospectionDialect dialect)
        {
            return ((IDialect)dialect).Name;
        }

        private static IDdlIntrospectionDialect[] Renderers()
        {
            return new IDdlIntrospectionDialect[]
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
