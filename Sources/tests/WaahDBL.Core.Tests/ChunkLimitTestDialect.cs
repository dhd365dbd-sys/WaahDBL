using System;
using WaahDBL.Dialect;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>把「IN 列表上限」与「语句参数上限」拉开差距的测试方言</b>（P37）。
    /// <para>
    /// <b>为什么需要它</b>：真实五方里这两个值要么相等、要么差距不大，一条用例很难看出
    /// 「分块用的是哪一个」。这里刻意设成 <c>IN=100</c> / <c>语句=300</c> ——
    /// 用错上限时分块数会明显不同（100 行 × 3 参数：语句上限给 1 条语句，IN 上限给 4 条）。
    /// </para>
    /// <para>
    /// 它只实现 <see cref="IStatementParameterLimitDialect"/>（分块要用），
    /// 不实现 <c>IUpdateDeleteBulkDialect</c>（那是 L3 暂存表，与本组无关）。
    /// </para>
    /// </summary>
    internal sealed class ChunkLimitTestDialect : TestDialect, IStatementParameterLimitDialect
    {
        private readonly int _inListLimit;
        private readonly int _statementLimit;

        internal ChunkLimitTestDialect(int inListLimit, int statementLimit)
        {
            _inListLimit = inListLimit;
            _statementLimit = statementLimit;
        }

        /// <summary>故意的「小」IN 上限 —— 拿它分块会切得太碎。</summary>
        public override int MaxInParameterCount
        {
            get { return _inListLimit; }
        }

        /// <summary>故意的「大」语句上限 —— 正确的那一个。</summary>
        int IStatementParameterLimitDialect.MaxStatementParameterCount
        {
            get { return _statementLimit; }
        }
    }
}
