using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 多表 UPDATE / DELETE 测试（主计划 §5.2.2 / §5.3.2）。
    /// 用最小测试方言（SqlServer 形态）断言核心包的 API 链与关联校验逻辑。
    /// </summary>
    public class MultiTableDmlTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void 多表Update_生成正确SQL()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Update<OrderProbe>()
                    .Set(o => o.Status, "Refunded")
                    .Where<OrderProbe, CustomerProbe>((o, c) => c.Name == "x")
                    .ToRendered().Sql;

                Assert.Equal(
                    // 目标位只写别名：`UPDATE t AS o` 在 SQL Server 上是 Msg 156 语法错
                    // （目标位语法是 { table_alias | <object> | … }，别名只能由 FROM 段定义），
                    // 故与官方示例 L 同形：`UPDATE o SET … FROM t AS o INNER JOIN …`。
                    "UPDATE \"o\" SET \"o\".\"status\" = @p0"
                    + " FROM \"dbo\".\"t_order\" AS \"o\""
                    + " INNER JOIN \"dbo\".\"t_customer\" AS \"c\" ON \"o\".\"Id\" = \"c\".\"Id\""
                    + " WHERE \"c\".\"name\" = @p1",
                    sql);
            }
        }

        [Fact]
        public void 多表Delete_生成正确SQL()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Delete<OrderProbe>()
                    .Where<OrderProbe, CustomerProbe>((o, c) => c.Name == "x")
                    .ToRendered().Sql;

                Assert.Equal(
                    "DELETE \"o\" FROM \"dbo\".\"t_order\" AS \"o\""
                    + " INNER JOIN \"dbo\".\"t_customer\" AS \"c\" ON \"o\".\"Id\" = \"c\".\"Id\""
                    + " WHERE \"c\".\"name\" = @p0",
                    sql);
            }
        }

        [Fact]
        public void 省略Join_关联落在Where_合法()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 逗号形态：一张 JOIN 都不调，关联条件写在 Where 里 ——
                // 表池里的两张表都必须出现在 FROM 段（此前 c 被静默丢弃，
                // 生成出一条引用了不在 FROM 里、而报 Msg 4104 的 SQL）。
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .Update<OrderProbe>()
                    .Set(o => o.Status, "Refunded")
                    .Where<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id && c.Name == "x")
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"o\" SET \"o\".\"status\" = @p0"
                    + " FROM \"dbo\".\"t_order\" AS \"o\", \"dbo\".\"t_customer\" AS \"c\""
                    + " WHERE \"o\".\"Id\" = \"c\".\"Id\" AND \"c\".\"name\" = @p1",
                    sql);
            }
        }

        [Fact]
        public void 多表Delete_逗号形态_渲染FROM逗号列表()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 逗号形态的 DELETE 侧对称覆盖：UPDATE 侧见「省略Join_关联落在Where_合法」，
                // 这里验证 DELETE 也把池里的两张表都摆进 FROM（而不是丢掉 c）。
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .Delete<OrderProbe>()
                    .Where<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id && c.Name == "x")
                    .ToRendered().Sql;

                Assert.Equal(
                    "DELETE \"o\" FROM \"dbo\".\"t_order\" AS \"o\", \"dbo\".\"t_customer\" AS \"c\""
                    + " WHERE \"o\".\"Id\" = \"c\".\"Id\" AND \"c\".\"name\" = @p0",
                    sql);
            }
        }

        [Fact]
        public void 多表Delete_第三表未接入_抛异常()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 与 UPDATE 侧同一条规则：调了 JOIN 就必须把池里的表全部接入。
                var builder = db.From<OrderProbe, CustomerProbe, ProductProbe>("o", "c", "p")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Delete<OrderProbe>()
                    .Where<OrderProbe, CustomerProbe, ProductProbe>((o, c, p) => p.Code == "x");

                WaahDBL.NotSupportedException ex =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate { builder.ToRendered(); });

                Assert.Contains("被静默丢弃", ex.Message);
            }
        }

        [Fact]
        public void 无跨表关联_抛异常()
        {
            using (WaahDBLContext db = CreateContext())
            {
                var builder = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .Update<OrderProbe>()
                    .Set(o => o.Status, "Refunded")
                    .Where<OrderProbe, CustomerProbe>((o, c) => c.Name == "x");

                Assert.Throws<WaahDBL.NotSupportedException>(delegate { builder.ToRendered(); });
            }
        }

        [Fact]
        public void 目标表非主表_JOIN形态_如实渲染_链根进FROM首项()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // ★ P66（P58 甲案 A1）：目标表不再被要求"必须是首表"。
                //   SS / MySQL 的骨架里目标表就在 JOIN 树里（`UPDATE 目标 … FROM 链根 JOIN …`），
                //   把它放在链的哪一张都合法：语句头写目标别名，FROM 段仍从**链根**（o）开始铺整棵树。
                //   改造前这里抛 NotSupportedException（旧判据 EnsureTargetIsPrimaryTable 硬编码取 `[0]`）。
                //   ★ 断言里 FROM 首项是 o（链根）而非 c（目标）—— 这正是 P66 渲染器改动的落点：
                //     若渲染器仍从目标表起铺，会渲出 `FROM t_customer AS c INNER JOIN t_customer AS c`
                //     （别名重复 + 链根消失），P58 探针 T4 实测四家全产非法 SQL。
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Update<CustomerProbe>()   // CustomerProbe 是 JOIN 右表，非链根
                    .Set(c => c.Name, "x")
                    .Where<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"c\" SET \"c\".\"name\" = @p0"
                    + " FROM \"dbo\".\"t_order\" AS \"o\""
                    + " INNER JOIN \"dbo\".\"t_customer\" AS \"c\" ON \"o\".\"Id\" = \"c\".\"Id\""
                    + " WHERE \"o\".\"Id\" = \"c\".\"Id\"",
                    sql);
            }
        }

        [Fact]
        public void 目标表非主表_DELETE侧_如实渲染()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // DELETE 侧的对称覆盖：UPDATE 与 DELETE 共用「FROM 首项 = 链根」这一条规则
                // （两者各自一处渲染调用点），只钉一侧 = 另一侧处于"有实现、无证据"（V56 的教训）。
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Delete<CustomerProbe>()
                    .Where<OrderProbe, CustomerProbe>((o, c) => c.Name == "x")
                    .ToRendered().Sql;

                Assert.Equal(
                    "DELETE \"c\" FROM \"dbo\".\"t_order\" AS \"o\""
                    + " INNER JOIN \"dbo\".\"t_customer\" AS \"c\" ON \"o\".\"Id\" = \"c\".\"Id\""
                    + " WHERE \"c\".\"name\" = @p0",
                    sql);
            }
        }

        // ─────────── P66：目标表按「类型唯一性」解析 / 按「别名」解析 ───────────

        [Fact]
        public void 目标表按类型唯一性_自连接两张同类型_构建期抛并指向别名入口()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 自连接：From 里有两张 OrderProbe。按类型无从判断改哪一张，
                // 旧行为是"静默取第 0 张"（P58 探针 T1：按类型定位在自连接上必然静默）。
                // P66 把它转成显式报错，并把出路写进文案。
                WaahDBL.NotSupportedException ex =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<OrderProbe, OrderProbe>("o1", "o2")
                            .InnerJoin<OrderProbe, OrderProbe>((o1, o2) => o1.Id == o2.Id)
                            .Update<OrderProbe>()
                            .Set(o1 => o1.Status, "x")
                            .Where<OrderProbe, OrderProbe>((o1, o2) => o2.LotNo == "y")
                            .ToRendered();
                    });

                Assert.Contains("出现了多次", ex.Message);
                Assert.Contains(".Update<OrderProbe>(别名)", ex.Message);
                Assert.DoesNotContain("<b>", ex.Message);
            }
        }

        [Fact]
        public void 目标表按类型唯一性_表未声明_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 0 次：ProductProbe 根本没进 From(…) —— 报错应把实际声明的表名列出来。
                WaahDBL.NotSupportedException ex =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<OrderProbe, CustomerProbe>("o", "c")
                            .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                            .Delete<ProductProbe>()
                            .ToRendered();
                    });

                Assert.Contains("不在 From(…) 声明的表集合里", ex.Message);
                Assert.Contains("OrderProbe", ex.Message);
                Assert.Contains("CustomerProbe", ex.Message);
            }
        }

        [Fact]
        public void 目标表按别名_自连接_可精确指定第二张()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // ★ 自连接唯一可行的定位方式：给别名。这里改的是**第二张**（o2）——
                //   按类型入口永远只能拿到第 0 张（静默），这正是 P66 新增别名入口的理由。
                string sql = db.From<OrderProbe, OrderProbe>("o1", "o2")
                    .InnerJoin<OrderProbe, OrderProbe>((o1, o2) => o1.Id == o2.Id)
                    .Update<OrderProbe>("o2")
                    .Set(o2 => o2.Status, "x")
                    .Where<OrderProbe, OrderProbe>((o1, o2) => o1.LotNo == "y")
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"o2\" SET \"o2\".\"status\" = @p0"
                    + " FROM \"dbo\".\"t_order\" AS \"o1\""
                    + " INNER JOIN \"dbo\".\"t_order\" AS \"o2\" ON \"o1\".\"Id\" = \"o2\".\"Id\""
                    + " WHERE \"o1\".\"lot_no\" = @p1",
                    sql);
            }
        }

        [Fact]
        public void 目标表按别名_单表链_无参入口仍可用()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // P66 丙（修正口径）：From 里按类型唯一时，`.Update<T>()` 无参入口照常可用 ——
                // 别名入口是"额外能力"，不是"必须改写法"。
                string byType = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Update<OrderProbe>()
                    .Set(o => o.Status, "x")
                    .Where<OrderProbe, CustomerProbe>((o, c) => c.Name == "y")
                    .ToRendered().Sql;

                string byAlias = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Update<OrderProbe>("o")
                    .Set(o => o.Status, "x")
                    .Where<OrderProbe, CustomerProbe>((o, c) => c.Name == "y")
                    .ToRendered().Sql;

                Assert.Equal(byType, byAlias);
            }
        }

        [Fact]
        public void 目标别名_null或空串_构建期抛并给出两种写法()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // ⚠️ null 会被编译器静默路由到别名重载（P66 shape_b 探针格 4/5 实测），
                //    运行期必须自己校验，否则会拿 null 去查别名空间、报出一条误导性的"别名不在空间里"。
                foreach (string alias in new[] { null, "" })
                {
                    WaahDBL.NotSupportedException ex =
                        Assert.Throws<WaahDBL.NotSupportedException>(delegate
                        {
                            db.From<OrderProbe, CustomerProbe>("o", "c")
                                .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                                .Update<OrderProbe>(alias)
                                .Set(o => o.Status, "x");
                        });

                    Assert.Contains("不能为 null 或空串", ex.Message);
                    Assert.Contains(".Update<T>()", ex.Message);
                    Assert.Contains(".Update<T>(\"别名\")", ex.Message);
                }
            }
        }

        [Fact]
        public void 目标别名_不在别名空间_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<OrderProbe, CustomerProbe>("o", "c")
                            .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                            .Delete<OrderProbe>("x")
                            .ToRendered();
                    });

                Assert.Contains("不在当前 From 的别名空间里", ex.Message);
                Assert.Contains("[o, c]", ex.Message);
            }
        }

        [Fact]
        public void 目标别名_别名类型与泛型实参不符_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 泛型实参说 OrderProbe、别名给 c（实际是 CustomerProbe）—— 类型给类型、别名给别名，
                // 两者必须指向同一张表。放行的话 SET/语句头会按 OrderProbe 的列名去限定 c 别名 ⇒ 列不存在。
                WaahDBL.NotSupportedException ex =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<OrderProbe, CustomerProbe>("o", "c")
                            .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                            .Update<OrderProbe>("c")
                            .Set(o => o.Status, "x");
                    });

                Assert.Contains("与目标表类型 OrderProbe 不符", ex.Message);
                Assert.Contains("泛型实参按类型给、别名参数按表给", ex.Message);
            }
        }

        [Fact]
        public void Set重复列_抛异常()
        {
            using (WaahDBLContext db = CreateContext())
            {
                var builder = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Update<OrderProbe>()
                    .Set(o => o.Status, "A");

                // 第二次 Set 同一列在调用时即抛（与单表 UpdateBuilder 一致，早失败）。
                Assert.Throws<InvalidOperationException>(delegate
                {
                    builder.Set(o => o.Status, "B");
                });
            }
        }

        [Fact]
        public void 三表Update_第三表未接入_抛异常()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 目标表 o 与 c 用 JOIN 连上，p 声明了却既没 Join、也没跨表关联条件 ——
                // 与 SELECT 侧同规：调了 JOIN 就必须把池里的表全部接入，否则 p 会被静默丢弃
                // （SQL 里根本不会出现这张表，引用它的条件会报 Msg 4104）。
                // 旧断言断的正是那条丢弃型 SQL（表名写作「孤岛放行」），与规则相反。
                var builder = db.From<OrderProbe, CustomerProbe, ProductProbe>("o", "c", "p")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Update<OrderProbe>()
                    .Set(o => o.Status, "Refunded")
                    .Where<OrderProbe, CustomerProbe, ProductProbe>((o, c, p) => p.Code == "x");

                WaahDBL.NotSupportedException ex =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate { builder.ToRendered(); });

                Assert.Contains("被静默丢弃", ex.Message);
            }
        }

        // ─────────── V22 P6：Where 的 arity 1 与 4..8 ───────────
        // 这两个区间此前零覆盖：改造前 DML 的 Where 只有 2/3/4/5 四个手工重载
        // （既写不全 8 表、也没有 arity 1），P3 才补齐到 1..8；D393 再把全族上限扩到 14。

        [Fact]
        public void Where单表arity_只声明一张表()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // arity 1：谓词只引用一张表。表池仍是 2 张（Join 已全接入），
                // 这里验证"每次至少显式指派 1 个 T"的下界确实可用。
                string sql = db.From<OrderProbe, CustomerProbe>("o", "c")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .Update<OrderProbe>()
                    .Set(o => o.Status, "Refunded")
                    .Where<OrderProbe>(o => o.Status == "x")
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"o\" SET \"o\".\"status\" = @p0"
                    + " FROM \"dbo\".\"t_order\" AS \"o\""
                    + " INNER JOIN \"dbo\".\"t_customer\" AS \"c\" ON \"o\".\"Id\" = \"c\".\"Id\""
                    + " WHERE \"o\".\"status\" = @p1",
                    sql);
            }
        }

        [Fact]
        public void Where四表arity_渲染正确()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, CustomerProbe, ProductProbe, MaterialProbe>("o", "c", "p", "m")
                    .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                    .InnerJoin<OrderProbe, ProductProbe>((o, p) => o.Id == p.Id)
                    .InnerJoin<OrderProbe, MaterialProbe>((o, m) => o.Id == m.Id)
                    .Update<OrderProbe>()
                    .Set(o => o.Status, "Refunded")
                    .Where<OrderProbe, CustomerProbe, ProductProbe, MaterialProbe>(
                        (o, c, p, m) => m.Name == "y")
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"o\" SET \"o\".\"status\" = @p0"
                    + " FROM \"dbo\".\"t_order\" AS \"o\""
                    + " INNER JOIN \"dbo\".\"t_customer\" AS \"c\" ON \"o\".\"Id\" = \"c\".\"Id\""
                    + " INNER JOIN \"dbo\".\"t_product\" AS \"p\" ON \"o\".\"Id\" = \"p\".\"Id\""
                    + " INNER JOIN \"dbo\".\"t_material\" AS \"m\" ON \"o\".\"Id\" = \"m\".\"Id\""
                    + " WHERE \"m\".\"name\" = @p1",
                    sql);
            }
        }

        [Fact]
        public void Where八表arity_8表档位可编译且渲染()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // arity = 8（历史上限档位；D393 起上限为 14，十四表另见下方用例）：
                // 验证签名位真的存在（8 个泛型实参 + 8 个形参），而不是只有 2..5。
                // 走 JOIN 形态：8 张表全部接入（逗号形态另见「省略Join_关联落在Where_合法」）。
                // ★ P66：8 张全是 OrderProbe ⇒ 按类型不唯一，无参 `.Update<T>()` 已改为构建期抛
                //   （见「目标表按类型唯一性_自连接两张同类型_构建期抛并指向别名入口」）。
                //   这里改走别名入口 `.Update<T>(别名)` —— 顺带把 arity=8 的**别名重载**签到位也钉住了。
                //   目标取链根 o1 ⇒ 渲染结果与改造前逐字相同（零漂移）。
                string sql = db.From<OrderProbe, OrderProbe, OrderProbe, OrderProbe,
                        OrderProbe, OrderProbe, OrderProbe, OrderProbe>(
                        "o1", "o2", "o3", "o4", "o5", "o6", "o7", "o8")
                    .InnerJoin<OrderProbe, OrderProbe>((o1, o2) => o1.Id == o2.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((o1, o3) => o1.Id == o3.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((o1, o4) => o1.Id == o4.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((o1, o5) => o1.Id == o5.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((o1, o6) => o1.Id == o6.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((o1, o7) => o1.Id == o7.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((o1, o8) => o1.Id == o8.Id)
                    .Update<OrderProbe>("o1")
                    .Set(o1 => o1.Status, "Refunded")
                    .Where<OrderProbe, OrderProbe, OrderProbe, OrderProbe,
                        OrderProbe, OrderProbe, OrderProbe, OrderProbe>(
                        (o1, o2, o3, o4, o5, o6, o7, o8) => o8.LotNo == "x")
                    .ToRendered().Sql;

                Assert.Equal(
                    "UPDATE \"o1\" SET \"o1\".\"status\" = @p0"
                    + " FROM \"dbo\".\"t_order\" AS \"o1\""
                    + " INNER JOIN \"dbo\".\"t_order\" AS \"o2\" ON \"o1\".\"Id\" = \"o2\".\"Id\""
                    + " INNER JOIN \"dbo\".\"t_order\" AS \"o3\" ON \"o1\".\"Id\" = \"o3\".\"Id\""
                    + " INNER JOIN \"dbo\".\"t_order\" AS \"o4\" ON \"o1\".\"Id\" = \"o4\".\"Id\""
                    + " INNER JOIN \"dbo\".\"t_order\" AS \"o5\" ON \"o1\".\"Id\" = \"o5\".\"Id\""
                    + " INNER JOIN \"dbo\".\"t_order\" AS \"o6\" ON \"o1\".\"Id\" = \"o6\".\"Id\""
                    + " INNER JOIN \"dbo\".\"t_order\" AS \"o7\" ON \"o1\".\"Id\" = \"o7\".\"Id\""
                    + " INNER JOIN \"dbo\".\"t_order\" AS \"o8\" ON \"o1\".\"Id\" = \"o8\".\"Id\""
                    + " WHERE \"o8\".\"lot_no\" = @p1",
                    sql);
            }
        }

        [Fact]
        public void Where泛型与参数名不一致_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 泛型第 3 位说 ProductProbe，形参 m 解析出的却是 MaterialProbe —— DML 侧同样走 V-A。
                // （改造前这三个算子连泛型实参都不看，写错只会静默指向另一张表的列。）
                WaahDBL.NotSupportedException ex =
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<OrderProbe, CustomerProbe, ProductProbe, MaterialProbe>("o", "c", "p", "m")
                            .InnerJoin<OrderProbe, CustomerProbe>((o, c) => o.Id == c.Id)
                            .InnerJoin<OrderProbe, ProductProbe>((o, p) => o.Id == p.Id)
                            .InnerJoin<OrderProbe, MaterialProbe>((o, m) => o.Id == m.Id)
                            .Update<OrderProbe>()
                            .Set(o => o.Status, "Refunded")
                            // 形参名 m 解析出 MaterialProbe（第 4 张表），泛型第 3 位却是 ProductProbe。
                            // 形参的静态类型由泛型推断为 ProductProbe，故体内只能用 Code —— 编译能过，
                            // 但构建期 V-A 会按"名字 → 别名 → 表位"核对类型，当场否决。
                            .Where<OrderProbe, CustomerProbe, ProductProbe>(
                                (o, c, m) => m.Code == "y")
                            .ToRendered();
                    });

                Assert.Contains("泛型实参写的是 ProductProbe", ex.Message);
            }
        }

        [Fact]
        public void 十四表arity_From联表投影可编译且渲染()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe,
                        OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe>(
                        "t1", "t2", "t3", "t4", "t5", "t6", "t7", "t8", "t9", "t10", "t11", "t12", "t13", "t14")
                    .InnerJoin<OrderProbe, OrderProbe>((t1, t2) => t1.Id == t2.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((t1, t3) => t1.Id == t3.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((t1, t4) => t1.Id == t4.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((t1, t5) => t1.Id == t5.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((t1, t6) => t1.Id == t6.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((t1, t7) => t1.Id == t7.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((t1, t8) => t1.Id == t8.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((t1, t9) => t1.Id == t9.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((t1, t10) => t1.Id == t10.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((t1, t11) => t1.Id == t11.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((t1, t12) => t1.Id == t12.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((t1, t13) => t1.Id == t13.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((t1, t14) => t1.Id == t14.Id)
                    .Where<OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe,
                        OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe>(
                        (t1, t2, t3, t4, t5, t6, t7, t8, t9, t10, t11, t12, t13, t14) => t14.LotNo == "x")
                    .Select((t1, t2, t3, t4, t5, t6, t7, t8, t9, t10, t11, t12, t13, t14) => t14.LotNo)
                    .ToRendered().Sql;

                string expected = "SELECT \"t14\".\"lot_no\" FROM \"dbo\".\"t_order\" AS \"t1\"";
                for (int i = 2; i <= 14; i++)
                {
                    expected += " INNER JOIN \"dbo\".\"t_order\" AS \"t" + i + "\" ON \"t1\".\"Id\" = \"t" + i + "\".\"Id\"";
                }

                expected += " WHERE \"t14\".\"lot_no\" = @p0";
                Assert.Equal(expected, sql);
            }
        }

        [Fact]
        public void 十四表arity_多表Update与Delete条件可编译()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string updateSql = db.From<OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe,
                        OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe>(
                        "u1", "u2", "u3", "u4", "u5", "u6", "u7", "u8", "u9", "u10", "u11", "u12", "u13", "u14")
                    .Update<OrderProbe>("u1")
                    .Set<string, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe,
                        OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe>(
                        u1 => u1.LotNo,
                        (u1, u2, u3, u4, u5, u6, u7, u8, u9, u10, u11, u12, u13, u14) => u14.LotNo)
                    .Where<OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe,
                        OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe>(
                        (u1, u2, u3, u4, u5, u6, u7, u8, u9, u10, u11, u12, u13, u14) => u1.Id == u14.Id && u14.LotNo == "x")
                    .ToRendered().Sql;

                Assert.Contains("\"u14\".\"lot_no\"", updateSql);

                string deleteSql = db.From<OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe,
                        OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe>(
                        "d1", "d2", "d3", "d4", "d5", "d6", "d7", "d8", "d9", "d10", "d11", "d12", "d13", "d14")
                    .Delete<OrderProbe>("d1")
                    .Where<OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe,
                        OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe>(
                        (d1, d2, d3, d4, d5, d6, d7, d8, d9, d10, d11, d12, d13, d14) => d1.Id == d14.Id && d14.LotNo == "x")
                    .ToRendered().Sql;

                Assert.Contains("WHERE \"d1\".\"Id\" = \"d14\".\"Id\" AND \"d14\".\"lot_no\" = @p0", deleteSql);
            }
        }

        [Fact]
        public void 十四表arity_分组聚合投影可渲染()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe,
                        OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe>(
                        "g1", "g2", "g3", "g4", "g5", "g6", "g7", "g8", "g9", "g10", "g11", "g12", "g13", "g14")
                    .InnerJoin<OrderProbe, OrderProbe>((g1, g2) => g1.Id == g2.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((g1, g3) => g1.Id == g3.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((g1, g4) => g1.Id == g4.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((g1, g5) => g1.Id == g5.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((g1, g6) => g1.Id == g6.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((g1, g7) => g1.Id == g7.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((g1, g8) => g1.Id == g8.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((g1, g9) => g1.Id == g9.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((g1, g10) => g1.Id == g10.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((g1, g11) => g1.Id == g11.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((g1, g12) => g1.Id == g12.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((g1, g13) => g1.Id == g13.Id)
                    .InnerJoin<OrderProbe, OrderProbe>((g1, g14) => g1.Id == g14.Id)
                    .GroupBy((g1, g2, g3, g4, g5, g6, g7, g8, g9, g10, g11, g12, g13, g14) =>
                        new object[] { g14.LotNo })
                    .Select((g1, g2, g3, g4, g5, g6, g7, g8, g9, g10, g11, g12, g13, g14) =>
                        new { g14.LotNo, Cnt = Sql.Count() })
                    .ToRendered().Sql;

                Assert.Contains("SELECT \"g14\".\"lot_no\"", sql);
                Assert.Contains("GROUP BY \"g14\".\"lot_no\"", sql);
                Assert.Contains("COUNT(*)", sql);
            }
        }

        [Fact]
        public void 十四表arity_表位From重载可渲染()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe,
                        OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe>(
                        TableSlot.Physical("p1"), TableSlot.Physical("p2"), TableSlot.Physical("p3"), TableSlot.Physical("p4"),
                        TableSlot.Physical("p5"), TableSlot.Physical("p6"), TableSlot.Physical("p7"), TableSlot.Physical("p8"),
                        TableSlot.Physical("p9"), TableSlot.Physical("p10"), TableSlot.Physical("p11"), TableSlot.Physical("p12"),
                        TableSlot.Physical("p13"), TableSlot.Physical("p14"))
                    .Where((p1, p2, p3, p4, p5, p6, p7, p8, p9, p10, p11, p12, p13, p14) => p1.Id == p14.Id)
                    .Select((p1, p2, p3, p4, p5, p6, p7, p8, p9, p10, p11, p12, p13, p14) => p14.LotNo)
                    .ToRendered().Sql;

                Assert.Contains("SELECT \"p14\".\"lot_no\"", sql);
                Assert.Contains("\"dbo\".\"t_order\" AS \"p14\"", sql);
            }
        }

        [Fact]
        public void 十四元Ctes_重载可编译()
        {
            using (WaahDBLContext db = CreateContext())
            {
                var ctes = db.Ctes<OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe,
                    OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe, OrderProbe>(
                    "c1", "c2", "c3", "c4", "c5", "c6", "c7", "c8", "c9", "c10", "c11", "c12", "c13", "c14");

                Assert.NotNull(ctes);
                Assert.Equal("c1", ctes["c1", "x"].CteName);
                Assert.Equal("c14", ctes["c14", "x"].CteName);
            }
        }
    }
}
