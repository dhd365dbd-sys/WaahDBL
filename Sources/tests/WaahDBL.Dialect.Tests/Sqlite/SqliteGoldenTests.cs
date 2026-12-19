using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.Sqlite
{
    /// <summary>
    /// SQLite Golden SQL 测试：builder 链 → <c>ToRendered()</c> → 与金样逐字符对比。
    /// <para>
    /// <b>零依赖</b>：全程不建连接、不引驱动。这正是"SQL 构建期可见"（D40）
    /// 作为设计卖点的副产品——SQL 对不对可以完全离线断言，CI 全量跑。
    /// </para>
    /// </summary>
    public class SqliteGoldenTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void 全表查询_无别名_列顺序按声明顺序且排除忽略列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<PpLotDetail>().ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\"",
                    sql);
            }
        }

        [Fact]
        public void 全表查询_带别名_表与列都加限定()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<PpLotDetail>("t").ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"t\".\"Id\", \"t\".\"lot_no\", \"t\".\"Barcode\", \"t\".\"Seq\","
                    + " \"t\".\"qty\", \"t\".\"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\" AS \"t\"",
                    sql);
            }
        }

        [Fact]
        public void 单条件_常量走参数化_值不出现在SQL文本里()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<PpLotDetail>().Where(x => x.LotNo == "L001").ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " WHERE \"lot_no\" = @p0",
                    sql);

                // 参数化是硬约束：值绝对不能出现在 SQL 文本里。
                Assert.DoesNotContain("L001", sql);
            }
        }

        [Fact]
        public void 多次Where_按AND叠加_参数编号连续()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<PpLotDetail>()
                    .Where(x => x.LotNo == "L001")
                    .Where(x => x.Seq > 5)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " WHERE \"lot_no\" = @p0 AND \"Seq\" > @p1",
                    sql);
            }
        }

        [Fact]
        public void 闭包变量_求值后参数化()
        {
            string lotNo = "L002";
            int minSeq = 3;

            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<PpLotDetail>()
                    .Where(x => x.LotNo == lotNo && x.Seq >= minSeq)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " WHERE \"lot_no\" = @p0 AND \"Seq\" >= @p1",
                    sql);
            }
        }

        [Fact]
        public void OR嵌在AND内_自动补括号()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<PpLotDetail>()
                    .Where(x => (x.Seq == 1 || x.Seq == 2) && x.Barcode != null)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " WHERE (\"Seq\" = @p0 OR \"Seq\" = @p1) AND \"Barcode\" IS NOT NULL",
                    sql);
            }
        }

        [Fact]
        public void AND嵌在OR内_不加多余括号()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // AND 优先级高于 OR，因此 a OR (b AND c) 无需括号即可正确表达。
                string sql = db.From<PpLotDetail>()
                    .Where(x => x.Seq == 1 || (x.Seq == 2 && x.Barcode == "B"))
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " WHERE \"Seq\" = @p0 OR \"Seq\" = @p1 AND \"Barcode\" = @p2",
                    sql);
            }
        }

        [Fact]
        public void 等于null_翻译为IS_NULL()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<PpLotDetail>().Where(x => x.Barcode == null).ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " WHERE \"Barcode\" IS NULL",
                    sql);
            }
        }

        [Fact]
        public void 不等于null_翻译为IS_NOT_NULL()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<PpLotDetail>().Where(x => x.Barcode != null).ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " WHERE \"Barcode\" IS NOT NULL",
                    sql);
            }
        }

        [Fact]
        public void ORDER_BY_多列_降序带DESC()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<PpLotDetail>()
                    .Select(x => x).OrderBy<PpLotDetail>(x => new object[] { x.Seq })
                    .OrderBy<PpLotDetail>(x => new object[] { x.CreatedAt.Desc() })
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\" AS \"LotNo\", \"Barcode\", \"Seq\", \"qty\" AS \"Qty\", \"created_at\" AS \"CreatedAt\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " ORDER BY \"Seq\", \"created_at\" DESC",
                    sql);
            }
        }

        [Fact]
        public void 分页_Skip与Take_出LIMIT_OFFSET()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<PpLotDetail>()
                    .Select(x => x).OrderBy<PpLotDetail>(x => new object[] { x.Seq })
                    .Skip(20)
                    .Take(10)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\" AS \"LotNo\", \"Barcode\", \"Seq\", \"qty\" AS \"Qty\", \"created_at\" AS \"CreatedAt\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " ORDER BY \"Seq\" LIMIT 10 OFFSET 20",
                    sql);
            }
        }

        [Fact]
        public void 分页_只Take_出LIMIT()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // V46：分页在投影链上（先 Select 再 Take）；无别名 ⇒ 投影列不带表限定符，
                // 但整实体投影会把「列名 ≠ 属性名」的列补上 AS（lot_no→LotNo、qty→Qty、created_at→CreatedAt）。
                string sql = db.From<PpLotDetail>().Select(x => x).Take(5).ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\" AS \"LotNo\", \"Barcode\", \"Seq\", \"qty\" AS \"Qty\", \"created_at\" AS \"CreatedAt\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\" LIMIT 5",
                    sql);
            }
        }

        [Fact]
        public void 分页_只Skip不给Take_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException exception = Assert.Throws<NotSupportedException>(
                    () => db.From<PpLotDetail>().Select(x => x).Skip(20).ToRendered().Sql);

                Assert.Equal("分页", exception.Feature);
                Assert.Equal("Sqlite", exception.DialectName);
            }
        }

        [Fact]
        public void DISTINCT_生成DISTINCT关键字()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // V46：DISTINCT 也在投影链上（IFrom 的 Distinct 已硬删）。
                string sql = db.From<PpLotDetail>().Select(x => x).Distinct().ToRendered().Sql;

                Assert.Equal(
                    "SELECT DISTINCT \"Id\", \"lot_no\" AS \"LotNo\", \"Barcode\", \"Seq\", \"qty\" AS \"Qty\", \"created_at\" AS \"CreatedAt\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\"",
                    sql);
            }
        }

        // ───────────────────────── schema 折叠（单库布局） ─────────────────────────

        [Fact]
        public void schema折叠_默认关闭_保持点分隔()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 默认（不折叠）：[Table("tb_PP_Lotdetail", Schema="dbo")] 渲染成 "dbo"."tb_PP_Lotdetail"。
                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\"",
                    db.From<PpLotDetail>().ToRendered().Sql);
            }
        }

        [Fact]
        public void schema折叠_开启后_合并为单标识符()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect { CollapseSchemaIntoTablename = true };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 折叠后：[Table("tb_PP_Lotdetail", Schema="dbo")] 渲染成 "dbo_tb_PP_Lotdetail"（一个标识符）。
                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo_tb_PP_Lotdetail\"",
                    db.From<PpLotDetail>().ToRendered().Sql);
            }
        }

        [Fact]
        public void schema折叠_开启后_带别名()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect { CollapseSchemaIntoTablename = true };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                // 折叠只影响表名本身，别名照旧带 AS（SQLite 语法）。
                Assert.Equal(
                    "SELECT \"t\".\"Id\", \"t\".\"lot_no\", \"t\".\"Barcode\", \"t\".\"Seq\","
                    + " \"t\".\"qty\", \"t\".\"created_at\""
                    + " FROM \"dbo_tb_PP_Lotdetail\" AS \"t\"",
                    db.From<PpLotDetail>("t").ToRendered().Sql);
            }
        }
    }
}
