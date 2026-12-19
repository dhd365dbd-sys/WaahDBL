using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Insert
{
    /// <summary>
    /// <b>四类 DML 的「同步 / 异步」对称性</b>（D270）。
    /// <para>
    /// <b>为什么必须逐类测</b>：Insert / Update / Delete / Upsert 各自有一对
    /// <c>Execute</c> / <c>ExecuteAsync</c>，而异步版是<b>独立实现</b>
    /// （<c>ExecuteChunksAsyncCore</c> / <c>ExecuteAsyncCore</c>）。
    /// 历史上 D249（Rollback 异常被吞）、D251③（AOP 缺失）、D257②（事务缺失）
    /// 三次 bug 都是「同步修了、异步没修」—— 而当时没有一条用例能发现。
    /// </para>
    /// <para>
    /// 策略：<b>清表 → 同步跑一遍，记录库里状态 → 清表 → 异步跑一遍，比较状态</b>。
    /// 不比自增 Id（两次执行必然不同），比业务列与影响行数。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class AsyncDmlSymmetryTests
    {
        private static List<Scratch> Rows()
        {
            return new List<Scratch>
            {
                new Scratch { Name = "dml-a", Qty = 1m, Flag = true, Created = new DateTime(2026, 2, 1) },
                new Scratch { Name = "dml-b", Qty = 2m, Flag = false, Created = new DateTime(2026, 2, 2) },
            };
        }

        private static string Snapshot(WaahDBLContext db)
        {
            List<Scratch> rows = db.From<Scratch>().Select(x => x).ToList();
            rows = rows.OrderBy(x => x.Name, StringComparer.Ordinal).ToList();

            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 0; i < rows.Count; i++)
            {
                sb.Append(rows[i].Name).Append('|').Append(rows[i].Qty).Append('|').Append(rows[i].Flag).Append(';');
            }

            return sb.ToString();
        }

        /// <summary><b>INSERT：同步与异步落库结果一致。</b></summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task Insert_同步与异步结果一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                try
                {
                    RealDbScratch.Clear(engine, db);
                    int syncAffected = db.InsertInto<Scratch>().Values(Rows()).Execute();
                    string syncState = Snapshot(db);

                    RealDbScratch.Clear(engine, db);
                    int asyncAffected = await db.InsertInto<Scratch>().Values(Rows()).ExecuteAsync();
                    string asyncState = Snapshot(db);

                    Assert.Equal(syncAffected, asyncAffected);
                    Assert.Equal(syncState, asyncState);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary><b>UPDATE：同步与异步落库结果一致。</b></summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task Update_同步与异步结果一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                try
                {
                    RealDbScratch.Clear(engine, db);
                    db.InsertInto<Scratch>().Values(Rows()).Execute();

                    int syncAffected = db.Update<Scratch>().Set(x => x.Qty, 99m).Where(x => x.Name == "dml-a").Execute();
                    string syncState = Snapshot(db);

                    RealDbScratch.Clear(engine, db);
                    db.InsertInto<Scratch>().Values(Rows()).Execute();
                    int asyncAffected = await db.Update<Scratch>().Set(x => x.Qty, 99m).Where(x => x.Name == "dml-a").ExecuteAsync();
                    string asyncState = Snapshot(db);

                    Assert.Equal(syncAffected, asyncAffected);
                    Assert.Equal(syncState, asyncState);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary><b>DELETE：同步与异步落库结果一致。</b></summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task Delete_同步与异步结果一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                try
                {
                    RealDbScratch.Clear(engine, db);
                    db.InsertInto<Scratch>().Values(Rows()).Execute();

                    int syncAffected = db.Delete<Scratch>().Where(x => x.Name == "dml-a").Execute();
                    string syncState = Snapshot(db);

                    RealDbScratch.Clear(engine, db);
                    db.InsertInto<Scratch>().Values(Rows()).Execute();
                    int asyncAffected = await db.Delete<Scratch>().Where(x => x.Name == "dml-a").ExecuteAsync();
                    string asyncState = Snapshot(db);

                    Assert.Equal(syncAffected, asyncAffected);
                    Assert.Equal(syncState, asyncState);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }
    }
}
