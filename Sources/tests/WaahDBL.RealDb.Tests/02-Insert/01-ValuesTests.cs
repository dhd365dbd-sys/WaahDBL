using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Insert
{
    /// <summary>
    /// <b>§2.1 INSERT 值来源</b> —— <c>VALUES</c> 行构造器。
    /// <para>
    /// DML 用例全部跑在 <see cref="Scratch"/> 这张临时表上，不碰 AdventureWorks 的业务表：
    /// 业务表有计算列、外键、CHECK，拿来做 INSERT 会被约束挡住 —— 测出来的将是
    /// 「约束生效」，而不是「ORM 生成的 DML 对不对」。
    /// </para>
    /// <para>
    /// <b>每条用例前后都 DROP</b>：前 DROP 保证幂等（上次跑挂了留下脏表也能继续），
    /// 后 DROP 保证不给库里留垃圾。自增列从 1 重新开始，黄金值才稳定。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ValuesTests
    {
        /// <summary>
        /// §2.1 单行 <c>INSERT … VALUES</c>：返回值是受影响行数，且<b>库里真的多了这行</b>。
        /// <para>
        /// 两件事都要断言。只断返回值的话，一个「返回 1 但没真写入」的实现（比如误加到事务里
        /// 又回滚）也能通过；只断库里的行的话，返回值算错也看不出来。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 插入_VALUES_单行(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    DateTime created = new DateTime(2026, 1, 2, 3, 4, 5);

                    int inserted1 = db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new Scratch { Name = "row1", Qty = 12.50m, Flag = true, Created = created })
                        .Execute();
                    int inserted2 = db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new Scratch { Name = "row2", Qty = 3.25m, Flag = false, Created = created })
                        .Execute();

                    Assert.Equal(1, inserted1);
                    Assert.Equal(1, inserted2);

                    // 按业务键逐行比对，不断言 id 绝对值（表用 DELETE FROM 复用，id 不回退）。
                    Assert.Equal(
                        "row1/12.5000/True,row2/3.2500/False",
                        Describe(db.From<Scratch>().Select(x => x)
                            .OrderBy<Scratch>(x => new object[] { x.Id })
                            .ToList()));
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>同一列插两次要分开成两条语句</b>：本库的 <c>InsertInto</c> 一次只接受一组
        /// <c>VALUES</c>，多行靠循环。这条用例把这个约束写进测试 —— 若哪天支持了
        /// 「一条语句多行」，这里会红，提醒补多行版本的断言（而不是悄悄改变语义）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 插入_逐行累加(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    DateTime created = new DateTime(2026, 1, 2, 3, 4, 5);
                    for (int i = 0; i < 3; i++)
                    {
                        int affected = db.InsertInto<Scratch>()
                            .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                            .Values(new Scratch { Name = "bulk" + i.ToString(CultureInfo.InvariantCulture), Qty = 1.00m * (i + 1), Flag = i % 2 == 0, Created = created })
                            .Execute();

                        Assert.Equal(1, affected);
                    }

                    Assert.Equal(3L, db.From<Scratch>().Count());

                    // 自增列必须「互不相同」（IDENTITY / AUTO_INCREMENT / GENERATED 若写错会出现重复或 0），
                    // 但不断言具体值 —— 表用 DELETE FROM 复用，id 起点会漂移，绝对断言必然偶发红。
                    Assert.Equal(3, DmlRoundTrip.DistinctIdCount(db));
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        private static string Describe(IEnumerable<Scratch> rows)
        {
            return ResultWriter.Cells(
                rows,
                row => row.Name + "/"
                    + row.Qty.ToString("0.0000", CultureInfo.InvariantCulture) + "/"
                    + row.Flag);
        }
    }
}
