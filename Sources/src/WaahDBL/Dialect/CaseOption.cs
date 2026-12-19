namespace WaahDBL.Dialect
{
    /// <summary>
    /// SQL 关键字的大小写风格（美化输出的后处理，默认保持原样）。
    /// </summary>
    public enum KeywordCase
    {
        /// <summary>保持渲染器原本输出（默认，历史输出全大写）。</summary>
        Preserve,

        /// <summary>强制大写：<c>SELECT</c> / <c>FROM</c> / <c>WHERE</c> …</summary>
        Upper,

        /// <summary>强制小写：<c>select</c> / <c>from</c> / <c>where</c> …</summary>
        Lower
    }

    /// <summary>
    /// SQL 函数名的大小写风格（美化输出的后处理，默认保持原样）。
    /// </summary>
    public enum FunctionCase
    {
        /// <summary>保持渲染器原本输出（默认）。</summary>
        Preserve,

        /// <summary>强制大写：<c>COUNT(</c> / <c>SUM(</c> …</summary>
        Upper,

        /// <summary>强制小写：<c>count(</c> / <c>sum(</c> …</summary>
        Lower
    }

    /// <summary>
    /// SQL 数据类型名的大小写风格（美化输出的后处理，默认保持原样）。
    /// <para>仅作用于 CAST/CONVERT 的目标类型与 DDL 列定义里的类型，见
    /// <see cref="SqlFormatOptions.DataTypeCase"/>。</para>
    /// </summary>
    public enum DataTypeCase
    {
        /// <summary>保持渲染器原本输出（默认）。</summary>
        Preserve,

        /// <summary>强制大写：<c>VARCHAR</c> / <c>INT</c> / <c>DATETIME</c> …</summary>
        Upper,

        /// <summary>强制小写：<c>varchar</c> / <c>int</c> / <c>datetime</c> …</summary>
        Lower
    }
}
