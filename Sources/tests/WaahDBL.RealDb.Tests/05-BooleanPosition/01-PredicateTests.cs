using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.BooleanPosition
{
    /// <summary>
    /// <b>§1.4 布尔值出现在「谓词位」</b> —— <c>WHERE</c> / <c>HAVING</c> / <c>ON</c> 的位置。
    /// <para>
    /// 这是 V67 的重点回归。为什么非要在真库上验：SQL Server 的 <c>bit</c> 是<b>值类型</b>
    /// 不是布尔类型，<c>WHERE [onlineorderflag]</c> 会抛<b>运行时</b> T-SQL 4145
    /// （<c>An expression of non-boolean type specified in a context where a condition is expected</c>）。
    /// 文本断言看这段 SQL 完全合法 —— 只有把语句发给服务器才会炸。
    /// </para>
    /// <para>
    /// <b>断言里必须查参数值</b>：V67 把 <c>!x</c> 译成 <c>col = @p0</c> 之后，「取反」不再
    /// 体现在 SQL 文本里，而体现在<b>参数值</b>上。只看文本会放过「文本对、参数错」——
    /// 那会造成静默的错行，比抛异常更难发现。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class PredicateTests
    {
        /// <summary>全表行数：<c>waahdbltest.smoke_order_header</c>（自建 12 行）。</summary>
        private const long TotalOrders = 12L;

        /// <summary>真值行数：<c>onlineorderflag = 1</c>（种子 id 1–8）。</summary>
        private const long OnlineOrders = 8L;

        /// <summary>假值行数：<c>onlineorderflag = 0</c>（种子 id 9–12）。</summary>
        private const long OfflineOrders = 4L;

        /// <summary>§1.4 <c>x == true</c> ⇒ <c>col = @p0(true)</c>。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 谓词位_等于true(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var query = db.From<SalesOrderHeader>().Where(h => h.OnlineOrderFlag == true);
                RenderedSql rendered = query.ToRendered();

                Assert.Equal(OnlineOrders, query.Count());
                AssertSingleBooleanParameter(engine, rendered, true);
            }
        }

        /// <summary>§1.4 <c>x == false</c> ⇒ <c>col = @p0(false)</c>。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 谓词位_等于false(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var query = db.From<SalesOrderHeader>().Where(h => h.OnlineOrderFlag == false);
                RenderedSql rendered = query.ToRendered();

                Assert.Equal(OfflineOrders, query.Count());
                AssertSingleBooleanParameter(engine, rendered, false);
            }
        }

        /// <summary>
        /// §1.4 逻辑非 <c>!x</c> ⇒ <c>col = @p0(false)</c>。
        /// <para>
        /// <b>不能出 <c>NOT col</c></b>：T-SQL 与 Oracle 都不接受「非布尔类型的操作数」，
        /// 这正是修复前 SQL Server 抛 4145 的直接原因 —— 也是这条用例存在的全部理由
        /// （MySQL / PostgreSQL 当时跑出 3806 是对的，只有 SQL Server 抛异常）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 谓词位_取反(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var query = db.From<SalesOrderHeader>().Where(h => !h.OnlineOrderFlag);
                RenderedSql rendered = query.ToRendered();

                Assert.Equal(OfflineOrders, query.Count());
                AssertSingleBooleanParameter(engine, rendered, false);

                Assert.DoesNotContain("NOT", rendered.Sql);
            }
        }

        /// <summary>
        /// §1.4 裸布尔列 <c>x</c> ⇒ <c>col = @p0(true)</c>。
        /// <para>
        /// V67 之前这个写法被构建期守卫直接拒绝（<c>NotSupportedException</c>），
        /// 理由就是它在 SQL Server / Oracle 上不合法。现在改成参数化等值比较，
        /// 五方言逐字相同，也就不必再拒绝了。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 谓词位_裸列(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                var query = db.From<SalesOrderHeader>().Where(h => h.OnlineOrderFlag);
                RenderedSql rendered = query.ToRendered();

                Assert.Equal(OnlineOrders, query.Count());
                AssertSingleBooleanParameter(engine, rendered, true);
            }
        }

        /// <summary>三库总行数必须等于真值 + 假值 —— 布尔列在表里没有 NULL。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 谓词位_真假互补(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);
                long total = db.From<SalesOrderHeader>().Count();
                long online = db.From<SalesOrderHeader>().Where(h => h.OnlineOrderFlag).Count();
                long offline = db.From<SalesOrderHeader>().Where(h => !h.OnlineOrderFlag).Count();

                Assert.Equal(TotalOrders, total);
                Assert.Equal(total, online + offline);
            }
        }

        /// <summary>
        /// 断言「谓词是 <c>col = @p0</c> 且只有一个布尔参数」，且参数值就是期望的那个。
        /// <para>
        /// 同时验三件事，缺一不可：SQL 形态（不是 <c>NOT</c>、不是字面量内联）、
        /// 参数个数（多一个就是别的逻辑混进来了）、参数值（取反到底有没有生效）。
        /// </para>
        /// </summary>
        private static void AssertSingleBooleanParameter(DbEngine engine, RenderedSql rendered, bool expected)
        {
            // 参数前缀：Oracle 用冒号（:p0），其余四家用 @p0。
            string paramRef = engine == DbEngine.Oracle ? ":p0" : "@p0";
            Assert.Contains(
                RealDbTargets.Quote(engine, "onlineorderflag") + " = " + paramRef,
                rendered.Sql);

            Assert.Single(rendered.Parameters);

            // 参数值：Oracle 把 bool 归一化成 short(0/1)（NUMBER(1) 列），其余四家保留 bool。
            if (engine == DbEngine.Oracle)
            {
                Assert.Equal(expected ? (short)1 : (short)0, rendered.Parameters[0].Value);
            }
            else
            {
                Assert.Equal(expected, (bool)rendered.Parameters[0].Value);
            }
        }
    }
}
