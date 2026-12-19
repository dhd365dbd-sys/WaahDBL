using System.Collections.Generic;

namespace WaahDBL.Ddl
{
    /// <summary>
    /// <b>从数据库目录读出的组合唯一约束</b>（D365）。单列唯一不建本对象，
    /// 见 <see cref="TableColumnDefinition.IsUnique"/>。
    /// </summary>
    public sealed class TableUniqueConstraint
    {
        /// <summary>约束名（唯一索引也有名字，数据库给什么就返回什么）。</summary>
        public string Name { get; private set; }

        /// <summary>参与约束的列名，按约束里的列顺序。</summary>
        public IReadOnlyList<string> Columns { get; private set; }

        internal TableUniqueConstraint(string name, IReadOnlyList<string> columns)
        {
            Name = name;
            Columns = columns;
        }

        /// <summary>返回约束名。</summary>
        public override string ToString()
        {
            return Name;
        }
    }
}
