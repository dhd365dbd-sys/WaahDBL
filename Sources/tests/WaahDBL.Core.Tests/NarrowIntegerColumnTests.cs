using System;
using System.Data;
using WaahDBL;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>窄整数 <c>byte</c> / <c>sbyte</c> / <c>ushort</c> 也是合法列类型</b>（P37）。
    /// <para>
    /// 此前它们不在 <see cref="TypeRegistry"/> 的 Map 里 —— 属性一标上就在**映射期**被拒，
    /// 用户只能退化成 <c>int</c>（语义丢失）。载体统一取 <c>int</c>：三者全值域都装得下，
    /// 也是五家都支持的公共类型（不用 <c>DbType.Byte</c>/<c>UInt16</c>：PG 没有无符号类型，
    /// MySQL 的 tinyint 还带 signedness 分歧）。
    /// </para>
    /// </summary>
    public class NarrowIntegerColumnTests
    {
        private static DbType Resolve(Type type)
        {
            DbType dbType;
            Assert.True(TypeRegistry.TryResolve(type, out dbType), "TryResolve 应支持 " + type.Name);
            return dbType;
        }

        /// <summary>三个窄整数都映射到 Int32 载体（含可空形态）。</summary>
        [Fact]
        public void 映射到Int32载体()
        {
            Assert.Equal(DbType.Int32, Resolve(typeof(byte)));
            Assert.Equal(DbType.Int32, Resolve(typeof(sbyte)));
            Assert.Equal(DbType.Int32, Resolve(typeof(ushort)));
            Assert.Equal(DbType.Int32, Resolve(typeof(byte?)));
            Assert.Equal(DbType.Int32, Resolve(typeof(ushort?)));
        }

        /// <summary>读回：int / long / decimal / string 四种载体都要认。</summary>
        [Fact]
        public void 读回_四种载体()
        {
            Assert.Equal((byte)255, WaahDBL.Materialize.EntityReader.CoerceScalar(255, typeof(byte)));
            Assert.Equal((sbyte)(-128), WaahDBL.Materialize.EntityReader.CoerceScalar(-128L, typeof(sbyte)));
            Assert.Equal((ushort)65535, WaahDBL.Materialize.EntityReader.CoerceScalar(65535m, typeof(ushort)));
            Assert.Equal((byte)7, WaahDBL.Materialize.EntityReader.CoerceScalar("7", typeof(byte)));
        }

        /// <summary>
        /// <b>越界必须抛</b>（三种各自的边界各测一条）：<c>unchecked</c> 转换会把 256 变成 0、
        /// 65536 变成 0 —— 静默错值比报错难查得多。
        /// </summary>
        [Fact]
        public void 越界_三个类型都抛()
        {
            AssertOutOfRange(256, typeof(byte), "0–255");
            AssertOutOfRange(-129, typeof(sbyte), "-128–127");
            AssertOutOfRange(65536, typeof(ushort), "0–65535");
        }

        /// <summary>小数部分同样拒绝（截断会静默改值）。</summary>
        [Fact]
        public void 有小数部分_拒绝()
        {
            Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { WaahDBL.Materialize.EntityReader.CoerceScalar(1.5m, typeof(byte)); });
        }

        /// <summary>边界值本身要放过（差一位就错的经典位置）。</summary>
        [Fact]
        public void 边界值合法()
        {
            Assert.Equal((byte)0, WaahDBL.Materialize.EntityReader.CoerceScalar(0, typeof(byte)));
            Assert.Equal((byte)255, WaahDBL.Materialize.EntityReader.CoerceScalar(255, typeof(byte)));
            Assert.Equal((sbyte)(-128), WaahDBL.Materialize.EntityReader.CoerceScalar(-128, typeof(sbyte)));
            Assert.Equal((sbyte)127, WaahDBL.Materialize.EntityReader.CoerceScalar(127, typeof(sbyte)));
            Assert.Equal((ushort)0, WaahDBL.Materialize.EntityReader.CoerceScalar(0, typeof(ushort)));
            Assert.Equal((ushort)65535, WaahDBL.Materialize.EntityReader.CoerceScalar(65535, typeof(ushort)));
        }

        private static void AssertOutOfRange(object raw, Type target, string expectedRange)
        {
            WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { WaahDBL.Materialize.EntityReader.CoerceScalar(raw, target); });

            Assert.Contains(expectedRange, ex.Message);
        }
    }
}
