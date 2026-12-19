using System.Collections.Generic;

namespace WaahDBL.SqlNode
{
    /// <summary>
    /// 窗口函数表达式节点（主计划 §4.8）：<c>fn(args) OVER (PARTITION BY … ORDER BY … [frame])</c>。
    /// <para>
    /// <b>方言无关</b>：窗口函数名（ROW_NUMBER / LAG / SUM …）在五库上完全一致，属 ANSI SQL 范畴，
    /// 不经过 <c>IFunctionDialect</c>（那个接口是给"函数名因库而异"的标量函数用的）。
    /// 因此 <see cref="WindowFunctionKind"/> 直接映射为 SQL 关键字。
    /// </para>
    /// </summary>
    public sealed class WindowNode : SqlNodeBase
    {
        internal override IEnumerable<SqlNodeBase> GetChildren()
        {
            List<SqlNodeBase> children = new List<SqlNodeBase>();

            if (Arguments != null)
            {
                for (int i = 0; i < Arguments.Count; i++)
                {
                    children.Add(Arguments[i]);
                }
            }

            if (PartitionBy != null)
            {
                for (int i = 0; i < PartitionBy.Count; i++)
                {
                    children.Add(PartitionBy[i]);
                }
            }

            if (OrderBy != null)
            {
                for (int i = 0; i < OrderBy.Count; i++)
                {
                    children.Add(OrderBy[i].Expression);
                }
            }


            return children;
        }

        /// <summary>窗口函数族。</summary>
        public WindowFunctionKind Function { get; private set; }

        /// <summary>函数实参（有序）。如 SUM(col)、LAG(col, offset, default)、NTILE(n)。</summary>
        public IList<SqlNodeBase> Arguments { get; private set; }

        /// <summary>PARTITION BY 表达式列表。空 = 无 PARTITION BY。</summary>
        public IList<SqlNodeBase> PartitionBy { get; private set; }

        /// <summary>OVER 内的 ORDER BY 列表（有序）。空 = 无 ORDER BY。</summary>
        public IList<OrderByItem> OrderBy { get; private set; }

        /// <summary>window frame 子句（ROWS BETWEEN …）。null = 无 frame。</summary>
        public WindowFrameSpec Frame { get; set; }

        /// <summary>
        /// 构造窗口函数节点。
        /// </summary>
        /// <param name="function">窗口函数族。</param>
        public WindowNode(WindowFunctionKind function)
        {
            Function = function;
            Arguments = new List<SqlNodeBase>();
            PartitionBy = new List<SqlNodeBase>();
            OrderBy = new List<OrderByItem>();
        }
    }

    /// <summary>
    /// 窗口函数族（§4.8.2 支持矩阵的 <b>16 个函数</b>）。
    /// <para>
    /// 分四类：① 编号（ROW_NUMBER/RANK/DENSE_RANK/NTILE，4 个）、② 聚合窗口（SUM/AVG/COUNT/MIN/MAX，5 个）、
    /// ③ 偏移（LAG/LEAD/FIRST_VALUE/LAST_VALUE/NTH_VALUE，5 个）、④ 分布（PERCENT_RANK/CUME_DIST，2 个）
    /// —— 合计 4+5+5+2 = 16，与枚举成员一一对应。
    /// </para>
    /// </summary>
    public enum WindowFunctionKind
    {
        /// <summary>ROW_NUMBER()。</summary>
        RowNumber,

        /// <summary>RANK()。</summary>
        Rank,

        /// <summary>DENSE_RANK()。</summary>
        DenseRank,

        /// <summary>NTILE(n)。</summary>
        Ntile,

        /// <summary>SUM(col)。</summary>
        Sum,

        /// <summary>AVG(col)。</summary>
        Average,

        /// <summary>COUNT(col) / COUNT(*)。</summary>
        Count,

        /// <summary>MIN(col)。</summary>
        Min,

        /// <summary>MAX(col)。</summary>
        Max,

        /// <summary>LAG(col, offset, default)。</summary>
        Lag,

        /// <summary>LEAD(col, offset, default)。</summary>
        Lead,

        /// <summary>FIRST_VALUE(col)。</summary>
        FirstValue,

        /// <summary>LAST_VALUE(col)。</summary>
        LastValue,

        /// <summary>NTH_VALUE(col, n)。</summary>
        NthValue,

        /// <summary>PERCENT_RANK()。</summary>
        PercentRank,

        /// <summary>CUME_DIST()。</summary>
        CumeDist
    }

    /// <summary>
    /// window frame 子句（§4.8.4）：<c>{ROWS|RANGE|GROUPS} BETWEEN … AND …</c>。
    /// <para>
    /// <b>帧类型为什么必须建模</b>：它决定了「一行到底包哪些行」——
    /// <c>ROWS</c> 按<b>物理行</b>、<c>RANGE</c> 按<b>排序值</b>（并列值整组进出）、
    /// <c>GROUPS</c> 按<b>并列组</b>。同一份数据三种算法结果不同（见各用例注释），
    /// 因此<b>绝不能</b>把 RANGE 渲染成 ROWS 之类的"等价降级"——那不是降级，是改结果。
    /// </para>
    /// </summary>
    public sealed class WindowFrameSpec
    {
        /// <summary>帧类型（ROWS / RANGE / GROUPS）。</summary>
        public WindowFrameKind Kind { get; private set; }

        /// <summary>frame 起点（含 UNBOUNDED PRECEDING / n PRECEDING / CURRENT ROW / n FOLLOWING）。</summary>
        public WindowFrameBound Start { get; private set; }

        /// <summary>frame 终点。null = 单边界形态（<c>ROWS &lt;start&gt;</c>，省略 BETWEEN…AND）。</summary>
        public WindowFrameBound End { get; private set; }

