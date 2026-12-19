using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// <b>向零截断</b>节点：把小数截成整数部分（<c>1.9 → 1</c>、<c>-1.9 → -1</c>）。
    /// <para>
    /// <b>存在理由（D186）</b>：C# 的 <c>(int)</c> / <c>(long)</c> 显式转换是<b>向零截断</b>，
    /// 而 SQL 的 <c>CAST(x AS int)</c> 在 PostgreSQL / Oracle 上是<b>四舍五入</b>
    /// （实测 <c>CAST(1.5 AS int)</c> = 2），MySQL 的 <c>CAST(x AS SIGNED)</c> 同样取整；
    /// SQL Server 与 SQLite 的 CAST 才是截断。翻译期曾把「数值↔数值」的 Convert <b>透明消解</b>
    /// （本意是消解 CLR 提升），于是 <c>Select(x =&gt; (int)x.Amt)</c> 渲染成裸列、
    /// 读回时再被 <c>Convert.ChangeType</c> 按银行家舍入变成 2 —— 用户的截断意图整个丢了。
    /// </para>
    /// <para>
    /// <b>为什么单独一个节点，而不是翻成 <c>FunctionNode("TRUNC")</c></b>：
    /// 五家的写法不同（SQL Server 用 <c>ROUND(x, 0, 1)</c>、MySQL 用 <c>TRUNCATE(x, 0)</c>、
    /// SQLite 用 <c>CAST(x AS INTEGER)</c>），把函数名写进翻译期等于把方言知识塞回核心包
    /// （违反 D38）。节点只表达「向零截断」这个<b>语义</b>，写法留给各渲染器。
    /// </para>
    /// <para>
    /// <b>只用于「有小数 → 截成整数」的显式转换</b>：<c>(int)intCol</c> / <c>(long)intCol</c>
    /// 这类源本来就是整数的转换仍是透明消解（SQL 里无事可做，加了只是噪音）。
    /// </para>
    /// </summary>
    public sealed class TruncateNode : SqlNodeBase
    {
        /// <summary>被截断的操作数。</summary>
        public SqlNodeBase Operand { get; private set; }

        /// <summary>
        /// 构造截断节点。
        /// </summary>
        /// <param name="operand">被截断的表达式（必须有小数部分，如 decimal / double / float）。</param>
        public TruncateNode(SqlNodeBase operand)
        {
            Operand = operand;
        }

        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            yield return Operand;
        }
    }
}
