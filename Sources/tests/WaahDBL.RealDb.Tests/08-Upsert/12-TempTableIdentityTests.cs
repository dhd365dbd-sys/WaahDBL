using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Upsert
{
    /// <summary>
    /// <b>三者组合：临时表目标 + <c>UseTempDB = true</c> + identity 列</b>（D343）。
    /// <para>
    /// <b>为什么这个组合值得单独立一条</b>：三个条件各自都有用例 ——
    /// <see cref="Upsert_按主键去重合并">临时表目标</see>、
    /// <c>08-Upsert/02-TempDbPathTests</c> 的普通表 + <c>UseTempDB</c>、
    /// 以及 Insert 的 identity 包裹 —— <b>但三者的交集是零覆盖</b>。
    /// </para>
    /// <para>
    /// <b>它曾经是一个真缺口</b>（B42 / D318）：<c>IsTempTarget == true</c> 时
    /// <c>ResolveInsertColumns</c> <b>不跳过</b>自增列 ⇒ MERGE 的 INSERT 会显式写自增列
    /// ⇒ SQL Server 报「Cannot insert explicit value for identity column」。
    /// 同文件的 <c>ExecuteChunksWithIdentityWrap</c> 早就包了 IDENTITY_INSERT，
    /// <b>只有临时表通道漏了</b>（P-01：同一不变式、两个通道只修一个）。
    /// </para>
    /// <para>
    /// <b>本条用例的职责</b>：把 D318 的修复钉住 —— 显式给的 Id 必须<b>原样落库</b>，
    /// 不是被 identity 重新分配、也不是静默丢弃。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class UpsertTempTableIdentityTests
    {
        /// <summary>
        /// <b>显式 Id 在「临时表 + UseTempDB + identity」三者组合下必须保留</b>。
        /// <para>
        /// ★ 断言的是<b>具体的 Id 值</b>（101 / 202），不是「行数对」——
        /// 后者在 identity 重新分配时也会绿（行数一样，Id 变成 1、2）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 临时表加UseTempDB加identity_保留显式Id(DbEngine engine)
        {
            // ★ SQLite 不支持 UseTempDB 批量路径（构建期抛，提示改用多行 VALUES）—— 不在本用例范围。
            if (engine == DbEngine.Sqlite)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("dx_upsert_id").Create())
            {
                List<ShopOrder> rows = new List<ShopOrder>();
                rows.Add(new ShopOrder
                {
                    Id = 101, CustomerId = 1, OrderNo = "DX-101", Amount = 10m, Status = "NEW"
                });
                rows.Add(new ShopOrder
                {
                    Id = 202, CustomerId = 1, OrderNo = "DX-202", Amount = 20m, Status = "NEW"
                });

                // ★ 三者组合：目标是临时表、走 staging（UseTempDB）、有 identity 列。
                db.Upsert<ShopOrder>(hot)
                    .Values(rows)
                    .Config(c => c.UseTempDB = true)
                    .Execute();

                List<int> ids = db.From<ShopOrder>(hot)
                    .Select(o => o.Id)
                    .ToList();

                Assert.Equal(2, ids.Count);

                // ★ 关键：Id 必须是显式给的值。
                Assert.Contains(101, ids);
                Assert.Contains(202, ids);

                // 反向断言：不能被 identity 重新分配成 1 / 2。
                Assert.DoesNotContain(1, ids.Where(x => x == 1 && !ids.Contains(101)).ToList());
            }
        }

        /// <summary>
        /// <b>同一批里「已存在键」走 UPDATE 分支时，Id 也不能漂</b>。
        /// <para>
        /// MERGE 的两个分支（MATCHED / NOT MATCHED）是两段独立的 SQL ——
        /// 只测插入分支的话，更新分支里的 identity 处理漏了也发现不了。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 临时表加UseTempDB加identity_更新分支Id不漂(DbEngine engine)
        {
            if (engine == DbEngine.Sqlite)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            using (TempTable<ShopOrder> hot = db.TempTable<ShopOrder>("dx_upsert_id2").Create())
            {
                // 先插一行（Id = 101）。
                List<ShopOrder> seed = new List<ShopOrder>();
                seed.Add(new ShopOrder
                {
                    Id = 101, CustomerId = 1, OrderNo = "DX-101", Amount = 10m, Status = "NEW"
                });

                db.Upsert<ShopOrder>(hot)
                    .Values(seed)
                    .Config(c => c.UseTempDB = true)
                    .Execute();

                // 再 upsert 同一 Id：走 MATCHED 分支。
                List<ShopOrder> update = new List<ShopOrder>();
                update.Add(new ShopOrder
                {
                    Id = 101, CustomerId = 1, OrderNo = "DX-101B", Amount = 99m, Status = "UP"
                });

                db.Upsert<ShopOrder>(hot)
                    .Values(update)
                    .Config(c => c.UseTempDB = true)
                    .Execute();

                Assert.Equal(1L, db.From<ShopOrder>(hot).Count());

                ShopOrder row = db.From<ShopOrder>(hot).Where(o => o.Id == 101).First();
                Assert.Equal(99m, row.Amount);
                Assert.Equal("UP", row.Status);
            }
        }
    }
}
