using WaahDBL.Metadata;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// 列引用：表别名 + 列名。
    /// <para>
    /// <see cref="Alias"/> 为 null 表示不加表限定（单表且未声明别名时的形态）。
    /// 列名在此已经是**数据库列名**，CLR 属性名到列名的翻译在 Metadata 层完成。
    /// </para>
    /// </summary>
    public sealed class ColumnNode : SqlNodeBase
    {
        /// <summary>表别名。null = 不加限定。</summary>
        public string Alias { get; private set; }

        /// <summary>数据库列名（非 CLR 属性名）。</summary>
        public string ColumnName { get; private set; }

        /// <summary>
        /// 构造列引用。
        /// </summary>
        /// <param name="alias">表别名，可为 null。</param>
        /// <param name="columnName">数据库列名。</param>
        public ColumnNode(string alias, string columnName)
        {
            Alias = alias;
            ColumnName = columnName;
        }

        /// <summary>
        /// <b>该列对应的元数据</b>（D289）—— 供翻译期判断"这一列有没有值转换器"。
        /// <para>
        /// 只有从实体属性翻译出来的列才有它（<c>VisitMember</c> 里填）；
        /// 从 <c>Sql.Raw</c> / 别名展开等路径造的列可能是 null，渲染器不依赖它。
        /// </para>
        /// <para>
        /// <b>为什么要带着它</b>：<c>Where(x =&gt; x.Status == Enum.Active)</c> 里，
        /// 常量必须按<b>这一列</b>的转换器转成数据库形态（<c>"A"</c>）再参数化 ——
        /// 而比较节点拿到的两个操作数都已经翻译成节点了，<c>ColumnInfo</c> 只剩这里能带出来。
        /// </para>
        /// </summary>
        internal ColumnInfo Column { get; set; }
    }
}
