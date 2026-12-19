using System;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Insert
{
    /// <summary>
    /// <b>§2.1 INSERT 的往返自证</b> —— 严格按「清空 → 插入 → SELECT 验结果 → 对比一致 → DELETE」走。
    /// <para>
    /// 单看「返回 1」是没意义的：一个返回 1 但根本没落盘的实现（写进了被回滚的事务、
    /// 或参数全绑成 NULL）也能返回 1。单看「查到了这行」也不够 —— 若插入被误译成
    /// <c>INSERT … SELECT</c> 的某种退化形式，可能插进了别的列顺序，值全错但行存在。
    /// 所以 INSERT 的闭环是：<b>清空 → 插入 → 读回逐字段对比 → 删掉 → 确认表回到空</b>，
    /// 同时排除「没写进去」「写错值」「写错行数」「删除没生效」四种失败模式。
    /// </para>
    /// <para>
    /// <b>流程（用户指定，逐条落地）：</b>
    /// <list type="number">
    /// <item><b>清空</b>：确保表存在（<c>EnsureExists</c>）后 <c>Clear</c>（<c>DELETE FROM</c>）；</item>
    /// <item><b>执行 INSERT</b>；</item>
    /// <item><b>SELECT 验结果</b>：读回逐字段断言与预期一致（id 不写死）；</item>
    /// <item><b>DELETE</b>：删掉刚插的行；</item>
    /// <item><b>SELECT 验空</b>：确认表回到插入前的空状态；</item>
    /// <item><b>finally 清空</b>：即使断言失败也清数据。</item>
    /// </list>
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class RoundTripTests
    {
        /// <summary>
        /// <b>非可空业务列的完整闭环</b>：插入 → 读回逐字段 → 删掉 → 确认表空。
        /// <para>
        /// 因为表用 <c>DELETE FROM</c> 复用、id 不回退，所以<b>不断言 id 的具体值</b>，
        /// 只断言「插入后 id 非默认值、且全表 id 互不相同」（用 <see cref="DmlRoundTrip.DistinctIdCount"/>）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 插入_往返自证_插后删净(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                // 1. 清空：确保表存在，并清掉可能残留的数据。
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    DateTime newCreated = new DateTime(2026, 3, 4, 5, 6, 7);

                    // 2. 执行 INSERT。
                    int inserted = db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new Scratch { Name = "roundtrip", Qty = 55.50m, Flag = true, Created = newCreated })
                        .Execute();
                    Assert.Equal(1, inserted);

                    // 3. SELECT 验结果：逐字段与预期一致。
                    Scratch added = DmlRoundTrip.FindByName(db, "roundtrip");
                    Assert.NotNull(added);
                    Assert.NotEqual(0, added.Id);          // 自增列分配了值（非 0），但具体值不写死
                    Assert.Equal("roundtrip", added.Name);
                    Assert.Equal(55.50m, added.Qty);
                    Assert.True(added.Flag);
                    Assert.Equal(newCreated, added.Created);

                    // 行数 + 主键唯一性（不断言具体 id 值）。
                    Assert.Equal(1L, db.From<Scratch>().Count());
                    Assert.Equal(1, DmlRoundTrip.DistinctIdCount(db));

                    // 4. DELETE：删掉刚插的行。
                    int removed = db.Delete<Scratch>().Where(x => x.Name == "roundtrip").Execute();
                    Assert.Equal(1, removed);

                    // 5. SELECT 验空：表回到插入前的空状态。
                    Assert.Null(DmlRoundTrip.FindByName(db, "roundtrip"));
                    Assert.Equal(0L, db.From<Scratch>().Count());
                    Assert.Equal(string.Empty, DmlRoundTrip.Signature(db));
                }
                finally
                {
                    // 6. 清空兜底。
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>可空列写 NULL 的往返</b>：<c>Name</c> 是可空列，插 <c>NULL</c> 后读回必须仍是
        /// <c>NULL</c>，而不是空串或字符串 <c>"NULL"</c>。
        /// <para>
        /// 这条抓的是参数绑定层：<c>DBNull</c> 若被当成 <c>null</c> 引用处理（或反过来），
        /// 有的驱动会写成长度 0 的字符串，有的直接抛「参数不能为 null」。
        /// 顺带覆盖 <c>WHERE name IS NULL</c> 的翻译 —— 用 NULL 列做定位谓词，
        /// 若译成 <c>name = NULL</c> 会永远为假，删除就会返回 0。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 插入_往返自证_可空列NULL(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    int inserted = db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new Scratch { Name = (string)null, Qty = 0.00m, Flag = false, Created = DmlRoundTrip.SeedCreated })
                        .Execute();
                    Assert.Equal(1, inserted);

                    // SELECT 验结果：NULL 必须还是 NULL。断言 null 之外再断一次空串，
                    // 防止「NULL 被悄悄写成 ''」这种能通过 Equal(null) 的假象。
                    var nullRows = db.From<Scratch>()
                        .Where(x => x.Name == null)
                        .Select(x => x)
                        .ToList();
                    Assert.Single(nullRows);
                    Assert.Null(nullRows[0].Name);
                    Assert.NotEqual(string.Empty, nullRows[0].Name);

                    // DELETE：用 IS NULL 谓词定位删除 —— 若译成 name = NULL，这里会返回 0。
                    int removed = db.Delete<Scratch>().Where(x => x.Name == null).Execute();
                    Assert.Equal(1, removed);

                    // SELECT 验空。
                    Assert.Equal(0L, db.From<Scratch>().Count());
                    Assert.Equal(string.Empty, DmlRoundTrip.Signature(db));
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }
    }
}
