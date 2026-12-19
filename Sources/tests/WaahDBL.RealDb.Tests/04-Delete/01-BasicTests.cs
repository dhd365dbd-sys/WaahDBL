using System;
using System.Globalization;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Delete
{
    /// <summary>
    /// <b>§4.1 DELETE 基础形态</b> —— <c>DELETE FROM t WHERE pred</c>。
    /// <para>
    /// 断言的重点与 UPDATE 一致：<b>受影响行数</b> + <b>该删的删了</b> + <b>该留的还在</b>。
    /// 最后一条尤其重要 —— WHERE 译错导致多删，在「删除成功」的视角下是看不出来的。
    /// </para>
    /// <para>
    /// 表用「首次创建 + <c>DELETE FROM</c> 清空」复用，所以<b>不写死 id</b>，
    /// 描述也只拼业务列。与往返用例（<c>02-RoundTripTests</c>）策略一致。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class BasicTests
    {
        /// <summary>§4.1 按谓词删一行。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 删除_WHERE(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    DmlRoundTrip.SeedTargetAndNonTarget(db);

                    int deleted = db.Delete<Scratch>().Where(x => x.Name == "row2").Execute();

                    Assert.Equal(1, deleted);
                    Assert.Equal(1L, db.From<Scratch>().Count());
                    Assert.Equal("row1/12.5000/True", DescribeAll(db));
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// §4.1 <b>无匹配行时返回 0</b>，且表一行都不能少。
        /// <para>
        /// 这是 DELETE 最危险的失败模式：谓词没译进去（比如 <c>WHERE</c> 整段丢失），
        /// 语句会变成全表删除，返回值可能仍是「删了很多」而不是报错。所以这里同时断言
        /// 「返回 0」和「表还是那两行」。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 删除_无匹配行_返回0(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    DmlRoundTrip.SeedTargetAndNonTarget(db);

                    int deleted = db.Delete<Scratch>().Where(x => x.Name == "no-such-row").Execute();

                    Assert.Equal(0, deleted);
                    Assert.Equal(2L, db.From<Scratch>().Count());
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        private static string DescribeAll(WaahDBLContext db)
        {
            return ResultWriter.Cells(
                db.From<Scratch>().Select(x => x)
                    .OrderBy<Scratch>(x => new object[] { x.Id })
                    .ToList(),
                row => row.Name + "/"
                    + row.Qty.ToString("0.0000", CultureInfo.InvariantCulture) + "/"
                    + row.Flag);
        }
    }
}
