using System;
using System.Data;
using WaahDBL.Dialect;
using Xunit;

namespace WaahDBL.Dialect.Tests.BulkInsert
{
    /// <summary>
    /// <b>原生批量通道的值归一：<c>DateTime.Kind</c> 必须抹平</b>（P43）。
    /// <para>
    /// <b>缺陷形态</b>：单行通道由 <c>ParameterBinder</c> 把 <c>Kind</c> 抹成 <c>Unspecified</c>
    /// （墙上时间语义，D176），而批量通道<b>不经过 ParameterBinder</b>。
    /// 于是实体里放一个 <c>DateTime.Now</c>（<c>Kind=Local</c>）：
    /// <c>Execute()</c> 能插，<c>ExecuteBulk()</c> 在 PostgreSQL 上直接抛
    /// <c>Cannot write DateTime with Kind=Local to PostgreSQL type 'timestamp without time zone'</c>。
    /// 而「大批量导入」恰恰是最可能用到 <c>DateTime.Now</c> 的场景。
    /// </para>
    /// <para>
    /// 同一段归一还被 <c>IUpdateDeleteBulkDialect</c> / <c>IUpsertBulkDialect</c> 复用，
    /// 所以批量 UPDATE / DELETE / Upsert 也一并受管。
    /// </para>
    /// </summary>
    public class BulkValueNormalizerTests
    {
        [Fact]
        public void DateTime_Local_抹成Unspecified_且刻度不变()
        {
            DateTime value = new DateTime(2026, 11, 16, 10, 30, 15, DateTimeKind.Local);

            object normalized = BulkValueNormalizer.Normalize(value);

            DateTime stamp = Assert.IsType<DateTime>(normalized);
            Assert.Equal(DateTimeKind.Unspecified, stamp.Kind);

            // ★ 只换标记、不动刻度（SpecifyKind，不是 ToUniversalTime）。
            Assert.Equal(value.Ticks, stamp.Ticks);
        }

        [Fact]
        public void DateTime_Utc_同样抹成Unspecified()
        {
            DateTime value = new DateTime(2026, 11, 16, 10, 30, 15, DateTimeKind.Utc);

            DateTime stamp = (DateTime)BulkValueNormalizer.Normalize(value);

            Assert.Equal(DateTimeKind.Unspecified, stamp.Kind);
            Assert.Equal(value.Ticks, stamp.Ticks);
        }

        [Fact]
        public void DateTime_已经Unspecified_不重新装箱()
        {
            DateTime value = new DateTime(2026, 11, 16, 10, 30, 15, DateTimeKind.Unspecified);
            object boxed = value;

            object normalized = BulkValueNormalizer.Normalize(boxed);

            // 「没有发生转换」本身是可断言的信号：无谓地重新装箱会让这类断言变成假红。
            Assert.Same(boxed, normalized);
        }

        [Fact]
        public void 其它类型原样返回()
        {
            Assert.Equal(5, BulkValueNormalizer.Normalize(5));
            Assert.Equal("x", BulkValueNormalizer.Normalize("x"));
            Assert.Equal(DBNull.Value, BulkValueNormalizer.Normalize(DBNull.Value));
            Assert.Null(BulkValueNormalizer.Normalize(null));
        }

        /// <summary>原有的三条归一规则不能因新分支被破坏（uint / 窄整数 / ulong）。</summary>
        [Fact]
        public void 既有归一规则保持()
        {
            Assert.Equal(typeof(long), BulkValueNormalizer.Normalize(uint.MaxValue).GetType());
            Assert.Equal((long)uint.MaxValue, BulkValueNormalizer.Normalize(uint.MaxValue));

            Assert.Equal(typeof(int), BulkValueNormalizer.Normalize((ushort)7).GetType());

            Assert.Equal(typeof(decimal), BulkValueNormalizer.Normalize(ulong.MaxValue).GetType());
        }
    }
}
