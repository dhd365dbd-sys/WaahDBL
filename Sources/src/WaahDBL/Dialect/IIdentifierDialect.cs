namespace WaahDBL.Dialect
{
    /// <summary>
    /// 标识符长度上限的方言钩子（D49 拆分的独立小接口，P29）。
    /// <para>
    /// <b>为什么需要它</b>：整体实体投影（P28/P29）会<b>自动生成</b>列别名
    /// （<c>表别名_CLR属性名</c>，多层嵌套时再叠成员路径）。这个长度我们无法预知 ——
    /// 表别名和属性名都来自用户代码。而各库对标识符长度是**硬约束**：
    /// </para>
    /// <list type="bullet">
    /// <item>Oracle 30（12.2 之前；超长直接 <c>ORA-00972</c>）；</item>
    /// <item>PostgreSQL 63（超长<b>静默截断</b> —— 比报错更阴，别名与预期不符）；</item>
    /// <item>MySQL 64（超长报错）；SQL Server 128（超长报错）；</item>
    /// <item>SQLite 无长度限制 ⇒ <b>不实现本接口</b>（不实现 = 不限制，见 <see cref="MaxIdentifierLength"/>）。</item>
    /// </list>
    /// <para>
    /// <b>不实现本接口 = 不限制</b>（沿用「转型取用」惯例：<c>dialect as IIdentifierDialect</c>
    /// 为 <c>null</c> 即按 <c>0</c> 处理），因此这是一个<b>向后兼容</b>的增量，
    /// 第三方 provider 不实现它也能编译通过。
    /// </para>
    /// <para>
    /// 消费点只有一个：<c>SqlExpressionTranslator</c> 在生成列别名时判断是否超出上限；
    /// 超出则改用 <c>C01/C02/C03…</c> 形式的短名（见 <c>MyOrmDocs/02-Proposals/
    /// MyOrm-V34-Whole-Entity-Projection-MultiLevel.md</c>）。
    /// </para>
    /// <para>
    /// ★ <b>P30：用户显式写的成员名也一并纳入兜底</b>（原先只兜自动拼名）—— 超长别名
    /// 在 Oracle 是硬报错、在 PostgreSQL 是<b>静默截断</b>，用户自己无法规避；改写后的名字
    /// 会在投影绑定表里同步登记，物化按<b>列序号</b>读取，故改名不影响回填。
    /// </para>
    /// </summary>
    public interface IIdentifierDialect
    {
        /// <summary>
        /// 单个标识符（表名 / 列名 / <b>列别名</b>）允许的最大字符数；<b>0 = 该方言不限制</b>。
        /// </summary>
        int MaxIdentifierLength { get; }
    }
}
