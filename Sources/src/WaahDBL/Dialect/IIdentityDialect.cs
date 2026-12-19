namespace WaahDBL.Dialect
{
    /// <summary>
    /// <b>自增主键回读</b>钩子：给出「取本会话最近一次插入生成的自增值」的标量 SQL。
    /// <para>
    /// <b>为什么必须是方言的事</b>：五家的机制完全不同，没有任何可移植写法。
    /// </para>
    /// <list type="table">
    /// <listheader><term>方言</term><description>写法 / 语义</description></listheader>
    /// <item><term>SQL Server</term><description><c>SCOPE_IDENTITY()</c>：<b>当前作用域</b>最后一次插入，不受触发器内插入干扰</description></item>
    /// <item><term>MySQL</term><description><c>LAST_INSERT_ID()</c>：<b>连接级</b>，且只记第一个成功生成的值</description></item>
    /// <item><term>PostgreSQL</term><description><c>lastval()</c>：本会话最后取过的序列值 —— 只在插入用序列（serial / identity）时成立</description></item>
    /// <item><term>SQLite</term><description><c>last_insert_rowid()</c>：连接级，行被删除后<span>不会</span>回退</description></item>
    /// <item><term>Oracle</term><description><b>没有</b>「会话级最后自增值」这回事（12c 前靠序列 + <c>CURRVAL</c>，而 <c>CURRVAL</c> 必须<b>先知道序列名</b>）⇒ 不实现本接口</description></item>
    /// </list>
    /// <para>
    /// <b>不实现 = 不支持</b>（沿用「转型取用」惯例）：Oracle 走
    /// <c>INSERT … RETURNING id INTO :id</c>，或用 <see cref="ParameterSpec"/> 声明一个
    /// <c>Output</c> 参数接收（见 <c>Ado.ExecuteNonQuery</c>）。
    /// </para>
    /// </summary>
    public interface IIdentityDialect
    {
        /// <summary>
        /// 取最近一次自增值的标量 SQL；null / 空 = 本方言无此能力。
        /// <para>返回的 SQL 必须能独立执行（不得依赖前一条语句的参数）。</para>
        /// </summary>
        string LastInsertIdSql { get; }
    }
}
