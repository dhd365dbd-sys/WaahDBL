using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Ddl;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.SqlServer;
using Xunit;

namespace WaahDBL.Dialect.Tests.Ddl
{
    /// <summary>
    /// 表结构读取的<b>构建期守卫</b>（D365）：这些用例在不连库的情况下必须抛，
    /// <c>ConnectionFactory</c> 一旦被调用即说明守卫漏了。
    /// </summary>
    public class DdlIntrospectionApiGuardTests
    {
        [Fact]
        public void 空表名列表_构建期拒绝()
        {
            using (WaahDBLContext db = CreateOffline(new SqlServerDialect()))
            {
                ArgumentException ex = Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.GetTables(); });
                Assert.Equal("names", ex.ParamName);

                Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.GetTablesIn("dbo"); });
            }
        }

        [Fact]
        public async Task 空表名列表_异步同样拒绝()
        {
            using (WaahDBLContext db = CreateOffline(new SqlServerDialect()))
            {
                ArgumentException ex = await Assert.ThrowsAsync<ArgumentException>(
                    delegate { return db.Ddl.GetTablesAsync(); });
                Assert.Equal("names", ex.ParamName);

                await Assert.ThrowsAsync<ArgumentException>(
                    delegate { return db.Ddl.GetTablesInAsync("dbo"); });
            }
        }

        [Fact]
        public void 空实体列表_构建期拒绝()
        {
            using (WaahDBLContext db = CreateOffline(new SqlServerDialect()))
            {
                ArgumentException ex = Assert.Throws<ArgumentException>(
                    delegate { db.Ddl.GetTablesForEntities(new List<Type>()); });
                Assert.Equal("entityTypes", ex.ParamName);
            }

            using (WaahDBLContext db = CreateOffline(new SqlServerDialect()))
            {
                Assert.Throws<ArgumentNullException>(
                    delegate { db.Ddl.GetTablesForEntities(null); });
            }
        }

        [Fact]
        public void 折叠方言按schema取全部_构建期拒绝()
        {
            OracleDialect oracle = new OracleDialect();
            oracle.CollapseSchemaIntoTablename = true;

            using (WaahDBLContext db = CreateOffline(oracle))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Ddl.GetAllTables("waahdbltest"); });
                Assert.Equal("DDL.INTROSPECT", ex.Feature);

                Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Ddl.GetAllViews("waahdbltest"); });
            }
        }

        [Fact]
        public void 方言未实现表结构读取_构建期拒绝()
        {
            using (WaahDBLContext db = CreateOffline(new PlainDialect()))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Ddl.GetTables("t"); });
                Assert.Equal("DDL.INTROSPECT", ex.Feature);
                Assert.Contains("Plain", ex.Message);
            }
        }

        private static WaahDBLContext CreateOffline(WaahDBL.Dialect.IDialect dialect)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionString = "Server=offline;Database=offline;Trusted_Connection=True;";
            options.ConnectionFactory = delegate(string cs)
            {
                throw new InvalidOperationException("表结构读取的构建期守卫失效：不应打开连接。");
            };
            return new WaahDBLContext(options);
        }

        private sealed class PlainDialect : WaahDBL.Dialect.IDialect, WaahDBL.Dialect.IQueryRendererProvider
        {
            private readonly WaahDBL.Dialect.DialectCapabilities _capabilities =
                new WaahDBL.Dialect.DialectCapabilities();

            public string Name
            {
                get { return "Plain"; }
            }

            public WaahDBL.Dialect.DialectCapabilities Capabilities
            {
                get { return _capabilities; }
            }

            public string ParameterPrefix
            {
                get { return "@"; }
            }

            public int MaxInParameterCount
            {
                get { return 0; }
            }

            public string QuoteIdentifier(string name)
            {
                return "\"" + name + "\"";
            }

            public string SelectPagination(int take)
            {
                return " LIMIT " + take;
            }

            public string SelectPagination(int skip, int take)
            {
                return " LIMIT " + take + " OFFSET " + skip;
            }

            public string LikeEscapeClause(char escapeChar)
            {
                return " ESCAPE '" + escapeChar + "'";
            }

            public WaahDBL.Dialect.IQueryRenderer CreateRenderer()
            {
                return new SqlServerDialect().CreateRenderer();
            }
        }
    }
}
