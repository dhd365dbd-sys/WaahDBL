using System.Collections.Generic;

namespace WaahDBL.Schema
{
    /// <summary>单个索引的比对差异（D366）。</summary>
    public sealed class SchemaIndexDifference
    {
        /// <summary>索引名。</summary>
        public string Name { get; private set; }

        /// <summary>差异种类。</summary>
        public SchemaDifferenceKind Kind { get; private set; }

        /// <summary>逐项差异说明；缺失 / 多余时为空列表。</summary>
        public IReadOnlyList<string> Details { get; private set; }

        internal SchemaIndexDifference(
            string name, SchemaDifferenceKind kind, IReadOnlyList<string> details)
        {
            Name = name;
            Kind = kind;
            Details = details;
        }
    }
}
