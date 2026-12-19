using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using WaahDBL.RealDb.Tests.ValueConversion;
using Xunit;

namespace WaahDBL.RealDb.Tests
{
    /// <summary>
    /// <b>值转换器 × 原生批量通道</b>（D342）—— 真的走 <c>BulkValueNormalizer</c> 的验证。
    /// <para>
    /// <b>为什么不复用 <c>VcProbe</c></b>：它只在 SQLite 上建表（方言 DDL 差异），
    /// 而 SQLite <b>没有原生通道</b> ⇒ 走参数化多行 VALUES ⇒ <b>测不到</b>本次改动。
    /// （实测过：把 <c>Normalize</c> 里的转换注释掉，基于 <c>vc_probe</c> 的用例仍然全绿。）
    /// </para>
    /// <para>
    /// <b>这里的做法</b>：复用跨引擎的 <c>smoke_scratch</c> 表（`RealDbScratch` 建好的），
    /// 另写一个实体映射到同一张表、<b>只给 <c>name</c> 列加转换器</b>。
    /// 于是 SS / PG / MySQL / Oracle 四家走原生通道（<c>SqlBulkCopy</c> / <c>COPY</c> /
    /// <c>LOAD DATA</c> / 数组绑定），SQLite 走参数化的多行 VALUES —— 五家全覆盖。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class BulkValueConverterNativeTests
    {
        /// <summary>
        /// 与 <c>Scratch</c> 同一张表，但 <c>name</c> 列声明了 <c>VcReverseConverter</c>
        /// （<c>string ↔ string</c>：值变形、不改类型 ⇒ 守卫放行）。
        /// </summary>
        [Table("smoke_scratch", Schema = RealDbTargets.TestSchema)]
        public class ScratchReverse
        {
            [Column(Name = "id", IsPrimary = true, IsIdentity = true)]
            public int Id { get; set; }

            [Column(Name = "name")]
            [ValueConverter(typeof(VcReverseConverter))]
            public string Name { get; set; }

            [Column(Name = "qty")]
            public decimal Qty { get; set; }

            [Column(Name = "flag")]
            public bool Flag { get; set; }

            [Column(Name = "created")]
            public DateTime Created { get; set; }
        }

        /// <summary>
        /// <b>原生批量通道上，值变形转换器生效</b>：程序写 <c>"abc"</c>，库里是 <c>"cba"</c>。
        /// <para>
        /// 修前：<c>ConverterBulkGuard</c> 见到任何转换器就抛，本用例在
        /// <c>ExecuteBulk</c> 处红。修后：<c>BulkValueNormalizer.Normalize(column, value)</c>
        /// 调 <c>Converter.ToProvider</c>，库里的值是转换后的。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 原生批量_值变形转换器生效(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    List<ScratchReverse> rows = new List<ScratchReverse>();
                    rows.Add(new ScratchReverse
                    {
                        Name = "abc", Qty = 1.5m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5)
                    });
                    rows.Add(new ScratchReverse
                    {
                        Name = "xyz", Qty = 2.5m, Flag = false, Created = new DateTime(2026, 2, 3, 4, 5, 6)
                    });

                    db.InsertInto<ScratchReverse>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(rows)
                        .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.Auto });

                    // 用<b>无转换器</b>的 Scratch 读回 —— 拿到的就是库里的真值（避免裸 SQL 的方言引号问题）。
                    List<Scratch> read = db.From<Scratch>().ToList();

                    Assert.Equal(2, read.Count);
                    Assert.Contains(read, x => x.Name == "cba");
                    Assert.Contains(read, x => x.Name == "zyx");
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>对照：单行通道写同一个值，结果与批量一致</b>。
        /// <para>单行走 <c>ParameterCollector</c>（D289 起），批量走 <c>BulkValueNormalizer</c>（D342 起）——
        /// 两条路不一致就是历史缺陷的形状。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 单行与原生批量_写出同一个值_对照(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    // 单行
                    db.InsertInto<ScratchReverse>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new ScratchReverse
                        {
                            Name = "abc", Qty = 1m, Flag = true, Created = new DateTime(2026, 3, 4, 5, 6, 7)
                        })
                        .Execute();

                    // 批量
                    List<ScratchReverse> rows = new List<ScratchReverse>();
                    rows.Add(new ScratchReverse
                    {
                        Name = "abc", Qty = 2m, Flag = false, Created = new DateTime(2026, 4, 5, 6, 7, 8)
                    });

                    db.InsertInto<ScratchReverse>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(rows)
                        .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.Auto });

                    // 两行的 name 都必须是 "cba"（转换一致）。
                    long reversedCount = db.From<Scratch>()
                        .Where(x => x.Name == "cba")
                        .Count();

                    Assert.Equal(2L, reversedCount);

                    // 且库里不存在原值 "abc"。
                    Assert.Equal(0L, db.From<Scratch>().Where(x => x.Name == "abc").Count());
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

    }
}
