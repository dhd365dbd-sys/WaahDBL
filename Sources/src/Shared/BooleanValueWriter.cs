using System;
using WaahDBL.SqlNode;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 渲染 <see cref="BooleanValueNode"/>——「布尔列取反后当值用」的方言写法。
    /// <para>
    /// <b>为什么在 <c>src/Shared/</c></b>：它要接 <see cref="SqlWriter"/>，而 SqlWriter 只以
    /// 「源码链接」形式活在五个 provider 程序集里。与 <see cref="OrderByNullsWriter"/> 同一处境。
    /// </para>
    /// <para>
    /// <b>为什么是「共享写手」而不是能力位</b>：五家都能表达「把布尔取反」这个语义，
    /// 差别只在<b>怎么写</b>。按铁律「位管能不能、renderer 管怎么写」，不新增能力位，
    /// 由各 renderer 直接选定写法。
    /// </para>
    /// <para>
    /// 两种写法：
    /// <list type="bullet">
    /// <item><b>有布尔类型</b>（PostgreSQL / MySQL / SQLite）：<c>NOT &lt;col&gt;</c>。</item>
    /// <item><b>无布尔类型</b>（SQL Server 的 <c>bit</c> / Oracle 的 <c>NUMBER(1)</c>）：
    /// <c>CASE WHEN &lt;col&gt; = 1 THEN 0 WHEN &lt;col&gt; = 0 THEN 1 END</c>。
    /// 第二支之后<b>不带 ELSE</b> —— 隐式 ELSE 即 NULL，于是 <c>NOT NULL</c> 仍是 NULL，
    /// 与 C# <c>!bool?</c> 的语义逐行等价。
    /// 若补成 <c>ELSE 0</c>（三家 ORM 的通行做法）会把 NULL 压成 false，
    /// 与 C# 不符，是结果层面的静默错误。</item>
    /// </list>
    /// </para>
    /// </summary>
    internal static class BooleanValueWriter
    {
        /// <summary>
        /// 渲染一个布尔值节点。<b>不</b>负责外层括号，由调用方按上下文决定。
        /// </summary>
        /// <param name="sql">目标缓冲。</param>
        /// <param name="node">布尔值节点。</param>
        /// <param name="boolAsValue">
        /// true = 该方言有布尔类型，值位可直接 <c>NOT</c>；
        /// false = 只有 <c>bit</c> / <c>NUMBER(1)</c>，必须走三支 CASE。
        /// </param>
        /// <param name="render">把列引用写进 <paramref name="sql"/> 的回调。</param>
        public static void Write(
            SqlWriter sql,
            BooleanValueNode node,
            bool boolAsValue,
            Action<SqlNodeBase> render)
        {
            if (sql == null)
            {
                throw new ArgumentNullException("sql");
            }

            if (node == null)
            {
                throw new ArgumentNullException("node");
            }

            if (render == null)
            {
                throw new ArgumentNullException("render");
            }

            if (!node.Negated)
            {
                // 未取反：裸列本身就是值，各库一致。
                render(node.Operand);
                return;
            }

            if (boolAsValue)
            {
                sql.Append("NOT ");
                render(node.Operand);
                return;
            }

            sql.Append("CASE WHEN ");
            render(node.Operand);
            sql.Append(" = 1 THEN 0 WHEN ");
            render(node.Operand);
            sql.Append(" = 0 THEN 1 END");
        }
    }
}
