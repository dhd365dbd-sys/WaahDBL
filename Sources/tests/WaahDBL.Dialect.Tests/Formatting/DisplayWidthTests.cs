using WaahDBL.Dialect;
using Xunit;

namespace WaahDBL.Dialect.Tests.Formatting
{
    /// <summary>
    /// 显示宽度测量测试（<c>PrettyLayout.MeasureWidth</c> / <c>IsFullWidth</c>）。
    /// <para>
    /// 这是列对齐正确性的地基：等宽字体下中文单字的显示宽度是英文的两倍，
    /// 若按 <c>string.Length</c> 补空格，含中文的列块必然错位。
    /// </para>
    /// </summary>
    public class DisplayWidthTests
    {
        [Fact]
        public void 空串与null_宽度为零()
        {
            Assert.Equal(0, PrettyLayout.MeasureWidth(null));
            Assert.Equal(0, PrettyLayout.MeasureWidth(""));
        }

        [Fact]
        public void 纯ASCII_宽度等于字符数()
        {
            Assert.Equal(0, PrettyLayout.MeasureWidth(""));
            Assert.Equal(1, PrettyLayout.MeasureWidth("a"));
            // 含引号："qty" = 5 个字符
            Assert.Equal(5, PrettyLayout.MeasureWidth("\"qty\""));
            // created_at = 10 个字符
            Assert.Equal(10, PrettyLayout.MeasureWidth("created_at"));
        }

        [Fact]
        public void 纯中文_每字算两宽()
        {
            Assert.Equal(2, PrettyLayout.MeasureWidth("中"));
            Assert.Equal(4, PrettyLayout.MeasureWidth("中文"));
            Assert.Equal(6, PrettyLayout.MeasureWidth("车间号"));
        }

        [Fact]
        public void 中英混排_按各自宽度累加()
        {
            // "批" (2) + "号" (2) + "=" (1) + "A" (1) + "1" (1) = 7
            Assert.Equal(7, PrettyLayout.MeasureWidth("批号=A1"));
        }

        [Fact]
        public void 全角标点_算两宽()
        {
            // 全角冒号 0xFF1A
            Assert.Equal(2, PrettyLayout.MeasureWidth("："));
            // 全角逗号 0xFF0C
            Assert.Equal(2, PrettyLayout.MeasureWidth("，"));
            // 全角括号 0xFF08 / 0xFF09
            Assert.Equal(4, PrettyLayout.MeasureWidth("（）"));
        }

        [Fact]
        public void 代理对_整体算两宽()
        {
            // U+1F600 = 😀，占两个 char
            string emoji = "\U0001F600";
            Assert.Equal(2, emoji.Length);
            Assert.Equal(2, PrettyLayout.MeasureWidth(emoji));
        }

        [Fact]
        public void 代理对与中文混排_正确累加()
        {
            // "工"(2) + emoji(2) + "厂"(2) = 6
            Assert.Equal(6, PrettyLayout.MeasureWidth("工\U0001F600厂"));
        }

        [Fact]
        public void 中文列名与英文列名_宽度可比较()
        {
            // "批次号" = 6 宽，而 "barcode" = 7 宽 —— 字符数少但宽度接近。
            Assert.Equal(6, PrettyLayout.MeasureWidth("批次号"));
            Assert.Equal(7, PrettyLayout.MeasureWidth("barcode"));
        }

        [Theory]
        [InlineData('a', false)]
        [InlineData('Z', false)]
        [InlineData('0', false)]
        [InlineData(' ', false)]
        [InlineData('"', false)]
        [InlineData('中', true)]
        [InlineData('日', true)]
        [InlineData('한', true)]
        [InlineData('，', true)]
        [InlineData('：', true)]
        public void IsFullWidth_按码点区间判定(char c, bool expected)
        {
            Assert.Equal(expected, PrettyLayout.IsFullWidth(c));
        }
    }
}
