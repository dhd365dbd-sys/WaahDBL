using System.Collections.Generic;
using System.Text;
using WaahDBL.Ddl;

namespace WaahDBL.Schema
{
    /// <summary>
    /// <see cref="SchemaApi.CompareEntity{T}"/> 的只读比对结果（D366）。
    /// <para>
    /// <b>只报告，不修改数据库。</b><see cref="ToString"/> 生成给人看的报告；
    /// 程序判断请用 <see cref="IsSame"/> 或各项差异列表。
    /// </para>
    /// <para>
    /// 索引比较默认关闭（实体没有索引声明）。<see cref="IndexesCompared"/> 为 <c>false</c> 时
    /// <see cref="Indexes"/> 为空，<see cref="ActualIndexes"/> 仍会带出数据库上的实际索引。
    /// </para>
    /// </summary>
    public sealed class SchemaComparison
    {
        /// <summary>被比对表的全名（schema.table，按实际物理名）。</summary>
        public string Table { get; private set; }

        /// <summary>列差异（缺少 / 不一致 / 多余）。</summary>
        public IReadOnlyList<SchemaColumnDifference> Columns { get; private set; }

        /// <summary>主键是否一致（列与顺序都一致才算）。</summary>
        public bool PrimaryKeyMatches { get; private set; }

        /// <summary>期望主键列（按顺序）。</summary>
        public IReadOnlyList<string> ExpectedPrimaryKey { get; private set; }

        /// <summary>实际主键列（按顺序）。</summary>
        public IReadOnlyList<string> ActualPrimaryKey { get; private set; }

        /// <summary>是否比较了索引（调用方是否提供了期望索引）。</summary>
        public bool IndexesCompared { get; private set; }

        /// <summary>索引差异；未比较索引时为空。</summary>
        public IReadOnlyList<SchemaIndexDifference> Indexes { get; private set; }

        /// <summary>数据库上的实际手工索引（无论是否比较都会读）。</summary>
        public IReadOnlyList<TableIndexDefinition> ActualIndexes { get; private set; }

        /// <summary>
        /// 当前 provider 是否支持结构化类型比较。为 <c>false</c> 时列类型未比对。
        /// </summary>
        public bool TypeComparisonAvailable { get; private set; }

        /// <summary>按当前比较口径是否没有差异。</summary>
        public bool IsSame { get; private set; }

        internal SchemaComparison(
            string table,
            IReadOnlyList<SchemaColumnDifference> columns,
            bool primaryKeyMatches,
            IReadOnlyList<string> expectedPrimaryKey,
            IReadOnlyList<string> actualPrimaryKey,
            bool indexesCompared,
            IReadOnlyList<SchemaIndexDifference> indexes,
            IReadOnlyList<TableIndexDefinition> actualIndexes,
            bool typeComparisonAvailable)
        {
            Table = table;
            Columns = columns;
            PrimaryKeyMatches = primaryKeyMatches;
            ExpectedPrimaryKey = expectedPrimaryKey;
            ActualPrimaryKey = actualPrimaryKey;
            IndexesCompared = indexesCompared;
            Indexes = indexes;
            ActualIndexes = actualIndexes;
            TypeComparisonAvailable = typeComparisonAvailable;

            IsSame = columns.Count == 0
                && primaryKeyMatches
                && (!indexesCompared || indexes.Count == 0);
        }

        /// <summary>生成只读比对报告。</summary>
        public override string ToString()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("表: ").Append(Table);

            AppendColumns(sb);
            AppendPrimaryKey(sb);
            AppendIndexes(sb);

            return sb.ToString();
        }

