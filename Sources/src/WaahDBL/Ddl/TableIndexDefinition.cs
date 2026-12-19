using System.Collections.Generic;

namespace WaahDBL.Ddl
{
    /// <summary>
    /// <b>从数据库目录读出的索引</b>（D366，D376 起含部分索引，D390 起含表达式 / 前缀索引）。
    /// <para>
    /// 范围：<b>手工创建</b>的普通 / 唯一索引、部分（筛选）索引、表达式索引，以及 MySQL 的前缀索引。
    /// 主键索引、唯一约束的背书索引、全文 / 空间索引都不在这里
    /// —— 主键与唯一约束分别由 <see cref="TableDefinition.PrimaryKey"/> /
    /// <see cref="TableDefinition.UniqueConstraints"/> 表达。
    /// </para>
    /// <para>
    /// <b>D376 修了一处「错答」</b>：此前部分索引被目录查询过滤掉，导致
    /// <c>db.Schema.IndexExists</c> 对<b>已经存在的部分索引</b>返回 <c>false</c> ——
    /// 调用方会以为没建，再建一次就撞名。现在它们会出现在这里，
    /// 谓词读进 <see cref="Filter"/>。
    /// </para>
    /// <para>
    /// <b>D390 修了同一类的三处</b>：表达式索引（以及 SQLite 的表达式键）、MySQL 前缀索引、
    /// Oracle 的 <c>DESC</c>（<c>FUNCTION-BASED NORMAL</c>）此前被目录查询过滤掉；
    /// 现在都读得回来 —— 表达式位见 <see cref="TableIndexColumnDefinition.Expression"/>，
    /// 前缀长度见 <see cref="TableIndexColumnDefinition.PrefixLength"/>。
    /// </para>
    /// <para>
    /// MySQL 没有「唯一约束」与「唯一索引」的目录区分：唯一约束也是一个唯一索引，
    /// 所以 MySQL 上 <see cref="IsUnique"/> 的索引可能来自约束，无法从目录判断。
    /// </para>
    /// </summary>
    public sealed class TableIndexDefinition
    {
        /// <summary>索引名（目录原文）。</summary>
        public string Name { get; private set; }

        /// <summary>是否唯一索引。</summary>
        public bool IsUnique { get; private set; }

        /// <summary>索引键列，按索引里的顺序（不含 SQL Server / PostgreSQL 的 INCLUDE 列）。</summary>
        public IReadOnlyList<TableIndexColumnDefinition> Columns { get; private set; }

        /// <summary>
        /// 部分（筛选）索引的谓词原文（目录给的形态），<c>null</c> = 不是部分索引<b>或读不到</b>。
        /// <para>
        /// <b>SQLite 恒为 null</b>：它的谓词只存在于 <c>sqlite_master.sql</c> 的建表文本里，
        /// 解析 DDL 文本是本库的禁区（P-05「按文本猜语义」）。所以 SQLite 上
        /// 「不是部分索引」与「是部分索引但读不到谓词」<b>无法区分</b>——
        /// 与 D374 的 <c>CheckConstraints</c> 同一性质，别把 null 当成「没有谓词」的证据。
        /// </para>
        /// <para>
        /// 各家的原文形态不同（SQL Server 给 <c>([status]='A')</c>、PostgreSQL 给
        /// <c>(status = 'A'::text)</c>），本库不做规范化 —— 与 CHECK 表达式同一口径。
        /// </para>
        /// </summary>
        public string Filter { get; private set; }

        internal TableIndexDefinition(
            string name, bool isUnique, IReadOnlyList<TableIndexColumnDefinition> columns, string filter)
        {
            Name = name;
            IsUnique = isUnique;
            Columns = columns;
            Filter = filter;
        }

        /// <summary>返回索引名。</summary>
        public override string ToString()
        {
            return Name;
        }
    }

    /// <summary>索引键列（D366）：列名 / 表达式（D390）、顺序（1 起）、方向与前缀长度。</summary>
    public sealed class TableIndexColumnDefinition
    {
        /// <summary>
        /// 列名（目录原文）。<b>表达式键时为 <c>null</c></b>（表达式见 <see cref="Expression"/>）。
        /// <para>
        /// <b>SQLite 的表达式键两个字段都是 <c>null</c></b>：<c>pragma_index_xinfo</c>
        /// 只能告诉你这一位是表达式（<c>cid = -2</c>），表达式原文只在 <c>sqlite_master.sql</c>
        /// 的建表文本里，本库不解析 DDL 文本。此时「表达式未知」≠「没有表达式」。
        /// </para>
        /// </summary>
        public string Name { get; private set; }

        /// <summary>在索引键里的位置（1 起）。</summary>
        public int Ordinal { get; private set; }

        /// <summary>是否降序（<c>DESC</c>）。</summary>
        public bool Descending { get; private set; }

        /// <summary>
        /// 表达式键的原文（D390）；普通列键为 <c>null</c>。
        /// <para>
        /// 是各方言目录的原文，不做规范化：PostgreSQL 由 <c>pg_get_indexdef</c> 给出
        /// （如 <c>lower(name::text)</c>）、MySQL 取 <c>information_schema.STATISTICS.EXPRESSION</c>
        /// （如 <c>lower(`name`)</c>）、Oracle 取 <c>ALL_IND_EXPRESSIONS.COLUMN_EXPRESSION</c>
        /// （如 <c>LOWER("name")</c>）。SQLite 恒为 <c>null</c>（见 <see cref="Name"/>）。
        /// </para>
        /// </summary>
        public string Expression { get; private set; }

        /// <summary>
        /// 前缀长度（D390）；整列进键时为 <c>null</c>。
        /// <para>
        /// <b>只有 MySQL 会给出非 null</b>（<c>STATISTICS.SUB_PART</c>）；其余四家没有前缀语法。
        /// </para>
        /// </summary>
        public int? PrefixLength { get; private set; }

        internal TableIndexColumnDefinition(
            string name, int ordinal, bool descending, string expression, int? prefixLength)
        {
            Name = name;
            Ordinal = ordinal;
            Descending = descending;
            Expression = expression;
            PrefixLength = prefixLength;
        }

        /// <summary>返回「列名 / 表达式 / 前缀 ASC / DESC」；SQLite 表达式键显示为「表达式未知」。</summary>
        public override string ToString()
        {
            string body;
            if (Name != null)
            {
                body = PrefixLength.HasValue ? Name + "(" + PrefixLength.Value + ")" : Name;
            }
            else
            {
                body = Expression ?? "(表达式未知)";
            }

            return Descending ? body + " DESC" : body + " ASC";
        }
    }
}
