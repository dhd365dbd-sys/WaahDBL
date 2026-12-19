using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.ValueConversion
{
    /// <summary>
    /// <b>改类型转换器 × 批量通道</b>（D350）。
    /// <para>
    /// <b>D342 → D350 的演进</b>：D342 只放行「值变形」（`ProviderType == ClrType`）。
    /// 根因是 <c>RenderColumnType</c> 用 <c>ClrType</c> ——
    /// <c>enum</c> 落到兜底 <c>varchar(255)</c>，而 `enum → int` 转换后的值是 <c>int</c>
    /// ⇒ <b>类型彻底错位</b>。
    /// </para>
    /// <para>
    /// <b>D350 的修法</b>：<c>RenderColumnType</c> 改用 <c>column.ProviderType</c>。
    /// 无转换器的列 `ProviderType == ClrType` ⇒ <b>行为逐字不变</b>。
    /// </para>
    /// <para>
    /// ★ <b>两个踩过的坑（写进用例避免重犯）</b>：
    /// </para>
    /// <list type="number">
    /// <item><b>必须用 <c>TempTable</c></b>：<c>RenderColumnType</c> 只在建临时表 / staging 表时被调用。
    /// 最初用普通表 + bulk，3 条全绿但<b>变异不红</b> —— 普通表根本不走那条路径。</item>
    /// <item><b>必须用实体投影读回</b>：`Select(x => x.Amount)` 是标量投影，
    /// <b>不走值转换器</b>（D289 已知限制）⇒ 读回的是分（1234）而不是元（12.34）。</item>
    /// </list>
    /// <para>
    /// ★★ <b>本用例的验证边界（如实标注）</b>：SQLite 是<b>动态类型</b> ——
    /// TEXT 列也能存整数，所以把 ProviderType 改回 ClrType 变异**不红**。
    /// 也就是说这三条钉住的是「改类型转换器能跑通」，<b>不是</b>「staging 列类型精确」。
    /// 要验证后者需要<b>严格类型</b>的库（SQL Server / PG），本轮没做。
    /// </para>
    /// </summary>
    [Collection(VcCollection.Name)]
    public class BulkTypeChangingConverterTests : VcTestBase
    {
        /// <summary>
        /// <b>枚举 ↔ 单字符（<c>VcStatus → string</c>）</b>：临时表列必须是 <c>TEXT</c>。
        /// </summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void 枚举转字符串_临时表批量生效()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            using (TempTable<VcProbe> hot = db.TempTable<VcProbe>("vc_bulk_enum").Create())
            {
                List<VcProbe> rows = new List<VcProbe>();
                rows.Add(new VcProbe { Id = 1, Status = VcStatus.Active, Secret = "s1", Name = "n1" });
                rows.Add(new VcProbe { Id = 2, Status = VcStatus.Closed, Secret = "s2", Name = "n2" });

                db.InsertInto<VcProbe>(hot)
                    .Values(rows)
                    .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.Auto });

                // 实体投影（走转换器）；标量投影不走 —— 见类注释第 2 条。
                VcProbe read = db.From<VcProbe>(hot).Where(x => x.Id == 1).First();
                Assert.Equal(VcStatus.Active, read.Status);

                Assert.Equal(1L, db.From<VcProbe>(hot).Where(x => x.Status == VcStatus.Closed).Count());
            }
        }

        /// <summary>
        /// <b>金额 ↔ 分（<c>decimal → int</c>）</b>：修前临时表列是 `TEXT`，
        /// 而值是 <c>1234</c>（int）⇒ 存成字符串 <c>"1234"</c>。
        /// </summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void 金额转分_临时表批量生效()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            using (TempTable<VcProbe> hot = db.TempTable<VcProbe>("vc_bulk_cents").Create())
            {
                List<VcProbe> rows = new List<VcProbe>();
                rows.Add(new VcProbe { Id = 1, Amount = 12.34m, Secret = "s1", Name = "n1" });
                rows.Add(new VcProbe { Id = 2, Amount = 0.99m, Secret = "s2", Name = "n2" });

                db.InsertInto<VcProbe>(hot)
                    .Values(rows)
                    .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.Auto });

                VcProbe first = db.From<VcProbe>(hot).Where(x => x.Id == 1).First();
                Assert.Equal(12.34m, first.Amount);

                VcProbe second = db.From<VcProbe>(hot).Where(x => x.Id == 2).First();
                Assert.Equal(0.99m, second.Amount);
            }
        }

        /// <summary>
        /// <b>两种转换器同一行共存</b>：`Status`（enum→string）+ `Amount`（decimal→int）
        /// 在同一个临时表里，各自的 staging 列类型必须分别正确。
        /// </summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void 两种转换器共存_临时表批量生效()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            using (TempTable<VcProbe> hot = db.TempTable<VcProbe>("vc_bulk_mix").Create())
            {
                List<VcProbe> rows = new List<VcProbe>();
                rows.Add(new VcProbe
                {
                    Id = 1, Status = VcStatus.Draft, Amount = 5.5m, Secret = "s", Name = "n"
                });

                db.InsertInto<VcProbe>(hot)
                    .Values(rows)
                    .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.Auto });

                VcProbe read = db.From<VcProbe>(hot).Where(x => x.Id == 1).First();
                Assert.Equal(VcStatus.Draft, read.Status);
                Assert.Equal(5.5m, read.Amount);
            }
        }
    }
}
