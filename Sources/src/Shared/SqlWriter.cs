using System;
using System.Text;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 单行 SQL 输出缓冲区。
    /// <para>
    /// <b>为什么要有这一层</b>：渲染器是一条 1700 行的分派链，到处是
    /// <c>_sql.Append(" FROM ")</c> 这种「裸分隔符」。本类提供一个与
    /// <see cref="StringBuilder"/> 同形的缓冲，让渲染器写起来和直接拼串一样自然。
    /// </para>
    /// <para>
    /// <b>V68 方案 B —— 职责单一化</b>：换行/缩进/对齐<b>不再</b>由本类承担，
    /// 而是统一由 <see cref="SqlPostProcessor"/>（<see cref="KeywordCaseApplier"/> +
    /// <see cref="SqlReformatter"/>）在渲染出口后处理。故本类退化为纯单行缓冲，
    /// 渲染器只负责把 SQL 拼成「单行纯文本」，与单行出口（<c>ToRendered()</c>）
    /// 的输出逐字节一致——这是保证既有测试与线上日志不受影响的硬约束。
    /// </para>
    /// </summary>
    internal sealed class SqlWriter
    {
        private readonly StringBuilder _buffer;

        public SqlWriter(SqlFormatOptions options)
        {
            // options 仅作接口兼容保留（历史上曾驱动换行行为）；本类已不读它。
            _buffer = new StringBuilder(256);
        }

        /// <summary>当前字符数。</summary>
        public int Length
        {
            get { return _buffer.Length; }
            set { _buffer.Length = value; }
        }

        /// <summary>追加一个字符（兼容 <see cref="StringBuilder.Append(char)"/>）。</summary>
        public SqlWriter Append(char value)
        {
            _buffer.Append(value);
            return this;
        }

        /// <summary>追加一个字符串（兼容 <see cref="StringBuilder.Append(string)"/>）。</summary>
        public SqlWriter Append(string value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                _buffer.Append(value);
            }
            return this;
        }

        /// <summary>清空缓冲。</summary>
        public void Clear()
        {
            _buffer.Length = 0;
        }

        /// <summary>取全部文本。</summary>
        public override string ToString()
        {
            return _buffer.ToString();
        }
    }
}
