using System;
using System.Data;
using System.Globalization;
using WaahDBL;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b><c>ulong</c> 作为合法列类型</b>（P37）—— 纯逻辑，不连库。
    /// <para>
    /// <b>为什么它能当列类型</b>：五家都有能装下 20 位无符号整数的载体
    /// （<c>decimal(20,0)</c> / <c>numeric(20,0)</c> / <c>BIGINT UNSIGNED</c> / <c>NUMBER(20)</c>），
    /// 只是<b>没有一家</b>支持 <c>DbType.UInt64</c> —— 所以统一按 <c>decimal</c> 承载，
    /// 与 D184 对 <c>uint</c>（载体 long）同一套思路。
    /// </para>
    /// <para>
    /// <b>不能装进 long</b>：<c>ulong.MaxValue</c> = 18446744073709551615（20 位）&gt; <c>long.MaxValue</c>。
    /// </para>
    /// </summary>
    public class ULongColumnTests
    {
        /// <summary>映射：ulong → <c>DbType.Decimal</c>（载体），且精度必须是 20/0。</summary>
        [Fact]
        public void 映射到Decimal载体()
        {
            DbType dbType;
            Assert.True(TypeRegistry.TryResolve(typeof(ulong), out dbType));
            Assert.Equal(DbType.Decimal, dbType);

            // 可空形态等价
            Assert.True(TypeRegistry.TryResolve(typeof(ulong?), out dbType));
            Assert.Equal(DbType.Decimal, dbType);
        }

        /// <summary>读回：decimal（PG/SS/Oracle/MySQL 的载体）能装进 ulong。</summary>
        [Fact]
        public void 读回_decimal载体()
        {
            object result = WaahDBL.Materialize.EntityReader.CoerceScalar(
                18446744073709551615m, typeof(ulong));

            Assert.Equal(ulong.MaxValue, result);
        }

        /// <summary>读回：SQLite 把 decimal 存成 TEXT ⇒ 拿到的是字符串。</summary>
        [Fact]
        public void 读回_文本载体_SQLite()
        {
            object result = WaahDBL.Materialize.EntityReader.CoerceScalar(
                "18446744073709551615", typeof(ulong));

            Assert.Equal(ulong.MaxValue, result);
        }

        /// <summary>读回：long 载体（小值场景，驱动按 long 给）。</summary>
        [Fact]
        public void 读回_long载体()
        {
            Assert.Equal((ulong)42, WaahDBL.Materialize.EntityReader.CoerceScalar(42L, typeof(ulong)));
        }

        /// <summary>
        /// <b>越界必须抛</b>：<c>unchecked</c> 的 <c>(ulong)</c> 转换会把 18446744073709551616 变成 0，
        /// 静默错值比报错难查得多。报错要给出两种改法（与 uint 的 D184 文案对称）。
        /// </summary>
        [Fact]
        public void 读回_超出ulong范围_抛并给改法()
        {
            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate
                {
                    WaahDBL.Materialize.EntityReader.CoerceScalar(20000000000000000000m, typeof(ulong));
                });

            Assert.Contains("ulong 的范围", ex.Message);
            Assert.Contains("18446744073709551615", ex.Message);
            Assert.Contains("decimal", ex.Message);
        }

        /// <summary>负数同样越界（ulong 没有负值）。</summary>
        [Fact]
        public void 读回_负数_抛()
        {
            Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { WaahDBL.Materialize.EntityReader.CoerceScalar(-1m, typeof(ulong)); });
        }

        /// <summary>边界值本身必须放过（差一位就错的经典位置）。</summary>
        [Fact]
        public void 读回_边界值恰好合法()
        {
            Assert.Equal((ulong)0, WaahDBL.Materialize.EntityReader.CoerceScalar(0m, typeof(ulong)));
            Assert.Equal(ulong.MaxValue,
                WaahDBL.Materialize.EntityReader.CoerceScalar(ulong.MaxValue, typeof(ulong)));
        }
    }
}
