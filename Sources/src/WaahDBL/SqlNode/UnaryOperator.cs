namespace WaahDBL.SqlNode
{
    /// <summary>
    /// 一元运算符。<see cref="IsNull"/> / <see cref="IsNotNull"/> 归在一元族，
    /// 因为它们的右操作数不存在，用二元节点表达会留一个空位。
    /// </summary>
    public enum UnaryOperator
    {
        /// <summary>NOT</summary>
        Not,

        /// <summary>取负</summary>
        Negate,

        /// <summary>IS NULL</summary>
        IsNull,

        /// <summary>IS NOT NULL</summary>
        IsNotNull
    }
}
