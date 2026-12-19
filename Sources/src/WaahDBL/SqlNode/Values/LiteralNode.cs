using System.Data;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// SQL 字面量节点。**只用于语法位置**（如 LIMIT/TOP 后的行数、方言关键字参数），
    /// 不进 WHERE/SET 等值位置——值位置一律参数化走 <see cref="ParamNode"/>。
    /// </summary>
    public sealed class LiteralNode : SqlNodeBase
    {
        /// <summary>字面量值。渲染器只支持数字与布尔，其余类型构建期抛。</summary>
        public object Value { get; private set; }

        /// <summary>
        /// 构造字面量节点。
        /// </summary>
        /// <param name="value">字面量值（数字或布尔）。</param>
        public LiteralNode(object value)
        {
            Value = value;
        }
    }
}
