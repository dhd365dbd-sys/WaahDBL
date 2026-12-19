using System;
using WaahDBL;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>临时表名是注入面</b>（P46）—— 这一组钉住「入口已经挡住了」这件事。
    /// <para>
    /// <b>缺陷报告说「TempTableBuilder 对逻辑名没有任何入口校验」——不成立</b>：
    /// <c>db.TempTable&lt;T&gt;(名字)</c> 第一件事就是 <c>IdentifierGuard.EnsureLogicalName</c>
    /// （白名单：字母/数字/_/$/#/@，其余一律拒绝），索引名在 <c>.Index(...)</c> 里也走同一个守卫。
    /// 所以报告里的两条复现都在<b>构造期</b>抛 <see cref="ArgumentException"/>，
    /// 根本到不了 SQL 渲染。
    /// </para>
    /// <para>
    /// <b>真正需要防的是另一层</b>：<c>ITempTableDialect</c> 是<b>公开接口</b>，
    /// 第三方 provider / 诊断脚本可以直接调 <c>RenderDropTempTable(任意名字)</c>，不受那道守卫保护。
    /// 那一层的转义由 <c>TempNameLiteralEscapingTests</c>（方言测试）钉住。
    /// </para>
    /// </summary>
    public class TempTableNameGuardTests
    {
        [Table("t_name_guard")]
        public class NameProbe
        {
            [Column(Name = "id", IsPrimary = true)]
            public int Id { get; set; }

            [Column(Name = "code")]
            public string Code { get; set; }
        }

        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TempTableTestDialect();
            options.ConnectionFactory = delegate(string cs) { return new FakeConnection(); };
            return new WaahDBLContext(options);
        }

        /// <summary>报告里的 SQL Server 复现：名字里带 <c>'</c> + 分号 + 注释符。</summary>
        [Fact]
        public void 名字含单引号_构造期拒绝()
        {
            using (WaahDBLContext db = CreateContext())
            {
                ArgumentException ex = Assert.Throws<ArgumentException>(delegate
                {
                    db.TempTable<NameProbe>("x') IS NOT NULL DROP TABLE AuditLog; --");
                });

                Assert.Contains("含非法字符", ex.Message);
                Assert.Contains("构建期拒绝", ex.Message);
            }
        }

        /// <summary>报告里的 Oracle 复现：名字里带 <c>'</c>。</summary>
        [Fact]
        public void 名字含单引号_拆不散Oracle的PLSQL字面量()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<ArgumentException>(
                    delegate { db.TempTable<NameProbe>("a'b"); });
            }
        }

        /// <summary>空白 / 点号 / 分号 同样在入口被拒（不给「拼错了也照样跑」的机会）。</summary>
        [Theory]
        [InlineData("a b")]
        [InlineData("dbo.hot")]
        [InlineData("hot;")]
        [InlineData("hot--")]
        public void 其它非标识符字符_构造期拒绝(string name)
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<ArgumentException>(
                    delegate { db.TempTable<NameProbe>(name); });
            }
        }

        /// <summary>索引名走同一个白名单（它同样被整体加引号）。</summary>
        [Fact]
        public void 索引名含单引号_构造期拒绝()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<ArgumentException>(delegate
                {
                    db.TempTable<NameProbe>("hot").Index("IX_') DROP TABLE x --", x => x.Code);
                });
            }
        }

        /// <summary>合法的中文名必须仍然放行（白名单包含 Unicode 字母）。</summary>
        [Fact]
        public void 中文名照常可用()
        {
            using (WaahDBLContext db = CreateContext())
            {
                using (TempTable<NameProbe> table = db.TempTable<NameProbe>("临时表").Create())
                {
                    Assert.NotNull(table);
                }
            }
        }
    }
}
