using System;
using System.Globalization;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Update
{
    /// <summary>
    /// <b>§3.1 UPDATE 基础形态</b> —— <c>SET 列 = 表达式 WHERE 谓词</c>。
    /// <para>
    /// UPDATE 的断言必须同时看三件事：<b>受影响行数</b>、<b>目标行变了</b>、
    /// <b>非目标行没变</b>。第三件最容易被漏掉 —— WHERE 写成恒真时，目标行照样正确，
    /// 只有「隔壁那行也被改了」能暴露问题。
    /// </para>
    /// <para>
    /// 表用「首次创建 + <c>DELETE FROM</c> 清空」复用，所以<b>所有定位走业务键（name），
    /// 不写死 id</b>。这是与往返用例（<c>02-RoundTripTests</c>）一致的策略。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class BasicTests
    {
        /// <summary>
        /// §3.1 常量赋值 + 单行定位。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 更新_常量SET(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    DmlRoundTrip.SeedTargetAndNonTarget(db);

                    int updated = db.Update<Scratch>()
                        .Set(x => x.Qty, 99.75m)
                        .Where(x => x.Name == "row1")
                        .Execute();

                    Assert.Equal(1, updated);
                    Assert.Equal(
                        "row1/99.7500/True,row2/3.2500/False",
                        DescribeAll(db));
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// §3.1 自引用表达式：<c>SET qty = qty - 10</c>。
        /// <para>
        /// 这条抓的是「右值里的列引用被当成参数」这类错误 —— 若译成 <c>SET qty = @p0</c>，
        /// 结果会是 2.5 而不是 -7.5，值一看就错。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 更新_自引用表达式SET(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    DmlRoundTrip.SeedTargetAndNonTarget(db);

                    // 定位用业务键，不用 id —— 表复用导致 id 漂移。
                    int updated = db.Update<Scratch>()
                        .Set(x => x.Qty, x => x.Qty - 10m)
                        .Where(x => x.Name == "row2")
                        .Execute();

                    Assert.Equal(1, updated);
                    Assert.Equal(
                        "row1/12.5000/True,row2/-6.7500/False",
                        DescribeAll(db));
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// §3.1 <b>无匹配行时返回 0</b>。
        /// <para>
        /// 这条防的是「受影响行数恒为 1」——有些驱动/实现会返回 <c>-1</c> 或 <c>1</c>，
        /// 让上层误以为更新成功。真库里 <c>ExecuteNonQuery</c> 的返回值就是匹配行数，
        /// 必须如实透出。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 更新_无匹配行_返回0(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    DmlRoundTrip.SeedTargetAndNonTarget(db);

                    int updated = db.Update<Scratch>()
                        .Set(x => x.Qty, 1m)
                        .Where(x => x.Name == "no-such-row")
                        .Execute();

                    Assert.Equal(0, updated);
                    Assert.Equal(
                        "row1/12.5000/True,row2/3.2500/False",
                        DescribeAll(db));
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
