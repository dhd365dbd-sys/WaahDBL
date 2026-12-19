using System.Collections.Generic;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 可选<b>表结构读取</b>能力接口（D365）：返回目录查询的计划（SQL + 参数），
    /// 由核心层执行并归并成 <see cref="WaahDBL.Ddl.TableDefinition"/>。
    /// <para>
    /// <b>为什么是「渲染查询」而不是「读表」</b>：provider 只负责方言事实（目录视图名、
    /// 类型文本怎么拼、参数前缀），不持有连接；执行、读器、合并都在核心层，
    /// 与 <see cref="IDdlDialect"/> 的分工完全一致。
    /// </para>
    /// <para>
    /// <b>两条查询的结果列名必须固定</b>（核心按列名取值）：
    /// </para>
    /// <list type="bullet">
    /// <item>表 / 列查询：<c>table_schema, table_name, is_view, table_comment,
    /// column_name, ordinal, type_name, data_type, length, precision, scale,
    /// is_nullable, is_identity, default_value, column_comment</c>；</item>
    /// <item>约束查询：<c>table_schema, table_name, constraint_name, constraint_type
    /// ('P' / 'U'), column_name, ordinal</c>；</item>
    /// <item>外键查询（D374，D390 起含延迟属性）：<c>table_schema, table_name, constraint_name,
    /// column_name, ordinal, ref_schema, ref_table, ref_column, on_delete, update_rule, deferral</c>。
    /// <c>constraint_name</c> 可为 <c>NULL</c>（SQLite 不保存外键名）；
    /// <c>on_delete</c> / <c>update_rule</c> 只允许 <c>NULL</c> / <c>'CASCADE'</c> / <c>'SET NULL'</c> 三种取值，
    /// 其余目录取值（<c>NO ACTION</c> / <c>RESTRICT</c> / <c>SET DEFAULT</c>）一律渲染成 <c>NULL</c>；
    /// <c>deferral</c> 只允许 <c>NULL</c>（不可延迟）/ <c>'IMMEDIATE'</c> / <c>'DEFERRED'</c> 三种取值 ——
    /// PostgreSQL / Oracle 逐条读回，SQLite（无结构化目录）与 SQL Server / MySQL（无此语法）恒为 <c>NULL</c>；</item>
    /// <item>CHECK 查询（D374）：<c>table_schema, table_name, constraint_name, check_expression</c>。
    /// <b>一行就是一条约束</b>（CHECK 不按列展开），因此<b>不参与按名字分组</b>；
    /// <c>check_expression</c> 是目录原文，不做规范化。</item>
    /// </list>
    /// <para>
    /// <b>筛选参数</b>：<c>schema</c> 为物理 schema / owner（<c>null</c> = 当前用户默认 schema）；
    /// <c>tableNames</c> 为物理表名列表（<c>null</c> = 该 schema 下全部）；
    /// <c>includeTables</c> / <c>includeViews</c> 控制是否包含表 / 视图。
    /// </para>
    /// </summary>
    public interface IDdlIntrospectionDialect
    {
        /// <summary>渲染「表 + 列」目录查询。</summary>
        /// <param name="schema">物理 schema / owner；null = 当前默认 schema。</param>
        /// <param name="tableNames">物理表名列表；null = 不过滤表名。</param>
        /// <param name="includeTables">是否包含表。</param>
        /// <param name="includeViews">是否包含视图。</param>
        /// <returns>待执行的查询计划。</returns>
        DdlIntrospectionPlan RenderTableQuery(
            string schema, IList<string> tableNames, bool includeTables, bool includeViews);

        /// <summary>渲染「主键 / 唯一约束」目录查询。视图没有约束，返回空结果即可。</summary>
        /// <param name="schema">物理 schema / owner；null = 当前默认 schema。</param>
        /// <param name="tableNames">物理表名列表；null = 不过滤表名。</param>
        /// <param name="includeTables">是否包含表。</param>
        /// <param name="includeViews">是否包含视图（约束查询通常忽略）。</param>
        /// <returns>待执行的查询计划。</returns>
        DdlIntrospectionPlan RenderConstraintQuery(
            string schema, IList<string> tableNames, bool includeTables, bool includeViews);

        /// <summary>渲染「外键」目录查询（D374）。视图没有外键，返回空结果即可。</summary>
        /// <param name="schema">物理 schema / owner；null = 当前默认 schema。</param>
        /// <param name="tableNames">物理表名列表；null = 不过滤表名。</param>
        /// <param name="includeTables">是否包含表。</param>
        /// <param name="includeViews">是否包含视图（外键查询通常忽略）。</param>
        /// <returns>待执行的查询计划。</returns>
        DdlIntrospectionPlan RenderForeignKeyQuery(
            string schema, IList<string> tableNames, bool includeTables, bool includeViews);

        /// <summary>
        /// <b>能否</b>从目录读到 CHECK 约束（D374）。
        /// <para>
        /// SQLite 为 <c>false</c>：CHECK 只存在 <c>sqlite_master.sql</c> 的<b>建表文本</b>里，
        /// 没有结构化目录。本库不解析 DDL 文本（P-05），所以
        /// <c>TableDefinition.CheckConstraints</c> 在 SQLite 上恒为空 —— 这里返回 false
        /// 是让<b>读路径跳过那条查询</b>，而不是让它去猜。
        /// </para>
        /// <para>
        /// 为 false 时实现仍须提供 <see cref="RenderCheckQuery"/>，但允许直接抛
        /// <see cref="WaahDBL.NotSupportedException"/>（核心层不会走到它）。
        /// </para>
        /// </summary>
        bool ReadsCheckConstraints { get; }

        /// <summary>渲染「CHECK 约束」目录查询（D374）。一行一条约束。</summary>
        /// <param name="schema">物理 schema / owner；null = 当前默认 schema。</param>
        /// <param name="tableNames">物理表名列表；null = 不过滤表名。</param>
        /// <param name="includeTables">是否包含表。</param>
        /// <param name="includeViews">是否包含视图（CHECK 查询通常忽略）。</param>
        /// <returns>待执行的查询计划。</returns>
        /// <exception cref="WaahDBL.NotSupportedException">
        /// <see cref="ReadsCheckConstraints"/> 为 false 的方言（SQLite）。
        /// </exception>
        DdlIntrospectionPlan RenderCheckQuery(
            string schema, IList<string> tableNames, bool includeTables, bool includeViews);
    }
}