        private void AppendColumns(StringBuilder sb)
        {
            sb.AppendLine().AppendLine().Append("[列]");

            List<SchemaColumnDifference> missing = new List<SchemaColumnDifference>();
            List<SchemaColumnDifference> different = new List<SchemaColumnDifference>();
            List<SchemaColumnDifference> extra = new List<SchemaColumnDifference>();

            for (int i = 0; i < Columns.Count; i++)
            {
                SchemaColumnDifference column = Columns[i];
                if (column.Kind == SchemaDifferenceKind.Missing)
                {
                    missing.Add(column);
                }
                else if (column.Kind == SchemaDifferenceKind.Different)
                {
                    different.Add(column);
                }
                else
                {
                    extra.Add(column);
                }
            }

            if (Columns.Count == 0)
            {
                sb.AppendLine("  一致");
            }

            for (int i = 0; i < missing.Count; i++)
            {
                sb.Append("  缺少: ").AppendLine(missing[i].Name);
                sb.Append("    期望: ").AppendLine(missing[i].Expected);
            }

            for (int i = 0; i < different.Count; i++)
            {
                SchemaColumnDifference column = different[i];
                sb.Append("  不一致: ").AppendLine(column.Name);
                sb.Append("    期望: ").AppendLine(column.Expected);
                sb.Append("    实际: ").AppendLine(column.Actual);

                for (int d = 0; d < column.Details.Count; d++)
                {
                    sb.Append("    - ").AppendLine(column.Details[d]);
                }
            }

            for (int i = 0; i < extra.Count; i++)
            {
                sb.Append("  多余: ").AppendLine(extra[i].Name);
                sb.Append("    实际: ").AppendLine(extra[i].Actual);
            }

            if (!TypeComparisonAvailable)
            {
                sb.AppendLine("  注意: 当前 provider 未提供结构化类型比较，列类型未比对。");
            }
        }

        private void AppendPrimaryKey(StringBuilder sb)
        {
            sb.AppendLine().Append("[主键]");

            if (PrimaryKeyMatches)
            {
                sb.Append("  一致");
                if (ExpectedPrimaryKey.Count == 0)
                {
                    sb.AppendLine("（均无主键）");
                }
                else
                {
                    sb.Append(": ").AppendLine(JoinNames(ExpectedPrimaryKey));
                }

                return;
            }

            sb.Append("  期望: ").AppendLine(FormatNames(ExpectedPrimaryKey));
            sb.Append("  实际: ").AppendLine(FormatNames(ActualPrimaryKey));
        }

        private void AppendIndexes(StringBuilder sb)
        {
            sb.AppendLine().Append("[索引]");

            if (!IndexesCompared)
            {
                sb.AppendLine("  未比较（实体没有索引声明；需通过 SchemaCompareOptions.Indexes 提供期望索引）");
                AppendActualIndexes(sb);
                return;
            }

            if (Indexes.Count == 0)
            {
                sb.Append("  一致（").Append(ActualIndexes.Count).AppendLine(" 个）");
                return;
            }

            for (int i = 0; i < Indexes.Count; i++)
            {
                SchemaIndexDifference index = Indexes[i];
                if (index.Kind == SchemaDifferenceKind.Missing)
                {
                    sb.Append("  缺少: ").AppendLine(index.Name);
                }
                else if (index.Kind == SchemaDifferenceKind.Extra)
                {
                    sb.Append("  多余: ").AppendLine(index.Name);
                }
                else
                {
                    sb.Append("  不一致: ").AppendLine(index.Name);
                }

                for (int d = 0; d < index.Details.Count; d++)
                {
                    sb.Append("    - ").AppendLine(index.Details[d]);
                }
            }
        }

        private void AppendActualIndexes(StringBuilder sb)
        {
            if (ActualIndexes.Count == 0)
            {
                sb.AppendLine("  实际: 无");
                return;
            }

            sb.AppendLine("  实际:");
            for (int i = 0; i < ActualIndexes.Count; i++)
            {
                sb.Append("    - ").AppendLine(FormatIndex(ActualIndexes[i]));
            }
        }

        private static string FormatIndex(TableIndexDefinition index)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(index.Name).Append(" (");
            for (int i = 0; i < index.Columns.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                sb.Append(index.Columns[i]);
            }

            sb.Append(')');
            if (index.IsUnique)
            {
                sb.Append(" [唯一]");
            }

            return sb.ToString();
        }

        private static string JoinNames(IReadOnlyList<string> names)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < names.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                sb.Append(names[i]);
            }

            return sb.ToString();
        }

        private static string FormatNames(IReadOnlyList<string> names)
        {
            return names.Count == 0 ? "无" : JoinNames(names);
        }
    }
}
