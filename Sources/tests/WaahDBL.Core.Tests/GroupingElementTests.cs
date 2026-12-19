using System;
using WaahDBL.Dialect;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// D222：分组元素（<c>ROLLUP</c> / <c>CUBE</c> / <c>GROUPING SETS</c>）的结构与构建期否决。
    /// <para>
    /// <b>★ 这三样只有部分数据库支持</b>，且本库<b>不做 <c>UNION ALL</c> 模拟</b> ——
    /// 能力位为 <c>false</c> 的方言一律构建期抛出。本文件同时钉住「支持的形态」与「不支持的报错」。
    /// </para>
    /// <para>
    /// SQL 文本的金样（含 MySQL 的 <c>WITH ROLLUP</c> 后缀）在 <c>Dialect.Tests</c> 里，
    /// 这里只验证「翻译成了什么结构」与「该不该拦」。
    /// </para>
    /// </summary>
    public class GroupingElementTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        private static WaahDBLContext CreateContextWithoutGroupingElements()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect(
                false, 30, false, true, true,
                SetOperationGroupingModel.IntersectTighter, true,
                DateOnlyStorage.Native, TimeOnlyStorage.Native, TimeSpanStorage.Ticks,
                DateTimeOffsetStorage.Native, true,
                false, false, false);   // D222：三种分组元素全部不支持
            return new WaahDBLContext(options);
        }

        // ───────────────── ① 支持的形态 ─────────────────

        [Fact]
        public void Rollup_全量_渲染成GROUP_BY_ROLLUP()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { Sql.Rollup(x.LotNo, x.Status) })
                    .Select(x => new { x.LotNo, x.Status, Cnt = Sql.Count() })
                    .ToRendered().Sql;

                Assert.Contains("GROUP BY ROLLUP(\"o\".\"lot_no\", \"o\".\"status\")", sql);
            }
        }

        [Fact]
        public void Rollup_部分_普通列在前元素在尾部()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { x.LotNo, Sql.Rollup(x.Status) })
                    .Select(x => new { x.LotNo, x.Status, Cnt = Sql.Count() })
                    .ToRendered().Sql;

                Assert.Contains("GROUP BY \"o\".\"lot_no\", ROLLUP(\"o\".\"status\")", sql);
            }
        }

        [Fact]
        public void Cube_渲染成GROUP_BY_CUBE()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { Sql.Cube(x.LotNo, x.Status) })
                    .Select(x => new { x.LotNo, x.Status, Cnt = Sql.Count() })
                    .ToRendered().Sql;

                Assert.Contains("GROUP BY CUBE(\"o\".\"lot_no\", \"o\".\"status\")", sql);
            }
        }

        [Fact]
        public void GroupingSets_含空集_渲染成GROUPING_SETS()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[]
                    {
                        Sql.GroupingSet(x.LotNo, x.Status),
                        Sql.GroupingSet(x.LotNo),
                        Sql.GroupingSet()
                    })
                    .Select(x => new { x.LotNo, x.Status, Cnt = Sql.Count() })
                    .ToRendered().Sql;

                Assert.Contains(
                    "GROUPING SETS ((\"o\".\"lot_no\", \"o\".\"status\"), (\"o\".\"lot_no\"), ())",
                    sql);
            }
        }

        [Fact]
        public void Grouping函数_渲染成GROUPING调用()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .GroupBy(x => new object[] { Sql.Rollup(x.LotNo, x.Status) })
                    .Select(x => new
                    {
                        x.LotNo,
                        IsSubtotal = Sql.Func.Grouping(x.LotNo),
                        Cnt = Sql.Count()
                    })
                    .ToRendered().Sql;

                Assert.Contains("GROUPING(\"o\".\"lot_no\")", sql);
            }
        }

        // ───────────────── ② 能力位否决（★ 只有部分数据库支持）─────────────────

        [Fact]
        public void 方言不支持Rollup_构建期否决()
        {
            using (WaahDBLContext db = CreateContextWithoutGroupingElements())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .GroupBy(x => new object[] { Sql.Rollup(x.LotNo) })
                        .Select(x => new { x.LotNo, Cnt = Sql.Count() })
                        .ToRendered();
                });

                Assert.Contains("Sql.Rollup", ex.Message);
                Assert.Contains("只有部分数据库", ex.Message);
                Assert.Contains("不做 UNION ALL 模拟", ex.Message);
                Assert.Contains("三条出路", ex.Message);
            }
        }

        [Fact]
        public void 方言不支持Cube_构建期否决()
        {
            using (WaahDBLContext db = CreateContextWithoutGroupingElements())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .GroupBy(x => new object[] { Sql.Cube(x.LotNo) })
                        .Select(x => new { x.LotNo, Cnt = Sql.Count() })
                        .ToRendered();
                });

                Assert.Contains("Sql.Cube", ex.Message);
                Assert.Contains("MySQL 与 SQLite 都没有", ex.Message);
            }
        }

        [Fact]
        public void 方言不支持GroupingSet_构建期否决()
        {
            using (WaahDBLContext db = CreateContextWithoutGroupingElements())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .GroupBy(x => new object[] { Sql.GroupingSet(x.LotNo) })
                        .Select(x => new { x.LotNo, Cnt = Sql.Count() })
                        .ToRendered();
                });

                Assert.Contains("Sql.GroupingSet", ex.Message);
            }
        }

        // ───────────────── ③ 形态守卫 ─────────────────

        [Fact]
        public void 分组元素后不能再跟普通列()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .GroupBy(x => new object[] { Sql.Rollup(x.LotNo), x.Status })
                        .Select(x => new { x.LotNo, Cnt = Sql.Count() })
                        .ToRendered();
                });

                Assert.Contains("最后一段", ex.Message);
                Assert.Contains("MySQL", ex.Message);
            }
        }

        [Fact]
        public void Rollup与GroupingSet不得混用()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .GroupBy(x => new object[] { Sql.Rollup(x.LotNo), Sql.GroupingSet(x.Status) })
                        .Select(x => new { x.LotNo, Cnt = Sql.Count() })
                        .ToRendered();
                });

                Assert.Contains("不能与", ex.Message);
                Assert.Contains("二选一", ex.Message);
            }
        }

        [Fact]
        public void 两个Rollup不得叠加()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .GroupBy(x => new object[] { Sql.Rollup(x.LotNo), Sql.Rollup(x.Status) })
                        .Select(x => new { x.LotNo, Cnt = Sql.Count() })
                        .ToRendered();
                });

                Assert.Contains("一次只能用一个", ex.Message);
            }
        }

        [Fact]
        public void Rollup零列_构建期否决()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .GroupBy(x => new object[] { Sql.Rollup() })
                        .Select(x => new { Cnt = Sql.Count() })
                        .ToRendered();
                });

                Assert.Contains("至少要一列", ex.Message);
                Assert.Contains("Sql.GroupingSet()", ex.Message);
            }
        }

        // ───────────────── ④ GROUPING() 的守卫 ─────────────────

        [Fact]
        public void Grouping_没有分组元素时否决()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .GroupBy(x => new object[] { x.LotNo })
                        .Select(x => new { x.LotNo, G = Sql.Func.Grouping(x.LotNo) })
                        .ToRendered();
                });

                Assert.Contains("只能用在含分组元素的查询里", ex.Message);
            }
        }

        [Fact]
        public void Grouping_实参不是分组列时否决()
        {
            // 用 Having 而不是 Select：投影位若引用了非分组列，会先被 GroupKeyProjectionGuard 拦下
            // （「投影里只能出现分组键的列或聚合值」），那条口径更宽；这里要验证的是
            // **Grouping 自己的实参校验**，所以选一个只有它能管到的位置。
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .GroupBy(x => new object[] { Sql.Rollup(x.LotNo) })
                        .Having(x => Sql.Func.Grouping(x.Status) == 1)
                        .Select(x => new { x.LotNo, Cnt = Sql.Count() })
                        .ToRendered();
                });

                Assert.Contains("必须是本次 GroupBy 里出现过的列", ex.Message);
            }
        }

        [Fact]
        public void Grouping_写进Where时否决()
        {
            // Where 在 GroupBy 之前翻译 ⇒ 那时还没有分组元素，落到「孤立」那条守卫。
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<OrderProbe>("o")
                        .Where(x => Sql.Func.Grouping(x.LotNo) == 1)
                        .GroupBy(x => new object[] { Sql.Rollup(x.LotNo) })
                        .Select(x => new { x.LotNo, Cnt = Sql.Count() })
                        .ToRendered();
                });

                Assert.Contains("不能出现在 Where 条件里", ex.Message);
                Assert.Contains("请放到 Having 里", ex.Message);
            }
        }
    }
}
