using System;
using WaahDBL;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>有符号整数（<c>int</c> / <c>long</c> / <c>short</c>）的读回边界</b>（P48）—— 纯逻辑，不连库。
    /// <para>
    /// <b>缺陷形态</b>：这三个类型在 <c>EntityReader.Coerce</c> 里<b>没有任何分支</b>，直接落到末尾的
    /// <c>return Convert.ChangeType(raw, naked, …)</c>。而 <c>Convert</c> 对小数是
    /// <b>四舍六入（.NET 的银行家舍入）</b>：库里 <c>12.5</c> 读进 <c>int</c> 属性就是 <c>12</c>。
    /// 同一方法里 <c>byte/sbyte/ushort</c> / <c>uint</c> / <c>ulong</c> 三个分支<b>都</b>有
    /// 「小数部分 ⇒ 抛 + 越界 ⇒ 抛」这两道判据 —— 漏掉的偏偏是最常用的三个，
    /// 也就是「同一不变式、三个出口修了两个」的又一次重演。
    /// </para>
    /// <para>
    /// 断言分三组：① 正常载体与边界值必须放过；② 小数（decimal / double / TEXT 三种载体）必须抛；
    /// ③ 越界必须抛、且报文指出范围与改法（原先 <c>Convert</c> 抛的是 <c>OverflowException</c>，
    /// 只有「值太大或太小」，指不出是哪一列、也提不出改法）。
    /// </para>
    /// </summary>
    public class SignedIntegerCoercionTests
    {
        private static object Coerce(object raw, Type target)
        {
            return WaahDBL.Materialize.EntityReader.CoerceScalar(raw, target);
        }

        // ─────────────────── ① 正常载体与边界值 ───────────────────

        /// <summary>四种数值载体都能装进 int（驱动给 decimal 的场景：Oracle 的 NUMBER）。</summary>
        [Fact]
        public void int_读回_各种数值载体()
        {
            Assert.Equal(42, Coerce(42, typeof(int)));
            Assert.Equal(42, Coerce(42L, typeof(int)));
            Assert.Equal(42, Coerce(42m, typeof(int)));
            Assert.Equal(42, Coerce(42d, typeof(int)));
            Assert.Equal(42, Coerce("42", typeof(int)));   // SQLite 的 TEXT 亲和性
        }

        /// <summary>边界值本身必须放过（差一位就错的经典位置）。</summary>
        [Fact]
        public void 边界值恰好合法()
        {
            Assert.Equal(int.MaxValue, Coerce((long)int.MaxValue, typeof(int)));
            Assert.Equal(int.MinValue, Coerce((decimal)int.MinValue, typeof(int)));
            Assert.Equal(long.MaxValue, Coerce((decimal)long.MaxValue, typeof(long)));
            Assert.Equal(long.MinValue, Coerce(long.MinValue, typeof(long)));
            Assert.Equal(short.MaxValue, Coerce((long)short.MaxValue, typeof(short)));
            Assert.Equal(short.MinValue, Coerce((decimal)short.MinValue, typeof(short)));
        }

        // ─────────────────── ② 小数部分：必须抛（本条缺陷的正面判据）───────────────────

        /// <summary>
        /// <c>decimal 12.5</c> → <c>int</c>：修前静默得到 <c>12</c>（银行家舍入），现在构建期之外
        /// （读回时）直接拒绝。
        /// </summary>
        [Fact]
        public void int_读回_decimal带小数_抛()
        {
            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { Coerce(12.5m, typeof(int)); });

            Assert.Contains("小数部分", ex.Message);
            Assert.Contains("12.5", ex.Message);
            Assert.Contains("int", ex.Message);
            Assert.Contains("decimal", ex.Message);   // 报文要给出改法
            Assert.Equal("int 范围", ex.Feature);
        }

        /// <summary>
        /// <c>double 12.5</c> → <c>int</c>：SQLite 的 REAL 亲和性、以及 <c>AVG()</c> 一类聚合会给 double。
        /// </summary>
        [Fact]
        public void int_读回_double带小数_抛()
        {
            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { Coerce(12.5d, typeof(int)); });

            Assert.Contains("12.5", ex.Message);
        }

        /// <summary>TEXT 载体带小数（SQLite 把 decimal 存成文本时会带 <c>.0</c>）同样要拦。</summary>
        [Fact]
        public void int_读回_文本带小数_抛()
        {
            Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { Coerce("12.5", typeof(int)); });
        }

        /// <summary><c>long</c> / <c>short</c> 与 <c>int</c> 走同一条判据（三个类型一个收口）。</summary>
        [Fact]
        public void long与short_小数同样抛()
        {
            Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { Coerce(1.0000001m, typeof(long)); });

            Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { Coerce(300.5d, typeof(short)); });
        }

        /// <summary>
        /// <c>.0</c> 的小数部分<b>不算</b>小数（SQLite 的 TEXT decimal 会给 <c>"1844…615.0"</c>）——
        /// 这条防的是「守卫太严把正常值也拦了」。
        /// </summary>
        [Fact]
        public void 小数部分为0_放行()
        {
            Assert.Equal(12, Coerce(12.0m, typeof(int)));
            Assert.Equal(12, Coerce("12.0", typeof(int)));
        }

        // ─────────────────── ③ 越界：必须抛，且报文能指导改法 ───────────────────

        /// <summary>int 越界（<c>Convert</c> 原本抛 <c>OverflowException</c>，报文没有列与改法）。</summary>
        [Fact]
        public void int_越界_抛并给范围和改法()
        {
            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { Coerce(2147483648L, typeof(int)); });

            Assert.Contains("2147483648", ex.Message);
            Assert.Contains("-2147483648–2147483647", ex.Message);
            Assert.Contains("long", ex.Message);
        }

        /// <summary>long 越界（decimal 载体，Oracle 的 NUMBER(20) 会给到这个宽度）。</summary>
        [Fact]
        public void long_越界_抛()
        {
            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { Coerce(9223372036854775808m, typeof(long)); });

            Assert.Contains("9223372036854775808", ex.Message);
            Assert.Contains("-9223372036854775808–9223372036854775807", ex.Message);
        }

        /// <summary>short 越界（40000 是典型「看着像能装下」的值 —— 它能装进 int，装不进 short）。</summary>
        [Fact]
        public void short_越界_抛()
        {
            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { Coerce(40000L, typeof(short)); });

            Assert.Contains("-32768–32767", ex.Message);
            Assert.Contains("short", ex.Message);
        }

        /// <summary>short 的正常范围（300 在范围内，不能误杀）。</summary>
        [Fact]
        public void short_范围内_放行()
        {
            Assert.Equal((short)300, Coerce(300L, typeof(short)));
        }
    }
}
