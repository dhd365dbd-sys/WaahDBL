namespace WaahDBL.Ddl
{
    /// <summary>
    /// <b>从数据库目录读出的 CHECK 约束</b>（D374）—— <see cref="TableDefinition.CheckConstraints"/>
    /// 的元素。
    /// <para>
    /// <b>表达式是目录原文，本库不做任何规范化</b>：SQL Server 给
    /// <c>([qty]&gt;(0))</c>、PostgreSQL 给 <c>(qty &gt; 0)</c>、MySQL 给 <c>(`qty` &gt; 0)</c>、
    /// Oracle 给 <c>"QTY"&gt;0</c> —— 引号风格、外层括号、大小写全都不同。
    /// 想把它写回去，请当作「某方言的原样 SQL」看待（与 <see cref="DdlColumn.Check"/> 同一口径）。
    /// </para>
    /// <para>
    /// <b>只有表级 CHECK 还是也含列级</b>：目录不区分，两者都在这张清单里 ——
    /// 列级 <c>CHECK</c> 在库里也是一个独立的约束对象，只是它恰好只引用一列。
    /// </para>
    /// </summary>
    public sealed class TableCheckConstraint
    {
        /// <summary>
        /// 约束名（目录原文）。少数情况为 null：匿名 <c>CHECK</c> 在某些方言里没有名字。
        /// </summary>
        public string Name { get; private set; }

        /// <summary>约束表达式原文（不含 <c>CHECK</c> 关键字本身，各库括号风格不一）。</summary>
        public string Expression { get; private set; }

        internal TableCheckConstraint(string name, string expression)
        {
            Name = name;
            Expression = expression;
        }

        /// <summary>返回 <c>名字: 表达式</c> 形式的诊断文本（不是 SQL）。</summary>
        public override string ToString()
        {
            return (Name ?? "(匿名)") + ": " + Expression;
        }
    }
}
