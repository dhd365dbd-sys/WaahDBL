using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// <c>col IN (v1, v2, …)</c> 节点（本地集合，主计划 §4.17.3）。
    /// <para>
    /// 与子查询 IN 不同：这里的右值是一组<b>参数</b>，不是 SELECT。
    /// </para>
    /// <para>
    /// <b>参数上限（D191 校正）</b>：本节点确实只表达「单块内的 IN」，但<b>不存在「超限才发现」</b>——
    /// 翻译期（<c>SqlExpressionTranslator.BuildIn</c>）会拿
    /// <c>ParameterCountBudget.InListLimit</c> = <c>min(IN 元素上限, 语句参数上限)</c>
    /// 直接判，超了<b>构建期抛</b>（<c>Feature = "IN"</c>），报文给出三条出路。真库实测（2026-11-09）：
    /// Oracle 1001 / SQL Server 2099 / SQLite 1000 / MySQL·PG 32768 全部在构建期被拒，
    /// 根本走不到数据库。另外「多个 IN 叠加」「宽表多行 INSERT」这类<b>整语句</b>超限由
    /// <c>WaahDBLContext.EnsureParameterCountWithinStatement</c> 在命令创建时兜一道。
    /// </para>
    /// <para>
    /// <b>本库不做自动分块</b>（V81b 的既定决策，理由不是"懒得做"）：SQL Server 的 2098 是
    /// <b>整语句绑定参数总数</b>，把 <c>IN (…)</c> 拆成 <c>IN (…) OR IN (…)</c> 一点用没有
    /// （参数个数不变）；而自动拆会让「一条 C# 语句」变成用户看不见的多段 SQL，
    /// 违背「你写什么就执行什么」。要分批的语义只有调用方知道（多批查询 / 子查询 / 临时表 JOIN）。
    /// </para>
    /// </summary>
    public sealed class InNode : SqlNodeBase
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (Operand != null)
            {
                children.Add(Operand);
            }

            if (Values != null)
            {
                for (int i = 0; i < Values.Count; i++)
                {
                    children.Add(Values[i]);
                }
            }


            return children;
        }

        /// <summary>左值（被判断的列/表达式）。</summary>
        public SqlNodeBase Operand { get; private set; }

        /// <summary>值列表（参数化，有序）。</summary>
        public IList<SqlNodeBase> Values { get; private set; }

        /// <summary>是否取反（NOT IN）。</summary>
        public bool Negated { get; private set; }

        /// <summary>
        /// 构造 IN 节点。
        /// </summary>
        /// <param name="operand">左值。</param>
        /// <param name="values">值列表。</param>
        /// <param name="negated">是否 NOT IN。</param>
        public InNode(SqlNodeBase operand, IList<SqlNodeBase> values, bool negated)
        {
            Operand = operand;
            Values = values;
            Negated = negated;
        }
    }
}
