using System;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Providers.SqlServer;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// <b><c>db.Table()</c> 的标识符白名单</b>。
    /// <para>
    /// <b>缺陷形态</b>：此前只校验「非空」。传 <c>"dbo.orders"</c> 时，渲染阶段会把它整体
    /// 过 <c>QuoteIdentifier</c>，得到 <c>[dbo.orders]</c> —— 一个<b>名字里含点号</b>的表，
    /// 数据库要到运行期才报「对象不存在」。构建期明明能判定这是笔误。
    /// </para>
    /// <para>
    /// 修复：按<b>白名单</b>校验（字母含中文 / 数字 / <c>_</c> / <c>$</c> / <c>#</c> / <c>@</c>），
    /// 点号单独给最具体的提示（最常见的误用就是想写 <c>schema.table</c>）。
    /// </para>
    /// </summary>
    public class TableIdentifierGuardTests
    {
        private static WaahDBLContext CreateDb()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqlServerDialect();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void 表名带点号_构建期拒绝并提示schema()
        {
            using (WaahDBLContext db = CreateDb())
            {
                ArgumentException ex = Assert.Throws<ArgumentException>(() => db.Table("dbo.orders"));

                Assert.Contains("点号", ex.Message);
                Assert.Contains("schema", ex.Message);
            }
        }

        [Theory]
        [InlineData("t; DROP TABLE x")]
        [InlineData("t -- comment")]
        [InlineData("t\"x")]
        [InlineData("t'x")]
        [InlineData("t`x")]
        [InlineData("t x")]
        [InlineData("t,x")]
        [InlineData("t(x)")]
        public void 表名含非法字符_构建期拒绝(string invalidName)
        {
            using (WaahDBLContext db = CreateDb())
            {
                Assert.Throws<ArgumentException>(() => db.Table(invalidName));
            }
        }

        /// <summary>
        /// <b>对照组</b>：合法的单标识符必须照常放行 —— 守卫不能误伤中文表名、
        /// SQL Server 临时表（<c>#tmp</c>）、以及 <c>$</c> 命名。
        /// </summary>
        [Theory]
        [InlineData("orders")]
        [InlineData("order_202601")]
        [InlineData("订单")]
        [InlineData("#tmp_stage")]
        [InlineData("t$1")]
        [InlineData("_hidden")]
        public void 表名合法_正常放行(string validName)
        {
            using (WaahDBLContext db = CreateDb())
            {
                TableSlot slot = db.Table(validName);

                // ★ 不写 Assert.NotNull(slot) —— 那个断言恒真（工厂方法不返回 null），等于没验。
                //   真正要验的是「名字被原样接受、没有被校验器改写」。
                Assert.Equal(validName, slot.PhysicalName);
                Assert.Null(slot.Alias);
            }
        }

        [Fact]
        public void 别名带点号_构建期拒绝()
        {
            using (WaahDBLContext db = CreateDb())
            {
                ArgumentException ex = Assert.Throws<ArgumentException>(() => db.Table("orders", "a.b"));

                Assert.Contains("别名", ex.Message);
                Assert.Contains("点号", ex.Message.Replace("非法字符 '.'", "点号"));
            }
        }

        /// <summary>
        /// <b>合法表名 + 合法别名</b>照常工作（对照组，确认两个校验都不误伤）。
        /// </summary>
        [Fact]
        public void 表名与别名都合法_正常放行()
        {
            using (WaahDBLContext db = CreateDb())
            {
                TableSlot slot = db.Table("orders_202601", "o_jan");

                Assert.Equal("orders_202601", slot.PhysicalName);
                Assert.Equal("o_jan", slot.Alias);
            }
        }
    }
}
