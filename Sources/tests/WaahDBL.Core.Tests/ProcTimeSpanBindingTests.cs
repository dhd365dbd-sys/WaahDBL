using System;
using WaahDBL.Dialect;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>存储过程参数的 <c>TimeSpan</c> 必须按「时长」而不是「时刻」绑定</b>（D307 / B15）。
    /// <para>
    /// <b>缺陷</b>：<c>ProcBuilder.ToDbType</c> 把 <c>TimeSpan</c> 映射成 <c>DbType.Time</c>。
    /// 而 <c>DbType.Time</c> 在本库是<b>时刻语义</b>的开关（00:00–23:59），
    /// DML 侧的 <c>TimeSpan</c> 默认载体却是<b>时长</b>（SS/SQLite ticks、PG interval、
    /// Oracle INTERVAL DAY TO SECOND、MySQL time(6)）。
    /// </para>
    /// <para>
    /// 后果分两种方言：
    /// </para>
    /// <list type="bullet">
    /// <item><b>PG / Oracle</b>：<c>ParameterBinder.ResolveTimeSpan</c> 直接抛
    /// 「请去掉 <c>[Column(StoreTimeSpanAsTime = true)]</c>」—— 而存储过程参数
    /// <b>根本没有那个特性入口</b>，报文指向一条用户走不通的路；</item>
    /// <item><b>SQL Server</b>：不抛，但 OUT 绑成 <c>time</c>，与同一过程的
    /// <c>In("@ts", ts)</c>（按 ticks 绑 bigint）<b>同一个 CLR 类型、两种 SQL 类型</b>。</item>
    /// </list>
    /// <para>
    /// <b>修法</b>：<c>ToDbType(TimeSpan)</c> 改成中立声明 <c>Int64</c>，
    /// 由 <c>ParameterBinder</c> 按方言换成真正的载体。
    /// </para>
    /// </summary>
    public class ProcTimeSpanBindingTests
    {
        /// <summary>
        /// 「只有时长载体、没有时刻语义」的方言替身 —— 等价于 PostgreSQL / Oracle。
        /// <para>
        /// <see cref="TestDialect"/> 默认声明 <c>SupportsTimeSpanAsTime = true</c>（SQL Server 形态），
        /// 所以必须显式重新实现接口才能复现「PG/Oracle 会抛」的那一半。
        /// </para>
        /// </summary>
        private sealed class DurationOnlyDialect : TestDialect, ITimeSpanDialect
        {
            TimeSpanStorage ITimeSpanDialect.TimeSpanStorage
            {
                get { return TimeSpanStorage.Interval; }
            }

            bool ITimeSpanDialect.SupportsTimeSpanAsTime
            {
                get { return false; }
            }
        }

        private static WaahDBLContext CreateContext(IDialect dialect, FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>Out&lt;TimeSpan&gt; 在「只有时长载体」的方言上不该抛「时刻语义」</b>。
        /// <para>
        /// 修前：<c>ToDbType</c> 给出 <c>DbType.Time</c> ⇒ <c>ResolveTimeSpan</c> 走进
        /// 「StoreTimeSpanAsTime」那条守卫 ⇒ 报文让用户去掉一个他从未写过的特性。
        /// </para>
        /// </summary>
        [Fact]
        public void Out_TimeSpan_按时长绑定_不抛时刻语义()
        {
            DurationOnlyDialect dialect = new DurationOnlyDialect();
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 0;

            using (WaahDBLContext db = CreateContext(dialect, connection))
            {
                // 修前这一句必抛 NotSupportedException（Feature = "TimeSpan 时刻语义"）。
                db.Ado.Proc("p_demo")
                    .Out<TimeSpan>("@duration")
                    .Execute();
            }
        }

        /// <summary>
        /// <b>In 与 Out 用同一种载体</b>（SQL Server 形态的替身）。
        /// <para>
        /// <see cref="TestDialect"/> 的 <c>SupportsTimeSpanAsTime = true</c> 等价于 SQL Server：
        /// 修前 <c>In</c> 按 ticks 绑 <c>bigint</c>、<c>Out</c> 绑 <c>time</c> ——
        /// 同一过程同一个 CLR 类型两种 SQL 类型。修后两者都是「时长」。
        /// </para>
        /// <para>
        /// 判据：只要 <c>Out&lt;TimeSpan&gt;</c> 不再被当成「时刻语义」，
        /// 这条链就不会走到那个特性守卫 —— 用「不抛」表达即可（载体的具体 DbType
        /// 由 <c>ParameterBinder</c> 按方言决定，单独断言它属于 binder 的测试范围）。
        /// </para>
        /// </summary>
        [Fact]
        public void In与Out_TimeSpan_同语义_不抛()
        {
            TestDialect dialect = new TestDialect();
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 0;

            using (WaahDBLContext db = CreateContext(dialect, connection))
            {
                db.Ado.Proc("p_demo")
                    .In("@duration", TimeSpan.FromMinutes(90))
                    .Out<TimeSpan>("@elapsed")
                    .Execute();
            }
        }
    }
}