        /// <summary>
        /// 帧的<b>排除子句</b>（<c>EXCLUDE CURRENT ROW / GROUP / TIES / NO OTHERS</c>）。
        /// <para>
        /// <b>语义</b>：先按 ROWS/RANGE/GROUPS 算出帧，再从中<b>挖掉</b>若干行。
        /// <c>CURRENT ROW</c> 只挖当前行；<c>GROUP</c> 挖「当前行 + 它的所有并列行」；
        /// <c>TIES</c> 挖隔壁并列行但<b>保留当前行</b>；<c>NO OTHERS</c> 是显式声明"不排除"（等价于不写）。
        /// </para>
        /// <para>
        /// <b>为什么不建模成"另一种帧类型"</b>：它是<b>正交</b>于 ROWS/RANGE/GROUPS 的一层 ——
        /// 三种帧都能配四种排除，写进 Kind 会导致 12 种组合的枚举爆炸。
        /// </para>
        /// <para><b>方言</b>：SQL Server / MySQL 完全不支持（实测四种形态全部语法错），由构建期门禁拒绝。</para>
        /// </summary>
        public WindowFrameExclusion Exclude { get; set; }

        /// <summary>
        /// 构造 frame 子句。
        /// </summary>
        /// <param name="kind">帧类型。</param>
        /// <param name="start">起点。</param>
        /// <param name="end">终点，可为 null（单边界形态）。</param>
        public WindowFrameSpec(WindowFrameKind kind, WindowFrameBound start, WindowFrameBound end)
        {
            Kind = kind;
            Start = start;
            End = end;
        }

        /// <summary>构造 ROWS 帧（历史形态，等价于显式传 <see cref="WindowFrameKind.Rows"/>）。</summary>
        /// <param name="start">起点。</param>
        /// <param name="end">终点，可为 null。</param>
        public WindowFrameSpec(WindowFrameBound start, WindowFrameBound end)
            : this(WindowFrameKind.Rows, start, end)
        {
        }
    }

    /// <summary>
    /// window frame 的<b>类型</b>：决定「当前行的帧里包含哪些行」。
    /// <para>
    /// 三者的差异只在<b>有并列值时</b>才显形，而这正是最容易写错的地方：
    /// 数据 <c>10, 20, 20, 30</c>（按值排序）上，
    /// <c>ROWS UNBOUNDED PRECEDING … CURRENT ROW</c> 逐行得 10/30/50/80，
    /// <c>RANGE</c> 同款得 10/<b>50</b>/<b>50</b>/80（并列值整组进帧）。
    /// </para>
    /// </summary>
    public enum WindowFrameKind
    {
        /// <summary>ROWS：按物理行数偏移。五库全支持。</summary>
        Rows,

        /// <summary>RANGE：按排序值偏移（CURRENT ROW = 所有并列值）。</summary>
        Range,

        /// <summary>GROUPS：按并列组偏移。SQL Server / MySQL 不支持。</summary>
        Groups
    }

    /// <summary>
    /// 帧的<b>排除子句</b>（ANSI <c>EXCLUDE</c>）：从算好的帧里再挖掉一部分行。
    /// <para>
    /// 实测支持情况：PostgreSQL / Oracle / SQLite ✅ 四种全支持；
    /// SQL Server ❌（<c>Incorrect syntax near 'EXCLUDE'</c>）、
    /// MySQL ❌（<c>This version of MySQL doesn't yet support 'EXCLUDE'</c>）——
    /// 两家的语法里根本没有这个子句，四种形态一个都不认。
    /// </para>
    /// </summary>
    public enum WindowFrameExclusion
    {
        /// <summary>不写 EXCLUDE（默认）。</summary>
        None,

        /// <summary><c>EXCLUDE CURRENT ROW</c>：只挖掉当前行。</summary>
        CurrentRow,

        /// <summary><c>EXCLUDE GROUP</c>：挖掉当前行<b>及其所有并列行</b>（排序键值相同的整组）。</summary>
        Group,

        /// <summary><c>EXCLUDE TIES</c>：挖掉并列行，但<b>保留当前行</b>（与 GROUP 的唯一区别）。</summary>
        Ties,

        /// <summary><c>EXCLUDE NO OTHERS</c>：显式声明不排除，等价于不写（但语法上仍要求方言支持）。</summary>
        NoOthers
    }

    /// <summary>
    /// frame 的单个边界（如 <c>UNBOUNDED PRECEDING</c> / <c>2 FOLLOWING</c> / <c>CURRENT ROW</c>）。
    /// </summary>
    public sealed class WindowFrameBound
    {
        /// <summary>边界类型。</summary>
        public WindowFrameBoundKind Kind { get; private set; }

        /// <summary>偏移量（仅 Preceding/Following 有值，其余为 null）。</summary>
        public int? Offset { get; private set; }

        /// <summary>
        /// 构造边界。
        /// </summary>
        /// <param name="kind">边界类型。</param>
        /// <param name="offset">偏移量（Preceding/Following 用）。</param>
        public WindowFrameBound(WindowFrameBoundKind kind, int? offset)
        {
            Kind = kind;
            Offset = offset;
        }
    }

    /// <summary>
    /// frame 边界类型。
    /// </summary>
    public enum WindowFrameBoundKind
    {
        /// <summary>UNBOUNDED PRECEDING。</summary>
        UnboundedPreceding,

        /// <summary>UNBOUNDED FOLLOWING。</summary>
        UnboundedFollowing,

        /// <summary>CURRENT ROW。</summary>
        CurrentRow,

        /// <summary>n PRECEDING。</summary>
        Preceding,

        /// <summary>n FOLLOWING。</summary>
        Following
    }
}
