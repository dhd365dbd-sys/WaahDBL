using WaahDBL.SqlNode;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// JOIN 类型的能力门禁：把"这个方言到底能不能写这种 JOIN"从<b>能力表</b>搬到拦在路上的检查点，
    /// 从而把"生成一条目标库解析不了的 SQL"变成构建期异常。
    /// <para>
    /// <b>为什么需要它</b>：五家渲染器的 <c>GetJoinKeyword</c> 都是无条件映射
    /// （<c>JoinType.Full → "FULL JOIN"</c>），而 MySQL <b>语法层面就没有</b> FULL JOIN、
    /// SQLite 的 RIGHT/FULL 需 3.39.0+。在补上门禁之前，这些组合会一路渲染成功，
    /// 直到 SQL 送到数据库才报语法错 —— 违反项目铁律「构建期显式否决、不静默降级」。
    /// </para>
    /// <para>
    /// <b>为什么单独成类</b>：RIGHT / FULL 有两个入口，都需要拦 ——
    /// ① 外层链 <c>db.From&lt;…&gt;().FullJoin&lt;…&gt;(…)</c> 经
    /// <c>MultiTableQueryBuilder.Join</c>；
    /// ② 内层（子查询 / WithApply 内层）的方法名映射经
    /// <c>SqlExpressionTranslator.HandleInnerJoin</c>，<b>不经过</b> ①。
    /// 两处共用本类，保证判定规则与报错文案只有一份。
    /// </para>
    /// <para>
    /// <b>为什么不自动改写</b>：FULL JOIN 的通用替身是「LEFT JOIN ∪ RIGHT JOIN 的 UNION」，
    /// 但那要求写出反连接谓词（<c>WHERE 右表.主键 IS NULL</c>）——
    /// 渲染层从 AST 里推不出"哪一列是主键"，硬猜出来的 SQL 会静默改变结果集。
    /// 故按主计划 §3.3 划入"假装等价"范畴，一律否决而不降级。
    /// </para>
    /// </summary>
    public static class JoinCapabilityGuard
    {
        /// <summary>
        /// 校验该方言是否支持指定的 JOIN 类型，不支持则抛
        /// <see cref="WaahDBL.NotSupportedException"/>。
        /// <para>
        /// 判定覆盖两类：<see cref="JoinType.Right"/> / <see cref="JoinType.Full"/>，
        /// 以及横向连接 <see cref="JoinType.CrossApply"/> / <see cref="JoinType.OuterApply"/>。
        /// 后两者转交给 <see cref="EnsureApplySupported"/>（读 <c>SupportsApply</c> / <c>SupportsLateral</c>），
        /// 保证「能不能写 APPLY」与「能不能写 RIGHT JOIN」出自同一处、报错文案只有一份。
        /// INNER / LEFT / CROSS 在五家方言上形态齐备，直接放行。
        /// </para>
        /// </summary>
        /// <param name="dialect">当前方言（取 <c>Capabilities</c> 与 <c>Name</c>）。</param>
        /// <param name="joinType">本次要渲染的 JOIN 类型。</param>
        public static void EnsureSupported(IDialect dialect, JoinType joinType)
        {
            if (joinType == JoinType.CrossApply || joinType == JoinType.OuterApply)
            {
                EnsureApplySupported(dialect, joinType);
                return;
            }

            if (joinType != JoinType.Right && joinType != JoinType.Full)
            {
                return;
            }

            bool full = joinType == JoinType.Full;
            string keyword = full ? "FULL JOIN" : "RIGHT JOIN";

            if (full ? dialect.Capabilities.SupportsFullJoin : dialect.Capabilities.SupportsRightJoin)
            {
                return;
            }

            throw new NotSupportedException(
                "当前方言 " + dialect.Name + " 不支持 " + keyword + "。"
                + "该能力在能力表里标为不支持（DialectCapabilities."
                + (full ? "SupportsFullJoin" : "SupportsRightJoin") + "），"
                + "渲染出来的 SQL 在目标库上无法解析，故在此显式否决，不静默降级。"
                + "两条出路：① 改用 INNER / LEFT JOIN；"
                + "② 若确需全外连接，请手工改写成 LEFT JOIN 与 RIGHT JOIN 的 UNION"
                + "（自动改写需要主键信息才能写反连接谓词，渲染层拿不到，故不做）。",
                "JOIN",
                dialect.Name,
                null);
        }

        /// <summary>
        /// 校验该方言是否支持<b>横向连接</b>（APPLY / LATERAL），不支持则抛
        /// <see cref="WaahDBL.NotSupportedException"/>。
        /// <para>
        /// <b>判定规则</b>：<c>SupportsApply || SupportsLateral</c>。
        /// 两位刻画的是同一件事的两种写法 —— SQL Server / Oracle 写 <c>CROSS / OUTER APPLY</c>，
        /// PG / MySQL 写 <c>INNER / LEFT JOIN LATERAL</c>；只要有一种能写，
        /// 横向连接的语义就表达得出来，故取「或」。SQLite 两位皆 false ⇒ 否决。
        /// </para>
        /// <para>
        /// ★ <b>Oracle 归 APPLY 一侧、不是 LATERAL 一侧</b>（V89 B0 订正）：Oracle 12c+
        /// 的横向连接是 <c>CROSS APPLY</c> / <c>OUTER APPLY</c>，<b>没有 <c>LATERAL</c> 关键字</b>
        /// （那是 PG / MySQL 8.0.14+ 的写法）。此前 <c>OracleCapabilities</c> 把
        /// <c>SupportsLateral</c> 标成 true、<c>SupportsApply</c> 标成 false，
        /// 渲染器于是照抄 PG 的 <c>INNER JOIN LATERAL</c> —— 这段在 Oracle 上必然 ORA-00933。
        /// </para>
        /// <para>
        /// <b>为什么必须有这道门禁</b>：在本方法出现之前，<c>SupportsApply</c> /
        /// <c>SupportsLateral</c> 在生产代码里<b>零消费</b> —— SQLite 的否决被硬编码在
        /// <c>SqliteRenderer.RenderApply</c> 里、抛点在<b>渲染期</b>（<c>ToRendered()</c>），
        /// 而 <c>MySqlRenderer</c> 的注释却写着「SQLite → 构建期就抛」，注释与事实不符。
        /// 本门禁把判定搬到构建期，与铁律「构建期显式否决、不静默降级」对齐，
        /// 也让这两个能力位真正成为「能不能」的唯一依据。
        /// </para>
        /// <para>
        /// <b>为什么是「构建期」而不是「渲染期」</b>：APPLY 节点在
        /// <c>MultiTableQueryBuilder.WithApplyCore</c> 与
        /// <c>SqlExpressionTranslator.BuildApplySubquery</c> 里生成，二者都在调用算子的当下执行；
        /// 在此否决，错误就暴露在离调用点最近的地方，不必先把整棵 AST 搭出来再等渲染期失败。
        /// </para>
        /// </summary>
        /// <param name="dialect">当前方言（取 <c>Capabilities</c> 与 <c>Name</c>）。</param>
        /// <param name="joinType">
        /// 本次要判定的横向连接类型，只接受 <see cref="JoinType.CrossApply"/> /
        /// <see cref="JoinType.OuterApply"/>（其余类型不属本门禁职责）。
        /// </param>
        public static void EnsureApplySupported(IDialect dialect, JoinType joinType)
        {
            DialectCapabilities caps = dialect.Capabilities;
            if (caps.SupportsApply || caps.SupportsLateral)
            {
                return;
            }

            bool cross = joinType == JoinType.CrossApply;

            throw new NotSupportedException(
                "当前方言 " + dialect.Name + " 写不出横向连接："
                + "Capabilities.SupportsApply = false（无 APPLY 语法）、"
                + "Capabilities.SupportsLateral = false（无 LATERAL 关键字），两种写法都不可用，"
                + "横向连接无法等价翻译。本次要的是 " + (cross ? "CROSS" : "OUTER") + " 语义（"
                + (cross ? "CROSS APPLY / INNER JOIN LATERAL" : "OUTER APPLY / LEFT JOIN LATERAL")
                + "）。该能力在能力表里标为不支持，渲染出来的 SQL 在目标库上无法解析，"
                + "故在构建期显式否决，不静默降级。两条出路："
                + "① 改用相关子查询（EXISTS / 标量子查询）；"
                + "② 若内层不引用外层表，改用 0 元 WithSubQuery（不相关派生表，不产生横向连接）。",
                "APPLY",
                dialect.Name,
                null);
        }
    }
}
