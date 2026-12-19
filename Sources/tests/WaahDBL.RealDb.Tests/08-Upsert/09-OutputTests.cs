using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Execution;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Upsert
{
    /// <summary>
    /// <b>UPSERT 的 OUTPUT / RETURNING</b>（D261）。
    /// <para>
    /// Insert / Update / Delete 三者都能回读受影响的行，唯独「插或改」这条没有 —— 而它最需要：
    /// 调用方往往要知道<b>这一行究竟是新插的还是被更新的</b>，或者要拿回数据库侧的取值
    /// （自增、默认值、触发器改过的列、`ON CONFLICT` 里算出来的结果）。
    /// </para>
    /// <para>
    /// 支持范围与三者一致：SQL Server（<c>MERGE ... OUTPUT</c>）/ PostgreSQL / SQLite（<c>RETURNING</c>）；
    /// MySQL 的 <c>ON DUPLICATE KEY UPDATE</c> 与 Oracle 的 MERGE 都不回读结果集 ⇒ <b>构建期否决</b>。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class UpsertOutputTests
    {
        private static bool SupportsOutput(DbEngine engine)
        {
            return engine == DbEngine.SqlServer || engine == DbEngine.PostgreSql || engine == DbEngine.Sqlite;
        }

        /// <summary><b>新插入的行要能回读。</b></summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 新插入_Output回读写入后的行(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    if (!SupportsOutput(engine))
                    {
                        Assert.Throws<NotSupportedException>(delegate
                        {
                            db.Upsert<UpsertScratch>()
                                .Values(new UpsertScratch { LotNo = "LOT-OUT-1", Seq = 1, Qty = 1m, Remark = "a" })
                                .On(x => new { x.LotNo, x.Seq })
                                .Output(x => new UpsertScratch { LotNo = x.LotNo, Qty = x.Qty })
                                .ToList();
                        });

                        return;
                    }

                    var rows = db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch { LotNo = "LOT-OUT-1", Seq = 1, Qty = 7m, Remark = "a" })
                        .On(x => new { x.LotNo, x.Seq })
                        .Output(x => new { x.LotNo, x.Qty })
                        .ToList();

                    Assert.Single(rows);
                    Assert.Equal("LOT-OUT-1", rows[0].LotNo);
                    Assert.Equal(7m, rows[0].Qty);
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>整行投影 <c>Output(x =&gt; x)</c> 要返回整个实体。</b>
        /// <para>
        /// 这条抓的是一个<b>一直存在、但从没被用过</b>的路径：整行通配在
        /// <c>OutputProjectionParser</c> 里把 <c>ResultProperties</c> 设成了 <c>null</c>，
        /// 而 <c>null</c> 在物化里表示「标量投影（取第 0 列）」——
        /// 于是它把第一列（<c>lot_no</c> 的 string）强转成整个实体类型，
        /// 抛 <c>InvalidCastException</c>。Insert / Update / Delete 的整行投影同样坏着。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 整行投影_返回整个实体(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    if (!SupportsOutput(engine))
                    {
                        return;
                    }

                    List<UpsertScratch> rows = db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch { LotNo = "LOT-WHOLE", Seq = 1, Qty = 3m, Remark = "w" })
                        .On(x => new { x.LotNo, x.Seq })
                        .Output(x => x)
                        .ToList();

                    Assert.Single(rows);
                    Assert.Equal("LOT-WHOLE", rows[0].LotNo);
                    Assert.Equal(3m, rows[0].Qty);
                    Assert.Equal("w", rows[0].Remark);
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b><c>Output</c> 参与用户显式事务：能回滚。</b>
        /// <para>
        /// 这条确认了两个方向：① <c>ToList()</c> 用的是<b>当前连接/事务</b>（不会另开一条）；
        /// ② 回读成功后外层 <c>Rollback</c> 依然生效 —— 数据不会因为「已经读到了」就落库。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Output在用户事务内_能回滚(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    if (!SupportsOutput(engine))
                    {
                        return;
                    }

                    int readBack;

                    using (WaahDBLTransaction transaction = db.BeginTransaction())
                    {
                        var rows = db.Upsert<UpsertScratch>()
                            .Values(new UpsertScratch { LotNo = "LOT-TX", Seq = 1, Qty = 1m, Remark = "r" })
                            .On(x => new { x.LotNo, x.Seq })
                            .Output(x => new { x.Qty })
                            .ToList();

                        readBack = rows.Count;

                        // 事务内能看到（同一连接）。
                        Assert.Equal(1, db.From<UpsertScratch>().Where(x => x.LotNo == "LOT-TX").Count());

                        transaction.Rollback();
                    }

                    // 回读成功 ≠ 已提交。
                    Assert.Equal(1, readBack);
                    Assert.Equal(0, db.From<UpsertScratch>().Where(x => x.LotNo == "LOT-TX").Count());
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b><c>Output</c> 回读的是「数据库真正写进去的值」，不是客户端算的。</b>
        /// <para>
        /// <c>WhenMatched((e, i) =&gt; new { Qty = e.Qty + i.Qty })</c> 的新值是<b>在库内算出来</b>的
        /// （<c>SET qty = qty + EXCLUDED.qty</c>）。如果 <c>Output</c> 返回的是客户端那条实体的值，
        /// 这里会得到 5（源值）而不是 15（旧 10 + 新 5）—— 这类错误极难在业务侧察觉。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Output回读的是库内计算后的值(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    if (!SupportsOutput(engine))
                    {
                        return;
                    }

                    db.InsertInto<UpsertScratch>()
                        .Values(new List<UpsertScratch>
                        {
                            new UpsertScratch { LotNo = "LOT-CALC", Seq = 1, Qty = 10m, Remark = "r" }
                        })
                        .Execute();

                    var rows = db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch { LotNo = "LOT-CALC", Seq = 1, Qty = 5m, Remark = "r" })
                        .On(x => new { x.LotNo, x.Seq })
                        .WhenMatched((existing, incoming) => new UpsertScratch
                        {
                            Qty = existing.Qty + incoming.Qty
                        })
                        .Output(x => new { x.Qty })
                        .ToList();

                    Assert.Single(rows);

                    // 10 + 5 = 15（库内算的）；如果回读到 5 或 10，说明取值来源错了。
                    Assert.Equal(15m, rows[0].Qty);
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>混合场景：同一批里既有冲突行（走 UPDATE）又有新行（走 INSERT）。</b>
        /// <para>
        /// 这是 upsert 最真实的用法，也是三条渲染路径差异最大的地方：
        /// PG/SQLite 的 <c>ON CONFLICT</c> 与 SS 的 <c>MERGE</c> 必须<b>两种分支都产出 OUTPUT</b>。
        /// 只测「全冲突」或「全新」，会漏掉「两条分支都走」的情况。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 混合批次_冲突与新插都要回读(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    if (!SupportsOutput(engine))
                    {
                        return;
                    }

                    db.InsertInto<UpsertScratch>()
                        .Values(new List<UpsertScratch>
                        {
                            new UpsertScratch { LotNo = "LOT-MIX-A", Seq = 1, Qty = 10m, Remark = "old-a" }
                        })
                        .Execute();

                    var rows = db.Upsert<UpsertScratch>()
                        .Values(new List<UpsertScratch>
                        {
                            // 冲突行：会被更新成 99。
                            new UpsertScratch { LotNo = "LOT-MIX-A", Seq = 1, Qty = 99m, Remark = "new-a" },
                            // 新行：会被插入。
                            new UpsertScratch { LotNo = "LOT-MIX-B", Seq = 1, Qty = 7m, Remark = "new-b" },
                        })
                        .On(x => new { x.LotNo, x.Seq })
                        .Output(x => new { x.LotNo, x.Qty })
                        .ToList();

                    Assert.Equal(2, rows.Count);

                    Dictionary<string, decimal> byKey = new Dictionary<string, decimal>();
                    for (int i = 0; i < rows.Count; i++)
                    {
                        byKey[rows[i].LotNo] = rows[i].Qty;
                    }

                    // 冲突行走 UPDATE 分支 ⇒ 回读的是更新后的值。
                    Assert.Equal(99m, byKey["LOT-MIX-A"]);
                    // 新行走 INSERT 分支 ⇒ 回读的是插入的值。
                    Assert.Equal(7m, byKey["LOT-MIX-B"]);

                    // 库里也确实是这样。
                    Assert.Equal(99m, db.From<UpsertScratch>().Where(x => x.LotNo == "LOT-MIX-A").First().Qty);
                    Assert.Equal(7m, db.From<UpsertScratch>().Where(x => x.LotNo == "LOT-MIX-B").First().Qty);
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>多行 upsert 时返回的行数必须与写入的行数一致。</b>
        /// <para>
        /// 这条守的是「有没有丢行」：<c>RETURNING</c> / <c>OUTPUT</c> 的<b>顺序</b>不作保证
        /// （PG 文档明确 "The order of the rows is not guaranteed"），但<b>数量</b>必须对得上。
        /// 顺序不对可以用业务键自己排，数量不对就是丢数据。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 多行Output_行数守恒(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    if (!SupportsOutput(engine))
                    {
                        return;
                    }

                    List<UpsertScratch> input = new List<UpsertScratch>
                    {
                        new UpsertScratch { LotNo = "LOT-M1", Seq = 1, Qty = 1m, Remark = "a" },
                        new UpsertScratch { LotNo = "LOT-M2", Seq = 1, Qty = 2m, Remark = "b" },
                        new UpsertScratch { LotNo = "LOT-M3", Seq = 1, Qty = 3m, Remark = "c" },
                    };

                    var rows = db.Upsert<UpsertScratch>()
                        .Values(input)
                        .On(x => new { x.LotNo, x.Seq })
                        .Output(x => new { x.LotNo, x.Qty })
                        .ToList();

                    Assert.Equal(input.Count, rows.Count);

                    // 按业务键核对内容（不依赖返回顺序）。
                    Dictionary<string, decimal> byKey = new Dictionary<string, decimal>();
                    for (int i = 0; i < rows.Count; i++)
                    {
                        byKey[rows[i].LotNo] = rows[i].Qty;
                    }

                    Assert.Equal(1m, byKey["LOT-M1"]);
                    Assert.Equal(2m, byKey["LOT-M2"]);
                    Assert.Equal(3m, byKey["LOT-M3"]);
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary><b>冲突更新时也要回读（这是 UPSERT 与 INSERT 的差别所在）。</b></summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 冲突更新_Output回读更新后的行(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbUpsertScratch.EnsureExists(engine, db);
                try
                {
                    if (!SupportsOutput(engine))
                    {
                        return;
                    }

                    // 先插一行。
                    db.InsertInto<UpsertScratch>()
                        .Values(new List<UpsertScratch>
                        {
                            new UpsertScratch { LotNo = "LOT-OUT-2", Seq = 1, Qty = 10m, Remark = "old" }
                        })
                        .Execute();

                    // 再 upsert 同键（走冲突更新分支）。
                    var rows = db.Upsert<UpsertScratch>()
                        .Values(new UpsertScratch { LotNo = "LOT-OUT-2", Seq = 1, Qty = 99m, Remark = "new" })
                        .On(x => new { x.LotNo, x.Seq })
                        .Output(x => new UpsertScratch { Qty = x.Qty, Remark = x.Remark })
                        .ToList();

                    Assert.Single(rows);
                    Assert.Equal(99m, rows[0].Qty);
                    Assert.Equal("new", rows[0].Remark);
                }
                finally
                {
                    RealDbUpsertScratch.Drop(engine, db);
                }
            }
        }
    }
}
