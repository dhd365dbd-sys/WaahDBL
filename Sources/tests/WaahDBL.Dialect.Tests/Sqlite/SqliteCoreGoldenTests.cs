using System.Linq;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.Sqlite
{
    /// <summary>
    /// 核心查询能力（LIKE / IN / BETWEEN / CASE / 标量函数 / CompareTo 折叠 / 三元）的 Golden 测试。
    /// <para>
    /// 覆盖主计划 §4.13（CASE）、§4.14（标量函数）、§4.16（运算符矩阵）、§4.17（谓词）。
    /// 全部零依赖：只走 <c>ToRendered()</c>，不建连接。
    /// </para>
    /// </summary>
    public class SqliteCoreGoldenTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            return new WaahDBLContext(options);
        }

        // ───────────────────────── LIKE（§4.17.1）─────────────────────────

        [Fact]
        public void Contains_生成LIKE包含模式并转义()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<PpLotDetail>()
                    .Where(x => x.LotNo.Contains("A_1"))
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " WHERE \"lot_no\" LIKE @p0 ESCAPE '\\'",
                    sql);
            }
        }

        [Fact]
        public void StartsWith_生成前缀LIKE()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<PpLotDetail>()
                    .Where(x => x.LotNo.StartsWith("AB"))
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " WHERE \"lot_no\" LIKE @p0 ESCAPE '\\'",
                    sql);
            }
        }

        [Fact]
        public void EndsWith_生成后缀LIKE()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<PpLotDetail>()
                    .Where(x => x.LotNo.EndsWith("99"))
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " WHERE \"lot_no\" LIKE @p0 ESCAPE '\\'",
                    sql);
            }
        }

        // ───────────────────────── IN（§4.17.3）─────────────────────────

        [Fact]
        public void 本地数组Contains_展开为IN参数列表()
        {
            var ids = new[] { 1, 2, 3 };

            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<PpLotDetail>()
                    .Where(x => ids.Contains(x.Seq))
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " WHERE \"Seq\" IN (@p0, @p1, @p2)",
                    sql);
            }
        }

        [Fact]
        public void 空集合IN_生成恒假()
        {
            var ids = new int[0];

            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<PpLotDetail>()
                    .Where(x => ids.Contains(x.Seq))
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " WHERE 1 = 0",
                    sql);
            }
        }

        // ───────────────────────── CompareTo 折叠（§4.16.2）─────────────────────────

        [Fact]
        public void CompareTo大于0_折叠为大于比较()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<PpLotDetail>()
                    .Where(x => x.LotNo.CompareTo("A500") > 0)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " WHERE \"lot_no\" > @p0",
                    sql);
            }
        }

        [Fact]
        public void CompareTo等于0_折叠为等于比较()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<PpLotDetail>()
                    .Where(x => x.LotNo.CompareTo("A500") == 0)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " WHERE \"lot_no\" = @p0",
                    sql);
            }
        }

        [Fact]
        public void CompareTo阈值非零_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException exception = Assert.Throws<NotSupportedException>(
                    () => db.From<PpLotDetail>().Where(x => x.LotNo.CompareTo("A500") > 1).ToRendered().Sql);

                Assert.Equal("CompareTo 阈值", exception.Feature);
            }
        }

        // ───────────────────────── Sql.Gt 显式比较（§4.16.2 形态 C）─────────────────────────

        [Fact]
        public void SqlGt_显式大于()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<PpLotDetail>()
                    .Where(x => Sql.Gt(x.LotNo, "A500"))
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " WHERE \"lot_no\" > @p0",
                    sql);
            }
        }

        [Fact]
        public void SqlLt_表达式级比较()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<PpLotDetail>()
                    .Where(x => Sql.Lt(x.Qty * 10, 100))
                    .ToRendered().Sql;

                // 常量一律参数化（M1 铁律）：10 与 100 都走参数，不内联进 SQL 文本。
                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " WHERE \"qty\" * @p0 < @p1",
                    sql);
            }
        }

        // ───────────────────────── 三元 ?: → CASE（§4.13.7）─────────────────────────

        [Fact]
        public void 三元条件_生成CASE()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 三元用于 WHERE 里没有意义，这里验证它在值上下文的编译不崩、能出 CASE。
                // 更完整的投影场景留到 Select 落位后；此处直接对表达式翻译做冒烟。
                string sql = db.From<PpLotDetail>()
                    .Where(x => (x.Qty > 1 ? 1 : 0) > 0)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " WHERE CASE WHEN \"qty\" > @p0 THEN @p1 ELSE @p2 END > @p3",
                    sql);
            }
        }

        // ───────────────────────── Sql.Case（§4.13）─────────────────────────

        [Fact]
        public void SqlCase_链式WhenElse()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<PpLotDetail>()
                    .Where(x => Sql.CaseWhen(x.Seq > 10, "高")
                        .When(x.Seq > 5, "中")
                        .Else("低")
                        .End() == "高")
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " WHERE CASE WHEN \"Seq\" > @p0 THEN @p1 WHEN \"Seq\" > @p2 THEN @p3 ELSE @p4 END = @p5",
                    sql);
            }
        }

        // ───────────────────────── 标量函数（§4.14）─────────────────────────

        [Fact]
        public void SqlFunc_Length()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<PpLotDetail>()
                    .Where(x => Sql.Func.Length(x.LotNo) > 5)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " WHERE LENGTH(\"lot_no\") > @p0",
                    sql);
            }
        }

        [Fact]
        public void SqlFunc_Coalesce()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<PpLotDetail>()
                    .Where(x => Sql.Func.Coalesce(x.Barcode, "N/A") == "N/A")
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " WHERE COALESCE(\"Barcode\", @p0) = @p1",
                    sql);
            }
        }

        [Fact]
        public void SqlFunc_Round()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<PpLotDetail>()
                    .Where(x => Sql.Func.Round(x.Qty, 2) > 0)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " WHERE ROUND(\"qty\", @p0) > @p1",
                    sql);
            }
        }

        [Fact]
        public void SqlFunc_Lower_嵌LIKE()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<PpLotDetail>()
                    .Where(x => Sql.Func.Lower(x.LotNo).Contains("a"))
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " WHERE LOWER(\"lot_no\") LIKE @p0 ESCAPE '\\'",
                    sql);
            }
        }

        // ───────────────────────── 混合数值比较（§4.16.3 Convert 消解）─────────────────────────

        [Fact]
        public void decimal列与int常量比较_Convert被透明消解()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // o.Qty 是 decimal，100 是 int，表达式树会插 Convert。
                // 这必须不报错，且不生成 CAST。
                string sql = db.From<PpLotDetail>()
                    .Where(x => x.Qty > 100)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\""
                    + " FROM \"dbo\".\"tb_PP_Lotdetail\""
                    + " WHERE \"qty\" > @p0",
                    sql);
            }
        }
    }
}
