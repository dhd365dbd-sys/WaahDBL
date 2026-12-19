namespace WaahDBL.Dialect
{
    /// <summary>
    /// 「schema 折叠进表名」的方言钩子（单用户布局专用）。
    /// <para>
    /// <b>为什么需要它</b>：某些方言没有（或不便使用）schema 层 —— Oracle 的典型部署把
    /// 所有表建在一个业务用户下、靠 <c>schema_table</c> 命名区分来源 schema；SQLite 是
    /// 单文件库、根本没有 schema 层。这类布局下，表在语句里的**可引用名**是
    /// <c>schema_table</c> 这一个标识符，而不是 <c>schema.table</c> 两段。
    /// </para>
    /// <para>
    /// <b>消费点</b>：DML 的<b>相关子查询</b>里引用外层目标表时，外层没有别名 ⇒ 必须用
    /// 「表名」作限定符（SQL 标准形态 <c>DELETE FROM t WHERE … t.col …</c>，五库一致）。
    /// 折叠方言下这个「表名」是 <c>schema_table</c>，非折叠方言下就是 <c>table</c>。
    /// 若此处硬编码方言名（<c>if (dialect is OracleDialect)</c>），既违反「方言事实收口到
    /// 能力位」的约定，也让第三方 provider 无法参与 —— 故收敛成本接口。
    /// </para>
    /// <para>
    /// <b>不实现本接口 = 不折叠</b>（沿用「转型取用」惯例，见 <see cref="IIdentifierDialect"/>），
    /// 因此这是向后兼容的增量，第三方 provider 不实现也能编译通过。
    /// </para>
    /// </summary>
    public interface ISchemaCollapseDialect
    {
        /// <summary>
        /// 该方言是否把 schema 折叠进表名。为 <c>true</c> 时，列引用的表名限定符应写成
        /// <c>schema_table</c> 单标识符；为 <c>false</c> 时写成 <c>table</c>。
        /// </summary>
        bool CollapsesSchemaIntoTableName { get; }
    }
}
