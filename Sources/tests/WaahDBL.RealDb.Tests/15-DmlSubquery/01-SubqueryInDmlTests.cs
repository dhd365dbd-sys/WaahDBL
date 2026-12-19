using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.DmlSubquery
{
    /// <summary>
    /// <b>DML 里嵌查询</b>的真库用例（五维评分里的 D5 维度）。
    /// <para>
    /// 之前 DML 用例只覆盖「值 + WHERE 常量」形态，子查询一侧全靠 SELECT 侧用例背书 ——
    /// 但 <c>UPDATE … SET c = (SELECT …)</c> 走的是<b>值位</b>、<c>WHERE EXISTS (…)</c> 走的是
    /// <b>谓词位</b>，翻译器对两者用不同的入口（<c>Translate</c> vs <c>TranslatePredicate</c>），
    /// 所以「SELECT 侧能跑」推不出「DML 侧能跑」。本文件把两侧都钉住。
    /// </para>
    /// <para>
    /// <b>实测结论（本文件就是证据）</b>：
    /// <list type="number">
    /// <item><b>DML 的相关子查询可用</b>（<c>EXISTS</c> / <c>NOT EXISTS</c>），但<b>目标表必须显式给别名</b>
    /// （<c>db.Delete&lt;T&gt;(db["o"])</c>）—— 否则子查询里引用外层列会渲染成 <c>o.id</c>，
    /// 而外层 <c>DELETE FROM t</c> 根本没有 <c>o</c>，四个库分别报
    /// 「multi-part identifier could not be bound」/「Unknown column」/「42P01」/「ORA-00904」。
    /// 这是<b>静默渲染出错误 SQL</b>，不是构建期否决 —— 已在下方用例注释里标明。</item>
    /// <item><b>标量子查询只支持三种终态</b>：<c>Any</c>（→ EXISTS）、<c>Count</c>（→ <c>SELECT COUNT(*)</c>）、
    /// <c>Select</c>（→ 投影子查询）。<c>Sum</c> / <c>Average</c> / <c>Max</c> / <c>Min</c> 一律在
    /// <b>构建期</b>抛 <see cref="WaahDBL.NotSupportedException"/>（<c>BuildSubquery</c> 的白名单）——
    /// 这条是「不支持就构建期炸」的正面例子，与上一条的静默渲染形成对照。</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>为什么复用 <see cref="RealDbJoinScratch"/> 的三张表</b>：它的种子（订单 1-4 有明细、5/6 没有）
    /// 天然构成「有来源 / 无来源」两侧，正好是反连接删除必须的两个面；且金额取整数，
    /// 期望值可以手算写死，不必在断言里再跑一遍同样的聚合（那样两条错会互相抵消）。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class SubqueryInDmlTests
    {
        /// <summary>
        /// DML 目标表的别名。<b>不是可选项</b>：相关子查询要引用外层列（<c>o.Id</c>），
        /// 外层就必须真的有 <c>o</c> 这个名字，否则渲染出的 <c>o.id</c> 无处绑定。
        /// </summary>
        private const string TargetAlias = "o";

        /// <summary>每条用例统一的生命周期：重建三张表 → 执行 → 无论成败都删表。</summary>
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
        /// 按 id 顺序把六张订单的金额拍平成 <c>"100,200,…"</c>。
        /// <para>
        /// 用字符串而不是 <c>decimal[]</c> 比对，是为了让失败信息直接显示<b>哪一位错了</b>；
        /// <c>"0.##"</c> 抹平「SQL Server 读回 35.00 / Oracle 读回 35」这类纯格式差异
        /// （数值相同，只是 decimal 的 scale 不同）。
        /// </para>
        /// </summary>
        private static string Amounts(WaahDBLContext db)
        {
            List<ShopOrder> orders = db.From<ShopOrder>()
                .Select(o => o)
                .OrderBy<ShopOrder>(o => new object[] { o.Id })
                .ToList();

            return string.Join(",", orders.Select(
                o => o.Amount.ToString("0.##", CultureInfo.InvariantCulture)));
        }

        /// <summary>按 id 顺序把「状态 = 指定值」的订单 id 拍平。</summary>
        private static string IdsWithStatus(WaahDBLContext db, string status)
        {
            List<int> ids = db.From<ShopOrder>()
                .Where(o => o.Status == status)
                .Select(o => o)
                .OrderBy<ShopOrder>(o => new object[] { o.Id })
                .ToList()
                .Select(o => o.Id)
                .ToList();

            return string.Join(",", ids);
        }

        /// <summary>
        /// <b>反连接删除</b>：删掉所有「没有任何明细」的订单。
        /// <para>
        /// <c>DELETE FROM smoke_order o WHERE NOT EXISTS (SELECT 1 FROM smoke_orderitem qi WHERE qi.orderid = o.id)</c>
        /// —— 这就是 <c>MERGE … WHEN NOT MATCHED BY SOURCE THEN DELETE</c> 的等价写法。
        /// 后者只有 SQL Server 支持，前者四库（SQL Server / MySQL / Oracle / PostgreSQL）通吃。
        /// 本用例的存在本身，就是「独立 MERGE 不做」这个决策的实证支撑。
        /// </para>
        /// <para>
        /// <b>别名为什么必须显式给</b>：<c>db.Delete&lt;ShopOrder&gt;(db["o"])</c> 里的 <c>"o"</c>
        /// 与 lambda 参数名 <c>o</c> 对应。若写成 <c>db.Delete&lt;ShopOrder&gt;()</c>，
        /// 渲染器仍按 lambda 参数名把外层列写成 <c>o.id</c>，但 <c>DELETE FROM smoke_order</c>
        /// 没有这个别名 ⇒ 四库分别在<b>运行期</b>报标识符无效。这不是本用例的写法问题，
        /// 而是「DML 相关子查询的外层列限定」这一处的既有缺陷，已按现状如实固化为用例。
        /// </para>
        /// <para>
        /// <b>期望 2 行</b>：订单 5、6 没有明细。断言里同时核对<b>剩余 id 恰好是 1..4</b>，
        /// 而不只是行数 —— 只看行数的话，「误删 5、6、3 再漏删 4」也能凑出同样的影响行数。
        /// </para>
        /// <para>
        /// <b>SQL Server 分支为什么能正向断言</b>：T-SQL 的 <c>DELETE</c> 不接受目标位 <c>AS</c>
        /// 别名（<c>DELETE FROM t AS o</c> 是语法错），渲染器已为带别名的单表 DELETE 改写为
        /// <c>DELETE o FROM t AS o</c>（别名由第二段 FROM 定义），四库统一走正向断言。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Delete_WHERE_NOT_EXISTS_删除没有明细的订单(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                string sql = db.Delete<ShopOrder>(db[TargetAlias])
                    .Where(o => !db.From<OrderItem>("qi").Where(i => i.OrderId == o.Id).Any())
                    .ToRendered()
                    .Sql;

                Assert.Contains("NOT", sql.ToUpperInvariant());
                Assert.Contains("EXISTS", sql.ToUpperInvariant());

                int affected = db.Delete<ShopOrder>(db[TargetAlias])
                    .Where(o => !db.From<OrderItem>("qi").Where(i => i.OrderId == o.Id).Any())
                    .Execute();

                Assert.Equal(2, affected);

                List<int> remain = db.From<ShopOrder>()
                    .Select(o => o)
                    .OrderBy<ShopOrder>(o => new object[] { o.Id })
                    .ToList()
                    .Select(o => o.Id)
                    .ToList();

                Assert.Equal("1,2,3,4", string.Join(",", remain));
            });
        }

        /// <summary>
        /// <b>反连接删除的 <c>NOT IN</c> 形态</b>：删掉所有「没有任何明细」的订单。
        /// <para>
        /// <c>DELETE FROM smoke_order o WHERE o.id NOT IN (SELECT qi.orderid FROM smoke_orderitem qi)</c>
        /// —— 与 <see cref="Delete_WHERE_NOT_EXISTS_删除没有明细的订单"/> 的 <c>NOT EXISTS</c> 写法
        /// 语义等价，但走的是<b>另一条翻译路径</b>：<c>NOT EXISTS</c> 是 <c>Any()</c> 终态直接出
        /// <c>EXISTS</c>，而这里 <c>!o.Id.In(投影子查询)</c> 先由 <c>BuildInSubquery</c> 出
        /// <c>IN (SELECT …)</c>、再由极性折叠把 <c>InSubqueryNode.Negated</c> 翻成 <c>true</c>，
        /// 直接产出字面的 <c>NOT IN (SELECT …)</c>（不是 <c>NOT (… IN …)</c>）。
        /// 两条路径在翻译器里不共享同一段代码，所以「EXISTS 能跑」推不出「IN 子查询能跑」，必须各坐实一条。
        /// </para>
        /// <para>
        /// <b>SQL Server 分支为什么是正向断言</b>：T-SQL 的 <c>DELETE</c> 不接受目标位 <c>AS</c> 别名，
        /// 渲染器已为带别名的单表 DELETE 改写为 <c>DELETE o FROM t AS o</c>（别名由第二段 FROM 定义），
        /// 于是四库统一走正向断言。此分支额外钉一条：SQL Server 的 SQL 以 <c>DELETE o FROM</c> 开头，
        /// 而非非法的 <c>DELETE FROM t AS o</c> —— 防止将来渲染器退化回旧形态。
        /// </para>
        /// <para>
        /// <b>期望 2 行</b>：订单 5、6 没有明细（<c>smoke_orderitem.orderid</c> 里不存在 5、6）。
        /// 断言同样核对<b>剩余 id 恰好是 1..4</b>，而不只是行数。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Delete_WHERE_NOT_IN_删除没有明细的订单(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                string sql = db.Delete<ShopOrder>(db[TargetAlias])
                    .Where(o => !o.Id.In(db.From<OrderItem>("qi").Select(i => i.OrderId)))
                    .ToRendered()
                    .Sql;

                // 极性折叠后是字面的 NOT IN，而非 NOT (… IN …)。
                Assert.Contains("NOT IN", sql.ToUpperInvariant());
                Assert.Contains("SELECT", sql.ToUpperInvariant());

                // SQL Server 的 DELETE 别名必须是 `DELETE o FROM t AS o`，不是 `DELETE FROM t AS o`。
                if (engine == DbEngine.SqlServer)
                {
                    Assert.StartsWith("DELETE [o] FROM", sql.TrimStart());
                }

                int affected = db.Delete<ShopOrder>(db[TargetAlias])
                    .Where(o => !o.Id.In(db.From<OrderItem>("qi").Select(i => i.OrderId)))
                    .Execute();

                Assert.Equal(2, affected);

                List<int> remain = db.From<ShopOrder>()
                    .Select(o => o)
                    .OrderBy<ShopOrder>(o => new object[] { o.Id })
                    .ToList()
                    .Select(o => o.Id)
                    .ToList();

                Assert.Equal("1,2,3,4", string.Join(",", remain));
            });
        }

        /// <summary>
        /// <b>值位 COUNT 标量子查询</b>：把「明细条数 ≥ 2」的订单标记为 <c>HOT</c>。
        /// <para>
        /// <c>UPDATE smoke_order o SET status = @p0
        /// WHERE (SELECT COUNT(*) FROM smoke_orderitem qi WHERE qi.orderid = o.id) &gt;= @p1</c>
        /// —— 这条同时压住三件事：① <c>Count</c> 是标量子查询<b>支持的终态</b>之一（渲染成
        /// <c>SELECT COUNT(*)</c>，不是 <c>EXISTS</c>）；② 子查询能<b>引用外层列</b>（相关子查询）；
        /// ③ 标量子查询的结果可以参与<b>比较运算</b>，而不仅仅是 <c>EXISTS</c> 那种布尔位。
        /// </para>
        /// <para>
        /// <b>期望 2 行</b>：订单 1（Apple + Banana）、订单 4（Cherry + Durian）各 2 条明细；
        /// 订单 2、3 各 1 条，不达标。断言用 <c>status = 'HOT'</c> 的 id 列表，
        /// 比只看影响行数更能证明「改对了行」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Update_WHERE_COUNT标量子查询_明细数达标的订单打标(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                string sql = db.Update<ShopOrder>(db[TargetAlias])
                    .Set(o => o.Status, "HOT")
                    .Where(o => db.From<OrderItem>("qi").Where(i => i.OrderId == o.Id).Count() >= 2)
                    .ToRendered()
                    .Sql;

                Assert.Contains("SELECT", sql);
                Assert.Contains("COUNT", sql.ToUpperInvariant());

                int affected = db.Update<ShopOrder>(db[TargetAlias])
                    .Set(o => o.Status, "HOT")
                    .Where(o => db.From<OrderItem>("qi").Where(i => i.OrderId == o.Id).Count() >= 2)
                    .Execute();

                Assert.Equal(2, affected);
                Assert.Equal("1,4", IdsWithStatus(db, "HOT"));
            });
        }

        /// <summary>
        /// <b>P83：<c>SET</c> 里的<b>非相关</b>聚合子查询（全表合计写回每一行）</b>。
        /// <para>
        /// 这条此前是<b>能力边界的固化</b>：<c>BuildSubquery</c> 的白名单只有
        /// <c>Any</c> / <c>Count</c> / <c>Select</c>，<c>Sum</c> 在<b>翻译那一刻</b>抛
        /// <see cref="WaahDBL.NotSupportedException"/>。注释当时就写明「将来补上聚合终态时，
        /// 本用例会立刻变红，提醒改成正向断言」—— 现在按那条约定翻转。
        /// </para>
        /// <para>
        /// 与 <see cref="Update_Set值位_聚合标量子查询_按明细合计回写金额"/> 的分工：那条是
        /// <b>相关</b>子查询（每个订单看自己的明细）；本条的聚合<b>不引用外层列</b>，
        /// 是一个全局标量 —— 两种形态在翻译上走同一处 <c>BuildSubquery</c>，但相关子查询还要
        /// 额外把外层列绑定进子查询，值得各钉一条。
        /// </para>
        /// <para>
        /// <b>期望值</b>：全表明细合计 = 10×2 + 15×1 + 10×3 + 50×2 + 50×1 + 80×1 = 295，
        /// 写回后 6 行金额全部为 295。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Update_SET聚合子查询_非相关全表合计(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                int affected = db.Update<ShopOrder>(db[TargetAlias])
                    .Set(o => o.Amount, o => db.From<OrderItem>("qi").Sum(i => i.Price * i.Qty))
                    // ★ 本用例的就是「全表合计写回**每一行**」⇒ 显式声明全表更新是意图的一部分
                    //   （没有它会被 DmlRowScopeGuard 在构建期拦下）。
                    .AllowAllRows()
                    .Execute();

                Assert.Equal(6, affected);
                Assert.Equal("295,295,295,295,295,295", Amounts(db));
            });
        }

        /// <summary>
        /// <b>P83：<c>WHERE</c> 里的<b>非相关</b>聚合标量子查询</b>。
        /// <para>
        /// <c>WHERE amount &gt; (SELECT MAX(price) FROM smoke_orderitem)</c> —— 子查询不引用外层列、
        /// 只返回一个标量。它此前落在 <c>BuildSubquery</c> 白名单之外（<c>Max</c> 不在
        /// Any/Count/Select 里），故这条从「构建期否决」翻转为正向。
        /// </para>
        /// <para>
        /// 与 SET 那条的区别只在<b>语法位置</b>（谓词位 vs 值位）：两条现在都通过，说明补齐点是
        /// <b>终态种类</b>那一处（<c>BuildSubquery</c>），不必分别改
        /// <c>Translate</c> 与 <c>TranslatePredicate</c> —— 这个区分对将来再加终态仍然成立。
        /// </para>
        /// <para>
        /// <b>聚合来源表为什么选 <c>smoke_orderitem</c> 而不是 <c>smoke_order</c> 自己</b>：
        /// MySQL 有硬限制 —— <c>UPDATE t … WHERE … (SELECT … FROM t …)</c> 报
        /// <c>You can't specify target table 't' for update in FROM clause</c>
        /// （不能在更新目标表的子查询里再读同一张表，除非包派生表）。用另一张表作聚合来源
        /// 既避开该方言之限，也正是最常见的业务形态（「主表按子表聚合值过滤」）。
        /// </para>
        /// <para>
        /// <b>期望值</b>：明细单价 10 / 15 / 10 / 50 / 50 / 80 ⇒ <c>MAX(price) = 80</c>；
        /// 金额高于 80 的是 100 / 200 / 300 / 400（订单 1-4），翻倍后 <c>200,400,600,800,50,25</c>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Update_WHERE聚合子查询_非相关最大值比较(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                int affected = db.Update<ShopOrder>(db[TargetAlias])
                    .Set(o => o.Amount, o => o.Amount * 2)
                    .Where(o => o.Amount > db.From<OrderItem>("qa").Max(x => x.Price))
                    .Execute();

                Assert.Equal(4, affected);
                Assert.Equal("200,400,600,800,50,25", Amounts(db));
            });
        }

        /// <summary>
        /// <b>不写表位也能跑</b>：<c>db.Delete&lt;T&gt;()</c>（<b>不</b>给 <c>db["o"]</c>）+
        /// 相关子查询引用外层列 <c>o.Id</c>。
        /// <para>
        /// 这正是问题 2 的修复点。修复前：外层 <c>DELETE FROM t</c> 没有别名，而列引用却吐
        /// <b>lambda 形参名</b> <c>o.id</c> ⇒ 构建期不报错，运行期四库各报各的
        /// （<c>multi-part identifier</c> / <c>Unknown column</c> / <c>42P01</c> / <c>ORA-00904</c>）。
        /// 修复后：外层无别名时限定符取<b>表名</b>（SQL 标准形态
        /// <c>DELETE FROM t WHERE … t.col …</c>，SQL Server 官方文档示例即此形；
        /// Oracle / SQLite 的 schema 折叠下取 <c>waahdbltest_smoke_order</c>）。
        /// </para>
        /// <para>
        /// 与 <see cref="Delete_WHERE_NOT_EXISTS_删除没有明细的订单"/> 的区别：那条显式给
        /// <c>db["o"]</c> 且形参恰好也写 <c>o</c>（靠人工对齐）；本条<b>不给</b>表位，
        /// 验证「不给别名也正确」。断言先钉 <c>sql</c> 里不出现形参名限定符，再真跑库。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Delete_无表位_相关子查询用表名限定_真库跑通(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                // 形参刻意叫 o（外层并无别名 o）—— 修复后限定符应是表名，不是 o。
                string sql = db.Delete<ShopOrder>()
                    .Where(o => !db.From<OrderItem>("qi").Where(i => i.OrderId == o.Id).Any())
                    .ToRendered()
                    .Sql;

                // 表名限定符：非折叠库是 smoke_order；Oracle / SQLite 折叠成 waahdbltest_smoke_order。
                string tableToken = engine == DbEngine.Oracle || engine == DbEngine.Sqlite
                    ? "waahdbltest_smoke_order"
                    : "smoke_order";
                Assert.Contains(
                    RealDbTargets.Quote(engine, tableToken) + "." + RealDbTargets.Quote(engine, "id"),
                    sql);

                // 绝不能出现「引用未声明别名」的形参名限定符。
                Assert.DoesNotContain(RealDbTargets.Quote(engine, "o") + ".", sql);

                int affected = db.Delete<ShopOrder>()
                    .Where(o => !db.From<OrderItem>("qi").Where(i => i.OrderId == o.Id).Any())
                    .Execute();

                Assert.Equal(2, affected); // 订单 5、6 无明细

                List<int> remain = db.From<ShopOrder>()
                    .Select(o => o)
                    .OrderBy<ShopOrder>(o => new object[] { o.Id })
                    .ToList()
                    .Select(o => o.Id)
                    .ToList();

                Assert.Equal("1,2,3,4", string.Join(",", remain));
            });
        }

        /// <summary>
        /// <b>SET 值位的聚合标量子查询（P83）</b>：把每个订单的 <c>amount</c> 回写成
        /// 「该订单明细的金额合计」—— <c>SET amount = (SELECT SUM(qty*price) FROM smoke_orderitem
        /// WHERE orderid = 订单.id)</c>。
        /// <para>
        /// 修复前这是<b>构建期</b>就抛的能力缺失：<c>BuildSubquery</c> 的终态白名单只有
        /// <c>Any</c> / <c>Count</c> / <c>Select</c>，<c>Sum</c> 直接 <c>NotSupportedException</c>
        /// （EF Core 10 支持该写法）。现在六个聚合终态（Sum/SumDistinct/Average/AvgDistinct/Min/Max）
        /// 都产出「<c>SELECT 聚合(列) FROM …</c>」的标量子查询。
        /// </para>
        /// <para>
        /// <b>为什么要 <c>WHERE EXISTS</c> 圈定 4 单</b>：<c>amount</c> 列是 <c>NOT NULL</c>，
        /// 而 <c>SUM</c> 对空集返回 <c>NULL</c> —— 订单 5、6 没有明细，若不圈定会把 NULL 写进
        /// <c>NOT NULL</c> 列而报约束错。这不是绕开问题，而是「SUM 空集为 NULL」这一 SQL 事实
        /// 的正常处理：业务上「没有明细就没有合计」，不该硬写 0。
        /// </para>
        /// <para>
        /// <b>期望值手算</b>（种子见 <see cref="RealDbJoinScratch.Seed"/>）：
        /// 订单 1 ⇒ 10×2 + 15×1 = 35；2 ⇒ 10×3 = 30；3 ⇒ 50×2 = 100；4 ⇒ 50×1 + 80×1 = 130；
        /// 订单 5、6 不变（50 / 25）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Update_Set值位_聚合标量子查询_按明细合计回写金额(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                int affected = db.Update<ShopOrder>()
                    .Set(o => o.Amount, o => db.From<OrderItem>("qi")
                        .Where(i => i.OrderId == o.Id)
                        .Sum(i => i.Qty * i.Price))
                    .Where(o => db.From<OrderItem>("qi2").Where(i => i.OrderId == o.Id).Any())
                    .Execute();

                Assert.Equal(4, affected);
                Assert.Equal("35,30,100,130,50,25", Amounts(db));
            });
        }

        /// <summary>
        /// <b>谓词位的聚合标量子查询（P83）</b>：<c>WHERE (SELECT SUM(qty*price) …) &gt; 60</c>
        /// —— 挑出「明细金额合计超过 60」的订单。
        /// <para>
        /// 与 SET 值位共用同一条翻译路径，这里在<b>真库</b>钉「相关子查询 + SUM 参与比较」的组合，
        /// 验证聚合子查询的结果真的参与了行过滤（而不只是渲染得像）。
        /// </para>
        /// <para>
        /// <b>期望值手算</b>：订单 1 ⇒ 10×2+15×1 = 35；2 ⇒ 10×3 = 30；3 ⇒ 50×2 = 100；
        /// 4 ⇒ 50×1+80×1 = 130；5、6 无明细 ⇒ SUM 为 NULL ⇒ 比较恒 UNKNOWN。故只有 3、4 命中。
        /// </para>
        /// <para>
        /// <b>SQLite 曾经踩的坑（已修）</b>：<c>Microsoft.Data.Sqlite</c> 会把 <c>decimal</c> 参数
        /// 绑成 <b>TEXT</b>。左侧是<b>列</b>时靠 SQLite 的列亲和性还能转回 REAL，所以
        /// <c>amount &gt; 60m</c> 正常；但左侧是<b>表达式</b>（本用例的聚合子查询）时没有亲和性可依，
        /// 按类型序 <c>REAL &gt; TEXT</c> 恒 false —— 查询<b>静默返回空集</b>。
        /// 现在 SQLite 通过 <see cref="WaahDBL.Dialect.IDecimalStorageDialect"/> 声明
        /// 「小数按 REAL 存」，参数改按 <c>DbType.Double</c> 绑定，与库里的 REAL 一致，
        /// 故本用例在 SQLite 上也能真跑（不再跳过）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Select_WHERE_聚合标量子查询_明细合计超阈值(DbEngine engine)
        {
            WithTables(engine, db =>
            {
                List<string> orderNos = db.From<ShopOrder>("o")
                    .Where(o => db.From<OrderItem>("qi")
                        .Where(i => i.OrderId == o.Id)
                        .Sum(i => i.Qty * i.Price) > 60m)
                    .Select(o => new { o.OrderNo })
                    .OrderBy(o => new object[] { o.OrderNo })
                    .ToList()
                    .Select(r => r.OrderNo)
                    .ToList();

                Assert.Equal("ORD-003,ORD-004", string.Join(",", orderNos));
            });
        }
    }
}
