using System;
using WaahDBL;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>内置值转换器</b>（D289）—— 公开 API，此前<b>一条测试都没有</b>（P37 补）。
    /// <para>
    /// 这两个类就是给用户写 <c>[ValueConverter(typeof(...))]</c> 用的；
    /// 写错一个字（把 <c>"1"</c> 写成 <c>1</c>、把 <c>"D"</c> 写成 <c>"N"</c>）不会编译报错，
    /// 只会在真库里<b>静默存成另一个形状</b>。所以直接把两个方向的映射钉死。
    /// </para>
    /// </summary>
    public class BuiltInConverterTests
    {
        /// <summary><c>bool ↔ "0"/"1"</c>：写 true 得 <c>"1"</c>、读 <c>"1"</c> 得 true。</summary>
        [Fact]
        public void BoolToZeroOneString_两个方向都把映射钉死()
        {
            // ★ 两个方向是 IValueConverter 的**显式实现**（框架只通过接口用它）⇒ 断言也得走接口。
            IValueConverter converter = new BoolToZeroOneStringConverter();

            Assert.Equal(typeof(string), converter.ProviderType);

            Assert.Equal("1", converter.ToProvider(true));
            Assert.Equal("0", converter.ToProvider(false));

            Assert.True((bool)converter.ToModel("1"));
            Assert.False((bool)converter.ToModel("0"));
        }

        // ───────────── bool 转换器的读方向：不许「认不出就当 false」（P48）─────────────

        /// <summary>
        /// <c>BoolToYNStringConverter</c> 读方向：<b>Y/N 不分大小写、忽略首尾空白</b>。
        /// <para>
        /// <b>缺陷形态</b>：原先写成 <c>v == "Y"</c> ⇒ <c>"y"</c>、<c>"Y "</c>（定长字符列补齐）、
        /// <c>"Yes"</c> 全部读成 <c>false</c>。<b>不报错、不错在别处，就是值错了</b> ——
        /// 而这类列往往决定业务分支（是否已审核 / 是否启用）。
        /// </para>
        /// </summary>
        [Fact]
        public void BoolToYNString_读方向_大小写与空白都认()
        {
            IValueConverter converter = new BoolToYNStringConverter();

            Assert.True((bool)converter.ToModel("Y"));
            Assert.True((bool)converter.ToModel("y"));
            Assert.True((bool)converter.ToModel(" Y "));

            // ★ 字面量是 tab + 'y' + CRLF（长度 4）。`Trim()` 只去**首尾**空白 ⇒ 剩下 "y"（长度 1），
            //   所以这里返回 true。别把它误读成「纯空白串」—— 纯空白 Trim 后是空串，走的是下面那条
            //   「认不出就抛」。两者的区别就是这中间的 y。
            Assert.True((bool)converter.ToModel("\ty\r\n"));

            Assert.False((bool)converter.ToModel("N"));
            Assert.False((bool)converter.ToModel("n"));
            Assert.False((bool)converter.ToModel(" N "));
        }

        /// <summary>
        /// <c>BoolToYNStringConverter</c> 读方向：<b>认不出的写法必须抛</b>，报文要指出该换哪个转换器。
        /// <para>
        /// 这一条比「改成不区分大小写」更重要：修前一概静默 <c>false</c>，等于把「数据形状不对」
        /// 藏成一个合法的业务值。库的铁律是「不静默降级」。
        /// </para>
        /// </summary>
        [Fact]
        public void BoolToYNString_读方向_认不出就抛并指路()
        {
            IValueConverter converter = new BoolToYNStringConverter();

            WaahDBL.NotSupportedException zeroOne =
                Assert.Throws<WaahDBL.NotSupportedException>(delegate { converter.ToModel("1"); });

            Assert.Contains("Y / N", zeroOne.Message);
            Assert.Contains("BoolToZeroOneStringConverter", zeroOne.Message);
            Assert.Equal("值转换器", zeroOne.Feature);

            // 空串同样进转换器（null 不会，见 IValueConverter 的约定）⇒ 也必须大声拒绝。
            Assert.Throws<WaahDBL.NotSupportedException>(delegate { converter.ToModel(string.Empty); });

            // ★ 纯空白（tab / CR / LF / 空格）Trim 后是空串 ⇒ 既不是 Y 也不是 N ⇒ 抛。
            //   这条与「\ty\r\n 返回 true」是一对：证明拦的是「去掉空白后仍认不出」，
            //   而不是「含空白就拦」—— 后者会把定长字符列（CHAR(1) 补空格）上的正常值也拦掉。
            Assert.Throws<WaahDBL.NotSupportedException>(delegate { converter.ToModel(" \t\r\n "); });

            Assert.Throws<WaahDBL.NotSupportedException>(delegate { converter.ToModel("true"); });
        }

        /// <summary><c>BoolToZeroOneStringConverter</c> 读方向：<c>"1"/"0"</c>（忽略首尾空白），其余抛。</summary>
        [Fact]
        public void BoolToZeroOneString_读方向_忽略空白_其余抛()
        {
            IValueConverter converter = new BoolToZeroOneStringConverter();

            Assert.True((bool)converter.ToModel("1"));
            Assert.True((bool)converter.ToModel(" 1 "));
            Assert.False((bool)converter.ToModel("0"));
            Assert.False((bool)converter.ToModel("0\r\n"));

            // ★ 修前这些全是 false：定长列补齐的空格、前导 0、以及 Y/N 形态。
            Assert.Throws<WaahDBL.NotSupportedException>(delegate { converter.ToModel("01"); });

            // 纯空白 Trim 后为空 ⇒ 认不出 ⇒ 抛（与 " 1 " 返回 true 是一对）。
            Assert.Throws<WaahDBL.NotSupportedException>(delegate { converter.ToModel(" \t\r\n "); });

            Assert.Throws<WaahDBL.NotSupportedException>(delegate { converter.ToModel("Y"); });
            Assert.Throws<WaahDBL.NotSupportedException>(delegate { converter.ToModel("false"); });

            WaahDBL.NotSupportedException yn =
                Assert.Throws<WaahDBL.NotSupportedException>(delegate { converter.ToModel("Y"); });
            Assert.Contains("BoolToYNStringConverter", yn.Message);
        }

        /// <summary>
        /// <c>Guid ↔ 36 位带连字符字符串</c>（<c>"D"</c> 格式）。
        /// <para>
        /// 特意断言<b>长度 36 且含 4 个连字符</b>：若有人改成 <c>"N"</c>（32 位无连字符），
        /// 列宽为 <c>varchar(36)</c> 的表不会报错，只是数据形状悄悄变了 —— 这条能抓住它。
        /// </para>
        /// </summary>
        [Fact]
        public void GuidToString_用D格式且能往返()
        {
            IValueConverter converter = new GuidToStringConverter();
            Guid value = new Guid("11223344-5566-7788-99aa-bbccddeeff00");

            object provider = converter.ToProvider(value);
            string text = (string)provider;

            Assert.Equal(typeof(string), converter.ProviderType);
            Assert.Equal(36, text.Length);
            Assert.Equal(4, CountChar(text, '-'));
            Assert.Equal("11223344-5566-7788-99aa-bbccddeeff00", text);

            Assert.Equal(value, converter.ToModel(text));
        }

        private static int CountChar(string text, char target)
        {
            int count = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == target)
                {
                    count++;
                }
            }

            return count;
        }
    }
}
