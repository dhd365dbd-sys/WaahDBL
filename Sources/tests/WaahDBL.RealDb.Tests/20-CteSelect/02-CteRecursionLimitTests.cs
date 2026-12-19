using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.CteSelect
{
    /// <summary>
    /// <b>递归 CTE 的方言上限</b>（2026-11-11 真库实测）。
    /// <para>
    /// ★ <b>这不是守卫，是「现状锁」</b>：同一段递归 CTE 返回 150 行，
    /// PostgreSQL / MySQL / Oracle / SQLite 全部成功，<b>SQL Server 报错</b>
    /// （<c>The maximum recursion 100 has been exhausted before statement completion</c>）。
    /// 默认上限 100 是 SQL Server 自己的行为，本库既不拦也不改 ——
    /// 把这条钉成断言，是为了让「将来要不要加 <c>OPTION (MAXRECURSION n)</c>」这个决定
    /// 有个会红的入口，而不是靠人记着。
    /// </para>
    /// <para>
    /// <b>为什么值得记一笔</b>：这是「同一份代码在四家能跑、在一家跑不起来」的典型形态，
    /// 而且<b>只在大数据量下暴露</b> —— 开发期的 7 层 BOM 树永远碰不到。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class CteRecursionLimitTests
    {
        /// <summary>链长：超过 SQL Server 的默认 100，足够触发它，又不至于让别的库变慢。</summary>
        private const int ChainLength = 150;

        /// <summary>链的起始 id（避开树节点的 1..7）。</summary>
        private const int ChainStart = 1000;

        /// <summary>
        /// <b>150 层链式递归</b>：SQL Server 撞默认 <c>MAXRECURSION 100</c>；其余四家返回 150 行。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 递归CTE_150层_SQLServer撞默认上限其余成功(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbTreeScratch.Recreate(engine, db);

                try
                {
                    SeedChain(db, ChainLength);

                    Func<int> run = delegate
                    {
                        CteSet<BomCteRow> ctes = db.Ctes<BomCteRow>("chain");

                        ctes["chain"].Body = db.From<BomTable>("b")
                            .Where<BomTable>(b => b.Id == ChainStart)
                            .Select<BomTable, BomCteRow>(b => new BomCteRow
                            {
                                Id = b.Id,
                                Level = 1
                            });

                        ctes["chain"].UnionAll(
                            db.From<BomTable, BomCteRow>(db["c"], ctes["chain", "t"])
                                .InnerJoin<BomTable, BomCteRow>((c, t) => c.ParentId == t.Id)
                                .Select<BomTable, BomCteRow, BomCteRow>((c, t) => new BomCteRow
                                {
                                    Id = c.Id,
                                    Level = t.Level + 1
                                }));

                        return (int)db.From<BomCteRow>(ctes["chain", "x"]).Count();
                    };

                    if (engine == DbEngine.SqlServer)
                    {
                        // ★ 现状锁：默认上限 100 ⇒ 150 层必报错。
                        System.Data.Common.DbException ex =
                            Assert.ThrowsAny<System.Data.Common.DbException>(delegate { run(); });

                        // 报文里点名 MAXRECURSION / 100，避免「反正抛了个错」蒙混过关。
                        Assert.Contains("recursion 100", ex.Message);

                        // 且这条与「语法错了」不同：100 层以内是能跑通的（见下一条断言）。
                        return;
                    }

                    // 其余四家没有默认上限。
                    Assert.Equal(ChainLength, run());
                }
                finally
                {
                    try
                    {
                        db.Ado.ExecuteSql("DELETE FROM " + QualifiedTable(db)
                            + " WHERE " + Quote(db, "id") + " >= " + ChainStart);
                    }
                    finally
                    {
                        RealDbTreeScratch.Drop(engine, db);
                    }
                }
            }
        }

        /// <summary>
        /// <b>100 层整（恰好在 SQL Server 默认上限内）五家都能跑</b> —— 与上一条配对，
        /// 证明失败原因确实是「超过 100」而不是「这种写法 SS 不支持」。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 递归CTE_恰好100层_五家都能跑(DbEngine engine)
        {
            const int Depth = 100;

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbTreeScratch.Recreate(engine, db);

                try
                {
                    SeedChain(db, Depth);

                    CteSet<BomCteRow> ctes = db.Ctes<BomCteRow>("chain100");

                    ctes["chain100"].Body = db.From<BomTable>("b")
                        .Where<BomTable>(b => b.Id == ChainStart)
                        .Select<BomTable, BomCteRow>(b => new BomCteRow
                        {
                            Id = b.Id,
                            Level = 1
                        });

                    ctes["chain100"].UnionAll(
                        db.From<BomTable, BomCteRow>(db["c"], ctes["chain100", "t"])
                            .InnerJoin<BomTable, BomCteRow>((c, t) => c.ParentId == t.Id)
                            .Select<BomTable, BomCteRow, BomCteRow>((c, t) => new BomCteRow
                            {
                                Id = c.Id,
                                Level = t.Level + 1
                            }));

                    Func<int> run = delegate
                    {
                        return (int)db.From<BomCteRow>(ctes["chain100", "x"]).Count();
                    };

                    Assert.Equal(Depth, run());
                }
                finally
                {
                    try
                    {
                        db.Ado.ExecuteSql("DELETE FROM " + QualifiedTable(db)
                            + " WHERE " + Quote(db, "id") + " >= " + ChainStart);
                    }
                    finally
                    {
                        RealDbTreeScratch.Drop(engine, db);
                    }
                }
            }
        }

        /// <summary>在树表尾部接一条链：<c>ChainStart</c> 为根，依次向下 <c>parent_id</c> 相连。</summary>
        private static void SeedChain(WaahDBLContext db, int length)
        {
            string table = QualifiedTable(db);

            for (int i = 0; i < length; i++)
            {
                int id = ChainStart + i;
                string parent = i == 0
                    ? "NULL"
                    : (ChainStart + i - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

                db.Ado.ExecuteSql(
                    "INSERT INTO " + table + " (" + Quote(db, "id") + ", " + Quote(db, "parent_id")
                    + ", " + Quote(db, "name") + ", " + Quote(db, "qty") + ") VALUES ("
                    + id.ToString(System.Globalization.CultureInfo.InvariantCulture) + ", " + parent
                    + ", 'chain', 0)");
            }
        }

        private static string QualifiedTable(WaahDBLContext db)
        {
            if (db.Dialect.Name == "Oracle" || db.Dialect.Name == "Sqlite")
            {
                return db.Dialect.QuoteIdentifier("waahdbltest_" + RealDbTreeScratch.TableName);
            }

            return db.Dialect.QuoteIdentifier(RealDbTargets.TestSchema) + "."
                + db.Dialect.QuoteIdentifier(RealDbTreeScratch.TableName);
        }

        private static string Quote(WaahDBLContext db, string name)
        {
            return db.Dialect.QuoteIdentifier(name);
        }
    }
}
