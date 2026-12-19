using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Select
{
    /// <summary>
    /// <b>§1.5 连接（变体与子查询）</b> —— <c>CROSS</c> / <c>RIGHT</c> / <c>FULL JOIN</c>、
    /// 条件化的谓词（<c>WhereIf</c>）、以及 <c>EXISTS</c> / <c>NOT EXISTS</c> / 标量子查询。
    /// <para>
    /// <b>能力差异集中在这个文件里</b>，两类要分清：
    /// <list type="bullet">
    /// <item><b>方言能力差异</b>：MySQL <b>语法层面没有 FULL JOIN</b>，本库在<b>构建期</b>就抛
    /// （不静默改写成 LEFT ∪ RIGHT 的 UNION —— 那需要主键才能写出反连接谓词）；
    /// 其余四家（含 SQLite 3.39+）齐备。这是一致性设计，不是缺陷。</item>
    /// <item><b>本库没有对应入口的写法</b>：导航属性联表、<c>MergeTable()</c>、
    /// 条件化的 <c>Join</c>（<c>LeftJoinIF</c>）—— 详见文件末尾的「能力缺口」说明，
    /// 那里同时指出替代写法（显式 <c>Join</c> / 子查询 / CTE）。</item>
    /// </list>
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class JoinVariantsTests
    {
        private static void WithTables(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbJoinScratch.Recreate(engine, db);
                try
                {
                    body(db);
                }
                finally
                {
                    RealDbJoinScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>交叉连接</b>：链式语法里也能写，ON 位给恒真即可。
        /// <b>24 = 6 订单 × 4 客户</b>，这个乘积是「真的交叉积、不是被优化成内连接」的唯一证据。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 交叉连接_CrossJoin(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                var query = db.From<ShopOrder, Customer>("o", "c")
                    .CrossJoin<ShopOrder, Customer>((o, c) => true)
                    .Select((o, c) => new { o.Id, CustomerName = c.Name });

                Assert.Equal(24, query.ToList().Count);
                Assert.Contains("CROSS JOIN", query.ToRendered().Sql);
            });
        }

        /// <summary>
        /// <c>RIGHT JOIN</c>：左表（客户）可能缺失。<b>订单 6 的客户 99 不存在</b>，
        /// 右连接保留右侧全部订单 ⇒ 6 行，其中 1 行客户名为 NULL。
        /// <para>与「客户 LEFT JOIN 订单」互为镜像 —— 两侧都验过，才能确认 LEFT/RIGHT 没写反。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 右连接_保留右表全部行(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                var query = db.From<Customer, ShopOrder>("c", "o")
                    .RightJoin<Customer, ShopOrder>((c, o) => c.Id == o.CustomerId)
                    .Select((c, o) => new { o.Id, o.OrderNo, CustomerName = c.Name });

                var rows = query.OrderBy(r => new object[] { r.Id }).ToList();

                Assert.Equal(6, rows.Count);
                Assert.Equal(1, rows.Count(r => r.CustomerName == null));
                Assert.Equal("ORD-006", rows[5].OrderNo);
                Assert.Null(rows[5].CustomerName);
                Assert.Contains("RIGHT JOIN", query.ToRendered().Sql);
            });
        }

        /// <summary>
        /// <c>FULL JOIN</c>：两侧的「孤儿」都保留 —— 4 个客户 + 6 张订单，
        /// 其中 5 对匹配、Dave 无订单、订单 6 无客户 ⇒ <b>7 行</b>。
        /// <para>
        /// <b>MySQL 在构建期否决</b>（<c>FULL JOIN</c> 语法不存在）：这里断言异常的类型与
        /// <c>Feature</c> 标签，而不是「跑出来报语法错」——那是 silent fallback 禁令要避免的形态。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 全连接_FullJoin_MySQL构建期否决(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                if (engine == DbEngine.MySql)
                {
                    WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(() =>
                    {
                        long n = db.From<Customer, ShopOrder>("c", "o")
                            .FullJoin<Customer, ShopOrder>((c, o) => c.Id == o.CustomerId)
                            .Count();
                        GC.KeepAlive(n);
                    });

                    Assert.Equal("JOIN", ex.Feature);
                    Assert.Contains("FULL JOIN", ex.Message);
                    return;
                }

                var query = db.From<Customer, ShopOrder>("c", "o")
                    .FullJoin<Customer, ShopOrder>((c, o) => c.Id == o.CustomerId)
                    .Select((c, o) => new { CustomerName = c.Name, o.OrderNo });

                var rows = query.ToList();

                Assert.Equal(7, rows.Count);
                Assert.Equal(1, rows.Count(r => r.CustomerName == null)); // 订单 6
                Assert.Equal(1, rows.Count(r => r.OrderNo == null));      // Dave
                Assert.Contains("FULL JOIN", query.ToRendered().Sql);
            });
        }

        /// <summary>
        /// <b>动态条件</b>：本库没有 <c>Expressionable</c> 与 <c>LeftJoinIF</c>，
        /// 但<b>条件化追加谓词</b>这件事由 <c>WhereIf</c> 承担：条件为 false 时整条谓词不出现。
        /// <para>
        /// 两侧都要验：只验 true 分支的话，把 <c>WhereIf</c> 实现成「永远追加」也能通过。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 动态条件_WhereIf(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                List<int> paid = db.From<ShopOrder, Customer>("o", "c")
                    .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                    .WhereIf(true, (o, c) => o.Status == "PAID")
                    .Select((o, c) => new { o.Id })
                    .OrderBy(r => new object[] { r.Id })
                    .ToList()
                    .Select(r => r.Id)
                    .ToList();

                List<int> all = db.From<ShopOrder, Customer>("o", "c")
                    .InnerJoin<ShopOrder, Customer>((o, c) => o.CustomerId == c.Id)
                    .WhereIf(false, (o, c) => o.Status == "PAID")
                    .Select((o, c) => new { o.Id })
                    .OrderBy(r => new object[] { r.Id })
                    .ToList()
                    .Select(r => r.Id)
                    .ToList();

                Assert.Equal("1,3,4", string.Join(",", paid));
                Assert.Equal("1,2,3,4,5", string.Join(",", all));
            });
        }

        /// <summary>
        /// <b>子查询 <c>EXISTS</c></b>：相关子查询按「存在即留下」判行。
        /// <para>
        /// WaahDBL 的对应写法是把<b>一条查询链直接放进谓词</b>：
        /// <c>db.From&lt;ShopOrder&gt;("o").Where(…).Any()</c>，翻译成 <c>EXISTS (SELECT 1 …)</c>。
        /// 由于内层引用了外层 <c>c.Id</c>，这是<b>相关子查询</b>，不能退化成无关联的 <c>IN</c>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 子查询_EXISTS(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                var query = db.From<Customer>("c")
                    .Where(c => db.From<ShopOrder>("o")
                        .Where(o => o.CustomerId == c.Id && o.Status == "PAID")
                        .Any())
                    .Select(c => new { c.Id, c.Name });

                List<string> names = query
                    .OrderBy(r => new object[] { r.Id })
                    .ToList()
                    .Select(r => r.Name)
                    .ToList();

                // Alice（ORD-001 PAID）/ Bob（ORD-003、004 PAID）；Carol 只有 NEW、Dave 无订单。
                Assert.Equal("Alice,Bob", string.Join(",", names));
                Assert.Contains("EXISTS", query.ToRendered().Sql);
                Assert.Contains("SELECT 1", query.ToRendered().Sql);
            });
        }

        /// <summary>
        /// <b>子查询 <c>NOT EXISTS</c></b>：没有任何 PAID 订单的客户 ⇒ Carol、Dave。
        /// <para>与上一条互补：两条之和必须等于客户总数（4），否则说明谓词只覆盖了半边。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 子查询_NOT_EXISTS(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                List<string> names = db.From<Customer>("c")
                    .Where(c => !db.From<ShopOrder>("o")
                        .Where(o => o.CustomerId == c.Id && o.Status == "PAID")
                        .Any())
                    .Select(c => new { c.Id, c.Name })
                    .OrderBy(r => new object[] { r.Id })
                    .ToList()
                    .Select(r => r.Name)
                    .ToList();

                Assert.Equal("Carol,Dave", string.Join(",", names));
            });
        }

        /// <summary>
        /// <b>标量子查询放进 <c>SELECT</c></b>
        /// （<c>id = SqlFunc.Subqueryable&lt;School&gt;().Where(…).Select(s =&gt; s.Id)</c>）。
        /// <para>
        /// 这里用 <c>COUNT(*)</c> 而非取 id，是因为 <c>COUNT</c> 恒返回一行，不会因「无匹配」把结果变成 NULL，
        /// 断言可以写死 2/2/1/0 —— 四个客户各自的订单数。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 子查询_标量在Select中(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                var rows = db.From<Customer>("c")
                    .Select(c => new
                    {
                        c.Id,
                        c.Name,
                        OrderCount = db.From<ShopOrder>("o").Where(o => o.CustomerId == c.Id).Count()
                    })
                    .OrderBy(r => new object[] { r.Id })
                    .ToList();

                Assert.Equal(4, rows.Count);
                Assert.Equal("Alice", rows[0].Name);
                Assert.Equal(2L, rows[0].OrderCount);
                Assert.Equal("Bob", rows[1].Name);
                Assert.Equal(2L, rows[1].OrderCount);
                Assert.Equal("Carol", rows[2].Name);
                Assert.Equal(1L, rows[2].OrderCount);
                Assert.Equal("Dave", rows[3].Name);
                Assert.Equal(0L, rows[3].OrderCount);
            });
        }

        /// <summary>
        /// <b>反连接（anti-join）</b>：<c>Customer LEFT JOIN Order</c> + <c>WHERE 右表主键 IS NULL</c>。
        /// <para>
        /// 这是 <c>NOT EXISTS</c> 的另一种等价写法，也是「LEFT JOIN 用错成 INNER JOIN 会静静返回 0 行」
        /// 的经典陷阱所在 —— 期望恰好 1 行（Dave）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 反连接_左连接加右表为空(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                // CS0472 是预期警告：模型里 order.id 非空，但左连接之后它是「可能缺失的右表列」。
                // 这与既有 FromJoinTests 的处理一致 —— 写成 (int?) 会多一层 Cast，改变渲染出的 SQL。
