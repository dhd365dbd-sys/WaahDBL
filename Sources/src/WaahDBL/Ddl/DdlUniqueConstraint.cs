using System.Collections.Generic;

namespace WaahDBL.Ddl
{
    /// <summary>建表时内联的组合唯一约束（D364）。单列唯一请直接用 <see cref="DdlColumn.IsUnique"/>。</summary>
    public sealed class DdlUniqueConstraint
    {
        /// <summary>约束名（裸名）。null / 空 = 由方言生成 <c>UQ_表名_首列名</c>。</summary>
        public string Name { get; set; }

        /// <summary>参与约束的列名（裸名≥2 个）。</summary>
        public IList<string> Columns { get; set; }
    }
}
