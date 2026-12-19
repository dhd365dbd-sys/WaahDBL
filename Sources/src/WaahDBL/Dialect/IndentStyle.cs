namespace WaahDBL.Dialect
{
    /// <summary>
    /// 缩进风格：美化输出时用制表符还是空格。
    /// <para>
    /// 默认空格。理由：制表符的显示宽度取决于编辑器设置（4 / 8 / 用户自定义），
    /// 而本功能的目的是"人肉阅读对齐"，只有空格能保证跨编辑器一致。
    /// </para>
    /// </summary>
    public enum IndentStyle
    {
        /// <summary>用 <see cref="SqlFormatOptions.IndentSize"/> 个空格缩进（默认）。</summary>
        Spaces,

        /// <summary>用一个制表符缩进（跨编辑器宽度不定，仅在你确定自己的客户端按同一宽度显示时使用）。</summary>
        Tab
    }
}
