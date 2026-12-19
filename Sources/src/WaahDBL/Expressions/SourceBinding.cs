using WaahDBL.Metadata;

namespace WaahDBL.Expressions
{
    /// <summary>
    /// 一个「lambda 参数 → 表」的绑定（多表 JOIN 的别名空间成员）。
    /// <para>
    /// 主计划 §4.0：多表 <c>db.From&lt;T1,T2&gt;("o","c")</c> 里，lambda 参数名
    /// <c>o</c> / <c>c</c> 即表别名，翻译器按参数名把成员访问落到正确的表。
    /// </para>
    /// </summary>
    internal sealed class SourceBinding
    {
        /// <summary>lambda 参数名（也即表别名）。</summary>
        internal string Parameter { get; private set; }

        /// <summary>表元数据。</summary>
        internal TableInfo Table { get; private set; }

        /// <summary>表别名（SQL 里的 AS 别名）。多表时恒有值（= Parameter）。</summary>
        internal string Alias { get; private set; }

        internal SourceBinding(string parameter, TableInfo table, string alias)
        {
            Parameter = parameter;
            Table = table;
            Alias = alias;
        }
    }
}
