using System;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 美化排版的纯函数工具箱：测宽、缩进。
    /// <para>
    /// <b>刻意不认识任何 SqlNode 类型</b>——只处理 <c>string</c>。
    /// 这样排版规则可以独立测试，也让「渲染」与「排版」的边界保持清晰：
    /// 渲染器负责产出单行片段文本，本类提供测宽与缩进，供 <see cref="SqlReformatter"/>
    /// 摆成好看的多行。
    /// </para>
    /// <para>
    /// 无状态、全静态，不持有配置（配置由调用方逐次传入），因此可安全并发使用。
    /// </para>
    /// </summary>
    internal static class PrettyLayout
    {
        /// <summary>半角空格的显示宽度。</summary>
        private const int HalfWidth = 1;

        /// <summary>全角字符（中文、全角标点等）的显示宽度。</summary>
        private const int FullWidth = 2;

        // ─────────────────────────── 测宽 ───────────────────────────

        /// <summary>
        /// 计算字符串的显示宽度：半角算 1，全角（中文/中日韩文字/全角标点）算 2。
        /// <para>
        /// 用于对齐。之所以不用 <c>string.Length</c>：等宽字体下中文单字的显示宽度
        /// 是英文字符的两倍，按字符数补空格会导致含中文的行整体左偏、对不齐。
        /// </para>
        /// </summary>
        /// <param name="text">待测文本。</param>
        /// <returns>显示宽度；<paramref name="text"/> 为 null/空时返回 0。</returns>
        public static int MeasureWidth(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }

            int width = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];

                // 代理对（emoji、扩展汉字等）：占两个 char，按整块算 2 宽并跳过低位。
                if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    width += FullWidth;
                    i++;
                    continue;
                }

                width += IsFullWidth(c) ? FullWidth : HalfWidth;
            }

            return width;
        }

        /// <summary>
        /// 判断单个字符是否按全角（宽度 2）计算。
        /// <para>
        /// 纯码点区间判定，不依赖任何平台 API（<c>System.Globalization</c> 里没有可靠的
        /// "东亚宽度"实现，且不同 .NET 版本行为不一，故手写区间表）。
        /// </para>
        /// </summary>
        /// <param name="c">待判定字符。</param>
        public static bool IsFullWidth(char c)
        {
            // CJK 部首补充 + 康熙部首 + 表意文字描述符……
            if (c >= (char)0x2E80 && c <= (char)0x303E)
            {
                return true;
            }

            // 注音符号、谚文兼容字母、中日韩符号与标点、平假名、片假名
            if (c >= (char)0x3041 && c <= (char)0x33FF)
            {
                return true;
            }

            // CJK 统一表意文字扩展 A + 统一表意文字
            if (c >= (char)0x3400 && c <= (char)0x4DBF)
            {
                return true;
            }

            if (c >= (char)0x4E00 && c <= (char)0x9FFF)
            {
                return true;
            }

            // 谚文音节
            if (c >= (char)0xA000 && c <= (char)0xA4CF)
            {
                return true;
            }

            if (c >= (char)0xAC00 && c <= (char)0xD7A3)
            {
                return true;
            }

            // CJK 兼容表意文字
            if (c >= (char)0xF900 && c <= (char)0xFAFF)
            {
                return true;
            }

            // CJK 兼容表意文字补充、竖排形式、小型变体形式
            if (c >= (char)0xFE30 && c <= (char)0xFE6F)
            {
                return true;
            }

            // 全角 ASCII 变体、全角标点
            if (c >= (char)0xFF00 && c <= (char)0xFF60)
            {
                return true;
            }

            // 半角及全角形式补充
            if (c >= (char)0xFFE0 && c <= (char)0xFFE6)
            {
                return true;
            }

            return false;
        }

        // ─────────────────────────── 缩进 ───────────────────────────

        /// <summary>
        /// 生成一级缩进字符串。
        /// </summary>
        /// <param name="options">格式化配置（取缩进风格与大小）。</param>
        /// <param name="level">缩进级数，&lt;= 0 时返回空串。</param>
        public static string Indent(SqlFormatOptions options, int level)
        {
            if (level <= 0 || options == null)
            {
                return string.Empty;
            }

            if (options.IndentStyle == IndentStyle.Tab)
            {
                return new string('\t', level);
            }

            int size = options.IndentSize < 1 ? 1 : options.IndentSize;
            return new string(' ', size * level);
        }
    }
}
