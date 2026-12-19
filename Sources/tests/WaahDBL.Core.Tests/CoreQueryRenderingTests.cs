using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 核心层查询渲染测试：用最小测试方言驱动 <c>ToRendered()</c>，断言核心包
    /// 产生的 SQL 结构与列别名（不依赖任何 provider 包）。
    /// <para>
    /// 覆盖本批新能力：Select 投影（标量 + 匿名对象）、Distinct、日期时间函数的
    /// 翻译（含枚举元数据不参数化）。
    /// </para>
    /// </summary>
    public class CoreQueryRenderingTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void 标量投影_替换默认全列为单列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>().Select(o => o.LotNo).ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"lot_no\" FROM \"dbo\".\"t_order\"",
                    sql);
            }
        }

        [Fact]
        public void 匿名对象投影_多列带别名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(o => new { o.Id, Name = o.LotNo, o.Qty })
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\" AS \"Name\", \"qty\" AS \"Qty\""
                    + " FROM \"dbo\".\"t_order\"",
                    sql);
            }
        }

        [Fact]
        public void 投影表达式_无别名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(o => o.Qty * 2)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"qty\" * @p0 FROM \"dbo\".\"t_order\"",
                    sql);
            }
        }

        [Fact]
        public void 投影加Distinct_生成SELECT_DISTINCT()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(o => o.Status)
                    .Distinct()
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT DISTINCT \"status\" FROM \"dbo\".\"t_order\"",
                    sql);
            }
        }

        [Fact]
        public void 日期函数DatePart_枚举进元数据不参数化()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Where(o => Sql.Func.DatePart(DateUnit.Year, o.CreatedAt) >= 2026)
                    .ToRendered().Sql;

                // DateUnit.Year 是枚举常量，不该被参数化（不会出现 @p 表示它）；
                // 测试方言把它渲染成 DATEPART(year, …) 的**关键字**形态（V81f 起带单位，
                // 否则 Core 层看不见单位，`.Month` 误翻成 year 也测不出来）。
                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"qty\", \"created_at\", \"status\""
                    + " FROM \"dbo\".\"t_order\""
                    + " WHERE DATEPART(year, \"created_at\") >= @p0",
                    sql);
            }
        }

        [Fact]
        public void 日期函数Now_无参数()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Where(o => o.CreatedAt > Sql.Func.Now())
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"qty\", \"created_at\", \"status\""
                    + " FROM \"dbo\".\"t_order\""
                    + " WHERE \"created_at\" > NOW()",
                    sql);
            }
        }

        [Fact]
        public void 日期函数EoMonth_在投影中()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(o => new { o.Id, MonthEnd = Sql.Func.EoMonth(o.CreatedAt) })
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", EOMONTH(\"created_at\") AS \"MonthEnd\""
                    + " FROM \"dbo\".\"t_order\"",
                    sql);
            }
        }
    }
}
