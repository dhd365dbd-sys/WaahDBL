using System;
using System.Collections.Generic;
using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.Sqlite;
using WaahDBL.Providers.SqlServer;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// 「SQL 生成归 provider」的接线验收。
    /// <para>
    /// 只比 SQL 文本<b>不足以</b>证明接管真的发生 —— provider 的渲染器是从 Core 复制来的同一套逻辑，
    /// 输出本来就相同。所以这里直接断言<b>渲染器是谁</b>：
    /// 方言实现了 <see cref="IQueryRendererProvider"/> 就用它产出的渲染器；
    /// 未实现则直接抛错（Core 里没有可回退的通用渲染器）。
    /// </para>
    /// <para>
    /// <b>已收尾</b>：五家 provider 全部交出各自的渲染器，Core 的通用渲染器与"回退"分支都已删除。
    /// 现在的边界是硬的 —— 方言不实现 <see cref="IQueryRendererProvider"/> 就构造不出
    /// <see cref="WaahDBLContext"/>，由桩方言 <see cref="NoRendererDialect"/> 单独验证。
    /// </para>
    /// </summary>
    public class RendererHandoffTests
    {
        private static WaahDBLContext Create(IDialect dialect)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            return new WaahDBLContext(options);
        }

        [Fact]
        public void SqlServer_由自己的渲染器接管()
        {
            using (WaahDBLContext db = Create(new SqlServerDialect()))
            {
                Assert.Equal("SqlServerRenderer", db.Renderer.GetType().Name);
            }
        }

        [Fact]
        public void PostgreSql_由自己的渲染器接管()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                Assert.Equal("PostgreSqlRenderer", db.Renderer.GetType().Name);
            }
        }

        [Fact]
        public void MySql_由自己的渲染器接管()
        {
            using (WaahDBLContext db = Create(new MySqlDialect()))
            {
                Assert.Equal("MySqlRenderer", db.Renderer.GetType().Name);
            }
        }

        [Fact]
        public void Oracle_由自己的渲染器接管()
        {
            using (WaahDBLContext db = Create(new OracleDialect()))
            {
                Assert.Equal("OracleRenderer", db.Renderer.GetType().Name);
            }
        }

        [Fact]
        public void Sqlite_由自己的渲染器接管()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                Assert.Equal("SqliteRenderer", db.Renderer.GetType().Name);
            }
        }

        /// <summary>
        /// 形态 C 的硬指标：五家的渲染器是<b>五个互不相同</b>的类型 ——
        /// 谁都没在共用某台"通用渲染器"（它已不存在，真共用了也必然是同一个类型）。
        /// <para>
        /// 单看这一条还不够（五家可能各自复制却仍退化成同一套分支），所以上面五条按名钉死具体类型。
        /// </para>
        /// </summary>
        [Fact]
        public void 五家方言_各用自己的渲染器类型()
        {
            IDialect[] dialects =
            {
                new SqlServerDialect(),
                new PostgreSqlDialect(),
                new MySqlDialect(),
                new OracleDialect(),
                new SqliteDialect()
            };

            List<Type> types = new List<Type>();
            for (int i = 0; i < dialects.Length; i++)
            {
                using (WaahDBLContext db = Create(dialects[i]))
                {
                    Assert.NotNull(db.Renderer);
                    types.Add(db.Renderer.GetType());
                }
            }

            Assert.Equal(dialects.Length, types.Count);
            for (int i = 0; i < types.Count; i++)
            {
                for (int j = i + 1; j < types.Count; j++)
                {
                    Assert.NotSame(types[i], types[j]);
                }
            }
        }

        /// <summary>
        /// 收尾后的硬边界：Core 不再内置任何渲染器，
        /// 未声明 <see cref="IQueryRendererProvider"/> 的方言<b>连上下文都构造不出来</b>，
        /// 不会悄悄落到某个"通用拼装"上。
        /// </summary>
        [Fact]
        public void 未声明渲染器供给的方言_构造上下文即抛错()
        {
            Assert.Throws<WaahDBL.NotSupportedException>(() =>
            {
                using (WaahDBLContext db = Create(new NoRendererDialect(new SqlServerDialect())))
                {
                    Assert.NotNull(db);
                }
            });
        }

        /// <summary>
        /// 桩方言：一切成员委托给内层方言，但<b>自己不实现</b> <see cref="IQueryRendererProvider"/> ——
        /// 以此把"回退"这条分支单独隔离出来验证，不与五家的接管状态纠缠。
        /// </summary>
        private sealed class NoRendererDialect : IDialect
        {
            private readonly IDialect _inner;

            internal NoRendererDialect(IDialect inner)
            {
                _inner = inner;
            }

            public string Name
            {
                get { return _inner.Name; }
            }

            public DialectCapabilities Capabilities
            {
                get { return _inner.Capabilities; }
            }

            public string ParameterPrefix
            {
                get { return _inner.ParameterPrefix; }
            }

            public int MaxInParameterCount
            {
                get { return _inner.MaxInParameterCount; }
            }

            public string QuoteIdentifier(string name)
            {
                return _inner.QuoteIdentifier(name);
            }

            public string SelectPagination(int take)
            {
                return _inner.SelectPagination(take);
            }

            public string SelectPagination(int skip, int take)
            {
                return _inner.SelectPagination(skip, take);
            }

            public string LikeEscapeClause(char escapeChar)
            {
                return _inner.LikeEscapeClause(escapeChar);
            }
        }
    }
}
