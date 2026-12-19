using System.Collections.Generic;

namespace WaahDBL.Schema
{
    /// <summary>
    /// 单列的比对差异（D366）。<see cref="Kind"/> 为 <see cref="SchemaDifferenceKind.Different"/> 时
    /// <see cref="Details"/> 列出具体不一致项（可空性 / 类型 / 自增）。
    /// </summary>
    public sealed class SchemaColumnDifference
    {
        /// <summary>列名。</summary>
        public string Name { get; private set; }

        /// <summary>差异种类。</summary>
        public SchemaDifferenceKind Kind { get; private set; }

        /// <summary>期望定义的可读描述（数据库里缺列时为期望的完整描述）。</summary>
        public string Expected { get; private set; }

        /// <summary>实际定义的可读描述（期望里有、数据库里缺列时为 null）。</summary>
        public string Actual { get; private set; }

        /// <summary>逐项差异说明；缺失 / 多余时为空列表。</summary>
        public IReadOnlyList<string> Details { get; private set; }

        internal SchemaColumnDifference(
            string name,
            SchemaDifferenceKind kind,
            string expected,
            string actual,
            IReadOnlyList<string> details)
        {
            Name = name;
            Kind = kind;
            Expected = expected;
            Actual = actual;
            Details = details;
        }
    }
}
