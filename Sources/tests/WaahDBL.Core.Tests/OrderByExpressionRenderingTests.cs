using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>ORDER BY 的表达式键：渲染形态</b>（D181）。
    /// <para>
    /// 真库用例（<c>43-OrderByExpressions</c>）证明「跑得对」，本组证明「翻成什么」——
    /// 两者缺一不可：只断结果的话，「展开成 <c>"status"</c>」和「保留别名 <c>"Status"</c>」
    /// 在四个引擎上结果完全相同，只有 SQL 文本能区分它们，而可移植性恰恰由文本决定。
    /// </para>
    /// </summary>
    public class OrderByExpressionRenderingTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        // ───────────── ① 裸列键：产物必须与改动前逐字相同（回归位） ─────────────

        /// <summary>
        /// 裸列键仍渲染成<b>结果列别名</b>：<c>ORDER BY "Status", "Id" DESC</c>。
        /// <para>
        /// 别名<b>独立成项</b>在五家都合法，且这是既有 Golden / 真库用例的形态 ——
        /// 展开机制绝不能顺手把它改掉（那会让一大票 SQL 文本变化，却没有收益）。
        /// </para>
        /// </summary>
        [Fact]
        public void 裸列键_仍渲染别名_不被展开()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(o => new { o.Id, o.Status })
                    .OrderBy(r => new object[] { r.Status, r.Id.Desc() })
                    .ToRendered().Sql;

                Assert.EndsWith("ORDER BY \"Status\", \"Id\" DESC", sql);
            }
        }

        // ───────────── ② 复合键：结果列别名要被展开成投影表达式 ─────────────

        /// <summary>
        /// <b>复合键里的结果列必须展开</b>：<c>CASE WHEN "Status" …</c> 里的别名不可移植
        /// （PG 明文禁止把输出列名用在表达式里，实测 <c>42703</c>；SQL Server 在别名不等于
        /// 源列名时报无效列名）⇒ 渲染成投影里的<b>真实列</b> <c>"status"</c>。
        /// </summary>
        [Fact]
        public void 复合键_结果列别名展开成源列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(o => new { Kind = o.Status, o.Id })
                    .OrderBy(r => new object[]
                    {
                        Sql.CaseWhen(r.Kind == "Paid", 0).Else(1).End(),
                        r.Id
                    })
                    .ToRendered().Sql;

                // 键 1：别名 Kind → 展开成物理列 status；键 2：裸列键保持别名 Id。
                Assert.EndsWith(
                    "ORDER BY CASE WHEN \"status\" = @p0 THEN @p1 ELSE @p2 END, \"Id\"", sql);
            }
        }

        /// <summary>
        /// <b>整实体投影</b>（<c>Select(o =&gt; o)</c>）的别名是 <c>t_Qty</c> 这类带前缀的名字，
        /// 复合键里也必须展开成 <c>"qty"</c> —— 否则 SQL Server 会去找一个叫 <c>t_Qty</c> 的列。
        /// </summary>
        [Fact]
        public void 复合键_整实体投影的带前缀别名也展开()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(o => o)
                    .OrderBy(r => new object[] { r.Qty > 100m ? 1 : 0 })
                    .ToRendered().Sql;

                Assert.EndsWith("ORDER BY CASE WHEN \"qty\" > @p0 THEN @p1 ELSE @p2 END", sql);
            }
        }

        // ───────────── ③ 布尔键：规范成 CASE WHEN … THEN 1 ELSE 0 END ─────────────

        /// <summary>
        /// <b>布尔键</b>：<c>ORDER BY "qty" &gt; @p0</c> 在 SQL Server（<c>Incorrect syntax near '&gt;'</c>）
        /// 与 Oracle（<c>ORA-00933</c>）非法 ⇒ 统一成 <c>CASE WHEN … THEN 1 ELSE 0 END</c>，
        /// 升序仍是「false 在前」，五家同义。
        /// </summary>
        [Fact]
        public void 布尔键_规范成CASE_五方言同义()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(o => o)
                    .OrderBy<OrderProbe>(o => new object[] { o.Qty > 100m })
                    .ToRendered().Sql;

                Assert.EndsWith(
                    "ORDER BY CASE WHEN \"qty\" > @p0 THEN 1 ELSE 0 END", sql);
            }
        }

        /// <summary>
        /// <b>布尔键 + <c>.Desc()</c> / <c>NullPosition</c></b>：方向与排位标记必须作用在整条
        /// <c>CASE</c> 上（而不是被标记吞掉）。
        /// <para>
        /// 这条防的是「规范化发生在标记处理之前」的实现——那会让 <c>.Desc()</c> 作用在内部谓词上，
        /// 生成 <c>CASE WHEN qty &gt; @p0 DESC …</c> 这种语法错。
        /// </para>
        /// </summary>
        [Fact]
        public void 布尔键_方向与NULL排位标记作用于整条CASE()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(o => o)
                    .OrderBy<OrderProbe>(o => new object[] { (o.Qty > 100m).Desc(NullPosition.Last) })
                    .ToRendered().Sql;

                Assert.EndsWith(
                    "ORDER BY CASE WHEN \"qty\" > @p0 THEN 1 ELSE 0 END DESC NULLS LAST", sql);
            }
        }

        // ───────────── ④ DISTINCT / 集合运算：构建期否决 ─────────────

        /// <summary>
        /// <c>Distinct()</c> 之后的条件键被<b>构建期否决</b>（四家都要求 ORDER BY 项出现在结果集里）。
        /// </summary>
        [Fact]
        public void Distinct_之后的条件键_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>()
                        .Select(o => new { o.Status })
                        .Distinct()
                        .OrderBy(r => new object[]
                        {
                            Sql.CaseWhen(r.Status == "Paid", 0).Else(1).End()
                        })
                        .ToRendered();
                });

                Assert.Equal("投影排序", ex.Feature);
                Assert.Contains("ORA-01791", ex.Message);
                Assert.Contains("Select 里起个别名", ex.Message);
            }
        }

        /// <summary>
        /// 集合运算之后的表达式键同样构建期否决（四家拒绝、只有 MySQL 放行）。
        /// </summary>
        [Fact]
        public void 集合运算_之后的表达式键_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<OrderProbe>()
                        .Select(o => new { o.Id, o.Status })
                        .Union(db.From<OrderProbe>().Select(o => new { o.Id, o.Status }))
                        .OrderBy(r => new object[]
                        {
                            Sql.CaseWhen(r.Status == "Paid", 0).Else(1).End()
                        })
                        .ToRendered();
                });

                Assert.Equal("集合运算排序", ex.Feature);
                Assert.Contains("ORA-01785", ex.Message);
            }
        }

        /// <summary>
        /// 集合运算之后的<b>裸结果列</b>键照旧放行（这是唯一合法形态，不能被门禁误杀）。
        /// </summary>
        [Fact]
        public void 集合运算_之后的裸列键_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(o => new { o.Id, o.Status })
                    .Union(db.From<OrderProbe>().Select(o => new { o.Id, o.Status }))
                    .OrderBy(r => new object[] { r.Status, r.Id.Desc() })
                    .ToRendered().Sql;

                Assert.EndsWith("ORDER BY \"Status\", \"Id\" DESC", sql);
            }
        }

        // ───────────── ⑤ 窗口 ORDER BY 走同一条规范化 ─────────────

        /// <summary>
        /// <b>窗口 <c>OVER(ORDER BY …)</c> 与查询级 ORDER BY 共用同一入口</b>：
        /// 布尔键在窗口里同样会被规范成 CASE（否则 <c>OVER(ORDER BY qty &gt; 100)</c>
        /// 在两家的 SQL 直接语法错）。
        /// </summary>
        [Fact]
        public void 窗口ORDER_BY_布尔键也规范成CASE()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(o => new
                    {
                        o.Id,
                        Rank = Sql.Window.RowNumber(null, new object[] { o.Qty > 100m })
                    })
                    .ToRendered().Sql;

                Assert.Contains(
                    "OVER (ORDER BY CASE WHEN \"qty\" > @p0 THEN 1 ELSE 0 END)", sql);
            }
        }
    }
}
