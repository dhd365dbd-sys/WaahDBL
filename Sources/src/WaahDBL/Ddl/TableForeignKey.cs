using System.Collections.Generic;

namespace WaahDBL.Ddl
{
    /// <summary>
    /// <b>从数据库目录读出的外键</b>（D374）—— <see cref="TableDefinition.ForeignKeys"/> 的元素。
    /// <para>
    /// 与建表输入模型 <see cref="DdlForeignKey"/> <b>刻意分开</b>（同 <see cref="TableDefinition"/>
    /// 与 <see cref="DdlTable"/> 的关系）：本类型的值全部来自目录，不表达任何意图。
    /// 要拿它回写，请自行装进 <see cref="DdlForeignKey"/> 再交给
    /// <c>AddForeignKey</c> —— 两个模型的字段名相同，是为了这种搬运不需要查文档。
    /// </para>
    /// <para>
    /// <b>一列一个对象还是多列一个对象</b>：一个外键<b>对象</b>，列清单按外键里的列顺序给出。
    /// 复合外键的「子列 ↔ 父列」按<b>位置</b>配对（目录就是这么存的），
    /// <see cref="Columns"/> 与 <see cref="ReferencedColumns"/> 长度恒等。
    /// </para>
    /// </summary>
    public sealed class TableForeignKey
    {
        /// <summary>
        /// 约束名（目录里的原文）；<b>SQLite 恒为 null</b> ——
        /// 它的 <c>PRAGMA foreign_key_list</c> 不返回名字，本库不编一个假名出来。
        /// </summary>
        public string Name { get; private set; }

        /// <summary>本表参与外键的列名（按外键里的列顺序）。</summary>
        public IReadOnlyList<string> Columns { get; private set; }

        /// <summary>被引用表的 schema（SQLite 恒为 <c>main</c>）。</summary>
        public string ReferencedSchema { get; private set; }

        /// <summary>被引用表名（裸名，折叠方言下也是物理名）。</summary>
        public string ReferencedTable { get; private set; }

        /// <summary>被引用表的列名，与 <see cref="Columns"/> 按位置一一对应。</summary>
        public IReadOnlyList<string> ReferencedColumns { get; private set; }

        /// <summary>
        /// <c>ON DELETE</c> 行为，只归三类（见 <see cref="DdlReferentialAction"/>）。
        /// <para>
        /// <b>目录里的其它取值一律落成 <see cref="DdlReferentialAction.None"/></b>：
        /// <c>NO ACTION</c> / <c>RESTRICT</c> / <c>SET DEFAULT</c> 都不在枚举里（D364 有意只收三种），
        /// 所以读回来的 <c>None</c> 只能理解为「没有 <c>ON DELETE CASCADE / SET NULL</c>」，
        /// <b>不等于</b>「数据库里没写 ON DELETE」—— 想区分请直接查目录。
        /// </para>
        /// </summary>
        public DdlReferentialAction OnDelete { get; private set; }

        /// <summary>
        /// <c>ON UPDATE</c> 行为，只归三类（D377）。<b>Oracle 恒为 <see cref="DdlReferentialAction.None"/></b>
        /// —— 那一侧根本没有 <c>ON UPDATE</c> 子句，目录里也没有对应列。
        /// <para>
        /// 与 <see cref="OnDelete"/> 同样，<c>NO ACTION</c> / <c>RESTRICT</c> / <c>SET DEFAULT</c>
        /// 都落成 <see cref="DdlReferentialAction.None"/>，读回来<b>不能区分</b>「没写」与「写了 NO ACTION」。
        /// </para>
        /// </summary>
        public DdlReferentialAction OnUpdate { get; private set; }

        /// <summary>
        /// 约束的延迟属性（D390）：<c>NOT DEFERRABLE</c> ⇒ <see cref="DdlConstraintDeferral.Default"/>，
        /// <c>DEFERRABLE INITIALLY IMMEDIATE</c> ⇒ <see cref="DdlConstraintDeferral.Immediate"/>，
        /// <c>DEFERRABLE INITIALLY DEFERRED</c> ⇒ <see cref="DdlConstraintDeferral.Deferred"/>。
        /// <para>
        /// <b>谁能读回</b>：PostgreSQL（<c>pg_constraint.condeferrable / condeferred</c>）与
        /// Oracle（<c>ALL_CONSTRAINTS.DEFERRABLE / DEFERRED</c>）逐条给出。
        /// <b>SQLite 恒为 <see cref="DdlConstraintDeferral.Default"/></b> —— 它的
        /// <c>pragma_foreign_key_list</c> 不报延迟属性，声明文本只在 <c>sqlite_master.sql</c> 里，
        /// 本库不解析 DDL 文本，所以「不是延迟」与「延迟但读不到」无法区分。
        /// <b>SQL Server / MySQL 恒为 Default</b>：两家没有 <c>DEFERRABLE</c> 语法。
        /// </para>
        /// </summary>
        public DdlConstraintDeferral Deferral { get; private set; }

        internal TableForeignKey(
            string name,
            IReadOnlyList<string> columns,
            string referencedSchema,
            string referencedTable,
            IReadOnlyList<string> referencedColumns,
            DdlReferentialAction onDelete,
            DdlReferentialAction onUpdate,
            DdlConstraintDeferral deferral)
        {
            Name = name;
            Columns = columns;
            ReferencedSchema = referencedSchema;
            ReferencedTable = referencedTable;
            ReferencedColumns = referencedColumns;
            OnDelete = onDelete;
            OnUpdate = onUpdate;
            Deferral = deferral;
        }

        /// <summary>返回 <c>本表列 → 被引用表(列)</c> 形式的诊断文本（不是 SQL）。</summary>
        public override string ToString()
        {
            return string.Join(", ", Columns) + " -> "
                + (string.IsNullOrEmpty(ReferencedSchema) ? string.Empty : ReferencedSchema + ".")
                + ReferencedTable
                + " (" + string.Join(", ", ReferencedColumns) + ")";
        }
    }
}