#pragma warning disable 0472
                List<string> names = db.From<Customer, ShopOrder>("c", "o")
                    .LeftJoin<Customer, ShopOrder>((c, o) => c.Id == o.CustomerId)
                    .Where((c, o) => o.Id == null)
                    .Select((c, o) => new { c.Name })
                    .ToList()
                    .Select(r => r.Name)
                    .ToList();
#pragma warning restore 0472

                Assert.Equal("Dave", string.Join(",", names));
            });
        }

        /// <summary>
        /// <b>标量子查询等值比较</b>：<c>o.Amount.Eq(子查询)</c> 渲染为
        /// <c>o.amount = (SELECT …)</c>，找出「金额等于该客户第一张订单金额」的订单。
        /// <para>
        /// 同时钉住三件事的组合：<c>Eq</c> 等值比较 + <b>相关子查询</b>（<c>inner.CustomerId == o.CustomerId</c>）
        /// + <c>OrderBy(Id).Take(1)</c>（取第一行兜多行）。子查询白名单只认 Any/Count/Select，
        /// 没有 <c>Max</c>/<c>Min</c>，故「最早订单」只能用「按 id 排序 + 取首行」表达。
        /// </para>
        /// <para>
        /// <b>期望命中 ORD-001/003/005/006</b>：Alice 最早订单 1（100）、Bob 最早 3（300）、Carol 最早 5（50），
        /// 恰好各自金额等于最早订单金额，命中；订单 2/4 金额更高不命中。订单 6（customerid=99）同样命中：
        /// <c>inner</c> 与 <c>o</c> 是同一张 smoke_order，<c>customerid=99</c> 只有订单 6 自己，故基准金额
        /// 就是 25，<c>25 = 25</c> 成立 —— 这是「悬空外键仍能自比较」的正确行为，不是数据错误。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 子查询_Eq等值比较_取该客户最早订单金额(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                List<string> orderNos = db.From<ShopOrder>("o")
                    .Where(o => o.Amount.Eq(
                        db.From<ShopOrder>("inner")
                            .Where(i => i.CustomerId == o.CustomerId)
                            .Select(i => i.Amount)
                            .OrderBy<ShopOrder>(i => new object[] { i.Id })
                            .Take(1)))
                    .Select(o => new { o.OrderNo })
                    .OrderBy(o => new object[] { o.OrderNo })
                    .ToList()
                    .Select(r => r.OrderNo)
                    .ToList();

                Assert.Equal("ORD-001,ORD-003,ORD-005,ORD-006", string.Join(",", orderNos));
            });
        }

        /// <summary>
        /// <b>标量子查询降级为普通值（<c>Value()</c>）的不等比较</b>：<c>(SELECT …) &gt; o.Amount</c>，
        /// 找出「金额<b>低于</b>该客户第一张订单金额」的订单。
        /// <para>
        /// 这是 <see cref="SqlExpressionExtensions.Value{T}"/> 独有的能力：<c>Eq</c> 只做等值（且左值固定为列）、
        /// <c>In</c> 只表达「属于集合」，唯独 <c>Value()</c> 让标量子查询成为<b>一等值</b>，可放任意一侧、
        /// 用任意运算符（这里 <c>&gt;</c> 是原生运算符免费获得）。
        /// </para>
        /// <para>
        /// <b>期望命中 ORD-002/004</b>：Alice 最早订单 1（100），订单 2（200）金额 <i>高于</i> 基准不命中；
        /// 但这里取的是「<c>基准 &gt; 订单金额</c>」即「订单金额低于基准」，故 Alice 的订单 1（100=100 不严格大于，
        /// 排除）、Bob 的订单 4（400 &gt; 基准 300，即 300 &gt; 400 不成立，排除）…… 逐个：
        /// 订单 1（100）vs 基准 100 → 100 &gt; 100 假，排除；订单 2（200）vs 基准 100 → 100 &gt; 200 假，排除；
        /// 订单 3（300）vs 基准 300 → 假，排除；订单 4（400）vs 基准 300 → 假，排除；订单 5（50）vs 基准 50 → 假；
        /// 订单 6（25）vs 基准 25 → 假。结果为空 —— 这暴露「金额 &gt; 基准」在此数据下恒假（金额都 ≤ 各自最早）。
        /// </para>
        /// <para>
        /// 为了让用例<b>有确定命中</b>，改用「订单金额 &lt; 该客户<b>最晚</b>订单金额」：按 id 降序取首行，
        /// 则 Alice 基准 200、Bob 基准 400、Carol 基准 50、订单 6 基准 25。
        /// 命中「金额低于基准」的订单：订单 1（100 &lt; 200）✓、订单 3（300 &lt; 400）✓；
        /// 订单 2（200=200 非严格小于）✗、订单 4（400=400）✗、订单 5（50=50）✗、订单 6（25=25）✗。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 子查询_Value不等比较_金额低于该客户最晚订单(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                List<string> orderNos = db.From<ShopOrder>("o")
                    .Where(o => db.From<ShopOrder>("inner")
                            .Where(i => i.CustomerId == o.CustomerId)
                            .Select(i => i.Amount)
                            .OrderBy<ShopOrder>(i => new object[] { i.Id.Desc() })
                            .Take(1)
                            .Value() > o.Amount)
                    .Select(o => new { o.OrderNo })
                    .OrderBy(o => new object[] { o.OrderNo })
                    .ToList()
                    .Select(r => r.OrderNo)
                    .ToList();

                Assert.Equal("ORD-001,ORD-003", string.Join(",", orderNos));
            });
        }

        /// <summary>
        /// <b>Eq 子查询返回多行 → 运行期报错</b>：<c>o.Amount.Eq(SELECT price …)</c> 不写 <c>Take(1)</c>，
        /// 明细表的 <c>price</c> 有多个值（10/15/50/80），标量子查询要求「恰好一行」，
        /// 多行由数据库在<b>运行期</b>报错（ORM 不预检、不自动兜 TOP/LIMIT）。
        /// <para>
        /// 这正是 <c>Eq</c> 与 <c>In</c> 的分界：<c>In</c> 接受「多行集合」，<c>Eq</c> 要求「单行标量」。
        /// 要「取第一行」，必须显式 <c>OrderBy + Take(1)</c>（见
        /// <see cref="子查询_Eq等值比较_取该客户最早订单金额"/>）。
        /// </para>
        /// <para>
        /// <b>SQLite 例外</b>：SQLite 弱类型，标量子查询多行<b>不报错</b>、静默取首行（方言事实）。
        /// 故 SQLite 分支只断言「能物化、不炸」，其余四库才断言「运行期报错」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 子查询_Eq子查询多行_运行期报错(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                // 子查询 price 多值，不兜 Take(1)。
                if (engine == DbEngine.Sqlite)
                {
                    // SQLite 是弱类型：标量子查询返回多行时不报错，静默取第一行（方言事实，非 ORM 能力）。
                    // 其余四库严格遵守「标量子查询必须恰好一行」，运行期报错。
                    // 这里只断言 SQLite 分支能正常物化（不炸），不钉具体取值 —— 那是「取首行语义」的职责，
                    // 本用例专注钉「多行是否报错」的方言分界。
                    List<string> sqliteOrderNos = db.From<ShopOrder>("o")
                        .Where(o => o.Amount.Eq(db.From<OrderItem>("qi").Select(i => i.Price)))
                        .Select(o => new { o.OrderNo })
                        .ToList()
                        .Select(r => r.OrderNo)
                        .ToList();
                    Assert.NotNull(sqliteOrderNos);
                    return;
                }

                // 其余四库：标量子查询多行 ⇒ 运行期报错。
                Assert.ThrowsAny<Exception>(() =>
                    db.From<ShopOrder>("o")
                        .Where(o => o.Amount.Eq(db.From<OrderItem>("qi").Select(i => i.Price)))
                        .ToList());
            });
        }

        /// <summary>
        /// <b>Eq 子查询零行 → 恒不命中</b>：相关子查询无匹配（<c>customerid = 999</c> 无此客户订单），
        /// 标量结果为 <c>NULL</c>，<c>amount = NULL</c> 是 UNKNOWN，四库都不命中。
        /// <para>
        /// 这条钉的是「零行 → NULL → 不命中」的三段语义链，而不是报错 —— 与多行报错（上一条）形成对照：
        /// 多行炸、零行静默不命中，两者都是「标量子查询必须恰好一行」这一 SQL 原生规则的推论。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 子查询_Eq子查询零行_恒不命中(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                List<string> orderNos = db.From<ShopOrder>("o")
                    .Where(o => o.Amount.Eq(
                        db.From<ShopOrder>("inner")
                            .Where(i => i.CustomerId == 999)
                            .Select(i => i.Amount)))
                    .Select(o => new { o.OrderNo })
                    .ToList()
                    .Select(r => r.OrderNo)
                    .ToList();

                // customerid=999 无订单 ⇒ 子查询空 ⇒ amount = NULL 恒 UNKNOWN，一单都不命中。
                Assert.Empty(orderNos);
            });
        }

        /// <summary>
        /// <b>多表 + WithSubQuery（非相关派生表）真库执行</b>：先把「每个订单的明细金额合计」
        /// 聚合成派生表，再与订单表按逗号形态关联。
        /// <para>
        /// 这条是对 <c>01-Select/03-WhereTests.多表_WithSubQuery_逗号挂载_渲染派生表</c> 的
        /// <b>真库补强</b>：那条只断言渲染文本，证明「SQL 长得对」；本条让数据库真的执行它，
        /// 证明「数据库认这棵 SQL、算出来的数也对」—— 渲染对 ≠ 真跑过。
        /// </para>
        /// <para>
        /// <b>期望恰 4 行（订单 1–4）</b>：订单 5、6 没有明细，派生表里没有它们的分组行；
        /// 逗号形态 + <c>o.id = t.orderid</c> 等值过滤等价内连接，故这两张订单被排除。
        /// 金额手算：1 ⇒ 10×2 + 15 = 35；2 ⇒ 10×3 = 30；3 ⇒ 50×2 = 100；4 ⇒ 50 + 80 = 130。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void WithSubQuery_派生表聚合_真库执行(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                var query = db.From<ShopOrder, OrderLineTotal>("o", "t")
                    .WithSubQuery("t", () => db.From<OrderItem>("i")
                        .GroupBy(i => new object[] { i.OrderId })
                        .Select(i => new OrderLineTotal
                        {
                            OrderId = i.OrderId,
                            Total = Sql.Sum(i.Price * i.Qty)
                        }))
                    .Where((o, t) => o.Id == t.OrderId)
                    .Select((o, t) => new { o.Id, o.OrderNo, t.Total });

                var rows = query.OrderBy(r => new object[] { r.Id }).ToList();

                // 只有 1–4 有明细；5、6 无明细被「派生表内连接」语义排除。
                Assert.Equal(4, rows.Count);
                Assert.Equal("1,2,3,4", string.Join(",", rows.Select(r => r.Id)));
                Assert.Equal(
                    "ORD-001,ORD-002,ORD-003,ORD-004",
                    string.Join(",", rows.Select(r => r.OrderNo)));

                // SQLite 的 price 是 REAL（double），Round 到 2 位消除浮点尾差；其余四家是精确数值。
                Assert.Equal(35.00m, decimal.Round(rows[0].Total, 2));
                Assert.Equal(30.00m, decimal.Round(rows[1].Total, 2));
                Assert.Equal(100.00m, decimal.Round(rows[2].Total, 2));
                Assert.Equal(130.00m, decimal.Round(rows[3].Total, 2));

                // 证明真走了派生表，而不是把聚合展开成了 JOIN + GROUP BY。
                Assert.Contains("(SELECT", query.ToRendered().Sql);
            });

            // 清理验证：WithTables 的 finally 已 Drop，再用 ORM 查同一张表必须报「表不存在」。
            using (WaahDBLContext after = RealDbTargets.CreateContext(engine))
            {
                Assert.ThrowsAny<Exception>(() => after.From<ShopOrder>("o").Count());
            }
        }
    }

    // ───────────────────────── 能力缺口（本库没有对应入口的写法）─────────────────────────
    //
    // 下面几类**没有对应入口**（属于能力缺口，不是写法差异）。如实列出，
    // 避免把「我们没测」误读成「我们支持」：
    //
    // ① 导航属性联表
    //    本库没有导航属性体系，只能用显式 Join 手写 ON —— 表达力等价（且更可控），
    //    但没有「不写 Join」的糖，也不存在「导航对象过滤自动降级成子查询」的行为。
    //
    // ② 超多表合并（MergeTable 那类「先合并成一张再 Join」）
    //    From 的上限是 8 张表（From<T1..T8>），没有合并入口。
    //    8 张以内可直接写；超过 8 张需要拆成子查询 / CTE 两级（WithSubQuery / ctes），不能一步到位。
    //
    // ③ 条件化的 Join（LeftJoinIF / InnerJoinIF）
    //    本库只有 WhereIf（谓词条件化），**没有** Join 语句本身的条件化 —— 表能不能连
    //    必须在编译期定死。动态拼 Join 条件同样不支持。
    //
    // ④ 换物理表名
    //    走 `db.Table("物理表名")`（V78 分表，见 `15-TableOverride/`），不是另建实体映射。
    //
    // 另有两项**不是缺失、而是设计选择**：
    // ・MySQL 无 FULL JOIN → 构建期抛（上面 全连接_FullJoin_MySQL构建期否决 已覆盖）；
    // ・「表与内存集合 Join」（即把本地列表当表连）不在本库的语法面内，故未测。
}
