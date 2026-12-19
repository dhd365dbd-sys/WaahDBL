using System;
using System.Globalization;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Update
{
    /// <summary>
    /// <b>§3.1 UPDATE 的往返自证</b> —— 严格按「准备两类数据 → 读回对齐 → 改 → 验 → 验非目标 → 改回 → 验复原 → 清空」走。
    /// <para>
    /// <b>流程（用户指定，逐条落地）：</b>
    /// <list type="number">
    /// <item><b>准备前置</b>：确保表存在（<c>EnsureExists</c>），若已有数据则先 <c>Clear</c>（<c>DELETE FROM</c>）；</item>
    /// <item><b>准备数据</b>：灌入「目标行 <c>row1</c>」与「非目标行 <c>row2</c>」两类；</item>
    /// <item><b>读回对齐</b>：SELECT 出要操作的数据，断言它就是目标数据（id 不写死，按业务键对齐）；</item>
    /// <item><b>执行 UPDATE</b>：改目标行；</item>
    /// <item><b>验更新结果</b>：SELECT 回读目标行，逐列断言已变；</item>
    /// <item><b>验非目标</b>：SELECT 非目标行，断言一个字段都没被误改；</item>
    /// <item><b>改回</b>：把目标行改回原值；</item>
    /// <item><b>验复原</b>：SELECT 全表，断言与改之前逐字相同；</item>
    /// <item><b>清空</b>：<c>finally { Clear }</c>，即使断言失败也清掉数据。</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>为什么必须改回去。</b> 只断言「改完是 99.75」有一个致命盲区：如果种子数据本来就
    /// 是 99.75，或者 <c>SET</c> 整段被丢掉而目标列恰好等于期望值，这条断言照样通过。
    /// 加上「改回原值且全表签名与改之前逐字相同」，就把「<c>SET</c> 真的生效」和
    /// 「<c>WHERE</c> 真的只圈住了目标行」同时钉死：改错了行，改回去时签名对不上；
    /// <c>SET</c> 没生效，第一步就红；<c>WHERE</c> 失效，非目标行会在第 6 步就红。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class RoundTripTests
    {
        /// <summary>
        /// <b>单列往返</b>：<c>qty 12.50 → 99.75 → 12.50</c>，全程按上面九步走。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 更新_往返自证_单列改后改回(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                // 1. 准备前置：表存在则复用，有数据则清空。
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    // 2. 准备数据：目标行 row1 + 非目标行 row2。
                    DmlRoundTrip.SeedTargetAndNonTarget(db);

                    // 3. 读回对齐：SELECT 出目标行，确认它就是目标数据（id 不写死）。
                    Scratch targetBefore = DmlRoundTrip.FindByName(db, "row1");
                    Assert.NotNull(targetBefore);
                    Assert.Equal(12.50m, targetBefore.Qty);

                    // 非目标行也读回，作为「不应被动」的参照。
                    Scratch nonTarget = DmlRoundTrip.FindByName(db, "row2");
                    Assert.NotNull(nonTarget);
                    Assert.Equal(3.25m, nonTarget.Qty);

                    string before = DmlRoundTrip.Signature(db);

                    // 4. 执行 UPDATE：把 row1 的 qty 改成 99.75。
                    int updated = db.Update<Scratch>()
                        .Set(x => x.Qty, 99.75m)
                        .Where(x => x.Name == "row1")
                        .Execute();
                    Assert.Equal(1, updated);

                    // 5. 验更新结果：目标行逐列确认已变。
                    Scratch changed = DmlRoundTrip.FindByName(db, "row1");
                    Assert.NotNull(changed);
                    Assert.Equal(99.75m, changed.Qty);
                    Assert.Equal(targetBefore.Id, changed.Id);      // id 不变：UPDATE 不换行
                    Assert.Equal(targetBefore.Flag, changed.Flag);   // 只改了 qty，flag 不动
                    Assert.Equal(targetBefore.Created, changed.Created);

                    // 6. 验非目标：row2 一个字段都没被误改。
                    Scratch untouched = DmlRoundTrip.FindByName(db, "row2");
                    Assert.NotNull(untouched);
                    Assert.Equal(nonTarget.Id, untouched.Id);
                    Assert.Equal(nonTarget.Qty, untouched.Qty);
                    Assert.Equal(nonTarget.Flag, untouched.Flag);
                    Assert.Equal(nonTarget.Created, untouched.Created);

                    // 7. 改回：把 qty 改回原值（取自改前快照，不是硬编码常量）。
                    int restored = db.Update<Scratch>()
                        .Set(x => x.Qty, targetBefore.Qty)
                        .Where(x => x.Name == "row1")
                        .Execute();
                    Assert.Equal(1, restored);

                    // 8. 验复原：全表签名与改之前逐字相同。
                    Assert.Equal(before, DmlRoundTrip.Signature(db));
                }
                finally
                {
                    // 9. 清空：即使断言失败也清掉数据，保证可重复。
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>多列往返</b>：四个业务列<b>同时</b>改掉，再同时改回。
        /// <para>
        /// 单列往返测不出「链式 <c>SET</c> 只实现了第一个」这类缺陷 —— 一次只改一列时，
        /// 漏掉的那几次 <c>SET</c> 根本没有被调用。这里一次挂四个 <c>SET</c>，
        /// 中间态逐列断言，能定位到「哪一列没跟上」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 更新_往返自证_多列改后改回(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    DmlRoundTrip.SeedTargetAndNonTarget(db);

                    Scratch original = DmlRoundTrip.FindByName(db, "row1");
                    Assert.NotNull(original);

                    Scratch nonTarget = DmlRoundTrip.FindByName(db, "row2");
                    Assert.NotNull(nonTarget);

                    string before = DmlRoundTrip.Signature(db);
                    DateTime changed = new DateTime(2027, 12, 31, 23, 59, 58);

                    // 正向：四列全改（大小写、符号、布尔、日期各一）。
                    int updated = db.Update<Scratch>()
                        .Set(x => x.Name, "row1-changed")
                        .Set(x => x.Qty, -1.25m)
                        .Set(x => x.Flag, false)
                        .Set(x => x.Created, changed)
                        .Where(x => x.Id == original.Id)
                        .Execute();
                    Assert.Equal(1, updated);

                    // 验更新结果：逐列断言，哪一列没跟上就指向哪一列。
                    Scratch changedRow = DmlRoundTrip.FindByName(db, "row1-changed");
                    Assert.NotNull(changedRow);
                    Assert.Equal(original.Id, changedRow.Id);
                    Assert.Equal(-1.25m, changedRow.Qty);
                    Assert.False(changedRow.Flag);
                    Assert.Equal(changed, changedRow.Created);

                    // 验非目标：row2 一个字段都没被误改。
                    Scratch untouched = DmlRoundTrip.FindByName(db, "row2");
                    Assert.NotNull(untouched);
                    Assert.Equal(nonTarget.Id, untouched.Id);
                    Assert.Equal(nonTarget.Qty, untouched.Qty);
                    Assert.Equal(nonTarget.Flag, untouched.Flag);
                    Assert.Equal(nonTarget.Created, untouched.Created);

                    // 改回：用原快照逐列改回。
                    int restored = db.Update<Scratch>()
                        .Set(x => x.Name, original.Name)
                        .Set(x => x.Qty, original.Qty)
                        .Set(x => x.Flag, original.Flag)
                        .Set(x => x.Created, original.Created)
                        .Where(x => x.Id == original.Id)
                        .Execute();
                    Assert.Equal(1, restored);

                    // 验复原：整表逐字复原。
                    Assert.Equal(before, DmlRoundTrip.Signature(db));
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }
    }
}
