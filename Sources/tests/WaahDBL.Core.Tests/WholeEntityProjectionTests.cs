using WaahDBL.Dialect;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    [Table("t_whole_order", Schema = "dbo")]
    public class WholeOrderProbe
    {
        [Column(IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        [Column(Name = "cust_id")]
        public int CustId { get; set; }

        [Column(Name = "lot_no", Length = 50)]
        public string LotNo { get; set; }

        [Column(Name = "qty", Precision = 18, Scale = 6)]
        public decimal Qty { get; set; }
    }

    [Table("t_whole_cust", Schema = "dbo")]
    public class WholeCustProbe
    {
        [Column(IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        [Column(Name = "cust_name", Length = 50)]
        public string CustName { get; set; }
    }

    /// <summary>整体实体投影的结果类型（属性 = 整实体）。</summary>
    public class OrderCustViewModel
    {
        public WholeOrderProbe Order { get; set; }

        public WholeCustProbe Cust { get; set; }
    }

    /// <summary>成员声明为 object（装箱）的探针：整实体投影要求成员类型 = 实体类型，用于构建期校验。</summary>
    public class ObjectOwnerViewModel
    {
        public object Order { get; set; }
    }

    /// <summary>嵌套投影的具名 DTO（公开无参构造 ⇒ 逐成员赋值）。</summary>
    public class NestedDetailDto
    {
        public int Key { get; set; }

        public decimal Qty { get; set; }
    }

    /// <summary>
    /// 只有 internal 无参构造的 DTO：<c>new X { … }</c> 在同一个程序集里能编译，
    /// 但物化层只认<b>公开</b>无参构造 ⇒ 构建期否决（P29 守卫用例）。
    /// </summary>
    public class InternalCtorDto
    {
        internal InternalCtorDto()
        {
        }

        public int Key { get; set; }
    }

    /// <summary>
    /// 整体实体投影（P28/P29）单测：整实体展开列名、同源列去重、绑定表结构、多层嵌套、别名长度预算、
    /// 构建期守卫。
    /// <para>
    /// 这些断言只覆盖「翻译 + 渲染」；真库物化在 Integration 工程。
    /// </para>
    /// </summary>
    public class WholeEntityProjectionTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// 建上下文：可指定方言的标识符长度上限（P29 别名预算用）。
        /// </summary>
        private static WaahDBLContext CreateContext(int maxIdentifierLength)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect(true, maxIdentifierLength);
            return new WaahDBLContext(options);
        }

        [Fact]
        public void 单表整实体投影_列名即属性名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // o => o 是整实体投影：单表无别名 ⇒ 列名 = CLR 属性名（Id 同名省略 AS）。
                string sql = db.From<WholeOrderProbe>()
                    .Select<WholeOrderProbe, WholeOrderProbe>(o => o)
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"Id\", \"cust_id\" AS \"CustId\", \"lot_no\" AS \"LotNo\", \"qty\" AS \"Qty\" "
                    + "FROM \"dbo\".\"t_whole_order\"",
                    sql);
            }
        }

        [Fact]
        public void 多表整实体投影_列名带物理别名前缀()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<WholeOrderProbe, WholeCustProbe>("o", "c")
                    .InnerJoin<WholeOrderProbe, WholeCustProbe>((o, c) => o.CustId == c.Id)
                    .Select<WholeOrderProbe, WholeCustProbe, OrderCustViewModel>(
                        (o, c) => new OrderCustViewModel { Order = o, Cust = c })
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"o\".\"Id\" AS \"o_Id\", \"o\".\"cust_id\" AS \"o_CustId\", "
                    + "\"o\".\"lot_no\" AS \"o_LotNo\", \"o\".\"qty\" AS \"o_Qty\", "
                    + "\"c\".\"Id\" AS \"c_Id\", \"c\".\"cust_name\" AS \"c_CustName\" "
                    + "FROM \"dbo\".\"t_whole_order\" AS \"o\" "
                    + "INNER JOIN \"dbo\".\"t_whole_cust\" AS \"c\" ON \"o\".\"cust_id\" = \"c\".\"Id\"",
                    sql);
            }
        }

        [Fact]
        public void 多表整实体投影_匿名类型()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<WholeOrderProbe, WholeCustProbe>("o", "c")
                    .InnerJoin<WholeOrderProbe, WholeCustProbe>((o, c) => o.CustId == c.Id)
                    .Select((o, c) => new { o, c })
                    .ToRendered().Sql;

                Assert.Equal(
                    "SELECT \"o\".\"Id\" AS \"o_Id\", \"o\".\"cust_id\" AS \"o_CustId\", "
                    + "\"o\".\"lot_no\" AS \"o_LotNo\", \"o\".\"qty\" AS \"o_Qty\", "
                    + "\"c\".\"Id\" AS \"c_Id\", \"c\".\"cust_name\" AS \"c_CustName\" "
                    + "FROM \"dbo\".\"t_whole_order\" AS \"o\" "
                    + "INNER JOIN \"dbo\".\"t_whole_cust\" AS \"c\" ON \"o\".\"cust_id\" = \"c\".\"Id\"",
                    sql);
            }
        }

        [Fact]
        public void 同源列去重_整实体列与显式列共用()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 整实体 Order 展开出 o_Id（列 0），显式的 Id2 = o.Id 与它**同源** ⇒ 只发一列，
                // 但绑定表把这一列同时喂给 Order.Id 与 Id2（见下方绑定表断言）。
                RenderedSql rendered = db.From<WholeOrderProbe, WholeCustProbe>("o", "c")
                    .InnerJoin<WholeOrderProbe, WholeCustProbe>((o, c) => o.CustId == c.Id)
                    .Select((o, c) => new { Order = o, Id2 = o.Id, Cust = c })
                    .ToRendered();

                Assert.Equal(
                    "SELECT \"o\".\"Id\" AS \"o_Id\", \"o\".\"cust_id\" AS \"o_CustId\", "
                    + "\"o\".\"lot_no\" AS \"o_LotNo\", \"o\".\"qty\" AS \"o_Qty\", "
                    + "\"c\".\"Id\" AS \"c_Id\", \"c\".\"cust_name\" AS \"c_CustName\" "
                    + "FROM \"dbo\".\"t_whole_order\" AS \"o\" "
                    + "INNER JOIN \"dbo\".\"t_whole_cust\" AS \"c\" ON \"o\".\"cust_id\" = \"c\".\"Id\"",
                    rendered.Sql);

                // 绑定表 3 条：Order(容器) / Id2(标量, 复用列 0) / Cust(容器)。
                Assert.Equal(3, rendered.ProjectionBindings.Count);
                Assert.Equal(4, rendered.ProjectionBindings[0].Children.Count);
                Assert.Equal(0, rendered.ProjectionBindings[1].ColumnIndex);
                Assert.Equal("o_Id", rendered.ProjectionBindings[1].SqlAlias);
                Assert.Equal(4, rendered.ProjectionBindings[2].Children[0].ColumnIndex);
            }
        }

        [Fact]
        public void 绑定表_整实体容器指向子列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                RenderedSql rendered = db.From<WholeOrderProbe, WholeCustProbe>("o", "c")
                    .InnerJoin<WholeOrderProbe, WholeCustProbe>((o, c) => o.CustId == c.Id)
                    .Select<WholeOrderProbe, WholeCustProbe, OrderCustViewModel>(
                        (o, c) => new OrderCustViewModel { Order = o, Cust = c })
                    .ToRendered();

                Assert.Equal(2, rendered.ProjectionBindings.Count);

                ProjectionBinding order = rendered.ProjectionBindings[0];
                Assert.NotNull(order.Children);
                Assert.Equal(4, order.Children.Count);
                Assert.Equal(0, order.Children[0].ColumnIndex);
                Assert.Equal("o_Id", order.Children[0].SqlAlias);

                ProjectionBinding cust = rendered.ProjectionBindings[1];
                Assert.NotNull(cust.Children);
                Assert.Equal(2, cust.Children.Count);
                Assert.Equal(4, cust.Children[0].ColumnIndex);
                Assert.Equal("c_Id", cust.Children[0].SqlAlias);
            }
        }

        [Fact]
        public void 逐列投影_无绑定表()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 纯逐列投影：既无整实体、也无嵌套对象 ⇒ 不产出绑定表（物化走老路径）。
                RenderedSql rendered = db.From<WholeOrderProbe>()
                    .Select(o => new { o.Id, Name = o.LotNo })
                    .ToRendered();

                Assert.Empty(rendered.ProjectionBindings);
            }
        }

        // ───────────────────────────── P29：多层嵌套 ─────────────────────────────

        [Fact]
        public void 二层嵌套_整实体与同源标量混装()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // L1 = { Order = o, Extra = o.Qty }：嵌套里既有整实体、又有与它同源的标量。
                RenderedSql rendered = db.From<WholeOrderProbe, WholeCustProbe>("o", "c")
                    .InnerJoin<WholeOrderProbe, WholeCustProbe>((o, c) => o.CustId == c.Id)
                    .Select((o, c) => new { L1 = new { Order = o, Extra = o.Qty }, C = c })
                    .ToRendered();

                // 列数不变（Extra 与 Order.Qty 同源 ⇒ 复用列 3，不重复发列）。
                Assert.Equal(
                    "SELECT \"o\".\"Id\" AS \"o_Id\", \"o\".\"cust_id\" AS \"o_CustId\", "
                    + "\"o\".\"lot_no\" AS \"o_LotNo\", \"o\".\"qty\" AS \"o_Qty\", "
                    + "\"c\".\"Id\" AS \"c_Id\", \"c\".\"cust_name\" AS \"c_CustName\" "
                    + "FROM \"dbo\".\"t_whole_order\" AS \"o\" "
                    + "INNER JOIN \"dbo\".\"t_whole_cust\" AS \"c\" ON \"o\".\"cust_id\" = \"c\".\"Id\"",
                    rendered.Sql);

                Assert.Equal(2, rendered.ProjectionBindings.Count);

                // L1 是匿名容器（无参构造 ⇒ 必须带 Ctor），两个子槽位：Order(容器) 与 Extra(标量)。
                ProjectionBinding l1 = rendered.ProjectionBindings[0];
                Assert.NotNull(l1.Ctor);
                Assert.Equal(2, l1.Children.Count);

                ProjectionBinding order = l1.Children[0];
                Assert.Null(order.Ctor);
                Assert.Equal(typeof(WholeOrderProbe), order.TargetType);
                Assert.Equal(4, order.Children.Count);

                // ★ 同源列复用：Extra 与 Order.Qty 指向同一列（col 3）。
                Assert.Equal(3, order.Children[3].ColumnIndex);
                Assert.Equal(3, l1.Children[1].ColumnIndex);
                Assert.Equal("o_Qty", l1.Children[1].SqlAlias);
            }
        }

        [Fact]
        public void 三层嵌套_绑定树逐层可走()
        {
            using (WaahDBLContext db = CreateContext())
            {
                RenderedSql rendered = db.From<WholeOrderProbe, WholeCustProbe>("o", "c")
                    .InnerJoin<WholeOrderProbe, WholeCustProbe>((o, c) => o.CustId == c.Id)
                    .Select((o, c) => new { A = new { B = new { Order = o } } })
                    .ToRendered();

                Assert.Equal(
                    "SELECT \"o\".\"Id\" AS \"o_Id\", \"o\".\"cust_id\" AS \"o_CustId\", "
                    + "\"o\".\"lot_no\" AS \"o_LotNo\", \"o\".\"qty\" AS \"o_Qty\" "
                    + "FROM \"dbo\".\"t_whole_order\" AS \"o\" "
                    + "INNER JOIN \"dbo\".\"t_whole_cust\" AS \"c\" ON \"o\".\"cust_id\" = \"c\".\"Id\"",
                    rendered.Sql);

                ProjectionBinding a = rendered.ProjectionBindings[0];
                Assert.NotNull(a.Ctor);
                ProjectionBinding b = a.Children[0];
                Assert.NotNull(b.Ctor);
                ProjectionBinding order = b.Children[0];
                Assert.Null(order.Ctor);
                Assert.Equal(typeof(WholeOrderProbe), order.TargetType);
                Assert.Equal(4, order.Children.Count);
                Assert.Equal("o_Id", order.Children[0].SqlAlias);
            }
        }

        [Fact]
        public void 嵌套标量_带路径前缀且分支隔离()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 两个分支各有 Key ⇒ 若不加路径前缀就会撞名；加前缀后 From_Key / To_Key 并存。
                // 注意：本投影不含整实体，只是嵌套对象 ⇒ 也必须产出绑定表（否则物化层对不齐）。
                RenderedSql rendered = db.From<WholeOrderProbe, WholeCustProbe>("o", "c")
                    .InnerJoin<WholeOrderProbe, WholeCustProbe>((o, c) => o.CustId == c.Id)
                    .Select((o, c) => new { From = new { Key = o.Id, o.LotNo }, To = new { Key = c.Id } })
                    .ToRendered();

                Assert.Equal(
                    "SELECT \"o\".\"Id\" AS \"From_Key\", \"o\".\"lot_no\" AS \"From_LotNo\", "
                    + "\"c\".\"Id\" AS \"To_Key\" "
                    + "FROM \"dbo\".\"t_whole_order\" AS \"o\" "
                    + "INNER JOIN \"dbo\".\"t_whole_cust\" AS \"c\" ON \"o\".\"cust_id\" = \"c\".\"Id\"",
                    rendered.Sql);

                Assert.Equal(2, rendered.ProjectionBindings.Count);
                Assert.Equal("From_Key", rendered.ProjectionBindings[0].Children[0].SqlAlias);
                Assert.Equal("From_LotNo", rendered.ProjectionBindings[0].Children[1].SqlAlias);
                Assert.Equal("To_Key", rendered.ProjectionBindings[1].Children[0].SqlAlias);
            }
        }

        [Fact]
        public void 嵌套具名DTO_无参构造_逐成员赋值()
        {
            using (WaahDBLContext db = CreateContext())
            {
                RenderedSql rendered = db.From<WholeOrderProbe, WholeCustProbe>("o", "c")
                    .InnerJoin<WholeOrderProbe, WholeCustProbe>((o, c) => o.CustId == c.Id)
                    .Select((o, c) => new { Detail = new NestedDetailDto { Key = o.Id, Qty = o.Qty } })
                    .ToRendered();

                Assert.Equal(
                    "SELECT \"o\".\"Id\" AS \"Detail_Key\", \"o\".\"qty\" AS \"Detail_Qty\" "
                    + "FROM \"dbo\".\"t_whole_order\" AS \"o\" "
                    + "INNER JOIN \"dbo\".\"t_whole_cust\" AS \"c\" ON \"o\".\"cust_id\" = \"c\".\"Id\"",
                    rendered.Sql);

                Assert.Single(rendered.ProjectionBindings);
                ProjectionBinding detail = rendered.ProjectionBindings[0];
                Assert.Equal(typeof(NestedDetailDto), detail.TargetType);
                Assert.Null(detail.Ctor);
                Assert.Equal(0, detail.Children[0].ColumnIndex);
            }
        }

        // ─────────────────── P31：具名实体对象初始化 = 只按 lambda 赋值 ───────────────────

        [Fact]
        public void 具名实体对象初始化_只发赋值过的成员()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 用户拍板（读法 B）：「不管实体类有多少属性，你都只能按照 lambda 赋值，没有的不需要管」。
                // WholeOrderProbe 有 4 个属性（Id/CustId/LotNo/Qty），这里只写 2 个 ⇒ 只发 2 列；
                // WholeCustProbe 有 2 个属性，只写 1 个 ⇒ 只发 1 列。合计 3 列（不补默认值、不发多余列）。
                RenderedSql rendered = db.From<WholeOrderProbe, WholeCustProbe>("o", "c")
                    .InnerJoin<WholeOrderProbe, WholeCustProbe>((o, c) => o.CustId == c.Id)
                    .Select((o, c) => new
                    {
                        From = new WholeOrderProbe
                        {
                            Id = o.Id,
                            LotNo = o.LotNo,
                        },
                        To = new WholeCustProbe
                        {
                            Id = c.Id,
                        },
                    })
                    .ToRendered();

                Assert.Equal(
                    "SELECT \"o\".\"Id\" AS \"From_Id\", \"o\".\"lot_no\" AS \"From_LotNo\", "
                    + "\"c\".\"Id\" AS \"To_Id\" "
                    + "FROM \"dbo\".\"t_whole_order\" AS \"o\" "
                    + "INNER JOIN \"dbo\".\"t_whole_cust\" AS \"c\" ON \"o\".\"cust_id\" = \"c\".\"Id\"",
                    rendered.Sql);

                // 绑定树只含「写过的」成员：未赋值的（CustId / Qty / CustName）不在树里 ⇒ 物化不碰它们。
                Assert.Equal(2, rendered.ProjectionBindings.Count);
                ProjectionBinding from = rendered.ProjectionBindings[0];
                Assert.Equal(typeof(WholeOrderProbe), from.TargetType);
                Assert.Equal(2, from.Children.Count);
                Assert.Equal("Id", from.Children[0].Member.Name);
                Assert.Equal("LotNo", from.Children[1].Member.Name);
                Assert.Equal(0, from.Children[0].ColumnIndex);
                Assert.Equal(1, from.Children[1].ColumnIndex);

                ProjectionBinding to = rendered.ProjectionBindings[1];
                Assert.Single(to.Children);
                Assert.Equal("Id", to.Children[0].Member.Name);
                Assert.Equal(2, to.Children[0].ColumnIndex);
            }
        }

        // ─────────────────────────── P29/P30：别名长度预算 ───────────────────────────

        [Fact]
        public void 自动别名超长_改用C序短名且绑定表同步()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 表别名 25 字符 ⇒ 拼出的 o_CustId 类列名超过 30（TestDialect 上限），
                // 超长的两列改用 C01/C02（P30 起两位补零），恰好等长的列（_Id / _Qty）保持原名。
                RenderedSql rendered = db.From<WholeOrderProbe, WholeCustProbe>(
                        "veryLongAliasForOracleXYZ", "c")
                    .InnerJoin<WholeOrderProbe, WholeCustProbe>(
                        (veryLongAliasForOracleXYZ, c) => veryLongAliasForOracleXYZ.CustId == c.Id)
                    .Select((veryLongAliasForOracleXYZ, c) => new
                    {
                        Order = veryLongAliasForOracleXYZ,
                        C = c,
                    })
                    .ToRendered();

                Assert.Equal(
                    "SELECT \"veryLongAliasForOracleXYZ\".\"Id\" AS \"veryLongAliasForOracleXYZ_Id\", "
                    + "\"veryLongAliasForOracleXYZ\".\"cust_id\" AS \"C01\", "
                    + "\"veryLongAliasForOracleXYZ\".\"lot_no\" AS \"C02\", "
                    + "\"veryLongAliasForOracleXYZ\".\"qty\" AS \"veryLongAliasForOracleXYZ_Qty\", "
                    + "\"c\".\"Id\" AS \"c_Id\", \"c\".\"cust_name\" AS \"c_CustName\" "
                    + "FROM \"dbo\".\"t_whole_order\" AS \"veryLongAliasForOracleXYZ\" "
                    + "INNER JOIN \"dbo\".\"t_whole_cust\" AS \"c\" "
                    + "ON \"veryLongAliasForOracleXYZ\".\"cust_id\" = \"c\".\"Id\"",
                    rendered.Sql);

                // ★ 绑定表里的别名必须与 SELECT 逐字一致（物化按序号读，别名只给人看，
                //   但两者不一致会让诊断信息误导人）。
                ProjectionBinding order = rendered.ProjectionBindings[0];
                Assert.Equal("C01", order.Children[1].SqlAlias);
                Assert.Equal(1, order.Children[1].ColumnIndex);
                Assert.Equal("C02", order.Children[2].SqlAlias);
                Assert.Equal("veryLongAliasForOracleXYZ_Qty", order.Children[3].SqlAlias);
            }
        }

        [Fact]
        public void 用户显式别名超长_一并改写()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // ★ P30（用户拍板「内部给他优化」）：成员名是用户写的（38 字符 > 30），
                //   照样由我们换成 C01 —— 超长在 Oracle 是硬报错、在 PG 是静默截断，
                //   用户自己规避不了，所以显式命名也纳入兜底（原 P29 约定已撤销）。
                RenderedSql rendered = db.From<WholeOrderProbe>()
                    .Select(o => new { VeryLongMemberNameForOracleBudgetTest = o.Id })
                    .ToRendered();

                Assert.Equal(
                    "SELECT \"Id\" AS \"C01\" FROM \"dbo\".\"t_whole_order\"",
                    rendered.Sql);
            }
        }

        [Fact]
        public void 用户显式别名超长_短名避开未超长的显式名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 用户恰好写了一个叫 C01 的成员（不超长 ⇒ 原样保留）⇒ 兜底短名必须跳过它。
                // ⚠️ 超长的那个成员写在**前面**，这样 «C01» 还没进过 Items ⇒ 只能靠
                //    «用户显式名保留集» 挡住；否则会与后面那个 C01 撞成重复别名。
                RenderedSql rendered = db.From<WholeOrderProbe>()
                    .Select(o => new
                    {
                        VeryLongMemberNameForOracleBudgetTest = o.Id,
                        C01 = o.Qty,
                    })
                    .ToRendered();

                Assert.Equal(
                    "SELECT \"Id\" AS \"C02\", \"qty\" AS \"C01\" "
                    + "FROM \"dbo\".\"t_whole_order\"",
                    rendered.Sql);
            }
        }

        [Fact]
        public void 无长度上限的方言_不改写别名()
        {
            using (WaahDBLContext db = CreateContext(0))
            {
                // 上限 0 = 不限制（SQLite 形态）⇒ 长别名原样保留。
                string sql = db.From<WholeOrderProbe, WholeCustProbe>(
                        "veryLongAliasForOracleXYZ", "c")
                    .InnerJoin<WholeOrderProbe, WholeCustProbe>(
                        (veryLongAliasForOracleXYZ, c) => veryLongAliasForOracleXYZ.CustId == c.Id)
                    .Select<WholeOrderProbe, WholeCustProbe, OrderCustViewModel>(
                        (veryLongAliasForOracleXYZ, c) => new OrderCustViewModel
                        {
                            Order = veryLongAliasForOracleXYZ,
                            Cust = c,
                        })
                    .ToRendered().Sql;

                Assert.Contains("\"veryLongAliasForOracleXYZ_CustId\"", sql);
                Assert.DoesNotContain("C01", sql);
            }
        }

        // ─────────────────────────── 构建期守卫 ───────────────────────────

        [Fact]
        public void 整实体列名与显式成员撞名_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 整实体展开占用 "c_Id"，用户又显式写 o_Id = c.Id ⇒ 别名重复。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(
                    () => db.From<WholeOrderProbe, WholeCustProbe>("o", "c")
                        .InnerJoin<WholeOrderProbe, WholeCustProbe>((o, c) => o.CustId == c.Id)
                        .Select((o, c) => new { Order = o, o_Id = c.Id })
                        .ToRendered().Sql);

                Assert.Contains("重复", ex.Message);
            }
        }

        [Fact]
        public void 成员类型与实体不符_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // Order 声明为 object（装箱），而 o 实际是 WholeOrderProbe ⇒ 构建期抛。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(
                    () => db.From<WholeOrderProbe, WholeCustProbe>("o", "c")
                        .InnerJoin<WholeOrderProbe, WholeCustProbe>((o, c) => o.CustId == c.Id)
                        .Select<WholeOrderProbe, WholeCustProbe, ObjectOwnerViewModel>(
                            (o, c) => new ObjectOwnerViewModel { Order = o })
                        .ToRendered().Sql);

                Assert.Contains("整实体投影", ex.Message);
            }
        }

        [Fact]
        public void 嵌套类型无公开无参构造_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // InternalCtorDto 只有 internal 无参构造：同程序集里 new X { … } 能编译，
                // 但物化层只认公开无参构造 ⇒ 构建期否决（不留给运行时 MissingMethodException）。
                NotSupportedException ex = Assert.Throws<NotSupportedException>(
                    () => db.From<WholeOrderProbe, WholeCustProbe>("o", "c")
                        .InnerJoin<WholeOrderProbe, WholeCustProbe>((o, c) => o.CustId == c.Id)
                        .Select((o, c) => new { L = new InternalCtorDto { Key = o.Id } })
                        .ToRendered().Sql);

                Assert.Contains("没有可用的构造", ex.Message);
            }
        }
    }
}
