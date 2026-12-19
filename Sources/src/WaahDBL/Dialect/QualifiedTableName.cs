namespace WaahDBL.Dialect
{
    /// <summary>
    /// <b>「schema + 表名」渲染成带引用符的限定名 —— 全库唯一一处实现</b>（P47 / P49）。
    /// <para>
    /// 三种形态：
    /// <list type="bullet">
    /// <item>没有 schema ⇒ <c>"t"</c>；</item>
    /// <item>折叠方言（<see cref="ISchemaCollapseDialect.CollapsesSchemaIntoTableName"/>）⇒ <c>"schema_t"</c>
    /// —— <b>一个</b>标识符，schema 并进表名；</item>
    /// <item>其余 ⇒ <c>"schema"."t"</c> —— <b>两段各加引用符</b>。</item>
    /// </list>
    /// </para>
    /// <para>
    /// ★ <b>为什么必须有这一份</b>：这段逻辑此前在 <b>7 处</b>各写了一遍 —— 三个渲染器
    /// （Oracle / MySQL / SQLite 的 <c>RenderTableSource</c>）、三个方言方法
    /// （<c>RenderTruncate</c> / <c>BulkInsert</c> 的目标名 / Oracle 的 <c>RenderQualifiedTarget</c>），
    /// 以及核心层 <c>UpsertBuilder</c> 的临时表通道。其中 <c>BulkInsert</c> 那一份写错
    /// （把 <c>schema + "." + table</c> <b>整体</b>加引号 ⇒ <c>"APP.Orders"</c>，Oracle 当成一个表名 ⇒
    /// <c>ORA-00942</c>，P47），而核心层那一份<b>根本不看折叠开关</b>（P49 审计发现）。
    /// 两段代码只要各写一遍就会漂，写多少注释都没用 —— 所以收成这一处。
    /// </para>
    /// <para>
    /// <b>唯一的例外（有意）</b>：MySQL 的<b>临时表</b>引用（<c>MySqlDialect.TempTable.FormatRef</c>）不走这里 ——
    /// 临时表的 <c>schema</c> 是<b>库名</b>，不能参与「schema 并进表名」的折叠，否则与建表语句的写法不一致。
    /// 换句话说：本类管的是<b>业务表</b>的限定名。
    /// </para>
    /// <para>
    /// <b>为什么是 public</b>：三个 provider 是<b>独立程序集</b>，要调用它就必须公开。
    /// 它不是业务 API，而是「方言实现者的工具」——与 <see cref="ISchemaCollapseDialect"/> 同一性质。
    /// </para>
    /// </summary>
    public static class QualifiedTableName
    {
        /// <summary>
        /// 把 schema 与表名渲染成该方言下的限定名（已加引用符）。
        /// </summary>
        /// <param name="dialect">目标方言（提供引用符与被折叠时的形状）。</param>
        /// <param name="schema">表 schema，可为 <c>null</c> / 空（表示不限定）。</param>
        /// <param name="table">表名（裸名，未加引用符）。</param>
        /// <returns>形如 <c>"schema"."t"</c> / <c>"schema_t"</c> / <c>"t"</c> 的文本。</returns>
        public static string Render(IDialect dialect, string schema, string table)
        {
            if (dialect == null)
            {
                throw new System.ArgumentNullException("dialect");
            }

            if (string.IsNullOrEmpty(schema))
            {
                return dialect.QuoteIdentifier(table);
            }

            ISchemaCollapseDialect collapse = dialect as ISchemaCollapseDialect;
            if (collapse != null && collapse.CollapsesSchemaIntoTableName)
            {
                // 单用户布局：schema 并进表名，中间是下划线，不是点。
                return dialect.QuoteIdentifier(schema + "_" + table);
            }

            // ★ 两段**各**加引用符：引号里的点**不是**限定符。
            return dialect.QuoteIdentifier(schema) + "." + dialect.QuoteIdentifier(table);
        }
    }
}
