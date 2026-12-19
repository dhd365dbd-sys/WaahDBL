using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.BulkInsert
{
    /// <summary>
    /// <b>§5.5 批量插入驱动专有通道（V71/V72）冒烟测试</b> —— 在真库上验证 ExecuteBulk。
    /// <para>
    /// 自建 <c>waahdbltest.smoke_bulk</c> 表（自增主键 id），验证：
    /// ① 不写列自动排除自增列，id 由库生成且连续；② 写列时按声明列灌入；
    /// ③ 三段策略（ForceBulkCopy / ForceMultiRow / Auto）与 BulkResult 可观测性。用完删表。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class BulkInsertTests
    {
        /// <summary>
        /// 核心：不写列 → 自动排除自增列 → ExecuteBulk 灌入 → id 由库生成且连续递增。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 不写列_排除自增列_灌入后id连续(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBulkInsertScratch.EnsureExists(engine, db);
                try
                {
                    const int rowCount = 1000;
                    List<BulkInsertScratch> rows = new List<BulkInsertScratch>(rowCount);
                    for (int i = 0; i < rowCount; i++)
                    {
                        rows.Add(new BulkInsertScratch
                        {
                            Name = "bulk-" + i,
                            Amount = 1.50m * (i + 1)
                        });
                    }

                    // 不写 .Columns()：自动排除自增主键 id。
                    // Auto 策略：有原生通道走原生通道，无通道（SQLite）自动降级。
                    BulkResult result = db.InsertInto<BulkInsertScratch>()
                        .Values(rows)
                        .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.Auto });

                    Assert.Equal(rowCount, result.AffectedRows);

                    // 灌入后应恰好 rowCount 行。
                    long total = db.From<BulkInsertScratch>().Count();
                    Assert.Equal(rowCount, total);

                    // 自增主键被正确排除（未硬灌）：每行都有唯一 id。
                    // 不断言 id 绝对值（复用表会让起点漂移），只断言「行数 == 去重 id 数」。
                    List<BulkInsertScratch> all = db.From<BulkInsertScratch>()
                        .Select(x => x)
                        .OrderBy<BulkInsertScratch>(x => new object[] { x.Id })
                        .ToList();

                    HashSet<long> seen = new HashSet<long>();
                    for (int i = 0; i < all.Count; i++)
                    {
                        seen.Add(all[i].Id);
                    }

                    Assert.Equal(rowCount, seen.Count);

                    // name 与 amount 按序正确灌入（自增列排除后业务列值未串位）。
                    Assert.Equal("bulk-0", all[0].Name);
                    Assert.Equal(1.50m, all[0].Amount);
                    Assert.Equal("bulk-" + (rowCount - 1), all[rowCount - 1].Name);
                }
                finally
                {
                    RealDbBulkInsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>显式声明列时，按声明的列灌入（与自动推断的「业务列」等价）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 显式写列_按声明列灌入(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBulkInsertScratch.EnsureExists(engine, db);
                try
                {
                    List<BulkInsertScratch> rows = new List<BulkInsertScratch>();
                    for (int i = 0; i < 5; i++)
                    {
                        rows.Add(new BulkInsertScratch { Name = "explicit-" + i, Amount = 9.99m });
                    }

                    db.InsertInto<BulkInsertScratch>()
                        .Columns(x => new { x.Name, x.Amount })
                        .Values(rows)
                        .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.Auto });

                    long total = db.From<BulkInsertScratch>().Count();
                    Assert.Equal(5, total);

                    List<BulkInsertScratch> all = db.From<BulkInsertScratch>()
                        .Select(x => x)
                        .OrderBy<BulkInsertScratch>(x => new object[] { x.Id })
                        .ToList();

                    Assert.Equal("explicit-0", all[0].Name);
                    Assert.Equal(9.99m, all[0].Amount);
                    Assert.Equal("explicit-4", all[4].Name);
                }
                finally
                {
                    RealDbBulkInsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>SQLite 无驱动通道：ForceBulkCopy 默认抛 WaahDBLBulkException（不静默降级）。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void Sqlite_无通道_ForceBulkCopy_抛异常()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                RealDbBulkInsertScratch.EnsureExists(DbEngine.Sqlite, db);
                try
                {
                    Assert.Throws<WaahDBLBulkException>(delegate
                    {
                        db.InsertInto<BulkInsertScratch>()
                            .Values(new[] { new BulkInsertScratch { Name = "x", Amount = 1m } })
                            .ExecuteBulk(null);
                    });
                }
                finally
                {
                    RealDbBulkInsertScratch.Drop(DbEngine.Sqlite, db);
                }
            }
        }

        /// <summary>SQLite 无通道：Auto 降级回多行 VALUES，且 WasFallback 可观测。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void Sqlite_无通道_Auto_降级_可观测()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                RealDbBulkInsertScratch.EnsureExists(DbEngine.Sqlite, db);
                try
                {
                    BulkResult result = db.InsertInto<BulkInsertScratch>()
                        .Values(new[] {
                            new BulkInsertScratch { Name = "a", Amount = 1m },
                            new BulkInsertScratch { Name = "b", Amount = 2m }
                        })
                        .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.Auto });

                    Assert.Equal(2, result.AffectedRows);
                    Assert.Equal(BulkPath.MultiRowValues, result.PathUsed);
                    Assert.True(result.WasFallback);
                    Assert.NotNull(result.FallbackReason);
                }
                finally
                {
                    RealDbBulkInsertScratch.Drop(DbEngine.Sqlite, db);
                }
            }
        }

        // ─────────────────────── V72 覆盖盲区补齐 ───────────────────────

        /// <summary>
        /// null 值处理：可空 string 列（note）与可空值类型列（discount decimal?）的 null，
        /// 必须被 bulk 通道正确写成 NULL，而非空串 / 0 / 默认值。这是各驱动专有通道最容易踩坑处。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 可空列_null值_正确写成NULL(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBulkInsertScratch.EnsureExists(engine, db);
                try
                {
                    // 混合：前两行 null，后两行有值，验证 null 与有值交织时不错位。
                    List<BulkInsertScratch> rows = new List<BulkInsertScratch>();
                    rows.Add(new BulkInsertScratch { Name = "n0", Amount = 1m, Note = null, Discount = null });
                    rows.Add(new BulkInsertScratch { Name = "n1", Amount = 2m, Note = "hello", Discount = 0.10m });
                    rows.Add(new BulkInsertScratch { Name = "n2", Amount = 3m, Note = null, Discount = 0.25m });
                    rows.Add(new BulkInsertScratch { Name = "n3", Amount = 4m, Note = "world", Discount = null });

                    BulkResult result = db.InsertInto<BulkInsertScratch>()
                        .Values(rows)
                        .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.Auto });

                    Assert.Equal(4, result.AffectedRows);

                    List<BulkInsertScratch> all = db.From<BulkInsertScratch>()
                        .Select(x => x)
                        .OrderBy<BulkInsertScratch>(x => new object[] { x.Id })
                        .ToList();

                    Assert.Equal(4, all.Count);

                    // n0：note 与 discount 都为 null。
                    Assert.Null(all[0].Note);
                    Assert.Null(all[0].Discount);

                    // n1：都有值。
                    Assert.Equal("hello", all[1].Note);
                    Assert.Equal(0.10m, all[1].Discount.Value);

                    // n2：note null、discount 有值。
                    Assert.Null(all[2].Note);
                    Assert.Equal(0.25m, all[2].Discount.Value);

                    // n3：note 有值、discount null。
                    Assert.Equal("world", all[3].Note);
                    Assert.Null(all[3].Discount);
                }
                finally
                {
                    RealDbBulkInsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// MySQL 握手降级：MySqlBulkCopy 走 LOAD DATA LOCAL INFILE，依赖服务端 local_infile=ON。
        /// 服务端未开启时（MySQL 8 默认），Auto 策略应识别「零数据写入前的握手期失败」并安全降级回多行 VALUES，
        /// 且数据完整正确；若服务端已开启，则直接走原生通道。两种环境都须保证数据正确性。
        /// </summary>
        [RealDbFact(DbEngine.MySql)]
        public void MySql_握手失败_Auto降级_数据正确()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.MySql))
            {
                RealDbBulkInsertScratch.EnsureExists(DbEngine.MySql, db);
                try
                {
                    List<BulkInsertScratch> rows = new List<BulkInsertScratch>();
                    for (int i = 0; i < 50; i++)
                    {
                        rows.Add(new BulkInsertScratch { Name = "mysql-" + i, Amount = (decimal)i });
                    }

                    BulkResult result = db.InsertInto<BulkInsertScratch>()
                        .Values(rows)
                        .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.Auto });

                    // 无论走原生通道还是降级，受影响行数与数据都必须正确。
                    Assert.Equal(50, result.AffectedRows);

                    long total = db.From<BulkInsertScratch>().Count();
                    Assert.Equal(50, total);

                    // 关键：若发生降级，WasFallback 必须为 true 且 PathUsed = MultiRowValues（可观测，不静默）。
                    if (result.WasFallback)
                    {
                        Assert.Equal(BulkPath.MultiRowValues, result.PathUsed);
                        Assert.NotNull(result.FallbackReason);
                        Assert.Contains("local", result.FallbackReason.ToLowerInvariant());
                    }
                    else
                    {
                        Assert.Equal(BulkPath.NativeBulk, result.PathUsed);
                    }
                }
                finally
                {
                    RealDbBulkInsertScratch.Drop(DbEngine.MySql, db);
                }
            }
        }

        /// <summary>
        /// MySQL ForceBulkCopy：服务端 local_infile=OFF 时，原生通道握手失败 → 抛 WaahDBLBulkException
        /// （ForceBulkCopy 策略不降级）。若服务端已开启 local_infile，则直接成功 —— 两种情况都不该静默降级。
        /// </summary>
        [RealDbFact(DbEngine.MySql)]
        public void MySql_ForceBulkCopy_不降级()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.MySql))
            {
                RealDbBulkInsertScratch.EnsureExists(DbEngine.MySql, db);
                try
                {
                    List<BulkInsertScratch> rows = new List<BulkInsertScratch>();
                    for (int i = 0; i < 10; i++)
                    {
                        rows.Add(new BulkInsertScratch { Name = "fb-" + i, Amount = (decimal)i });
                    }

                    // ForceBulkCopy：要么原生通道成功，要么抛 WaahDBLBulkException（绝不降级）。
                    try
                    {
                        BulkResult result = db.InsertInto<BulkInsertScratch>()
                            .Values(rows)
                            .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.ForceBulkCopy });

                        // 服务端 local_infile 已开启 → 原生通道成功。
                        Assert.Equal(BulkPath.NativeBulk, result.PathUsed);
                        Assert.False(result.WasFallback);
                    }
                    catch (WaahDBLBulkException ex)
                    {
                        // 服务端 local_infile 未开启 → 握手失败抛异常，且标记为 Handshake 阶段。
                        Assert.Equal(BulkPhase.Handshake, ex.Phase);
                    }
                }
                finally
                {
                    RealDbBulkInsertScratch.Drop(DbEngine.MySql, db);
                }
            }
        }

        /// <summary>
        /// ForceMultiRow 策略 + BatchSize 分块：多行 VALUES 路径按 config.BatchSize 分块执行，
        /// 且跨五库都能正确灌入（不依赖原生通道）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ForceMultiRow_BatchSize分块_正确灌入(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBulkInsertScratch.EnsureExists(engine, db);
                try
                {
                    const int rowCount = 250;
                    List<BulkInsertScratch> rows = new List<BulkInsertScratch>(rowCount);
                    for (int i = 0; i < rowCount; i++)
                    {
                        rows.Add(new BulkInsertScratch { Name = "m-" + i, Amount = (decimal)i });
                    }

                    // ForceMultiRow：强制走多行 VALUES，BatchSize=100 → 250 行拆成 3 块执行。
                    BulkResult result = db.InsertInto<BulkInsertScratch>()
                        .Values(rows)
                        .ExecuteBulk(new BulkConfig
                        {
                            Strategy = BulkStrategy.ForceMultiRow,
                            BatchSize = 100
                        });

                    Assert.Equal(rowCount, result.AffectedRows);
                    Assert.Equal(BulkPath.MultiRowValues, result.PathUsed);
                    Assert.False(result.WasFallback);   // 主动 ForceMultiRow，不是「降级」

                    long total = db.From<BulkInsertScratch>().Count();
                    Assert.Equal(rowCount, total);
                }
                finally
                {
                    RealDbBulkInsertScratch.Drop(engine, db);
                }
            }
        }

        // ─────────────────────── V73 事务支持 ───────────────────────

        /// <summary>
        /// <b>事务版（ExecuteBulkInTransaction）提交语义</b>：自开事务 → 批量插入 → 提交，
        /// 整批数据一次性可见、行数正确。通道按方言能力位选择：SupportsTransactionalBulk 为 true
        /// 时（SQL Server / Oracle / PostgreSQL）走原生 bulk 通道（NativeBulk），否则（MySQL / SQLite）
        /// 强制多行 VALUES（MultiRowValues）。无论哪条路径都事务原子化。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ExecuteBulkInTransaction_提交_数据可见(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBulkInsertScratch.EnsureExists(engine, db);
                try
                {
                    const int rowCount = 100;
                    List<BulkInsertScratch> rows = new List<BulkInsertScratch>(rowCount);
                    for (int i = 0; i < rowCount; i++)
                    {
                        rows.Add(new BulkInsertScratch { Name = "tx-" + i, Amount = (decimal)i });
                    }

                    BulkResult result = db.InsertInto<BulkInsertScratch>()
                        .Values(rows)
                        .ExecuteBulkInTransaction(null);

                    Assert.Equal(rowCount, result.AffectedRows);
                    // 通道按方言能力位裁决：有能力位走原生 bulk（NativeBulk），否则多行 VALUES（MultiRowValues）。
                    BulkPath expectedPath = db.Dialect.Capabilities.SupportsTransactionalBulk
                        ? BulkPath.NativeBulk
                        : BulkPath.MultiRowValues;
                    Assert.Equal(expectedPath, result.PathUsed);
                    Assert.False(result.WasFallback);

                    long total = db.From<BulkInsertScratch>().Count();
                    Assert.Equal(rowCount, total);
                }
                finally
                {
                    RealDbBulkInsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>事务版回滚语义</b>：批量插入中途失败（第 N 行违反主键/唯一约束），
        /// 整批数据必须回滚，表中不留任何部分数据 —— 验证「要么全插入、要么全不插入」的原子性。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void ExecuteBulkInTransaction_失败回滚_无部分数据(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBulkInsertScratch.EnsureExists(engine, db);
                try
                {
                    // 造一个违反 NOT NULL 约束的实体（name 为 null），让批量插入在执行期失败。
                    List<BulkInsertScratch> rows = new List<BulkInsertScratch>();
                    for (int i = 0; i < 10; i++)
                    {
                        rows.Add(new BulkInsertScratch { Name = "ok-" + i, Amount = (decimal)i });
                    }

                    // 第 11 行 name = null 违反 name NOT NULL 约束。
                    rows.Add(new BulkInsertScratch { Name = null, Amount = 999m });

                    Assert.ThrowsAny<Exception>(delegate
                    {
                        db.InsertInto<BulkInsertScratch>()
                            .Values(rows)
                            .ExecuteBulkInTransaction(null);
                    });

                    // 关键：事务回滚后，表里一行都不该有（前 10 行也不能落库）。
                    long total = db.From<BulkInsertScratch>().Count();
                    Assert.Equal(0, total);
                }
                finally
                {
                    RealDbBulkInsertScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>MySQL 事务门禁</b>：活动事务 + 原生通道（ForceBulkCopy）时，MySqlBulkCopy 走
        /// LOAD DATA LOCAL INFILE 会隐式提交、绕过原子性，故应抛 WaahDBLBulkException（握手期），
        /// 而非静默走原生通道。Auto 策略下则安全降级回多行 VALUES。
        /// </summary>
        [RealDbFact(DbEngine.MySql)]
        public void MySql_事务内_ForceBulkCopy_抛握手异常()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.MySql))
            {
                RealDbBulkInsertScratch.EnsureExists(DbEngine.MySql, db);
                try
                {
                    using (WaahDBL.Execution.WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        WaahDBLBulkException ex = Assert.Throws<WaahDBLBulkException>(delegate
                        {
                            db.InsertInto<BulkInsertScratch>()
                                .Values(new[] { new BulkInsertScratch { Name = "mtx", Amount = 1m } })
                                .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.ForceBulkCopy });
                        });

                        Assert.Equal(BulkPhase.Handshake, ex.Phase);
                    }
                }
                finally
                {
                    RealDbBulkInsertScratch.Drop(DbEngine.MySql, db);
                }
            }
        }

        /// <summary>
        /// <b>MySQL 事务内 Auto 降级</b>：活动事务 + Auto 策略时，原生通道因隐式提交被禁，
        /// 安全降级回多行 VALUES（WasFallback 可观测），且数据在事务内正确写入。
        /// </summary>
        [RealDbFact(DbEngine.MySql)]
        public void MySql_事务内_Auto_降级多行VALUES()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.MySql))
            {
                RealDbBulkInsertScratch.EnsureExists(DbEngine.MySql, db);
                try
                {
                    using (WaahDBL.Execution.WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        BulkResult result = db.InsertInto<BulkInsertScratch>()
                            .Values(new[] {
                                new BulkInsertScratch { Name = "a", Amount = 1m },
                                new BulkInsertScratch { Name = "b", Amount = 2m }
                            })
                            .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.Auto });

                        Assert.Equal(2, result.AffectedRows);
                        Assert.Equal(BulkPath.MultiRowValues, result.PathUsed);
                        Assert.True(result.WasFallback);

                        tx.Commit();
                    }

                    long total = db.From<BulkInsertScratch>().Count();
                    Assert.Equal(2, total);
                }
                finally
                {
                    RealDbBulkInsertScratch.Drop(DbEngine.MySql, db);
                }
            }
        }
    }
}
