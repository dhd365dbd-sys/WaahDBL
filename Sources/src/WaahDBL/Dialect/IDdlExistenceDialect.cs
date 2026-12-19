namespace WaahDBL.Dialect
{
    /// <summary>
    /// 可选<b>表存在性检查</b>能力接口（D366）：返回一条只读的「表存在」查询计划。
    /// <para>
    /// <b>只认基础表</b>：视图返回「不存在」（第一期 Schema 只覆盖普通表）。
    /// 计划结果只要有一行即为存在，核心层不读列。
    /// </para>
    /// </summary>
    public interface IDdlExistenceDialect
    {
        /// <summary>渲染「基础表是否存在」查询。</summary>
        /// <param name="schema">物理 schema / owner；null = 当前默认 schema。</param>
        /// <param name="table">物理表名（已按方言折叠）。</param>
        /// <returns>待执行的查询计划。</returns>
        DdlIntrospectionPlan RenderTableExistsQuery(string schema, string table);
    }
}
