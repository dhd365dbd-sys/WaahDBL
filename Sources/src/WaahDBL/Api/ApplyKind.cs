namespace WaahDBL
{
    /// <summary>
    /// APPLY 的种类（主计划 §4.11）。
    /// </summary>
    public enum ApplyKind
    {
        /// <summary>CROSS APPLY（等价 INNER JOIN LATERAL）：内层无匹配行时整行消失。</summary>
        Cross,

        /// <summary>OUTER APPLY（等价 LEFT JOIN LATERAL）：内层无匹配行时左表保留、内层列为 NULL。</summary>
        Outer
    }
}
