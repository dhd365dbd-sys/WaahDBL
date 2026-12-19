using System;
using WaahDBL.Dialect;

namespace WaahDBL.Execution
{
    /// <summary>
    /// <b>参数个数预算</b> —— 两个<b>不同</b>的约束，混用就是错判（V81c）。
    /// <list type="table">
    /// <listheader><term>约束</term><description>是什么 / 谁受它管</description></listheader>
    /// <item><term><c>IN</c> 列表元素上限</term><description>单个 <c>IN (…)</c> 里能写多少个值。
    /// Oracle 的 1000（<c>ORA-01795</c>）是<b>表达式个数</b>限制，与参数个数无关 ——
    /// 所以内联字面量救不了它。</description></item>
    /// <item><term>语句绑定参数上限</term><description>整条语句一共能带多少个参数。
    /// SQL Server 2100（<c>too many parameters</c>）、Oracle / MySQL / PostgreSQL ≈ 65535、
    /// SQLite 32766。它管的是「整条语句」，不是单个列表。</description></item>
    /// </list>
    /// <para>
    /// 两者的关系：**一个 IN 列表最多只能是 min(两者)** —— 列表元素再多，语句也装不下；
    /// 而语句总数超限还会被「多个 IN 叠加」「宽表多行 INSERT」撑爆，那不是单个列表能判的，
    /// 只能在语句拼装完之后（执行前）整体判。
    /// </para>
    /// <para>
    /// <b>为什么这不是「找借口加限制」</b>：这些数字都是数据库的硬事实，超了必然报错 ——
    /// 区别只在「构建期一条能看懂的话」还是「执行时驱动吐一句 <c>too many parameters</c>」。
    /// </para>
    /// </summary>
    internal static class ParameterCountBudget
    {
        /// <summary>
        /// 单条语句可承载的绑定参数总数；<b>0 = 不限制</b>（方言未声明，沿用「转型取用」惯例）。
        /// </summary>
        internal static int StatementLimit(IDialect dialect)
        {
            IStatementParameterLimitDialect limit = dialect as IStatementParameterLimitDialect;
            return limit == null ? 0 : limit.MaxStatementParameterCount;
        }

        /// <summary>
        /// 单个 <c>IN</c> 列表的元素上限 = <c>min(方言声明的 IN 上限, 语句参数上限)</c>；
        /// <b>0 = 不限制</b>。
        /// <para>
        /// 取 min 的理由：方言声明的 IN 上限可能<b>宽于</b>语句能装的参数数（例如政策值 32767
        /// 配协议上限 65535 时没问题，但若将来某家声明 30000 而语句上限只有 20000，
        /// 按 30000 放行就会在执行时炸）。今天五家里只有 SQL Server 真正触发 min
        /// （声明 2100、语句上限 2098 ⇒ 实际 2098；Oracle 1000/65535、SQLite 32766/32766、
        /// MySQL·PG 32767/65535 都是「取小值不变」），
        /// 但「恰好相等」不是可以依赖的性质 —— 所以照 min 写，并用用例把它钉住。
        /// </para>
        /// </summary>
        internal static int InListLimit(IDialect dialect)
        {
            int inList = dialect.MaxInParameterCount;
            int statement = StatementLimit(dialect);

            if (inList <= 0)
            {
                return statement;
            }

            if (statement <= 0)
            {
                return inList;
            }

            return Math.Min(inList, statement);
        }

        /// <summary>
        /// 该方言的 <c>IN</c> 上限是「<b>单个列表里的表达式个数</b>」吗（D192）？
        /// <para>
        /// <c>true</c> ⇒ 超限可以靠**拆段**解决（<c>IN (…) OR IN (…)</c>，参数总数不变），
        /// 翻译期会替用户拆；<c>false</c> ⇒ 上限是整语句参数总数，拆了无效，只能构建期否决。
        /// </para>
        /// <para>真库实测的判据见 <see cref="DialectCapabilities.InListLimitIsPerList"/>。</para>
        /// </summary>
        internal static bool InListLimitIsPerList(IDialect dialect)
        {
            return dialect != null
                && dialect.Capabilities != null
                && dialect.Capabilities.InListLimitIsPerList;
        }

        /// <summary>
        /// <b>单条语句能装下的 <c>IN</c> 元素总数</b>（不是「一个列表能写几个」）。
        /// <list type="bullet">
        /// <item>per-list 方言（Oracle）：拆段后每个列表 ≤1000，但参数总数仍受语句上限约束 ⇒ <b>65535</b>。</item>
        /// <item>其余方言：上限本来就是参数总数 ⇒ 等于 <see cref="InListLimit"/>。</item>
        /// </list>
        /// <b>0 = 不限制</b>。
        /// </summary>
        internal static int InListCapacity(IDialect dialect)
        {
            return InListLimitIsPerList(dialect) ? StatementLimit(dialect) : InListLimit(dialect);
        }
    }
}
