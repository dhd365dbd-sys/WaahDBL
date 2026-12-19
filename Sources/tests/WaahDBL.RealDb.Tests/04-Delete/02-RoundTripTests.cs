using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Delete
{
    /// <summary>
    /// <b>§4.1 DELETE 的往返自证</b> —— 严格按「准备两类数据 → 读回对齐 → 删 → 验删 → 验非删 → 清空」走。
    /// <para>
    /// DELETE 的失败模式比 UPDATE 更危险，因为它是<b>不可逆</b>的：<c>WHERE</c> 译错导致多删，
    /// 「删除成功、返回 2」这个结果看起来完全正常。所以只断「行没了」不够 ——
    /// 必须显式地「<b>SELECT 目标行确认删掉、再 SELECT 非目标行确认没被误删</b>」，
    /// 才能钉死「删掉的正好是预期那几行」。
    /// </para>
    /// <para>
    /// <b>流程（用户指定，逐条落地）：</b>
    /// <list type="number">
    /// <item><b>准备前置</b>：确保表存在、有数据则清空；</item>
    /// <item><b>准备数据</b>：灌入「目标 <c>row2</c>」与「非目标 <c>row1</c>」两类；</item>
    /// <item><b>读回对齐</b>：SELECT 出要删的目标行，断言它就是目标数据；</item>
    /// <item><b>执行 DELETE</b>：删目标行；</item>
    /// <item><b>验删除结果</b>：SELECT 目标行，断言它已不存在、且受影响行数正确；</item>
    /// <item><b>验非删除结果</b>：SELECT 非目标行，断言它仍在、字段一个没变；</item>
    /// <item><b>清空</b>：<c>finally { Clear }</c> 兜底。</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>关于「插回」的取舍</b>：上一版删完会把行插回去「自证复原」，但那是为验证
    /// INSERT 与 DELETE 的<b>组合</b>正确性，混入了不属于 DELETE 的断言。按你现在的流程，
    /// DELETE 用例只验证「删除本身」——删得准、不多删、不误删。INSERT 的复原验证
    /// 由 <c>02-Insert/04-RoundTripTests</c> 独立承担。两者职责分开，失败时定位更准。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class RoundTripTests
    {
        /// <summary>
        /// <b>单行闭环</b>：删 <c>row2</c>（目标），<c>row1</c>（非目标）必须原封不动。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 删除_往返自证_删目标_非目标不动(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    // 2. 准备数据：row1 非目标、row2 目标。
                    DmlRoundTrip.SeedTargetAndNonTarget(db);

                    // 3. 读回对齐：SELECT 出目标行，确认它就是目标数据（id 不写死）。
                    Scratch target = DmlRoundTrip.FindByName(db, "row2");
                    Assert.NotNull(target);
                    Assert.Equal(3.25m, target.Qty);

                    // 非目标行读回，作为「不该被动」的参照。
                    Scratch nonTarget = DmlRoundTrip.FindByName(db, "row1");
                    Assert.NotNull(nonTarget);
                    Assert.Equal(12.50m, nonTarget.Qty);

                    // 4. 执行 DELETE：删目标行 row2。
                    int deleted = db.Delete<Scratch>().Where(x => x.Name == "row2").Execute();
                    Assert.Equal(1, deleted);

                    // 5. 验删除结果：目标行已不存在，且表里只剩 1 行。
                    Assert.Null(DmlRoundTrip.FindByName(db, "row2"));
                    Assert.Equal(1L, db.From<Scratch>().Count());

                    // 6. 验非删除结果：非目标行仍在，字段一个没变。
                    Scratch surviving = DmlRoundTrip.FindByName(db, "row1");
                    Assert.NotNull(surviving);
                    Assert.Equal(nonTarget.Id, surviving.Id);
                    Assert.Equal(nonTarget.Name, surviving.Name);
                    Assert.Equal(nonTarget.Qty, surviving.Qty);
                    Assert.Equal(nonTarget.Flag, surviving.Flag);
                    Assert.Equal(nonTarget.Created, surviving.Created);
                }
                finally
                {
                    // 7. 清空兜底。
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>无匹配行</b>：删一个不存在的名字，必须返回 0，且表一行不少。
        /// <para>
        /// 这是 DELETE 最危险的失败模式：谓词没译进去（比如 <c>WHERE</c> 整段丢失），
        /// 语句会变成全表删除，返回值可能仍是「删了很多」而不是报错。所以同时断言
        /// 「返回 0」和「表还是那两行」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 删除_无匹配行_返回0_表不动(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    DmlRoundTrip.SeedTargetAndNonTarget(db);
                    string before = DmlRoundTrip.Signature(db);

                    int deleted = db.Delete<Scratch>().Where(x => x.Name == "no-such-row").Execute();

                    Assert.Equal(0, deleted);
                    Assert.Equal(2L, db.From<Scratch>().Count());
                    Assert.Equal(before, DmlRoundTrip.Signature(db));
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>全删闭环</b>：一次删掉全部两行，验证受影响行数必须是 2、且表真的空了。
        /// <para>
        /// 与单行版本的差别在<b>受影响行数</b>：这里必须是 2 而不是 1。受 1 行影响却删了 2 行，
        /// 或反之，都是驱动层把行数算错 —— 单行用例永远看不出来。
        /// </para>
        /// <para>
        /// 另一个考点是<b>空表</b>：<c>COUNT(*) = 0</c> 与 <c>ToList()</c> 得到空集合，
        /// 这两条路径在物化层是分开的，空结果集时有的实现会抛「没有行」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 删除_往返自证_全删后表空(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    DmlRoundTrip.SeedTargetAndNonTarget(db);

                    List<Scratch> before = DmlRoundTrip.ReadAll(db);
                    Assert.Equal(2, before.Count);

                    int deleted = db.Delete<Scratch>().Where(x => x.Id > 0).Execute();
                    Assert.Equal(2, deleted);

                    // 验删除结果：表必须是空的，且「读空表」本身不能抛。
                    Assert.Equal(0L, db.From<Scratch>().Count());
                    Assert.Empty(DmlRoundTrip.ReadAll(db));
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
