using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// 布尔列的<b>值形态</b>——把 <c>bit</c> / <c>boolean</c> / <c>NUMBER(1)</c> 当成
    /// 「参与投影、排序、算术的 0/1 或 true/false 值」，而不是「条件」。
    /// <para>
    /// <b>为什么需要这个节点</b>：C# 里 <c>!x.Flag</c> 是一个布尔<b>值</b>，
    /// 但 SQL 里「布尔值」的地位五方言各不相同：
    /// <list type="bullet">
    /// <item>PostgreSQL / MySQL / SQLite 有真正的布尔类型，<c>NOT col</c> 在值位合法；</item>
    /// <item>SQL Server 的 <c>bit</c> 不是布尔类型（T-SQL 报 4145），
    /// <c>SELECT NOT [flag]</c> / <c>ORDER BY NOT [flag]</c> 都是语法错；</item>
    /// <item>Oracle 的 <c>NUMBER(1)</c> 同理。</item>
    /// </list>
    /// 直译必然「某库能跑、某库报错」，因此把这个语义单独建模，由渲染器按方言选写法。
    /// </para>
    /// <para>
    /// <b>只承载「取反」</b>：未取反的布尔列仍是普通 <see cref="ColumnNode"/>
    /// （裸列在各库都是合法的值表达式，无需包装）——这样既有输出零漂移。
    /// </para>
    /// <para>
    /// <b>为什么 <see cref="Operand"/> 只允许 <see cref="ColumnNode"/></b>：
    /// 三支 CASE 的判据是「列 = 1 / 列 = 0」，只对列形态成立。
    /// 更复杂的取反（如 <c>!(x.Qty &gt; 5)</c>）继续用 <see cref="UnaryNode"/> 表达，
    /// 不在此节点上扩张 —— 那条路本来就只在 SS/Oracle 的值位不合法，
    /// 与本次修复的「布尔列」是两件事。
    /// </para>
    /// </summary>
    public sealed class BooleanValueNode : SqlNodeBase
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (Operand != null)
            {
                children.Add(Operand);
            }


            return children;
        }

        /// <summary>被取反的布尔列。</summary>
        public ColumnNode Operand { get; private set; }

        /// <summary>是否取反。</summary>
        public bool Negated { get; private set; }

        /// <summary>
        /// 构造布尔值节点。
        /// </summary>
        /// <param name="operand">布尔列引用，不可为 null。</param>
        /// <param name="negated">是否取反。</param>
        public BooleanValueNode(ColumnNode operand, bool negated)
        {
            Operand = operand;
            Negated = negated;
        }
    }
}
