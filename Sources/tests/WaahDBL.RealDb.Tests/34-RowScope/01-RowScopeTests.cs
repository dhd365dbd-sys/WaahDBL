using System;
using System.Globalization;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.RowScope
{
    /// <summary>
    /// <b>无 WHERE 的 UPDATE / DELETE 在真库上的行为</b>（V90）。
    /// <para>
    /// 构建期拒绝只是「不发 SQL」；本文件要证的是另外两件事：
    /// <list type="number">
    /// <item><b>否决不执行</b>：抛异常之后，表里的数据<b>一行都没变</b> ——
    /// 如果守卫只是「抛之前顺手发了 SQL」，数据照样会烂，用例必须能抓到；</item>
    /// <item><b><c>AllowAllRows()</c> 真的改了全部行</b> —— 逃生口不是空语句，
    /// 否则用户按报文改完代码会拿到「0 行受影响」这种更坏的结果。</item>
    /// </list>
    /// </para>
    /// <para>
    /// 表用「首次创建 + <c>DELETE FROM</c> 清空」，定位一律走业务键（name）。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class RowScopeTests
    {
        /// <summary>
        /// 单表 UPDATE 无 Where：构建期抛，且<b>数据原封不动</b>。
        /// <para>
        /// 这条的黄金值是 <c>row1/12.5000/True,row2/3.2500/False</c>：
        /// 只要守卫被绕过、UPDATE 真跑了一次，qty 就会变成 99.75，断言立刻红。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 更新_无Where_构建期否决且一行未改(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    DmlRoundTrip.SeedTargetAndNonTarget(db);
                    string before = DescribeAll(db);
                    Assert.Equal("row1/12.5000/True,row2/3.2500/False", before);

                    NotSupportedException error = Assert.Throws<NotSupportedException>(delegate
                    {
                        db.Update<Scratch>().Set(x => x.Qty, 99.75m).Execute();
                    });

                    Assert.Equal("UPDATE 无 Where", error.Feature);
                    // 关键：一行都没改（守卫必须在执行前拦下，而不是执行后补抛）。
                    Assert.Equal(before, DescribeAll(db));
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>单表 DELETE 无 Where：构建期抛，且<b>一行都没被删</b>。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 删除_无Where_构建期否决且一行未删(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    DmlRoundTrip.SeedTargetAndNonTarget(db);

                    NotSupportedException error = Assert.Throws<NotSupportedException>(delegate
                    {
                        db.Delete<Scratch>().Execute();
                    });

                    Assert.Equal("DELETE 无 Where", error.Feature);
                    Assert.Equal("row1/12.5000/True,row2/3.2500/False", DescribeAll(db));
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// <c>AllowAllRows()</c>：全表更新真的发生（两行都变），受影响行数如实返回 2。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 更新_AllowAllRows_改到全部行(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    DmlRoundTrip.SeedTargetAndNonTarget(db);

                    int affected = db.Update<Scratch>()
                        .Set(x => x.Qty, 99.75m)
                        .AllowAllRows()
                        .Execute();

                    Assert.Equal(2, affected);
                    Assert.Equal("row1/99.7500/True,row2/99.7500/False", DescribeAll(db));
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary><c>AllowAllRows()</c>：全表删除真的清空（两行都没了）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 删除_AllowAllRows_清空全部行(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    DmlRoundTrip.SeedTargetAndNonTarget(db);

                    int affected = db.Delete<Scratch>().AllowAllRows().Execute();

                    Assert.Equal(2, affected);
                    Assert.Equal(string.Empty, DescribeAll(db));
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
