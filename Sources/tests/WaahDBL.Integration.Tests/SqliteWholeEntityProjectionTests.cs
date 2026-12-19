using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using WaahDBL;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Integration.Tests
{
    /// <summary>整体实体投影用的订单行（列名走 snake_case）。</summary>
    [Table("t_we_order")]
    public class WeOrderRow
    {
        [Column(IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        [Column(Name = "cust_id")]
        public int CustId { get; set; }

        [Column(Name = "lot_no", Length = 50)]
        public string LotNo { get; set; }

        [Column(Name = "qty", Precision = 18, Scale = 4)]
        public decimal Qty { get; set; }
    }

    /// <summary>整体实体投影用的客户行。</summary>
    [Table("t_we_cust")]
    public class WeCustRow
    {
        [Column(IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        [Column(Name = "cust_name", Length = 50)]
        public string CustName { get; set; }
    }

    /// <summary>整体实体投影的结果类型（属性 = 整实体）。</summary>
    public class WeOrderCustDto
    {
        public WeOrderRow Order { get; set; }

        public WeCustRow Cust { get; set; }
    }

    /// <summary>嵌套投影用的具名 DTO（公开无参构造 ⇒ 逐成员赋值）。</summary>
    public class WeNestedDetailDto
    {
        public int Key { get; set; }

        public decimal Qty { get; set; }
    }

    /// <summary>
    /// 整体实体投影（P28）<b>真库闸门</b>：验证「整实体二级回填」与「同源列去重复用」在真实驱动上
    /// 物化正确 —— 这两条都是新增的物化路径（绑定表），只有真库能证明它真的读对了列。
    /// </summary>
    public class SqliteWholeEntityProjectionTests : IClassFixture<SqliteFixture>
    {
        private readonly SqliteFixture _fixture;

        public SqliteWholeEntityProjectionTests(SqliteFixture fixture)
        {
            _fixture = fixture;
            EnsureSchema();
        }

        [Fact]
        public void 单表整体投影_物化各列()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                List<WeOrderRow> rows = db.From<WeOrderRow>()
                    .Where(x => x.LotNo == "LOT-A")
                    .Select<WeOrderRow, WeOrderRow>(o => o)
                    .ToList();

                Assert.Single(rows);
                Assert.True(rows[0].Id > 0);
                Assert.Equal(1, rows[0].CustId);
                Assert.Equal("LOT-A", rows[0].LotNo);
                Assert.Equal(10.5m, rows[0].Qty);
            }
        }

        [Fact]
        public void 多表整实体投影_二级回填()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                WeOrderCustDto row = db.From<WeOrderRow, WeCustRow>("o", "c")
                    .InnerJoin<WeOrderRow, WeCustRow>((o, c) => o.CustId == c.Id)
                    .Where((o, c) => o.LotNo == "LOT-A")
                    .Select<WeOrderRow, WeCustRow, WeOrderCustDto>(
                        (o, c) => new WeOrderCustDto { Order = o, Cust = c })
                    .Single();

                Assert.NotNull(row.Order);
                Assert.Equal("LOT-A", row.Order.LotNo);
                Assert.Equal(10.5m, row.Order.Qty);

                Assert.NotNull(row.Cust);
                Assert.Equal("华为", row.Cust.CustName);
            }
        }

        [Fact]
        public void 多表整实体投影_匿名类型()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                var row = db.From<WeOrderRow, WeCustRow>("o", "c")
                    .InnerJoin<WeOrderRow, WeCustRow>((o, c) => o.CustId == c.Id)
                    .Where((o, c) => o.LotNo == "LOT-B")
                    .Select((o, c) => new { o, c })
                    .Single();

                Assert.Equal("LOT-B", row.o.LotNo);
                Assert.Equal(20.25m, row.o.Qty);
                Assert.Equal("华为", row.c.CustName);
            }
        }

        [Fact]
        public void 同源列去重_整实体列与显式列共用()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // SQL 只发一列 o_Id；绑定表把同一列同时喂给 Order.Id 与 Id2。
                var row = db.From<WeOrderRow, WeCustRow>("o", "c")
                    .InnerJoin<WeOrderRow, WeCustRow>((o, c) => o.CustId == c.Id)
                    .Where((o, c) => o.LotNo == "LOT-A")
                    .Select((o, c) => new { Order = o, Id2 = o.Id })
                    .Single();

                Assert.NotNull(row.Order);
                Assert.Equal("LOT-A", row.Order.LotNo);
                Assert.True(row.Order.Id > 0);
                Assert.Equal(row.Order.Id, row.Id2);
            }
        }

        [Fact]
        public void 整实体与同源标量共存_各自填对()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // 整实体 Order 展开出 o_Id，另有同源标量 o_LotNo 与之并列 —— 两组互不干扰。
                var row = db.From<WeOrderRow, WeCustRow>("o", "c")
                    .InnerJoin<WeOrderRow, WeCustRow>((o, c) => o.CustId == c.Id)
                    .Where((o, c) => o.LotNo == "LOT-A")
                    .Select<WeOrderRow, WeCustRow, WeOrderCustDto>(
                        (o, c) => new WeOrderCustDto { Order = o, Cust = c })
                    .Single();

                Assert.Equal("LOT-A", row.Order.LotNo);
                Assert.Equal("华为", row.Cust.CustName);
            }
        }

        // ─────────────────────────── P29：多层嵌套物化 ───────────────────────────

        [Fact]
        public void 二层嵌套_子对象与同源标量都填对()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // L = { Order = o, Extra = o.Qty }：嵌套里既有整实体、又有与它同源的标量
                // （SQL 只发一列 o_Qty，绑定表把同一列喂给 Order.Qty 与 Extra）。
                var row = db.From<WeOrderRow, WeCustRow>("o", "c")
                    .InnerJoin<WeOrderRow, WeCustRow>((o, c) => o.CustId == c.Id)
                    .Where((o, c) => o.LotNo == "LOT-A")
                    .Select((o, c) => new { L = new { Order = o, Extra = o.Qty }, C = c })
                    .Single();

                Assert.NotNull(row.L.Order);
                Assert.Equal("LOT-A", row.L.Order.LotNo);
                Assert.Equal(10.5m, row.L.Order.Qty);
                Assert.Equal(row.L.Order.Qty, row.L.Extra);
                Assert.Equal("华为", row.C.CustName);
            }
        }

        [Fact]
        public void 三层嵌套_匿名链逐层回填()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // 三层：A → B → Order。中间两层是匿名类型（无参构造 ⇒ 走 ctor.Invoke）。
                var row = db.From<WeOrderRow, WeCustRow>("o", "c")
                    .InnerJoin<WeOrderRow, WeCustRow>((o, c) => o.CustId == c.Id)
                    .Where((o, c) => o.LotNo == "LOT-B")
                    .Select((o, c) => new { A = new { B = new { Order = o } } })
                    .Single();

                Assert.NotNull(row.A.B.Order);
                Assert.Equal("LOT-B", row.A.B.Order.LotNo);
                Assert.Equal(20.25m, row.A.B.Order.Qty);
            }
        }

        [Fact]
        public void 嵌套具名DTO_逐成员赋值()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                var row = db.From<WeOrderRow, WeCustRow>("o", "c")
                    .InnerJoin<WeOrderRow, WeCustRow>((o, c) => o.CustId == c.Id)
                    .Where((o, c) => o.LotNo == "LOT-A")
                    .Select((o, c) => new
                    {
                        Detail = new WeNestedDetailDto { Key = o.Id, Qty = o.Qty },
                    })
                    .Single();

                Assert.NotNull(row.Detail);
                Assert.True(row.Detail.Key > 0);
                Assert.Equal(10.5m, row.Detail.Qty);
            }
        }

        [Fact]
        public void 具名实体对象初始化_只回填赋值过的成员_其余保持默认()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // 用户拍板（读法 B）：只按 lambda 赋值 —— 只写 Id / LotNo ⇒ 只发这两列，
                // 未写的 CustId / Qty 保持 CLR 默认（物化层不许代填，更不许把列串到别的属性上）。
                List<WeOrderRow> rows = db.From<WeOrderRow>()
                    .Where(x => x.LotNo == "LOT-A")
                    .Select<WeOrderRow, WeOrderRow>(o => new WeOrderRow
                    {
                        Id = o.Id,
                        LotNo = o.LotNo,
                    })
                    .ToList();

                Assert.Single(rows);
                Assert.True(rows[0].Id > 0);
                Assert.Equal("LOT-A", rows[0].LotNo);
                Assert.Equal(0, rows[0].CustId);
                Assert.Equal(0m, rows[0].Qty);
            }
        }

        [Fact]
        public void 嵌套标量_路径别名不影响回填()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // 两个分支各有一个 Key（SQL 里是 From_Key / To_Key）：物化按列序号读，与别名无关。
                var row = db.From<WeOrderRow, WeCustRow>("o", "c")
                    .InnerJoin<WeOrderRow, WeCustRow>((o, c) => o.CustId == c.Id)
                    .Where((o, c) => o.LotNo == "LOT-A")
                    .Select((o, c) => new
                    {
                        From = new { Key = o.Id, o.LotNo },
                        To = new { Key = c.Id },
                    })
                    .Single();

                Assert.Equal(1, row.From.Key);
                Assert.Equal("LOT-A", row.From.LotNo);
                Assert.Equal(1, row.To.Key);
            }
        }

        private void EnsureSchema()
        {
            using (SqliteConnection connection = new SqliteConnection(_fixture.ConnectionString))
            {
                connection.Open();
                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.CommandText =
                        "CREATE TABLE IF NOT EXISTS t_we_order ("
                        + "  Id INTEGER PRIMARY KEY AUTOINCREMENT,"
                        + "  cust_id INTEGER,"
                        + "  lot_no TEXT,"
                        + "  qty REAL);"
                        + "CREATE TABLE IF NOT EXISTS t_we_cust ("
                        + "  Id INTEGER PRIMARY KEY AUTOINCREMENT,"
                        + "  cust_name TEXT);"
                        + "DELETE FROM t_we_order;"
                        + "DELETE FROM t_we_cust;"
                        // ⚠️ 显式写 Id：AUTOINCREMENT 的 rowid 计数器不随 DELETE 重置，
                        //    而本类的 EnsureSchema 每个测试方法都会重灌 —— 若靠自增，
                        //    第 2 次起 cust.Id 变 2/3… 而 cust_id 恒为 1 ⇒ JOIN 失配、结果空。
                        + "INSERT INTO t_we_cust (Id, cust_name) VALUES (1, '华为');"
                        + "INSERT INTO t_we_order (Id, cust_id, lot_no, qty) VALUES (1, 1, 'LOT-A', 10.5);"
                        + "INSERT INTO t_we_order (Id, cust_id, lot_no, qty) VALUES (2, 1, 'LOT-B', 20.25);";
                    command.ExecuteNonQuery();
                }
            }
        }
    }
}
