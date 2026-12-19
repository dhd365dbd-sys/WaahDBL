using System;
using System.Data;
using WaahDBL;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b><c>uint</c> 的读回边界</b>（D184 / P45）—— 纯逻辑，不连库。
    /// <para>
    /// 载体是 <c>long</c>（五家都不支持 <c>DbType.UInt32</c>），所以驱动给回来的可能是
    /// <c>long</c> / <c>int</c> / <c>decimal</c> / <c>double</c>。
    /// 读回的铁律与写出一致：<b>越界必须抛、不静默改值</b> ——
    /// <c>unchecked</c> 的 <c>(uint)</c> 会把 4294967296 变成 0。
    /// </para>
    /// <para>
    /// <b>本条缺陷</b>：只查了「范围」，没查「有没有小数部分」。<c>(uint)</c> 的显式转换是
    /// <b>朝零截断</b>，于是 <c>4294967294.7</c> 会静默变成 <c>4294967294</c>。
    /// 同一个方法里 <c>ulong</c> 与 <c>byte/sbyte/ushort</c> <b>都有</b>这道检查 ——
    /// 「同一不变式、三个出口修了两个」，正是本仓库反复踩的形态。
    /// </para>
    /// </summary>
    public class UIntColumnTests
    {
        private static object Coerce(object raw)
        {
            return WaahDBL.Materialize.EntityReader.CoerceScalar(raw, typeof(uint));
        }

        /// <summary>映射：uint → <c>DbType.Int64</c>（载体 long，D184）。</summary>
        [Fact]
        public void 映射到Int64载体()
        {
            DbType dbType;
            Assert.True(TypeRegistry.TryResolve(typeof(uint), out dbType));
            Assert.Equal(DbType.Int64, dbType);
        }

        /// <summary>正常读回：long / int / decimal / double 四种载体都能装进 uint。</summary>
        [Fact]
        public void 读回_各种数值载体()
        {
            Assert.Equal(42u, Coerce(42L));
            Assert.Equal(42u, Coerce(42));
            Assert.Equal(42u, Coerce(42m));
            Assert.Equal(42u, Coerce(42d));
        }

        /// <summary>边界值本身必须放过（差一位就错的经典位置）。</summary>
        [Fact]
        public void 读回_边界值恰好合法()
        {
            Assert.Equal(0u, Coerce(0L));
            Assert.Equal(uint.MaxValue, Coerce((long)uint.MaxValue));
            Assert.Equal(uint.MaxValue, Coerce((decimal)uint.MaxValue));
        }

        /// <summary>
        /// <b>有小数部分必须抛</b>（本条缺陷的正面判据）。
        /// <para>
        /// 修前：<c>(uint)4294967294.7m</c> 静默截断成 <c>4294967294</c> —— 读回的值与库里不同，
        /// 而 API 报"成功"。这类错误在 MES 里就是「计数少 1」这种查不出原因的症状。
        /// </para>
        /// </summary>
        [Fact]
        public void 读回_有小数部分_抛()
        {
            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { Coerce(4294967294.7m); });

            Assert.Contains("小数部分", ex.Message);
            Assert.Contains("4294967294.7", ex.Message);
            Assert.Contains("decimal", ex.Message);
        }

        /// <summary>小数部分来自 <c>double</c> 载体时同样要拦（SQLite 的 REAL 亲和性会给 double）。</summary>
        [Fact]
        public void 读回_double载体带小数_抛()
        {
            Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { Coerce(1234.25d); });
        }

        /// <summary>越界必须抛（<c>unchecked</c> 会把它变成 0，静默错值）。</summary>
        [Fact]
        public void 读回_越界_抛并给改法()
        {
            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { Coerce(4294967296L); });

            Assert.Contains("uint 的范围", ex.Message);
            Assert.Contains("4294967295", ex.Message);
            Assert.Contains("long", ex.Message);
        }

        /// <summary>负数越界（uint 没有负值）。</summary>
        [Fact]
        public void 读回_负数_抛()
        {
            Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { Coerce(-1L); });
        }
    }
}
