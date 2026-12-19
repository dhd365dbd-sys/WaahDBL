using System;
using System.Data;
using WaahDBL.Execution;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b><c>DateTime</c> 参数的 <see cref="DateTime.Kind"/> 不参与传输</b>（2026-11-08 真库实测）。
    /// <para>
    /// 本库把 CLR <c>DateTime</c> 映射成「无时区的墙上时间」：SQL Server <c>datetime2</c>、
    /// PG <c>timestamp</c>、MySQL <c>datetime</c>、Oracle <c>TIMESTAMP</c>、SQLite TEXT。
    /// 四家的驱动都忽略 <c>Kind</c>、照原样写墙上时间；<b>只有 Npgsql 会拦</b>
    /// （<c>Cannot write DateTime with Kind=UTC to PostgreSQL type 'timestamp without time zone'</c>），
    /// 于是 <c>Where(x =&gt; x.CreatedAt &gt;= DateTime.UtcNow.AddDays(-7))</c> 在 PG 上必炸。
    /// </para>
    /// <para>
    /// 修法是在 <see cref="ParameterBinder.Resolve"/> 里把标记抹成 <c>Unspecified</c>：
    /// <b>只换 Kind、不动刻度</b>（用 <c>DateTime.SpecifyKind</c> 而不是 <c>ToUniversalTime</c>），
    /// 这样五方言对同一个 <c>DateTime</c> 的落库/比较口径才一致。
    /// </para>
    /// </summary>
    public class DateTimeParameterKindTests
    {
        private static readonly DateTime Base = new DateTime(2024, 1, 15, 6, 30, 15, 250);

        /// <summary>Utc → Unspecified，刻度逐 tick 不变（不是换算成 UTC）。</summary>
        [Fact]
        public void Utc标记被抹成Unspecified_刻度不变()
        {
            DateTime utc = DateTime.SpecifyKind(Base, DateTimeKind.Utc);

            DateTime actual = Assert.IsType<DateTime>(Bind(new TestDialect(), utc));
            Assert.Equal(DateTimeKind.Unspecified, actual.Kind);
            Assert.Equal(utc.Ticks, actual.Ticks);
            Assert.Equal(Base.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                actual.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        }

        /// <summary>Local → Unspecified，刻度不变（不做时区换算）。</summary>
        [Fact]
        public void Local标记被抹成Unspecified_刻度不变()
        {
            DateTime local = DateTime.SpecifyKind(Base, DateTimeKind.Local);

            DateTime actual = Assert.IsType<DateTime>(Bind(new TestDialect(), local));

            Assert.Equal(DateTimeKind.Unspecified, actual.Kind);
            Assert.Equal(local.Ticks, actual.Ticks);
        }

        /// <summary>已经是 Unspecified 的值原样返回（不做多余的对象分配）。</summary>
        [Fact]
        public void Unspecified原样返回()
        {
            object value = DateTime.SpecifyKind(Base, DateTimeKind.Unspecified);

            Assert.Same(value, Bind(new TestDialect(), value));
        }

        /// <summary>null → <see cref="DBNull"/>（与 SQL 的 NULL 语义一致，驱动收到裸 null 会抛）。</summary>
        [Fact]
        public void null仍是DBNull()
        {
            Assert.Same(DBNull.Value, Bind(new TestDialect(), null));
        }

        /// <summary>非 DateTime 的值完全不受这条规则影响。</summary>
        [Fact]
        public void 其它类型不受影响()
        {
            TestDialect dialect = new TestDialect();

            Assert.Equal("abc", Bind(dialect, "abc"));
            Assert.Equal(42, Bind(dialect, 42));

            // decimal 在「有原生十进制」的方言上保持原值（只有 SQLite 那类才转 double）。
            Assert.Equal(1.25m, Bind(dialect, 1.25m));
        }

        /// <summary>走统一入口，只取绑定值（类型断言用不到）。</summary>
        private static object Bind(WaahDBL.Dialect.IDialect dialect, object value)
        {
            System.Data.DbType? dbType;
            object boundValue;
            ParameterBinder.Resolve(dialect, null, null, value, out dbType, out boundValue);
            return boundValue;
        }
    }
}
