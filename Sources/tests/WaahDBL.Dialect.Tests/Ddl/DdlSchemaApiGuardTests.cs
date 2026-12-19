using System;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.Providers.SqlServer;
using Xunit;

namespace WaahDBL.Dialect.Tests.Ddl
{
    /// <summary>
    /// Schema 只读能力（D366）的构建期守卫：参数为空 / 方言未实现能力接口时，
    /// 必须在打开连接之前抛。<c>ConnectionFactory</c> 一旦被调用即说明守卫漏了。
    /// </summary>
    public class DdlSchemaApiGuardTests
    {
        [Fact]
        public void 空表名_同步入口一律拒绝()
        {
            using (WaahDBLContext db = CreateOffline(new SqlServerDialect()))
            {
                AssertParam(delegate { db.Schema.TableExists(string.Empty); }, "table");
                AssertParam(delegate { db.Schema.GetColumns(null); }, "table");
                AssertParam(delegate { db.Schema.GetIndexes(string.Empty); }, "table");
                AssertParam(delegate { db.Schema.GetPrimaryKeys(null); }, "table");
                AssertParam(delegate { db.Schema.GetTableComment(string.Empty); }, "table");
            }
        }

        [Fact]
        public async Task 空表名_异步入口同样拒绝()
        {
            using (WaahDBLContext db = CreateOffline(new SqlServerDialect()))
            {
                await AssertParamAsync(
                    delegate { return db.Schema.TableExistsAsync(string.Empty); }, "table");
                await AssertParamAsync(
                    delegate { return db.Schema.GetColumnsAsync(string.Empty); }, "table");
                await AssertParamAsync(
                    delegate { return db.Schema.GetIndexesAsync(string.Empty); }, "table");
            }
        }

        [Fact]
        public void 空列名与索引名_同步入口拒绝()
        {
            using (WaahDBLContext db = CreateOffline(new SqlServerDialect()))
            {
                AssertParam(delegate { db.Schema.GetColumn("t", string.Empty); }, "column");
                AssertParam(delegate { db.Schema.ColumnExists("t", null); }, "column");
                AssertParam(delegate { db.Schema.GetIndex("t", string.Empty); }, "index");
                AssertParam(delegate { db.Schema.IndexExists("t", null); }, "index");
                AssertParam(delegate { db.Schema.GetIndexColumns("t", string.Empty); }, "index");
            }
        }

        [Fact]
        public async Task 空列名与索引名_异步入口拒绝()
        {
            using (WaahDBLContext db = CreateOffline(new SqlServerDialect()))
            {
                await AssertParamAsync(
                    delegate { return db.Schema.GetColumnAsync("t", string.Empty); }, "column");
                await AssertParamAsync(
                    delegate { return db.Schema.ColumnExistsAsync("t", null); }, "column");
                await AssertParamAsync(
                    delegate { return db.Schema.GetIndexAsync("t", string.Empty); }, "index");
                await AssertParamAsync(
                    delegate { return db.Schema.IndexExistsAsync("t", null); }, "index");
                await AssertParamAsync(
                    delegate { return db.Schema.GetIndexColumnsAsync("t", string.Empty); }, "index");
            }
        }

        [Fact]
        public void 没有存在性能力_表存在检查构建期拒绝()
        {
            using (WaahDBLContext db = CreateOffline(new PlainDialect()))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Schema.TableExists("t"); });
                Assert.Equal("DDL.EXISTS", ex.Feature);
                Assert.Contains("Plain", ex.Message);
            }
        }

        [Fact]
        public void 没有索引能力_索引读取构建期拒绝()
        {
            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { DdlCapabilityGuard.EnsureIndexIntrospectionUsable(new PlainDialect()); });
            Assert.Equal("DDL.INDEXES", ex.Feature);
            Assert.Contains("Plain", ex.Message);
        }

        [Fact]
        public void 没有表结构读取_CompareEntity构建期拒绝()
        {
            using (WaahDBLContext db = CreateOffline(new PlainDialect()))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Schema.CompareEntity<SchemaGuardEntity>(); });
                Assert.Equal("DDL.INTROSPECT", ex.Feature);
            }
        }

        private static void AssertParam(Action action, string paramName)
        {
            ArgumentException ex = Assert.Throws<ArgumentException>(action);
            Assert.Equal(paramName, ex.ParamName);
        }

        private static async Task AssertParamAsync(Func<Task> action, string paramName)
        {
            ArgumentException ex = await Assert.ThrowsAsync<ArgumentException>(action);
            Assert.Equal(paramName, ex.ParamName);
        }

        private static WaahDBLContext CreateOffline(IDialect dialect)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionString = "Server=offline;Database=offline;Trusted_Connection=True;";
            options.ConnectionFactory = delegate(string cs)
            {
                throw new InvalidOperationException("Schema 构建期守卫失效：不应打开连接。");
            };
            return new WaahDBLContext(options);
        }

        private sealed class PlainDialect : IDialect, IQueryRendererProvider
        {
            private readonly DialectCapabilities _capabilities = new DialectCapabilities();

            public string Name
            {
                get { return "Plain"; }
            }

            public DialectCapabilities Capabilities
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

            public IQueryRenderer CreateRenderer()
            {
                return new SqlServerDialect().CreateRenderer();
            }
        }

        [Table("schema_guard")]
        private sealed class SchemaGuardEntity
        {
            [Column(IsPrimary = true)]
            public int Id { get; set; }
        }
    }
}
