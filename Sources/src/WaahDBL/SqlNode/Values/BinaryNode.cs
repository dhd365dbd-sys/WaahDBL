using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// 二元运算节点。渲染器按运算符决定括号策略（AND/OR 的优先级处理在渲染期）。
    /// </summary>
    public sealed class BinaryNode : SqlNodeBase
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (Left != null)
            {
                children.Add(Left);
            }

            if (Right != null)
            {
                children.Add(Right);
            }


            return children;
        }

        /// <summary>运算符。</summary>
        public BinaryOperator Operator { get; private set; }

        /// <summary>左操作数。</summary>
        public SqlNodeBase Left { get; private set; }

        /// <summary>右操作数。</summary>
        public SqlNodeBase Right { get; private set; }

        /// <summary>
        /// 构造二元运算节点。
        /// </summary>
        /// <param name="operator">运算符。</param>
        /// <param name="left">左操作数。</param>
        /// <param name="right">右操作数</param>
        public BinaryNode(BinaryOperator @operator, SqlNodeBase left, SqlNodeBase right)
            : this(@operator, left, right, false)
        {
        }

        /// <summary>
        /// 构造二元运算节点（带「整数除法」标记）。
        /// </summary>
        /// <param name="operator">运算符。</param>
        /// <param name="left">左操作数。</param>
        /// <param name="right">右操作数。</param>
        /// <param name="integerDivision">
        /// <b>两侧都是整型</b>的除法（D186：C# 会向零截断，而 MySQL / Oracle 的 <c>/</c> 是精确除法）。
        /// 只有 <see cref="BinaryOperator.Divide"/> 可能为 <c>true</c>；其余运算符恒 <c>false</c>。
        /// 渲染器据此决定要不要补截断（见各家的 <c>RenderBinary</c> 与
        /// <c>DialectCapabilities.IntegerDivisionTruncates</c>）。
        /// <para>
        /// 为什么这个信息必须由翻译期给出：渲染器只看得到节点，看不到 C# 的静态类型 ——
        /// <c>a / b</c> 在 <c>int/int</c>（截断）与 <c>decimal/int</c>（精确）下文本完全一样。
        /// </para>
        /// </param>
        public BinaryNode(BinaryOperator @operator, SqlNodeBase left, SqlNodeBase right, bool integerDivision)
        {
            Operator = @operator;
            Left = left;
            Right = right;
            IntegerDivision = @operator == BinaryOperator.Divide && integerDivision;
        }

        /// <summary>
        /// 本次除法是否是<b>整数除法</b>（两侧都是整型，C# 语义为向零截断）。
        /// <para>
        /// 只对 <see cref="BinaryOperator.Divide"/> 可能为 <c>true</c>。
        /// 语义见 <c>DialectCapabilities.IntegerDivisionTruncates</c>：
        /// SQL Server / PostgreSQL / SQLite 的 <c>/</c> 本就截断；
        /// MySQL / Oracle 是精确除法，渲染器会补 <c>TRUNC</c> / <c>TRUNCATE</c>。
        /// </para>
        /// </summary>
        public bool IntegerDivision { get; private set; }
    }
}
