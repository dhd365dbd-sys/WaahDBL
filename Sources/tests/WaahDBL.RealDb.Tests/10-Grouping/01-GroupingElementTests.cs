using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Grouping
{
    /// <summary>
    /// D222：分组元素（<c>ROLLUP</c> / <c>CUBE</c> / <c>GROUPING SETS</c>）真库实跑。
    /// <para>
    /// <b>★ 只有部分数据库支持</b>，本库<b>不做 UNION ALL 模拟</b>：
    /// SQLite 三种全无、MySQL 只有 <c>ROLLUP</c>（后缀 <c>WITH ROLLUP</c>）—— 所以本文件的用例
    /// 按<b>引擎子集</b>跑，缺语法的引擎<b>不出现</b>（而不是出现一行红）。
    /// </para>
    /// <para>
    /// 这组用例要证明的核心不是「小计算得对」，而是 <b><c>GROUPING()</c> 能区分
    /// 「小计产生的 NULL」与「数据本身就是 NULL」</b> —— 没有这条，<c>ROLLUP</c> 的结果是有歧义的。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class GroupingElementTests
    {
        /// <summary>有 ROLLUP 的四家（排除 SQLite）。</summary>
        public static IEnumerable<object[]> RollupEngines()
        {
            foreach (object[] row in RealDbEngines.Configured())
            {
                if ((DbEngine)row[0] != DbEngine.Sqlite)
                {
                    yield return row;
                }
            }
        }

        /// <summary>
        /// 支持「部分 ROLLUP」的三家 —— MySQL 的 WITH ROLLUP 只作用于全部分组列，
        /// 表达不出 <c>GROUP BY name, ROLLUP(flag)</c>（会多一行总计），故排除。
        /// </summary>
        public static IEnumerable<object[]> PartialRollupEngines()
        {
            foreach (object[] row in RealDbScratch_ConfiguredWithout(DbEngine.MySql, DbEngine.Sqlite))
            {
                yield return row;
            }
        }

        private static IEnumerable<object[]> RealDbScratch_ConfiguredWithout(DbEngine a, DbEngine b)
        {
            foreach (object[] row in RealDbEngines.Configured())
            {
                DbEngine engine = (DbEngine)row[0];
                if (engine != a && engine != b)
                {
                    yield return row;
                }
            }
        }

        /// <summary>有 CUBE / GROUPING SETS 的三家（排除 MySQL 与 SQLite）。</summary>
        public static IEnumerable<object[]> CubeAndSetsEngines()
        {
            foreach (object[] row in RealDbEngines.Configured())
            {
                DbEngine engine = (DbEngine)row[0];
                if (engine != DbEngine.Sqlite && engine != DbEngine.MySql)
                {
                    yield return row;
                }
            }
        }

        /// <summary>三行数据：<c>("a",10) ("a",5) (NULL,7)</c> —— 总计 22。</summary>
        private static void SeedRows(WaahDBLContext db)
        {
            db.InsertInto<Scratch>()
                .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                .Values(new Scratch { Name = "a", Qty = 10m, Flag = true, Created = new DateTime(2026, 1, 1) })
                .Values(new Scratch { Name = "a", Qty = 5m, Flag = false, Created = new DateTime(2026, 1, 2) })
                .Values(new Scratch { Name = null, Qty = 7m, Flag = true, Created = new DateTime(2026, 1, 3) })
                .Execute();
        }

        [RealDbTheory]
        [MemberData(nameof(RollupEngines), MemberType = typeof(GroupingElementTests))]
        public void Rollup_小计与总计_Grouping能区分真NULL(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    SeedRows(db);

                    List<Row> rows = db.From<Scratch>("s")
                        .GroupBy(x => new object[] { Sql.Rollup(x.Name) })
                        .Select(x => new
                        {
                            Name = x.Name,
                            Total = Sql.Sum(x.Qty),
                            G = Sql.Func.Grouping(x.Name)
                        })
                        .ToList()
                        .Select(x => new Row { Name = x.Name, Total = x.Total, G = x.G })
                        .ToList();

                    // 分组集 = (name) + () ⇒ 3 行：a=15、真 NULL=7、总计=22
                    Assert.Equal(3, rows.Count);

                    // 明细行（a 与「真 NULL」两行）：G = 0
                    Row groupA = rows.Single(r => r.Name == "a");
                    Assert.Equal(0, groupA.G);
                    Assert.Equal(15m, groupA.Total);

                    // ★ 核心断言：数据本身为 NULL 的那一行，G 仍是 0（它是真分组，不是小计）
                    Row genuineNull = rows.Single(r => r.Name == null && r.G == 0);
                    Assert.Equal(7m, genuineNull.Total);

                    // ★ 核心断言：总计行的 Name 也是 NULL，但 G = 1 —— 这就是「有歧义」被消除的地方
                    Row grandTotal = rows.Single(r => r.G == 1);
                    Assert.Null(grandTotal.Name);
                    Assert.Equal(22m, grandTotal.Total);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(PartialRollupEngines), MemberType = typeof(GroupingElementTests))]
        public void 部分Rollup_普通列固定_只有末尾维度出小计(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    SeedRows(db);

                    // GROUP BY name, ROLLUP(flag)：分组集 = (name,flag) + (name)
                    // ⚠️ 不能投影 flag 本身：小计行里它是 NULL，而非空 bool 列会撞「NULL 装不进」守卫
                    //    （那条守卫是对的 —— 小计行本来就没有 flag）。所以用 Grouping(flag) 表达。
                    List<string> kinds = db.From<Scratch>("s")
                        .GroupBy(x => new object[] { x.Name, Sql.Rollup(x.Flag) })
                        .Select(x => new
                        {
                            Name = x.Name,
                            Total = Sql.Sum(x.Qty),
                            G = Sql.Func.Grouping(x.Flag)
                        })
                        .ToList()
                        .Select(x => (x.Name ?? "<null>") + "|" + x.G + "|" + x.Total.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture))
                        .OrderBy(x => x)
                        .ToList();

                    // 明细 3 行（G=0）：a=10、a=5、null=7
                    Assert.Contains("a|0|10", kinds);
                    Assert.Contains("a|0|5", kinds);
                    Assert.Contains("<null>|0|7", kinds);

                    // 小计 2 行（G=1）：a 合计 15、null 组合计 7
                    Assert.Contains("a|1|15", kinds);
                    Assert.Contains("<null>|1|7", kinds);

                    Assert.Equal(5, kinds.Count);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(CubeAndSetsEngines), MemberType = typeof(GroupingElementTests))]
        public void Cube_全组合_行数翻倍(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    SeedRows(db);

                    // CUBE(name) 与 ROLLUP(name) 在单列上等价 ⇒ 3 行
                    int count = db.From<Scratch>("s")
                        .GroupBy(x => new object[] { Sql.Cube(x.Name) })
                        .Select(x => new { x.Name, Total = Sql.Sum(x.Qty) })
                        .ToList()
                        .Count;

                    Assert.Equal(3, count);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(CubeAndSetsEngines), MemberType = typeof(GroupingElementTests))]
        public void GroupingSets_指定两组_只出这两组(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    SeedRows(db);

                    // 只取 (name) 与 () 两组：明细 2 行 + 总计 1 行 = 3 行
                    // （即 ROLLUP 的形状；区别是这个由我们显式列出）
                    int count = db.From<Scratch>("s")
                        .GroupBy(x => new object[]
                        {
                            Sql.GroupingSet(x.Name),
                            Sql.GroupingSet()
                        })
                        .Select(x => new { x.Name, Total = Sql.Sum(x.Qty), G = Sql.Func.Grouping(x.Name) })
                        .ToList()
                        .Count;

                    Assert.Equal(3, count);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        private sealed class Row
        {
            public string Name { get; set; }

            public decimal Total { get; set; }

            public int G { get; set; }
        }
    }
}
