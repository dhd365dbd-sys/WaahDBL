using System;
using WaahDBL.Dialect;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.Sqlite
{
    /// <summary>
    /// SQLite 能力矩阵逐格断言（21 项标志 + 渲染开关）。
    /// <para>
    /// <b>矩阵即测试</b>：能力表是"构建期放行/否决"的唯一依据，
    /// 改一个布尔值就会改变某条 API 链的生死，因此每一项都必须有断言钉住。
    /// 这也是后续四个 provider 打样时唯一必须逐格填的东西。
    /// </para>
    /// </summary>
    /// <remarks>
    /// 与 <c>CrossDialectGoldenTests</c> 同属 <c>DialectRegistry</c> 集合：本类的
    /// <c>注册后可查表</c> 与那条用例都会 <c>Clear()</c> 进程级全局注册表，
    /// 并行会互相踩（详见 <c>CrossDialectGoldenTests</c> 的 remarks）。
    /// </remarks>
    [Collection("DialectRegistry")]
    public class SqliteCapabilityTests
    {
        private static readonly IDialect Dialect = new SqliteDialect();

        // ── 域能力（13 项）──

        [Fact]
        public void 域能力_逐项断言()
        {
            DialectCapabilities caps = Dialect.Capabilities;

            Assert.False(caps.SupportsOutput);          // SQLite 无 OUTPUT
            Assert.True(caps.SupportsReturning);        // 有 RETURNING（3.35.0+）
            Assert.True(caps.SupportsIntersect);
            Assert.True(caps.SupportsExcept);
            Assert.False(caps.SupportsLateral);         // 无 LATERAL
            Assert.False(caps.SupportsApply);           // 无 APPLY
            Assert.True(caps.SupportsMultiTableUpdate); // UPDATE … FROM，需 3.33.0+（V13 勘误：属 PG 派）
            Assert.False(caps.SupportsMultiTableDelete);// V13 勘误：SQLite 无多表 DELETE
            Assert.True(caps.SupportsCte);
            Assert.True(caps.SupportsRecursiveWith);
            Assert.True(caps.SupportsWindowFunction);   // 3.25.0+
            Assert.True(caps.SupportsUpsert);           // ON CONFLICT，3.24.0+
            Assert.False(caps.SupportsTruncate);        // 无 TRUNCATE 语句，且 DELETE 不等价
        }

        // ── 事务能力（3 项；P22 起 SupportsExplicitBegin 已删除）──

        [Fact]
        public void 事务能力_逐项断言()
        {
            DialectCapabilities caps = Dialect.Capabilities;

            Assert.True(caps.SupportsSavepoint);
            Assert.True(caps.SupportsRollbackToSavepoint);
            Assert.True(caps.SupportsReleaseSavepoint);
        }

        // ── 锁能力（2 项）──

        [Fact]
        public void 锁能力_逐项断言()
        {
            DialectCapabilities caps = Dialect.Capabilities;

            Assert.False(caps.SupportsForUpdate);
            Assert.False(caps.SupportsNoLock);
        }

        // ── 标识符与分页模板 ──

        [Fact]
        public void 标识符引用_双引号包裹且内部引号翻倍()
        {
            Assert.Equal("\"col\"", Dialect.QuoteIdentifier("col"));
            Assert.Equal("\"we\"\"ird\"", Dialect.QuoteIdentifier("we\"ird"));
        }

        [Fact]
        public void 空标识符_抛()
        {
            Assert.Throws<ArgumentException>(() => Dialect.QuoteIdentifier(""));
        }

        [Fact]
        public void 分页模板()
        {
            Assert.Equal(" LIMIT 10", Dialect.SelectPagination(10));
            Assert.Equal(" LIMIT 10 OFFSET 20", Dialect.SelectPagination(20, 10));
        }

        [Fact]
        public void 注册后可查表()
        {
            DialectRegistry.Clear();
            try
            {
                SqliteDialect.Register();

                IDialect resolved;
                Assert.True(DialectRegistry.TryResolve("Sqlite", out resolved));
                Assert.Equal("Sqlite", resolved.Name);

                // 大小写不敏感
                Assert.True(DialectRegistry.TryResolve("sqlite", out resolved));

                // 未注册的名字必须抛，不得静默退化成默认方言
                Assert.Throws<ArgumentException>(() => DialectRegistry.Resolve("NoSuchDialect"));
            }
            finally
            {
                DialectRegistry.Clear();
            }
        }
    }
}
