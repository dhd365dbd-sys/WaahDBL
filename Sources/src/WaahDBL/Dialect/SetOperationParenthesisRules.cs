using WaahDBL.SqlNode;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 集合运算操作数的<b>括号判据</b>（V44）：给定「子算子 / 父算子 / 哪一侧」与方言分组模型，
    /// 判断该操作数是否必须加括号。
    /// <para>
    /// ★ <b>唯一权威</b>：5 家 provider 渲染器与 Core 替身渲染器<b>共用本方法</b>（6 份同构），
    /// 构建期守卫 <see cref="WaahDBL.Expressions.SetOperationParenthesisGuard"/> 也调它 ——
    /// 「渲染期怎么补」与「构建期拦什么」必须出自同一句判据，否则会出现
    /// "拦住了却渲染得出来"或"放行了却渲染出坏 SQL"。
    /// </para>
    /// <para>
    /// <b>为什么是三个元素而不是一个</b>：SQL 的集合运算分组由<b>优先级 + 结合性 + 位置</b>共同决定，
    /// 只看「子父是不是同算子」的旧判据（V44 之前）在左倾链上过保守、在右嵌套上又会算错
    /// （<c>a − (b − c)</c> 曾被平铺成 <c>a − b − c</c>，语义已变）。
    /// </para>
    /// </summary>
    public static class SetOperationParenthesisRules
    {
        /// <summary>
        /// 取某方言的分组模型；未实现 <see cref="ISetOperationGroupingDialect"/> 时按
        /// <see cref="SetOperationGroupingModel.IntersectTighter"/>（SQL 标准形态）处理。
        /// </summary>
        /// <param name="dialect">目标方言。</param>
        /// <returns>分组模型。</returns>
        public static SetOperationGroupingModel ResolveModel(IDialect dialect)
        {
            ISetOperationGroupingDialect declared = dialect as ISetOperationGroupingDialect;
            if (declared == null)
            {
                return SetOperationGroupingModel.IntersectTighter;
            }

            return declared.SetOperationGrouping;
        }

        /// <summary>
        /// 判断一个嵌套的集合运算操作数是否<b>必须</b>加括号。
        /// </summary>
        /// <param name="child">操作数自身的算子。</param>
        /// <param name="parent">父节点的算子。</param>
        /// <param name="isLeft">操作数是否位于父节点的左侧。</param>
        /// <param name="model">目标方言的分组模型。</param>
        /// <returns>true = 必须加括号。</returns>
        public static bool NeedParentheses(
            SetOperation child,
            SetOperation parent,
            bool isLeft,
            SetOperationGroupingModel model)
        {
            // ① 同族且可结合 ⇒ 两侧都能无损平铺。
            //   ★ EXCEPT 排除在外：差集不满足结合律，(a−b)−c ≠ a−(b−c)，右侧必须留括号。
            //   ★ UNION 与 UNION ALL 视为不同族：二者去重语义不同，混用时的分组会改变结果。
            if (child == parent && child != SetOperation.Except)
            {
                return false;
            }

            if (model == SetOperationGroupingModel.IntersectTighter)
            {
                int childPrecedence = Precedence(child);
                int parentPrecedence = Precedence(parent);
                if (childPrecedence != parentPrecedence)
                {
                    // 子比父紧 ⇒ 无论在哪一侧都会先结合，与树形一致；子比父松 ⇒ 必须显式括号。
                    return childPrecedence < parentPrecedence;
                }

                // 同级：一律从左到右 ⇒ 左侧平铺，右侧必须括号。
                return !isLeft;
            }

            if (model == SetOperationGroupingModel.FlatIntersectConservative)
            {
                // Oracle：同级、左到右，但官方预告将来 INTERSECT 会变得更紧。
                // 凡涉及 INTERSECT 的嵌套一律显式括号 ⇒ 今天与将来两种语义下都正确。
                if (child == SetOperation.Intersect || parent == SetOperation.Intersect)
                {
                    return true;
                }

                return !isLeft;
            }

            // FlatNoParentheses（SQLite）：全部同级、左到右。
            // 左侧恒可平铺（左结合把它固定在最左）；右侧平铺只有当二者同族可结合时才安全
            // （已在 ① 处理），此处剩下的都"必须括号"—— 而本方言没有括号档，
            // 故由构建期守卫拦下。
            return !isLeft;
        }

        /// <summary>
        /// 集合算子的优先级权重 —— 仅 <see cref="SetOperationGroupingModel.IntersectTighter"/>
        /// 档下有意义（该档唯一存在两级优先级）。
        /// </summary>
        private static int Precedence(SetOperation operation)
        {
            return operation == SetOperation.Intersect ? 2 : 1;
        }
    }
}
