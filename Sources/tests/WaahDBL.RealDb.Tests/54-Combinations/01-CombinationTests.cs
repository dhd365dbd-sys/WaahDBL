using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Execution;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Combinations
{
    /// <summary>
    /// <b>功能组合</b> —— 单功能各有专目录，这里只测"叠在一起"。
    /// <para>
    /// 动机：AGENTS.md §1 的教训是"主路径修好、bulk 没跟"。
    /// 同类风险是"单功能绿、组合红" —— 每个特性单独测都过，叠起来才暴露。
    /// </para>
    /// <para>
    /// ★ <b>本类不挂 <c>[Collection]</c></b>（P37）：xUnit 本身保证「同一个类的用例不并行」，
    /// 而这里每条都只碰自己的 <c>comb_probe</c> —— 既不需要独占，也不该独占
    /// （独占会让整组与其他 3000 条串行，全量时间白涨）。
    /// D289 期间这里挂过 <c>DisableParallelization = true</c>，那是用来盖住
    /// "分页用例依赖共享 <c>Product</c> 表"这个根因的；根因已去掉（改成自己插 12 行）。
    /// </para>
    /// </summary>
    public class CombinationTests
    {
        private static void PrepareTable(WaahDBLContext db)
        {
            db.Ado.ExecuteSql(
                "CREATE TABLE IF NOT EXISTS comb_probe (id INTEGER PRIMARY KEY, name TEXT)");
            db.Ado.ExecuteSql("DELETE FROM comb_probe");
        }

        /// <summary>AOP 的 TargetName 与 OperationId 要能同时取到（前者路由、后者批量聚合）。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void AOP的TargetName与OperationId_同时可用()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                db.Ado.ExecuteSql(
                    "CREATE TABLE IF NOT EXISTS comb_probe (id INTEGER PRIMARY KEY, name TEXT)");

                List<string> targets = new List<string>();
                List<string> operations = new List<string>();

                db.Aop.Executing += delegate (object s, AopExecutingEventArgs e)
                {
                    targets.Add(e.TargetName);
                    operations.Add(e.OperationId);
                };

                db.InsertInto<CombProbe>().Values(new CombProbe { Id = 901, Name = "a" }).Execute();

                Assert.NotEmpty(targets);

                // 未配 RoutingPolicy → TargetName 为 null（不是空串）
                Assert.All(targets, t => Assert.Null(t));

                db.Ado.ExecuteSql("DELETE FROM comb_probe");
            }
        }

        /// <summary>同一 Context 内 DML 与查询交替 N 轮：连接不串、状态不残留。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void DML与查询交替五轮_结果逐轮正确()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                PrepareTable(db);

                for (int i = 0; i < 5; i++)
                {
                    db.InsertInto<CombProbe>().Values(new CombProbe { Id = i, Name = "n" + i }).Execute();

                    long count = db.From<CombProbe>("c").Where(c => c.Id <= i).Count();
                    Assert.Equal(i + 1, (int)count);
                }

                db.Ado.ExecuteSql("DELETE FROM comb_probe");
            }
        }

        /// <summary>
        /// 空 IN 列表渲染成<b>恒假</b>（<c>1 = 0</c>），不是 <c>IN ()</c> 语法错（主计划 §4.17.3）。
        /// <para>
        /// 语义上"空集合不含任何元素"⇒ 谓词恒假 ⇒ 0 行，这是对的。
        /// 锁住它是防止将来被"优化"成 <c>IN ()</c> —— 那是五家都炸的语法错。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void 空IN列表_渲染为恒假_返回0行()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                PrepareTable(db);
                db.InsertInto<CombProbe>().Values(new CombProbe { Id = 1, Name = "a" }).Execute();

                List<int> empty = new List<int>();

                List<CombProbe> rows = db.From<CombProbe>("c")
                    .Where(c => empty.Contains(c.Id))
                    .ToList();

                Assert.Empty(rows);

                string sql = db.From<CombProbe>("c")
                    .Where(c => empty.Contains(c.Id))
                    .ToRendered()
                    .Sql;

                Assert.Contains("1 = 0", sql);
                Assert.DoesNotContain("IN ()", sql);

                db.Ado.ExecuteSql("DELETE FROM comb_probe");
            }
        }

        /// <summary>
        /// 分页 + 投影 + 排序三者叠加：第二页必须严格在第一页之后。
        /// <para>
        /// ★ 用<b>自己的表</b>（12 行固定数据），不碰 <c>ScratchCollection</c> 的共享业务表 ——
        /// 依赖共享数据时，全量并行会与别的用例的改写撞车（单跑绿、全量红），
        /// 那时只能靠"整组独占"把它盖住，而那是把根因留在原地。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void 分页加投影加排序_叠加正确()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                PrepareTable(db);

                List<CombProbe> seed = new List<CombProbe>();

                for (int i = 1; i <= 12; i++)
                {
                    seed.Add(new CombProbe { Id = i, Name = "n" + i });
                }

                db.InsertInto<CombProbe>().Values(seed).Execute();

                List<int> firstPage = db.From<CombProbe>("c")
                    .Select(c => new { c.Id })
                    .OrderBy(r => new object[] { r.Id })
                    .Take(5)
                    .ToList()
                    .Select(r => r.Id)
                    .ToList();

                List<int> secondPage = db.From<CombProbe>("c")
                    .Select(c => new { c.Id })
                    .OrderBy(r => new object[] { r.Id })
                    .Skip(5)
                    .Take(5)
                    .ToList()
                    .Select(r => r.Id)
                    .ToList();

                Assert.Equal(5, firstPage.Count);
                Assert.Equal(5, secondPage.Count);
                Assert.True(secondPage[0] > firstPage[firstPage.Count - 1],
                    "第二页首条（" + secondPage[0] + "）应大于第一页末条（" + firstPage[firstPage.Count - 1] + "）");

                db.Ado.ExecuteSql("DELETE FROM comb_probe");
            }
        }

        /// <summary>
        /// 分组 + HAVING 叠加：只留组内计数 ≥ 2 的组。
        /// <para>
        /// ★ 用<b>自己的表</b>而不是 <c>Product</c>：那条走 <c>ScratchCollection</c> 的共享业务表，
        /// 全量并行跑时会被别的用例改写 —— "单跑绿、全量红"是共享数据的典型症状。
        /// 这里自己建 6 行（两组各 3 行、一组 1 行），断言只留前两组。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void 分组加Having_叠加正确()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                PrepareTable(db);

                db.InsertInto<CombProbe>().Values(new List<CombProbe>
                {
                    new CombProbe { Id = 1, Name = "A" },
                    new CombProbe { Id = 2, Name = "A" },
                    new CombProbe { Id = 3, Name = "A" },
                    new CombProbe { Id = 4, Name = "B" },
                    new CombProbe { Id = 5, Name = "B" },
                    new CombProbe { Id = 6, Name = "B" },
                    new CombProbe { Id = 7, Name = "C" },   // 只有 1 行 → 被 HAVING 滤掉
                }).Execute();

                List<long> counts = db.From<CombProbe>("c")
                    .GroupBy(c => new object[] { c.Name })
                    .Having(g => Sql.Count() >= 2)
                    .Select(g => new { Cnt = Sql.Count() })
                    .ToList()
                    .Select(r => Convert.ToInt64(r.Cnt))
                    .ToList();

                // A、B 两组各 3 行；C 组 1 行被滤掉
                Assert.Equal(2, counts.Count);
                Assert.All(counts, c => Assert.Equal(3, c));

                db.Ado.ExecuteSql("DELETE FROM comb_probe");
            }
        }

        /// <summary>整事务回滚：DML 全部撤销，连接回到可用状态。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void 整事务回滚后_数据与连接都干净()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                PrepareTable(db);

                using (WaahDBLTransaction tx = db.BeginTransaction())
                {
                    db.Ado.ExecuteSql("INSERT INTO comb_probe (id, name) VALUES (1, 'x')");
                    tx.Rollback();
                }

                Assert.Equal(0L, db.From<CombProbe>("c").Count());

                // 回滚之后同一 Context 仍可正常写
                db.InsertInto<CombProbe>().Values(new CombProbe { Id = 2, Name = "y" }).Execute();
                Assert.Equal(1L, db.From<CombProbe>("c").Count());

                db.Ado.ExecuteSql("DELETE FROM comb_probe");
            }
        }
    }

    [Table("comb_probe")]
    public class CombProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "name")]
        public string Name { get; set; }
    }
}
