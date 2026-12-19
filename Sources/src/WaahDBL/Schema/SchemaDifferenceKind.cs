namespace WaahDBL.Schema
{
    /// <summary>结构差异的种类（D366）。</summary>
    public enum SchemaDifferenceKind
    {
        /// <summary>数据库里缺少期望的对象。</summary>
        Missing = 0,

        /// <summary>对象存在但定义不一致。</summary>
        Different = 1,

        /// <summary>数据库里有、期望里没有。</summary>
        Extra = 2
    }
}
