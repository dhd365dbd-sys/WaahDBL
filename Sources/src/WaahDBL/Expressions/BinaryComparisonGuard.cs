using System;
using System.Linq.Expressions;
using WaahDBL.Dialect;

namespace WaahDBL.Expressions
{
    /// <summary>
    /// <b>二进制列的比较门禁</b>（D178）：<c>byte[]</c> 参与 <c>= / &lt;&gt; / 大小比较</c> 前，
    /// 先看方言是否支持 —— 不支持就<b>构建期否决</b>，绝不发一条必炸的 SQL。
    /// <para>
    /// <b>为什么需要它</b>：真库实测（2026-11-08）Oracle 的 <c>BLOB</c> <b>不能按值比较</b> ——
    /// <c>Where(x =&gt; x.Payload == bytes)</c> 渲染成 <c>"payload" = :p0</c> 后直接
    /// <c>ORA-00932: 数据类型不一致: 应为 -, 但却获得 BLOB</c>。另外四家
    /// （<c>varbinary(max)</c> / <c>bytea</c> / <c>longblob</c> / <c>BLOB</c>）都能直接比较。
    /// </para>
    /// <para>
    /// <b>为什么否决而不是改写</b>：等价写法需要 <c>DBMS_LOB.COMPARE(a, b) = 0</c>，而它的参数
    /// 必须是 <c>BLOB</c>（小值按 <c>RAW</c> 绑定就类型不符），且 <c>&lt;&gt;</c> / <c>IN</c> /
    /// 大小比较都要另起形态 —— 这等于在方言里再造一套比较语义，与其他四家的 SQL 形态也没有对应关系。
    /// 按本库铁律「宁可构建期否决，也不静默降级」，这里直接拒绝并给出绕法。
    /// </para>
    /// <para>
    /// <b>与 <c>IS NULL</c> 无关</b>：<c>x.Payload == null</c> 会在翻译期先被改写成
    /// <c>IS NULL</c>（见 <c>VisitComparison</c> 的 null 分支），走不到本门禁 —— 空值判定照常可用。
    /// </para>
    /// </summary>
    internal static class BinaryComparisonGuard
    {
        /// <summary>门禁的异常特征标签。</summary>
        private const string Feature = "二进制比较";

        /// <summary>
        /// 比较运算的两侧若有 <c>byte[]</c>，校验方言是否支持按值比较；不支持则抛。
        /// </summary>
        /// <param name="dialect">目标方言。</param>
        /// <param name="dialectName">方言名（拼进报错文案）。</param>
        /// <param name="left">左操作数。</param>
        /// <param name="right">右操作数。</param>
        internal static void Require(IDialect dialect, string dialectName, Expression left, Expression right)
        {
            if (dialect == null || dialect.Capabilities == null || dialect.Capabilities.SupportsBinaryEquality)
            {
                return;
            }

            if (!IsBinary(left) && !IsBinary(right))
            {
                return;
            }

            throw new NotSupportedException(
                dialectName + " 的二进制列不支持按值比较（= / <> / 大小比较）。"
                + "Oracle 的 BLOB 会直接报 ORA-00932（LOB 没有可比较的值语义）。"
                + "两条出路：① 加一个哈希列（如 SHA-256 十六进制串）按它比较；"
                + "② 用原生 SQL：Sql.Raw<bool>(\"DBMS_LOB.COMPARE(\\\"payload\\\", :p) = 0\", Sql.Param(\"p\", bytes))"
                + "（参数须按 BLOB 绑定，小值会被当 RAW，需自己确认）。"
                + "判空（== null / != null）不受影响，仍走 IS NULL。",
                Feature,
                dialectName,
                null);
        }

        /// <summary>该表达式是否是 <c>byte[]</c> 形态（剥掉外层转换）。</summary>
        private static bool IsBinary(Expression expression)
        {
            if (expression == null)
            {
                return false;
            }

            Expression current = expression;
            while (current.NodeType == ExpressionType.Convert || current.NodeType == ExpressionType.ConvertChecked)
            {
                current = ((UnaryExpression)current).Operand;
            }

            return current.Type == typeof(byte[]);
        }
    }
}
