namespace WaahDBL.SqlNode
{
    /// <summary>
    /// 二元运算符。每个取值都必须在五库上有统一语义，否则不得入表——
    /// 语义有分歧的运算走能力标志 + 构建期抛（主计划 §3.3）。
    /// </summary>
    public enum BinaryOperator
    {
        /// <summary>=</summary>
        Equal,

        /// <summary>&lt;&gt;</summary>
        NotEqual,

        /// <summary>&lt;</summary>
        LessThan,

        /// <summary>&lt;=</summary>
        LessThanOrEqual,

        /// <summary>&gt;</summary>
        GreaterThan,

        /// <summary>&gt;=</summary>
        GreaterThanOrEqual,

        /// <summary>AND</summary>
        And,

        /// <summary>OR</summary>
        Or,

        /// <summary>+</summary>
        Add,

        /// <summary>-</summary>
        Subtract,

        /// <summary>*</summary>
        Multiply,

        /// <summary>/</summary>
        Divide,

        /// <summary>%（Oracle/MySQL/PG 均为 MOD 运算符形态，渲染器按方言出）</summary>
        Modulo,

        /// <summary>按位与（C# 的 <c>&amp;</c>；Oracle 没有 <c>&amp;</c>，渲染成 <c>BITAND(a, b)</c>）</summary>
        BitwiseAnd,

        /// <summary>按位或（C# 的 <c>|</c>；Oracle 渲染成 <c>a + b - BITAND(a, b)</c>）</summary>
        BitwiseOr,

        /// <summary>LIKE</summary>
        Like,

        /// <summary>NOT LIKE</summary>
        NotLike
    }
}
