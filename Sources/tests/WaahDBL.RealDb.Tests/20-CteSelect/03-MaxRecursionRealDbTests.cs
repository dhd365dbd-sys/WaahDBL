using System;
using System.Collections.Generic;
using System.Globalization;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.CteSelect
{
    /// <summary>
    /// <c>ctes["x"].WithMaxRecursion(n)</c> 的真库验证（<b>D235</b>）。
    /// <para>
    /// 它要解决的正是 <see cref="CteRecursionLimitTests"/> 锁住的那个边界：
    /// 同一段递归在 PG / Oracle / SQLite 能跑 1000+ 层，在 <b>SQL Server 默认只给 100 层</b>。
    /// </para>
    /// <para>
    /// ★ <b>对照关系（必须有，否则测不出真效果）</b>：
    /// <list type="bullet">
    /// <item><b>SQL Server</b>：150 层不设 → 报 <c>maximum recursion 100</c>（见上一条测试）；
    ///   设 <c>WithMaxRecursion(200)</c> → 150 行；设 <c>0</c>（无上限）→ 1100 行。</item>
    /// <item><b>MySQL</b>：上限是会话变量 <c>@@cte_max_recursion_depth</c>（默认 1000），
    ///   没有语句写法 ⇒ 本调用<b>构建期否决</b>；不调用则照常（<c>1110 层</c>会报 1001 次迭代中止）。</item>
    /// <item><b>PG / Oracle / SQLite</b>：无上限 ⇒ 本调用是<b>无操作</b>，1100 层照样通过。</item>
    /// </list>
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class CteMaxRecursionRealDbTests
    {
        private const int ChainStart = 1000;

        /// <summary>跨过 SQL Server 的 100 与 MySQL 的 1000，够证明「上限真的变了 / 真的没有」。</summary>
        private const int DeepChain = 1100;

        // ═══════════════ SQL Server：唯一有语句级选项的一家 ═══════════════

        /// <summary>
        /// <b>150 层 + <c>WithMaxRecursion(200)</c> ⇒ 成功返回 150 行</b>。
        /// <para>
        /// 与 <see cref="CteRecursionLimitTests.递归CTE_150层_SQLServer撞默认上限其余成功"/>
        /// 是<b>同一段 SQL</b>，唯一差别就是这一行调用 —— 那条红、这条绿，才证明是这个 API 起的作用。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 设置上限后_150层能跑(DbEngine engine)
        {
            if (engine == DbEngine.MySql)
            {
                // MySQL 上这个调用本身就会抛（会话级上限，语句层表达不了）——
                // 由 MySql_声明上限_构建期否决 单独覆盖，这里不重复。
                return;
            }

            withChain(engine, 150, delegate(CteBody body) { body.WithMaxRecursion(200); },
                delegate(int rows)
                {
                    // SS 现在能跑满 150；PG / Oracle / SQLite 本来就能（本调用是无操作）。
                    Assert.Equal(150, rows);
                });
        }

        /// <summary>
        /// <b><c>0</c> = 无上限</b>（SQL Server 自己的约定）：1100 层直接通过。
        /// <para>
        /// 这条同时证明「<c>MAXRECURSION 0</c> 不是「限制 0 层」」—— 一个很容易写反的语义。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 上限为零_表示无限制_1100层能跑(DbEngine engine)
        {
            if (engine == DbEngine.MySql)
            {
                return;   // MySQL 无法表达，见 MySql_声明上限_构建期否决
            }

            withChain(engine, DeepChain, delegate(CteBody body) { body.WithMaxRecursion(0); },
                delegate(int rows)
                {
                    Assert.Equal(DeepChain, rows);
                });
        }

        // ═══════════════ MySQL：只能按会话设 ⇒ 构建期否决 ═══════════════

        /// <summary>
        /// <b>MySQL 上调用即构建期抛</b>：它的上限是会话变量，不是语句级选项。
        /// <para>
        /// 判据是「能不能在 SQL 里表达」：能 ⇒ 渲染（SS）；没有这个限制 ⇒ 无操作（PG/Oracle/SQLite）；
        /// <b>有限制但表达不了</b> ⇒ 否决。静默忽略最坏 —— 用户以为已生效，实际在 1001 层炸。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.MySql)]
        public void MySql_声明上限_构建期否决()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.MySql))
            {
                RealDbTreeScratch.Recreate(DbEngine.MySql, db);
                try
                {
                    CteSet<BomCteRow> ctes = BuildChain(db, "chain_mysql");

                    NotSupportedException ex = Assert.Throws<NotSupportedException>(
                        delegate { ctes["chain_mysql"].WithMaxRecursion(500); });

                    Assert.Equal("CTE 递归深度上限", ex.Feature);
                    Assert.Contains("cte_max_recursion_depth", ex.Message);
                }
                finally
                {
                    RealDbTreeScratch.Drop(DbEngine.MySql, db);
                }
            }
        }

        /// <summary>
        /// <b>MySQL 的默认上限是 1000</b>（不是「无上限」）—— 与
        /// <see cref="CteRecursionLimitTests.递归CTE_恰好100层_五家都能跑"/> 凑成一组：
        /// 100 层过、1100 层撞 1000，说明上限确实存在且位置不同。
        /// </summary>
        [RealDbFact(DbEngine.MySql)]
        public void MySql_默认上限是1000_1100层被拒()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.MySql))
            {
                RealDbTreeScratch.Recreate(DbEngine.MySql, db);
                try
                {
                    Seed(db, DeepChain);

                    CteSet<BomCteRow> ctes = BuildChain(db, "chain_my");

                    System.Data.Common.DbException ex =
                        Assert.ThrowsAny<System.Data.Common.DbException>(
                            delegate { db.From<BomCteRow>(ctes["chain_my", "x"]).Count(); });

                    Assert.Contains("1001", ex.Message);
                    Assert.Contains("cte_max_recursion_depth", ex.Message);
                }
                finally
                {
                    Cleanup(db);
                    RealDbTreeScratch.Drop(DbEngine.MySql, db);
                }
            }
        }

        /// <summary>递归 CTE + 计数；<paramref name="configure"/> 用来挂 <c>WithMaxRecursion</c>。</summary>
        private static void withChain(
            DbEngine engine, int depth, Action<CteBody> configure, Action<int> assert)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbTreeScratch.Recreate(engine, db);
                try
                {
                    Seed(db, depth);

                    CteSet<BomCteRow> ctes = BuildChain(db, "chain_mr");
                    configure(ctes["chain_mr"]);

                    int rows = (int)db.From<BomCteRow>(ctes["chain_mr", "x"]).Count();
                    assert(rows);
                }
                finally
                {
                    Cleanup(db);
                    RealDbTreeScratch.Drop(engine, db);
                }
            }
        }

        private static CteSet<BomCteRow> BuildChain(WaahDBLContext db, string name)
        {
            CteSet<BomCteRow> ctes = db.Ctes<BomCteRow>(name);

            ctes[name].Body = db.From<BomTable>("b")
                .Where<BomTable>(b => b.Id == ChainStart)
                .Select<BomTable, BomCteRow>(b => new BomCteRow
                {
                    Id = b.Id,
                    Level = 1
                });

            ctes[name].UnionAll(
                db.From<BomTable, BomCteRow>(db["c"], ctes[name, "t"])
                    .InnerJoin<BomTable, BomCteRow>((c, t) => c.ParentId == t.Id)
                    .Select<BomTable, BomCteRow, BomCteRow>((c, t) => new BomCteRow
                    {
                        Id = c.Id,
                        Level = t.Level + 1
                    }));

            return ctes;
        }

        /// <summary>在树表尾部接一条 <paramref name="count"/> 节的链（链首 = <see cref="ChainStart"/>）。</summary>
        private static void Seed(WaahDBLContext db, int count)
        {
            string table = QualifiedTable(db);

            for (int i = 0; i < count; i++)
            {
                int id = ChainStart + i;
                string parent = i == 0
                    ? "NULL"
                    : (ChainStart + i - 1).ToString(CultureInfo.InvariantCulture);

                db.Ado.ExecuteSql(
                    "INSERT INTO " + table + " (" + Quote(db, "id") + ", " + Quote(db, "parent_id")
                    + ", " + Quote(db, "name") + ", " + Quote(db, "qty") + ") VALUES ("
                    + id.ToString(CultureInfo.InvariantCulture) + ", " + parent + ", 'chain', 0)");
            }
        }

        private static void Cleanup(WaahDBLContext db)
        {
            db.Ado.ExecuteSql("DELETE FROM " + QualifiedTable(db)
                + " WHERE " + Quote(db, "id") + " >= " + ChainStart);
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
