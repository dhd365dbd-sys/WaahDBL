using System;
using System.Collections.Generic;

namespace WaahDBL.Ddl
{
    /// <summary>
    /// <b>从数据库目录读出的表结构</b>（D365）—— <c>db.Ddl.GetTable&lt;T&gt;()</c> /
    /// <c>GetTables(…)</c> / <c>GetAllTables()</c> 的返回模型。
    /// <para>
    /// 与建表输入模型 <see cref="DdlTable"/> <b>刻意分开</b>：
    /// <see cref="DdlTable"/> 表达「我想建什么」，本类型表达「库里实际是什么」。
    /// 前者允许写意图（例如 <see cref="DdlColumn.ClrType"/>），后者的
    /// <see cref="TableColumnDefinition.DataType"/> 是数据字典给出的原文。
    /// </para>
    /// <para>
    /// <b>名字是数据字典里的物理名</b>：折叠方言（Oracle / SQLite 的
    /// <c>CollapseSchemaIntoTablename</c>）下，<c>schema_table</c> 是一个标识符，
    /// 因此 <see cref="Name"/> 会是 <c>schema_table</c>，<see cref="Schema"/> 是目录里的
    /// owner / <c>main</c>。不会为了「看起来像实体名」而反向拆拼接名。
    /// </para>
    /// </summary>
    public sealed class TableDefinition
    {
        /// <summary>数据字典里的 schema / owner；SQLite 恒为 <c>main</c>。</summary>
        public string Schema { get; private set; }

        /// <summary>数据字典里的表名（折叠方言下是 <c>schema_table</c> 单标识符）。</summary>
        public string Name { get; private set; }

        /// <summary>是视图还是表。</summary>
        public bool IsView { get; private set; }

        /// <summary>表注释；方言不支持注释（SQLite）或未设置时为 null。</summary>
        public string Comment { get; private set; }

        /// <summary>列定义，按数据库里的列顺序（<see cref="TableColumnDefinition.Ordinal"/> 升序）。</summary>
        public IReadOnlyList<TableColumnDefinition> Columns { get; private set; }

        /// <summary>
        /// 主键列名（按主键里的列顺序）。无主键（视图 / 无键表）时为空列表。
        /// </summary>
        public IReadOnlyList<string> PrimaryKey { get; private set; }

        /// <summary>
        /// <b>组合唯一约束</b>（≥2 列）。单列唯一只体现在
        /// <see cref="TableColumnDefinition.IsUnique"/>，不在这里重复列出 ——
        /// 与 <see cref="DdlTable.FromEntity{T}"/> 的口径一致。
        /// </summary>
        public IReadOnlyList<TableUniqueConstraint> UniqueConstraints { get; private set; }

        /// <summary>
        /// <b>外键</b>（D374），按目录返回顺序（同一张表内按约束名，匿名约束按目录顺序）。
        /// 视图恒为空列表。SQLite 也读（<c>PRAGMA foreign_key_list</c> 有结构化输出），
        /// 但它的外键<b>默认不强制</b> —— 需要每个连接 <c>PRAGMA foreign_keys=ON</c>。
        /// </summary>
        public IReadOnlyList<TableForeignKey> ForeignKeys { get; private set; }

        /// <summary>
        /// <b>CHECK 约束</b>（D374），表达式为目录原文。
        /// <para>
        /// ★ <b>空列表不等于表上没有 CHECK</b>：SQLite 把 CHECK 只存在建表语句的<b>文本</b>里，
        /// 没有任何结构化目录可查，本库<b>不解析 DDL 文本</b>（P-05：不按文本猜语义），
        /// 因此在 SQLite 上本属性<b>恒为空</b>。想读它请自行解析 <c>sqlite_master.sql</c>。
        /// 其余四家都给真值。
        /// </para>
        /// </summary>
        public IReadOnlyList<TableCheckConstraint> CheckConstraints { get; private set; }

        /// <summary>带 schema 的展示名（诊断文本，不是 SQL）。</summary>
        public string FullName
        {
            get { return string.IsNullOrEmpty(Schema) ? Name : Schema + "." + Name; }
        }

        internal TableDefinition(
            string schema,
            string name,
            bool isView,
            string comment,
            IReadOnlyList<TableColumnDefinition> columns,
            IReadOnlyList<string> primaryKey,
            IReadOnlyList<TableUniqueConstraint> uniqueConstraints,
            IReadOnlyList<TableForeignKey> foreignKeys,
            IReadOnlyList<TableCheckConstraint> checkConstraints)
        {
            Schema = schema;
            Name = name;
            IsView = isView;
            Comment = comment;
            Columns = columns;
            PrimaryKey = primaryKey;
            UniqueConstraints = uniqueConstraints;
            ForeignKeys = foreignKeys;
            CheckConstraints = checkConstraints;
        }

        /// <summary>按列名查找（<b>大小写不敏感</b>，与目录查询的跨方言口径一致）。</summary>
        /// <param name="columnName">列名（裸名）。</param>
        /// <returns>找到返回列定义，否则返回 null。</returns>
        public TableColumnDefinition FindColumn(string columnName)
        {
            if (string.IsNullOrEmpty(columnName))
            {
                return null;
            }

            for (int i = 0; i < Columns.Count; i++)
            {
                if (string.Equals(Columns[i].Name, columnName, StringComparison.OrdinalIgnoreCase))
                {
                    return Columns[i];
                }
            }

            return null;
        }

        /// <summary>返回 <see cref="FullName"/>。</summary>
        public override string ToString()
        {
            return FullName;
        }
    }
}
