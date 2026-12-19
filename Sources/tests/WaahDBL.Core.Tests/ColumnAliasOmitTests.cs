using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 投影别名「同名省略」行为测试。
    /// <para>
    /// 规则：纯列引用且匿名成员名与数据库列名 Ordinal 相等时省略 AS（结果集列名不变，物化不受影响）；
    /// 改名（成员名 ≠ 列名，含大小写差异）与表达式列（函数/运算/窗口）一律保留 AS。
    /// </para>
    /// <para>
    /// 这条规则<b>恒为开启</b>：它原先挂在 <c>RenderSwitches.OmitRedundantColumnAlias</c> 上，
    /// 随"SQL 生成归 provider"一并删除 —— 现在每一家渲染器都直接按此规则输出，
    /// 不再有"关掉它"这个开关位。
    /// </para>
    /// </summary>
    public class ColumnAliasOmitTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void 同名列_默认省略AS()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // OrderProbe.Id 无显式列名 → 列名 "Id"，匿名成员名也是 "Id" → 同名；
                // Status 列名 "status" ≠ 成员 "Status" → 保留 AS。
                string sql = db.From<OrderProbe>()
                    .Select(o => new { o.Id, o.Status })
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"status\" AS \"Status\" FROM \"dbo\".\"t_order\"",
                    sql);
            }
        }

        [Fact]
        public void 改名列_保留AS()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 成员名 Name ≠ 列名 lot_no → AS 保留（结果集列名依赖它）。
                string sql = db.From<OrderProbe>()
                    .Select(o => new { Name = o.LotNo })
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"lot_no\" AS \"Name\" FROM \"dbo\".\"t_order\"",
                    sql);
            }
        }

        [Fact]
        public void 大小写不同_保留AS()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 列名 "qty" vs 成员名 "Qty"：Ordinal 不相等 → AS 保留。
                // 带引号标识符大小写敏感，省略会改变结果集列名，必须保留。
                string sql = db.From<OrderProbe>()
                    .Select(o => new { o.Qty })
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"qty\" AS \"Qty\" FROM \"dbo\".\"t_order\"",
                    sql);
            }
        }

        [Fact]
        public void 表达式列_保留AS()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 函数列不是纯列引用 → AS 保留，否则结果集列名丢失。
                string sql = db.From<OrderProbe>()
                    .Select(o => new { MonthEnd = Sql.Func.EoMonth(o.CreatedAt) })
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT EOMONTH(\"created_at\") AS \"MonthEnd\" FROM \"dbo\".\"t_order\"",
                    sql);
            }
        }

        [Fact]
        public void 子查询内同名省略_外层引用仍可解析()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // UNION 两侧投影同名列省略 AS 后，列名即列本身，外层 * 引用不受影响。
                var a = db.From<OrderProbe>("u").Where(u => u.Status == "A").Select(u => new { u.Id });
                var b = db.From<OrderProbe>("u").Where(u => u.Status == "B").Select(u => new { u.Id });

                string sql = a.Union(b).ToRendered().Sql;

                Assert.Contains("SELECT \"u\".\"Id\" FROM", sql);
                Assert.DoesNotContain("AS \"Id\"", sql);
            }
        }
    }
}
