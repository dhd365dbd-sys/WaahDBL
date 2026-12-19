using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Insert
{
    /// <summary>
    /// <b>§2.1 INSERT 的第二种值来源：query</b> —— <c>INSERT INTO … SELECT …</c>。
    /// <para>
    /// 与 <c>VALUES</c> 的区别不只是语法：<c>SELECT</c> 源可以是任意查询（带 <c>WHERE</c>、
    /// <c>JOIN</c>、聚合），行数由查询决定，所以「插入多少行」这件事本身就是一个断言点。
    /// </para>
    /// <para>
    /// 构建期还有一条硬校验：<b>INSERT 的列数必须等于 SELECT 的投影列数</b>。
    /// 数量不符时必须在构建期抛，不能等到数据库返回一个含糊的「列数不匹配」。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class InsertSelectTests
    {
        /// <summary>
        /// §2.1 从 <c>waahdbltest.smoke_person</c> 取 3 行写入临时表：返回受影响行数 = 3。
        /// <para>
        /// 投影类型是匿名类型 —— 这条同时验证「<c>INSERT … SELECT</c> 不经过物化」：
        /// 若实现走 <c>ToList()</c> 再插，会撞上集合运算那条已知缺陷
        /// （<c>SetOperationBuilder.ReadOne</c> 把结果当标量）。这里能过，说明它确实
        /// 把 <c>SELECT</c> 拼进了 <c>INSERT</c>，交给数据库一次执行。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 插入_SELECT来源(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    var source = db.From<Person>()
                        .Where(p => p.BusinessEntityId <= 3)
                        .Select(p => new
                        {
                            Name = p.FirstName,
                            Qty = 1.00m,
                            Flag = p.NameStyle,
                            Created = p.ModifiedDate
                        });

                    var insert = db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .From(source);

                    // 语句里必须是 SELECT，不是 VALUES —— 这是「值来源是查询」的直接证据。
                    Assert.Contains("SELECT", insert.ToRendered().Sql);
                    Assert.DoesNotContain("VALUES", insert.ToRendered().Sql);

                    int affected = insert.Execute();

                    Assert.Equal(3, affected);
                    Assert.Equal(3L, db.From<Scratch>().Count());

                    // 三行的名字必须来自 smoke_person 的 id 1–3，顺序由源查询的排序决定。
                    List<string> names = db.From<Scratch>().Select(x => x)
                        .OrderBy<Scratch>(x => new object[] { x.Id })
                        .ToList()
                        .Select(x => x.Name)
                        .ToList();

                    Assert.Equal("Ken,Terri,Roberto", string.Join(",", names));
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// §2.1 <b>列数不匹配必须在构建期抛</b>。
        /// <para>
        /// 这条用例<b>连数据库都不需要</b>（异常发生在 <c>From</c> 调用的那一刻），
        /// 但仍放在真库工程里：它是「构建期否决」这条铁律的一部分，
        /// 和 <c>INSERT_OUTPUT</c> 的 MySQL 否决属于同一类保证。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 插入_SELECT列数不匹配_构建期抛(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                    delegate
                    {
                        var source = db.From<Person>()
                            .Where(p => p.BusinessEntityId <= 3)
                            .Select(p => new { Name = p.FirstName, Qty = 1.00m });

                        db.InsertInto<Scratch>()
                            .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                            .From(source);
                    });

                Assert.Contains("列数", error.Message);
            }
        }
    }
}
