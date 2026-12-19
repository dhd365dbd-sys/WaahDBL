using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.BooleanPosition
{
    /// <summary>
    /// <b>§1.2 布尔值出现在「值位」</b> —— <c>SELECT</c> 投影 / <c>ORDER BY</c> / <c>SET</c> 的位置。
    /// <para>
    /// 谓词位可以靠 <c>col = @p0</c> 绕过去，<b>值位绕不过去</b>：这里要的是一个「值」，
    /// 不是一个「条件」。有布尔类型的方言（PG / MySQL / SQLite）直接出 <c>NOT col</c>；
    /// 只有 <c>bit</c> / <c>NUMBER(1)</c> 的方言必须出<b>三支 CASE</b>。
    /// </para>
    /// <para>
    /// <b>最容易写错的一处是 <c>ELSE</c></b>。隐式 <c>ELSE NULL</c> 才能让 <c>NOT NULL</c>
    /// 仍是 NULL，与 C# 的 <c>!null == null</c> 一致。补 <c>ELSE 0</c> 是 FreeSql / EF Core /
    /// 很多 ORM 的共同做法、也是共同错误 —— 会把 NULL 行读成 <c>false</c>。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ValueTests
    {
        // 自建 smoke_order_header：12 行，onlineorderflag 8 真（id 1–8）/ 4 假（id 9–12）。
        private const long TotalOrders = 12L;
        private const long OnlineOrders = 8L;
        private const long OfflineOrders = 4L;

        /// <summary>
        /// §1.2 值位取反：<c>Select(x =&gt; !x.Flag)</c>。
        /// <para>
        /// 按引擎断言形态：SQL Server 必须是三支 <c>CASE</c> 且<b>不带 ELSE</b>；
        /// 其余两家必须是 <c>NOT col</c>。形态错了值也可能碰巧对（非 NULL 行），
        /// 所以形态与值都要断。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 值位_取反投影(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var query = db.From<SalesOrderHeader>().Select<bool>(h => !h.OnlineOrderFlag);
                string sql = query.ToRendered().Sql;

                if (engine == DbEngine.SqlServer || engine == DbEngine.Oracle)
                {
                    Assert.Contains("CASE WHEN", sql);
                    Assert.DoesNotContain("ELSE", sql);
                }
                else
                {
                    Assert.Contains("NOT " + RealDbTargets.Quote(engine, "onlineorderflag"), sql);
                }

                List<bool> values = query.ToList();
                Assert.Equal(TotalOrders, values.Count);
                Assert.Equal(OfflineOrders, CountTrue(values));
            }
        }

        /// <summary>
        /// §1.2 极性折叠：<c>!!x</c> 的 SQL 必须与 <c>x</c> <b>逐字相同</b>，
        /// <c>!!!x</c> 必须与 <c>!x</c> 逐字相同。
        /// <para>
        /// 逐字比对比「查有没有 <c>NOT</c> 字样」强得多：SQL Server 的取反形是 <c>CASE</c>，
        /// 根本没有 <c>NOT</c> 可查；而且偶数层若漏折，会多出一层包装，文本一变就红。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 值位_极性折叠(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var plain = db.From<SalesOrderHeader>().Select<bool>(h => h.OnlineOrderFlag);
                var twice = db.From<SalesOrderHeader>().Select<bool>(h => !!h.OnlineOrderFlag);
                var once = db.From<SalesOrderHeader>().Select<bool>(h => !h.OnlineOrderFlag);
                var thrice = db.From<SalesOrderHeader>().Select<bool>(h => !!!h.OnlineOrderFlag);

                Assert.Equal(plain.ToRendered().Sql, twice.ToRendered().Sql);
                Assert.Equal(once.ToRendered().Sql, thrice.ToRendered().Sql);

                Assert.Equal(OnlineOrders, CountTrue(plain.ToList()));
                Assert.Equal(OnlineOrders, CountTrue(twice.ToList()));
                Assert.Equal(OfflineOrders, CountTrue(once.ToList()));
                Assert.Equal(OfflineOrders, CountTrue(thrice.ToList()));
            }
        }

        /// <summary>
        /// §1.7 布尔值在<b>排序位</b>：<c>OrderBy(flag)</c> 的值序列必须与手工算出来的一致。
        /// <para>
        /// 这条最容易被写错：如果三支 CASE 的两个分支写反（<c>THEN 1 … THEN 0</c>），
        /// 只断言「NULL 行还是 NULL」是抓不到的 —— 非 NULL 行会整体反向。
        /// 所以断言的是<b>非 NULL 行的实际值序列</b>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 排序位_布尔排序(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var query = db.From<SalesOrderHeader>()
                    .Select(h => new { h.SalesOrderId, h.OnlineOrderFlag })
                    .OrderBy(r => new object[] { r.OnlineOrderFlag, r.SalesOrderId })
                    .Take(3);

                List<bool> flags = query.ToList().Select(x => x.OnlineOrderFlag).ToList();

                // ASC 时 false 在前：SQL Server / MySQL 的 bit/tinyint(1) 排序与 PG 的 boolean 排序
                // 在「false < true」这一点上一致，所以这个序列三库应当相同。
                Assert.Equal(3, flags.Count);
                for (int i = 0; i < flags.Count; i++)
                {
                    Assert.False(flags[i]);
                }
            }
        }

        private static long CountTrue(List<bool> values)
        {
            long count = 0;
            for (int i = 0; i < values.Count; i++)
            {
                if (values[i]) { count++; }
            }
            return count;
        }
    }
}
