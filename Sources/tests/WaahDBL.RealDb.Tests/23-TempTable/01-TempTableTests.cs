using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Execution;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.TempTable
{
    /// <summary>
    /// <b><c>db.TempTable&lt;T&gt;</c></b>：用实体定义临时表 → 写入数据 → 用现有 API 增删改查 → 自动清理。
    /// <para>
    /// <b>为什么要真库跑</b>：临时表的方言差异极大（SQL Server 的 <c>#</c>、MySQL 必须带库名、
    /// Oracle 只支持 GTT 且 DDL 会隐式提交、自增列的显式插入在 SQL Server 上要
    /// <c>SET IDENTITY_INSERT</c>），渲染层断言看不出这些差异，只有真跑才知道。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class TempTableTests
    {
        private static List<ShopOrder> BuildRows()
        {
            return new List<ShopOrder>
            {
                new ShopOrder { Id = 101, CustomerId = 1, OrderNo = "T-1", Amount = 10m, Status = "NEW" },
                new ShopOrder { Id = 102, CustomerId = 2, OrderNo = "T-2", Amount = 20m, Status = "NEW" },
                new ShopOrder { Id = 103, CustomerId = 3, OrderNo = "T-3", Amount = 30m, Status = "PAID" }
            };
        }

        /// <summary>
        /// <b>建表 → 写入（含显式自增列）→ 查 → 改 → 删</b>。
        /// <para>
        /// 关键断言：写入后的 Id 必须是我们给的 101/102/103，而不是数据库生成的 1/2/3 ——
        /// 后者说明「自增列被跳过」，数据能进但内容全错（这正是临时表最隐蔽的失败形态）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 临时表_建写查改删(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                TableSlot slot;

                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("hot_order").Create())
                {
                    slot = hot.Slot;

                    int inserted = db.InsertInto<ShopOrder>(hot).Values(BuildRows()).Execute();
                    Assert.Equal(3, inserted);

                    Assert.Equal(3L, db.From<ShopOrder>(hot).Count());

                    List<int> ids = db.From<ShopOrder>(hot)
                        .Select(o => new { o.Id })
                        .ToList()
                        .Select(r => r.Id)
                        .OrderBy(x => x)
                        .ToList();

                    Assert.Equal("101,102,103", string.Join(",", ids));

                    // 改：金额 > 15 的两行（102/103）改成 VIP。
                    int updated = db.Update<ShopOrder>(hot)
                        .Set(o => o.Status, "VIP")
                        .Where(o => o.Amount > 15m)
                        .Execute();
                    Assert.Equal(2, updated);

                    // ★ 不能只数「几条是 VIP」——行数对、行错（改了 101/102 而不是 102/103）照样过。
                    //   必须把「哪几行变了、变成了什么」钉死。
                    List<string> afterUpdate = db.From<ShopOrder>(hot)
                        .Select(o => new { o.Id, o.Status })
                        .OrderBy(o => new object[] { o.Id })
                        .ToList()
                        .Select(r => r.Id + ":" + r.Status)
                        .ToList();
                    Assert.Equal("101:NEW,102:VIP,103:VIP", string.Join(",", afterUpdate));

                    // 删：删掉一行。
                    int deleted = db.Delete<ShopOrder>(hot).Where(o => o.Id == 101).Execute();
                    Assert.Equal(1, deleted);

                    // ★ 同样要钉住「剩下的是哪两行」，而不是只数 2 行。
                    List<int> remain = db.From<ShopOrder>(hot)
                        .Select(o => new { o.Id })
                        .OrderBy(o => new object[] { o.Id })
                        .ToList()
                        .Select(r => r.Id)
                        .ToList();
                    Assert.Equal("102,103", string.Join(",", remain));
                    Assert.Equal(2L, db.From<ShopOrder>(hot).Count());
                }

                // 释放后表必须不存在 —— 查询直接报错（不是"表还在但为空"）。
                Assert.ThrowsAny<Exception>(() => db.From<ShopOrder>(slot).Count());
            }
        }

        /// <summary>
        /// <b>建表时声明索引</b>：索引与建表在同一个创建步骤里发出
        /// （Oracle 的 GTT 在有数据后建索引会报 <c>ORA-14452</c>，所以不能事后补）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 临时表_带索引(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("hot_indexed")
                // 索引列要选「可索引」的类型：Status 在实体里没声明 Length，映射成 nvarchar(max)，
                // SQL Server 不允许拿它做键（实测报 "invalid for use as a key column in an index"）。
                .Index("ix_hot_amount", x => x.Amount)
                .Index("ix_hot_amt_id", x => new { x.Amount, x.Id })
                .Create())
            {
                Assert.Equal(3, db.InsertInto<ShopOrder>(hot).Values(BuildRows()).Execute());

                // 写入后逐行验值（不只是数行数）：索引列的过滤要能命中正确的行。
                List<string> inserted = db.From<ShopOrder>(hot)
                    .Select(o => new { o.Id, o.OrderNo, o.Amount, o.Status })
                    .OrderBy(o => new object[] { o.Id })
                    .ToList()
                    .Select(r => r.Id + ":" + r.OrderNo + ":" + r.Status)
                    .ToList();

                Assert.Equal("101:T-1:NEW,102:T-2:NEW,103:T-3:PAID", string.Join(",", inserted));

                // 走索引的等值查询（结果正确即可；是否真的用到索引由优化器决定，此处不钉执行计划）。
                Assert.Equal(2L, db.From<ShopOrder>(hot).Where(o => o.Amount > 15m).Count());

                List<int> hits = db.From<ShopOrder>(hot)
                    .Where(o => o.Amount > 15m)
                    .Select(o => new { o.Id })
                    .OrderBy(o => new object[] { o.Id })
                    .ToList()
                    .Select(r => r.Id)
                    .ToList();

                Assert.Equal("102,103", string.Join(",", hits));
            }
        }

        /// <summary>
        /// <b>有活动事务时建表 → 明确抛</b>。
        /// <para>
        /// 不这么做的话：Oracle 的建表 DDL 会<b>隐式提交</b>用户事务（数据静默落库），
        /// 其余方言的建表会被回滚，导致释放时表已不存在。两种后果都不可接受。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 事务内建表_明确抛(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            using (WaahDBLTransaction tx = db.BeginTransaction())
            {
                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                    delegate { db.TempTable<ShopOrder>("hot_in_tx").Create(); });

                Assert.Contains("不能在有活动事务时创建临时表", ex.Message);
                tx.Rollback();
            }
        }

        /// <summary>
        /// <b>不指定名字</b>（<c>db.TempTable&lt;T&gt;()</c>）：自动生成且互不撞名。
        /// <para>
        /// 验两件事：① 能正常建/写/查/清；② 同一 Context 里连续两次拿到的名字不同 ——
        /// 后者是自动命名的唯一价值，写死一个常量就退化成「同名撞车」了。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 自动命名_两次不同且可用(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            using (TempTable<ShopOrder> first = db.TempTable<ShopOrder>().Create())
            using (TempTable<ShopOrder> second = db.TempTable<ShopOrder>().Create())
            {
                Assert.NotEqual(first.LogicalName, second.LogicalName);
                Assert.StartsWith("tmp_", first.LogicalName);

                // tmp_ + 36 进制序号：从 tmp_1 起，长度随序号增长（上限 16 = tmp_ + 12 位）。
                // 钉长度区间而不是定值：定值会把「序号从 1 开始」这个实现细节焊进测试，
                // 而真正要保证的是「短且合法」（Oracle 映射是 TMP_ + 名 + _ + 8 位随机，越长越危险）。
                Assert.InRange(first.LogicalName.Length, 5, 16);

                db.InsertInto<ShopOrder>(first).Values(BuildRows()).Execute();

                // 写入后验值（自动命名不该影响数据落到哪张表）。
                Assert.Equal(3L, db.From<ShopOrder>(first).Count());
                Assert.Equal("101,102,103", string.Join(",", db.From<ShopOrder>(first)
                    .Select(o => new { o.Id })
                    .OrderBy(o => new object[] { o.Id })
                    .ToList()
                    .Select(r => r.Id)));

                // 两张表互不干扰。
                Assert.Equal(0L, db.From<ShopOrder>(second).Count());

                // 带名重载仍照旧（自动命名不是替换，是并列的入口）。
                using (TempTable<ShopOrder> named = db.TempTable<ShopOrder>("hot_auto_cmp").Create())
                {
                    Assert.Equal("hot_auto_cmp", named.LogicalName);
                }
            }
        }

        /// <summary>
        /// <b>批量灌数（驱动专有通道）</b>：<c>ExecuteBulk</c> 直接写进临时表。
        /// <para>
        /// <b>为什么必须单独验</b>：临时表的主战场就是「灌几万行再联表分析」，
        /// 而 bulk 通道是<b>连接级</b> API（SqlBulkCopy / LOAD DATA / COPY / 数组绑定）——
        /// 临时表恰好也是<b>连接私有</b>的。两者能不能一起用是驱动层的事实，渲染层看不出：
        /// ① <c>#t</c> 只存在于当前连接，SqlBulkCopy 换连接就找不到表；
        /// ② 显式 Id 必须在 bulk 里保留（不许被重新生成）；
        /// ③ <c>ExecuteBulk</c> 会自开事务，而建表在事务外 —— 两者叠加后数据是否可见。
        /// </para>
        /// <para>行数刻意跨过默认批大小（2000）的边界，确保分块路径也被走到。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 临时表_批量灌数(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("hot_bulk").Create())
            {
                List<ShopOrder> rows = new List<ShopOrder>();
                for (int i = 1; i <= 2500; i++)
                {
                    rows.Add(new ShopOrder
                    {
                        Id = i,
                        CustomerId = (i % 4) + 1,
                        OrderNo = "BULK-" + i.ToString("D5"),
                        Amount = i * 1.5m,
                        Status = (i % 2 == 0) ? "NEW" : "PAID"
                    });
                }

                BulkResult result = db.InsertInto<ShopOrder>(hot)
                    .Values(rows)
                    .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.Auto });

                Assert.Equal(2500, result.AffectedRows);
                Assert.Equal(2500L, db.From<ShopOrder>(hot).Count());

                // Id 必须是原值（1..2500），不是驱动重新生成的序号。
                Assert.Equal(1, (int)db.From<ShopOrder>(hot).Min(o => o.Id));
                Assert.Equal(2500, (int)db.From<ShopOrder>(hot).Max(o => o.Id));

                // 抽查内容：金额按 1.5 递增，状态按奇偶交替。
                List<ShopOrder> sample = db.From<ShopOrder>(hot)
                    .Select(o => new { o.Id, o.OrderNo, o.Amount, o.Status })
                    .OrderBy(o => new object[] { o.Amount })
                    .ToList()
                    .Take(2)
                    .Select(r => new ShopOrder { Id = r.Id, OrderNo = r.OrderNo, Amount = r.Amount, Status = r.Status })
                    .ToList();

                Assert.Equal("BULK-00001,BULK-00002", string.Join(",", sample.Select(r => r.OrderNo)));
                Assert.Equal(new[] { 1.5m, 3.0m }, sample.Select(r => r.Amount).ToArray());
            }
        }

        /// <summary>
        /// <b>异步释放也能正确清理</b>：<see cref="IAsyncDisposable"/> 与 <c>DisposeAsync()</c> 两条口。
        /// <para>
        /// 与 <c>using</c> 走的是同一个 <see cref="TempTable{T}.Drop"/>。这里直接调接口
        /// 而不是写 <c>await using</c> —— 本仓库的 LangVersion 是 6，该语法不可用；
        /// 但<b>库消费者</b>用 C# 8+ 时就能写 <c>await using</c>，所以接口实现必须在。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async System.Threading.Tasks.Task 临时表_异步释放_能清理(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                TableSlot slot;

                using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("hot_async").Create())
                {
                    slot = hot.Slot;
                    Assert.Equal(0L, db.From<ShopOrder>(hot).Count());

                    // 走 IAsyncDisposable 的显式实现（而不是 Task 版的公有方法）。
                    await ((IAsyncDisposable)hot).DisposeAsync();
                }

                Assert.ThrowsAny<Exception>(() => db.From<ShopOrder>(slot).Count());
            }
        }

        /// <summary>
        /// <b>释放是幂等的</b>：重复 <c>Drop()</c> / <c>Dispose()</c> 不报错（表已不存在）。
        /// <para>
        /// 实测依据：五家的朴素 <c>DROP</c> 在表不存在时<b>全部报错</b>
        /// （MySQL <c>Unknown table</c>、PG <c>42P01</c>、SQLite <c>no such table</c>、
        /// Oracle <c>ORA-00942</c>、SQL Server <c>Cannot drop the table</c>）。
        /// 若不幂等，<c>Dispose</c> 里的异常会掩盖真正的业务异常。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 释放幂等_重复调用不报错(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("hot_idem").Create();
                hot.Drop();
                hot.Drop();      // 第二次：表已不存在
                hot.Dispose();   // 第三次
            }
        }
    }
}
