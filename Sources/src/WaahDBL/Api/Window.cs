using System;
using System.Linq.Expressions;
using WaahDBL.SqlNode;

namespace WaahDBL
{
    /// <summary>
    /// 窗口函数入口（主计划 §4.8）。挂 <c>Sql.Window</c> 命名空间（<see cref="Sql"/> 的嵌套静态类）。
    /// <para>
    /// <b>全部成员都是"表达式树标记"，不是可运行的方法</b>：只在 lambda 里被写下、
    /// 由表达式翻译器识别并转成 <see cref="WindowNode"/>，运行期一旦被真正调用会立即抛异常。
    /// </para>
    /// <para>
    /// 设计（§4.8.3 v8 定型）：每个函数一次性给出完整 OVER 子句，<b>返回类型由方法签名直接定型</b>，
    /// 无需 <c>.Value&lt;T&gt;()</c> 终端。判定总则（V19 §7）：能靠签名定出类型的，就不该有终端。
    /// </para>
    /// <para>
    /// 返回类型规则：
    /// ① 编号类（RowNumber / Rank / DenseRank / Ntile）→ <c>long</c>（SS 是 bigint、PG 是 integer，long 两边都装得下）；
    /// ② 聚合窗口类 Sum / Min / Max / FirstValue / LastValue / NthValue / Lag / Lead → 跟随列类型 <c>TCol</c>；
    /// ③ Avg → 固定 <c>decimal</c>（避免整数除法改结果）；
    /// ④ Count → 固定 <c>long</c>；
    /// ⑤ 分布类（PercentRank / CumeDist）→ 固定 <c>double</c>。
    /// </para>
    /// <para>
    /// ⚠️ 实现约束（偏离主计划示例的两处笔误，必须知悉）：
    /// ① <b>CS0854</b>：表达式树不允许"省略可选参数"的调用，故 partitionBy/orderBy/frame 不用可选参数，
    /// 改用重载；省略某个 OVER 子句时用 <c>null</c> 显式占位；
    /// ② <b>CS0411 + CS0136</b>：主计划示例 <c>partitionBy: o =&gt; o.CustomerId</c> 里的 lambda
    /// 参数 <c>o</c> 无法让静态方法推断实体类型 T（泛型参数不能靠"成员访问"反推），且与外层
    /// <c>Select(o =&gt; …)</c> 的 <c>o</c> 同名冲突（C# 禁止嵌套 lambda 同名参数）。
    /// 因此 partitionBy/orderBy/col 一律直接引用<b>外层 lambda 参数</b>（如 <c>x.CustomerId</c>），
    /// 参数类型用 <c>object</c> 承载表达式，由翻译器从表达式树还原列引用。
    /// </para>
    /// </summary>
    public static partial class Sql
    {
        /// <summary>
        /// 窗口函数库（ROW_NUMBER / RANK / SUM-OVER / LAG …，见 §4.8）。
        /// </summary>
        public static class Window
        {
            // ───────── ① 编号类（返回 long）─────────

            /// <summary><c>ROW_NUMBER() OVER (…)</c>。partitionBy/orderBy 传列引用（如 <c>x.CustomerId</c>），null = 省略。</summary>
            public static long RowNumber(object partitionBy, object orderBy)
            { throw WindowThrow(); }

            /// <summary><c>ROW_NUMBER() OVER (… [frame])</c>。</summary>
            public static long RowNumber(object partitionBy, object orderBy, SqlFrame frame)
            { throw WindowThrow(); }

            /// <summary><c>RANK() OVER (…)</c>。</summary>
            public static long Rank(object partitionBy, object orderBy)
            { throw WindowThrow(); }

            /// <summary><c>RANK() OVER (… [frame])</c>。</summary>
            public static long Rank(object partitionBy, object orderBy, SqlFrame frame)
            { throw WindowThrow(); }

            /// <summary><c>DENSE_RANK() OVER (…)</c>。</summary>
            public static long DenseRank(object partitionBy, object orderBy)
            { throw WindowThrow(); }

            /// <summary><c>DENSE_RANK() OVER (… [frame])</c>。</summary>
            public static long DenseRank(object partitionBy, object orderBy, SqlFrame frame)
            { throw WindowThrow(); }

            /// <summary><c>NTILE(n) OVER (…)</c>。</summary>
            public static long Ntile(int n, object partitionBy, object orderBy)
            { throw WindowThrow(); }

            /// <summary><c>NTILE(n) OVER (… [frame])</c>。</summary>
            public static long Ntile(int n, object partitionBy, object orderBy, SqlFrame frame)
            { throw WindowThrow(); }

            // ───────── ② 聚合窗口类 ─────────

            /// <summary><c>SUM(col) OVER ()</c>（全局，无 PARTITION/ORDER）。返回跟随列类型。</summary>
            public static TCol Sum<TCol>(TCol col)
            { throw WindowThrow(); }

            /// <summary><c>SUM(col) OVER (…)</c>。</summary>
            public static TCol Sum<TCol>(TCol col, object partitionBy, object orderBy)
            { throw WindowThrow(); }

            /// <summary><c>SUM(col) OVER (… [frame])</c>。</summary>
            public static TCol Sum<TCol>(TCol col, object partitionBy, object orderBy, SqlFrame frame)
            { throw WindowThrow(); }

            /// <summary><c>AVG(col) OVER ()</c>（全局）。返回固定 decimal。</summary>
            public static decimal Avg<TCol>(TCol col)
            { throw WindowThrow(); }

            /// <summary><c>AVG(col) OVER (…)</c>。</summary>
            public static decimal Avg<TCol>(TCol col, object partitionBy, object orderBy)
            { throw WindowThrow(); }

            /// <summary><c>AVG(col) OVER (… [frame])</c>。</summary>
            public static decimal Avg<TCol>(TCol col, object partitionBy, object orderBy, SqlFrame frame)
            { throw WindowThrow(); }

            /// <summary><c>COUNT(*) OVER (…)</c>。返回固定 long。</summary>
            public static long Count(object partitionBy, object orderBy)
            { throw WindowThrow(); }

            /// <summary><c>COUNT(*) OVER (… [frame])</c>。</summary>
            public static long Count(object partitionBy, object orderBy, SqlFrame frame)
            { throw WindowThrow(); }

            /// <summary><c>MIN(col) OVER (…)</c>。返回跟随列类型。</summary>
            public static TCol Min<TCol>(TCol col, object partitionBy, object orderBy)
            { throw WindowThrow(); }

            /// <summary><c>MIN(col) OVER (… [frame])</c>。</summary>
            public static TCol Min<TCol>(TCol col, object partitionBy, object orderBy, SqlFrame frame)
            { throw WindowThrow(); }

            /// <summary><c>MAX(col) OVER (…)</c>。返回跟随列类型。</summary>
            public static TCol Max<TCol>(TCol col, object partitionBy, object orderBy)
            { throw WindowThrow(); }

            /// <summary><c>MAX(col) OVER (… [frame])</c>。</summary>
            public static TCol Max<TCol>(TCol col, object partitionBy, object orderBy, SqlFrame frame)
            { throw WindowThrow(); }

            // ───────── ③ 偏移类 ─────────

            /// <summary><c>LAG(col, offset, default) OVER (…)</c>。返回跟随列类型。</summary>
            public static TCol Lag<TCol>(TCol col, int offset, TCol defaultValue, object partitionBy, object orderBy)
            { throw WindowThrow(); }

            /// <summary><c>LAG(col, offset, default) OVER (… [frame])</c>。</summary>
            public static TCol Lag<TCol>(TCol col, int offset, TCol defaultValue, object partitionBy, object orderBy, SqlFrame frame)
            { throw WindowThrow(); }

            /// <summary><c>LEAD(col, offset, default) OVER (…)</c>。返回跟随列类型。</summary>
            public static TCol Lead<TCol>(TCol col, int offset, TCol defaultValue, object partitionBy, object orderBy)
            { throw WindowThrow(); }

            /// <summary><c>LEAD(col, offset, default) OVER (… [frame])</c>。</summary>
            public static TCol Lead<TCol>(TCol col, int offset, TCol defaultValue, object partitionBy, object orderBy, SqlFrame frame)
            { throw WindowThrow(); }

            /// <summary><c>FIRST_VALUE(col) OVER (…)</c>。返回跟随列类型。</summary>
            public static TCol FirstValue<TCol>(TCol col, object partitionBy, object orderBy)
            { throw WindowThrow(); }

            /// <summary><c>FIRST_VALUE(col) OVER (… [frame])</c>。</summary>
            public static TCol FirstValue<TCol>(TCol col, object partitionBy, object orderBy, SqlFrame frame)
            { throw WindowThrow(); }

            /// <summary><c>LAST_VALUE(col) OVER (…)</c>。返回跟随列类型。</summary>
            public static TCol LastValue<TCol>(TCol col, object partitionBy, object orderBy)
            { throw WindowThrow(); }

            /// <summary><c>LAST_VALUE(col) OVER (… [frame])</c>。</summary>
            public static TCol LastValue<TCol>(TCol col, object partitionBy, object orderBy, SqlFrame frame)
            { throw WindowThrow(); }

            /// <summary><c>NTH_VALUE(col, n) OVER (…)</c>。返回跟随列类型。</summary>
            public static TCol NthValue<TCol>(TCol col, int n, object partitionBy, object orderBy)
            { throw WindowThrow(); }

            /// <summary><c>NTH_VALUE(col, n) OVER (… [frame])</c>。</summary>
            public static TCol NthValue<TCol>(TCol col, int n, object partitionBy, object orderBy, SqlFrame frame)
            { throw WindowThrow(); }

            // ───────── ④ 分布类（返回 double）─────────

            /// <summary><c>PERCENT_RANK() OVER (…)</c>。</summary>
            public static double PercentRank(object partitionBy, object orderBy)
            { throw WindowThrow(); }

            /// <summary><c>PERCENT_RANK() OVER (… [frame])</c>。</summary>
            public static double PercentRank(object partitionBy, object orderBy, SqlFrame frame)
            { throw WindowThrow(); }

            /// <summary><c>CUME_DIST() OVER (…)</c>。</summary>
            public static double CumeDist(object partitionBy, object orderBy)
            { throw WindowThrow(); }

            /// <summary><c>CUME_DIST() OVER (… [frame])</c>。</summary>
            public static double CumeDist(object partitionBy, object orderBy, SqlFrame frame)
            { throw WindowThrow(); }

            private static Exception WindowThrow()
            {
                return new InvalidOperationException(
                    "Sql.Window.* 只能在查询投影里使用（如 .Select(x => new { Rn = Sql.Window.RowNumber(x.Id, x.Amount.Desc()) })）。"
                    + "它是表达式树标记，不是可运行的方法——运行期被调用说明误用。");
            }
        }

        // ───────── 顶层便捷别名（对齐 §4.8.3 用法集里的 Sql.CurrentRow / Sql.Following(2)）─────────

        /// <summary>frame 边界快捷入口 <c>CURRENT ROW</c>（≡ <see cref="Sql.Frame.CurrentRow"/>）。</summary>
        public static SqlFrame CurrentRow
        {
            get { return Frame.CurrentRow; }
        }

        /// <summary>frame 边界快捷入口 <c>UNBOUNDED PRECEDING</c>（≡ <see cref="Sql.Frame.UnboundedPreceding"/>）。</summary>
        public static SqlFrame UnboundedPreceding
        {
            get { return Frame.UnboundedPreceding; }
        }

        /// <summary>frame 边界快捷入口 <c>UNBOUNDED FOLLOWING</c>（≡ <see cref="Sql.Frame.UnboundedFollowing"/>）。</summary>
        public static SqlFrame UnboundedFollowing
        {
            get { return Frame.UnboundedFollowing; }
        }

        /// <summary>frame 边界快捷入口 <c>n PRECEDING</c>（≡ <see cref="Sql.Frame.Preceding"/>）。</summary>
        public static SqlFrame Preceding(int n)
        {
            return Frame.Preceding(n);
        }

        /// <summary>frame 边界快捷入口 <c>n FOLLOWING</c>（≡ <see cref="Sql.Frame.Following"/>）。</summary>
        public static SqlFrame Following(int n)
        {
            return Frame.Following(n);
        }

        /// <summary>
        /// Window frame 构造器（§4.8.4）：<c>{ROWS|RANGE|GROUPS} BETWEEN … AND …</c>。
        /// <para>
        /// <b>三种帧类型的区别只在"有并列值时"才显形</b>，也是本组 API 唯一容易误用的地方：
        /// 数据 <c>10, 20, 20, 30</c> 按值排序时，<c>ROWS UNBOUNDED PRECEDING … CURRENT ROW</c>
        /// 逐行得 10/30/50/80，而 <c>RANGE</c> 同款得 10/<b>50</b>/<b>50</b>/80
        /// （<c>RANGE</c> 的 CURRENT ROW 指「当前值的所有并列行」）。
        /// 所以这三者<b>不可互换</b>，框架也不会做任何降级。
        /// </para>
        /// <para>
        /// <b>方言差异（构建期否决，不静默降级）</b>：
        /// <list type="table">
        /// <listheader><term>写法</term><description>不支持它的方言</description></listheader>
        /// <item><term><c>ROWS</c></term><description>无（五家全支持）</description></item>
        /// <item><term><c>RANGE</c> + UNBOUNDED/CURRENT ROW</term><description>无（五家全支持）</description></item>
        /// <item><term><c>RANGE</c> + <c>n PRECEDING/FOLLOWING</c>（偏移）</term>
        /// <description>SQL Server（"RANGE is only supported with UNBOUNDED and CURRENT ROW …"）</description></item>
        /// <item><term><c>GROUPS</c></term><description>SQL Server + MySQL</description></item>
        /// </list>
        /// </para>
        /// <para>
        /// <b>为什么默认是 ROWS</b>：<c>Sql.Frame.Preceding(1)</c> 是历史写法，等价
        /// <c>Sql.Frame.Rows.Preceding(1)</c>（不破坏既有代码）；要 RANGE / GROUPS 请走
        /// <c>Sql.Frame.Range.*</c> / <c>Sql.Frame.Groups.*</c> 显式声明 —— 帧类型不该有"猜"的成分。
        /// </para>
        /// </summary>
        public static class Frame
        {
            /// <summary><c>ROWS UNBOUNDED PRECEDING</c>（默认 ROWS 帧）。</summary>
            public static SqlFrame UnboundedPreceding
            {
                get { return new SqlFrame(WindowFrameKind.Rows, WindowFrameBoundKind.UnboundedPreceding, null); }
            }

            /// <summary><c>ROWS UNBOUNDED FOLLOWING</c>。</summary>
            public static SqlFrame UnboundedFollowing
            {
                get { return new SqlFrame(WindowFrameKind.Rows, WindowFrameBoundKind.UnboundedFollowing, null); }
            }

            /// <summary><c>ROWS CURRENT ROW</c>。</summary>
            public static SqlFrame CurrentRow
            {
                get { return new SqlFrame(WindowFrameKind.Rows, WindowFrameBoundKind.CurrentRow, null); }
            }

            /// <summary><c>ROWS n PRECEDING</c>。</summary>
            public static SqlFrame Preceding(int n)
            {
                return new SqlFrame(WindowFrameKind.Rows, WindowFrameBoundKind.Preceding, n);
            }

            /// <summary><c>ROWS n FOLLOWING</c>。</summary>
            public static SqlFrame Following(int n)
            {
                return new SqlFrame(WindowFrameKind.Rows, WindowFrameBoundKind.Following, n);
            }

            /// <summary>
            /// <b>ROWS 帧</b>（按物理行）：显式写法，与 <c>Sql.Frame.Preceding(1)</c> 等价。
            /// <para>
            /// <b>支持情况</b>（含偏移形态，五家全部支持 —— 唯一没有方言差异的帧）：
            /// SQL Server ✅ / PostgreSQL ✅ / MySQL ✅ / Oracle ✅ / SQLite ✅
            /// </para>
            /// <para>语义：<c>1 PRECEDING</c> = 上一<b>行</b>；并列值各算一行、互不影响。</para>
            /// </summary>
            public static class Rows
            {
                /// <summary><c>UNBOUNDED PRECEDING</c>。</summary>
                public static SqlFrame UnboundedPreceding
                {
                    get { return new SqlFrame(WindowFrameKind.Rows, WindowFrameBoundKind.UnboundedPreceding, null); }
                }

                /// <summary><c>UNBOUNDED FOLLOWING</c>。</summary>
                public static SqlFrame UnboundedFollowing
                {
                    get { return new SqlFrame(WindowFrameKind.Rows, WindowFrameBoundKind.UnboundedFollowing, null); }
                }

                /// <summary><c>CURRENT ROW</c>。</summary>
                public static SqlFrame CurrentRow
                {
                    get { return new SqlFrame(WindowFrameKind.Rows, WindowFrameBoundKind.CurrentRow, null); }
                }

                /// <summary><c>n PRECEDING</c>。</summary>
                public static SqlFrame Preceding(int n)
                {
                    return new SqlFrame(WindowFrameKind.Rows, WindowFrameBoundKind.Preceding, n);
                }

                /// <summary><c>n FOLLOWING</c>。</summary>
                public static SqlFrame Following(int n)
                {
                    return new SqlFrame(WindowFrameKind.Rows, WindowFrameBoundKind.Following, n);
                }
            }

            /// <summary>
            /// <b>RANGE 帧</b>（按排序值）：<c>CURRENT ROW</c> 表示「当前值的所有并列行」。
            /// <para>
            /// <b>支持情况</b>：
            /// <list type="bullet">
            /// <item><b>无偏移</b>（UNBOUNDED / CURRENT ROW）：SQL Server ✅ / PostgreSQL ✅ /
            /// MySQL ✅ / Oracle ✅ / SQLite ✅ —— 五家全支持；</item>
            /// <item><b>带偏移</b>（<c>Preceding(n)</c> / <c>Following(n)</c>）：
            /// SQL Server ❌（"RANGE is only supported with UNBOUNDED and CURRENT ROW …"）/
            /// 其余四家 ✅。</item>
            /// </list>
            /// </para>
            /// <para>
            /// <b>约束</b>：① 必须带 ORDER BY；② <b>带偏移时 ORDER BY 只能有一个键</b>；
            /// ③ 偏移是「值」的差值，所以排序键应为<b>数值或时间</b>列 ——
            /// 报表里最常见的「近 7 天累计」就是它（时间列 + <c>INTERVAL</c> 语义）。
            /// ①②在构建期校验，③由数据库判定。
            /// </para>
            /// <para>
            /// <b>偏移形态（<c>Preceding(n)</c> / <c>Following(n)</c>）在 SQL Server 上不可用</b>：
            /// 它的 RANGE 只接受 UNBOUNDED / CURRENT ROW（官方原文
            /// "RANGE is only supported with UNBOUNDED and CURRENT ROW window frame delimiters"）。
            /// 走 <c>Sql.Frame.Range.UnboundedPreceding.To(Sql.Frame.Range.CurrentRow)</c> 则五家都行。
            /// </para>
            /// </summary>
            public static class Range
            {
                /// <summary><c>UNBOUNDED PRECEDING</c>。</summary>
                public static SqlFrame UnboundedPreceding
                {
                    get { return new SqlFrame(WindowFrameKind.Range, WindowFrameBoundKind.UnboundedPreceding, null); }
                }

                /// <summary><c>UNBOUNDED FOLLOWING</c>。</summary>
                public static SqlFrame UnboundedFollowing
                {
                    get { return new SqlFrame(WindowFrameKind.Range, WindowFrameBoundKind.UnboundedFollowing, null); }
                }

                /// <summary><c>CURRENT ROW</c>（= 当前值的所有并列行）。</summary>
                public static SqlFrame CurrentRow
                {
                    get { return new SqlFrame(WindowFrameKind.Range, WindowFrameBoundKind.CurrentRow, null); }
                }

                /// <summary><c>n PRECEDING</c>（值域 <c>[当前值 − n, 当前值]</c>）。
            /// <para>支持：PostgreSQL ✅ / MySQL ✅ / Oracle ✅ / SQLite ✅ / <b>SQL Server ❌</b>（构建期抛）。
            /// 要求 ORDER BY 恰好一个数值/时间键。</para></summary>
                public static SqlFrame Preceding(int n)
                {
                    return new SqlFrame(WindowFrameKind.Range, WindowFrameBoundKind.Preceding, n);
                }

                /// <summary><c>n FOLLOWING</c>。
            /// <para>支持：PostgreSQL ✅ / MySQL ✅ / Oracle ✅ / SQLite ✅ / <b>SQL Server ❌</b>（构建期抛）。</para></summary>
                public static SqlFrame Following(int n)
                {
                    return new SqlFrame(WindowFrameKind.Range, WindowFrameBoundKind.Following, n);
                }
            }

            /// <summary>
            /// <b>GROUPS 帧</b>（按并列组）：<c>1 PRECEDING</c> 指「上一个并列组」，不是「上一行」。
            /// <para>
            /// <b>支持情况</b>：PostgreSQL ✅ / Oracle ✅ / SQLite ✅ /
            /// <b>MySQL ❌</b>（"This version of MySQL doesn't yet support 'GROUPS'"）/
            /// <b>SQL Server ❌</b>（<c>Incorrect syntax near 'GROUPS'</c>）。
            /// 两家不支持的在构建期抛 <c>NotSupportedException</c>，不降级。
            /// </para>
            /// <para>
            /// 语义：数据 <c>10, 20, 20, 30</c> 上 <c>GROUPS 1 PRECEDING … CURRENT ROW</c>
            /// 得 10/50/50/<b>70</b>；同数据的 <c>ROWS</c> 是 10/30/50/80、<c>RANGE 1 PRECEDING</c> 是 10/40/40/30。
            /// 三者结果各不相同，这正是不能互换的原因。
            /// </para>
            /// </summary>
            public static class Groups
            {
                /// <summary><c>UNBOUNDED PRECEDING</c>。</summary>
                public static SqlFrame UnboundedPreceding
                {
                    get { return new SqlFrame(WindowFrameKind.Groups, WindowFrameBoundKind.UnboundedPreceding, null); }
                }

                /// <summary><c>UNBOUNDED FOLLOWING</c>。</summary>
                public static SqlFrame UnboundedFollowing
                {
                    get { return new SqlFrame(WindowFrameKind.Groups, WindowFrameBoundKind.UnboundedFollowing, null); }
                }

                /// <summary><c>CURRENT ROW</c>（= 当前并列组）。</summary>
                public static SqlFrame CurrentRow
                {
                    get { return new SqlFrame(WindowFrameKind.Groups, WindowFrameBoundKind.CurrentRow, null); }
                }

                /// <summary><c>n PRECEDING</c>（前 n 个并列组）。
            /// <para>支持：PostgreSQL ✅ / Oracle ✅ / SQLite ✅ / <b>MySQL ❌</b> / <b>SQL Server ❌</b>（构建期抛）。</para></summary>
                public static SqlFrame Preceding(int n)
                {
                    return new SqlFrame(WindowFrameKind.Groups, WindowFrameBoundKind.Preceding, n);
                }

                /// <summary><c>n FOLLOWING</c>。
                /// <para>支持：PostgreSQL ✅ / Oracle ✅ / SQLite ✅ / <b>MySQL ❌</b> / <b>SQL Server ❌</b>（构建期抛）。</para></summary>
                public static SqlFrame Following(int n)
                {
                    return new SqlFrame(WindowFrameKind.Groups, WindowFrameBoundKind.Following, n);
                }
            }
        }
    }

    /// <summary>
    /// window frame 边界值（§4.8.4）。既是 frame 构造产物、又是 <c>.To()</c> 的调用目标，
    /// 翻译器在表达式树里识别 <c>.To()</c> 调用与 <c>Sql.Frame.*</c> 属性/方法，还原出 <see cref="WindowFrameSpec"/>。
    /// </summary>
    public sealed class SqlFrame
    {
        private readonly WindowFrameKind _kind;
        private readonly WindowFrameBoundKind _startKind;
        private readonly int? _startOffset;
        private readonly WindowFrameBoundKind? _endKind;
        private readonly int? _endOffset;
        private readonly WindowFrameExclusion _exclude;

        /// <summary>帧类型（ROWS / RANGE / GROUPS）—— 由「从哪个入口构造」决定，不再靠猜。</summary>
        internal WindowFrameKind Kind
        {
            get { return _kind; }
        }

        /// <summary>排除子句（None = 不写 EXCLUDE）。</summary>
        internal WindowFrameExclusion Exclude
        {
            get { return _exclude; }
        }

        internal WindowFrameBoundKind StartKind
        {
            get { return _startKind; }
        }

        internal int? StartOffset
        {
            get { return _startOffset; }
        }

        internal WindowFrameBoundKind? EndKind
        {
            get { return _endKind; }
        }

        internal int? EndOffset
        {
            get { return _endOffset; }
        }

        /// <summary>单边界构造（<c>{KIND} &lt;start&gt;</c>，无 BETWEEN…AND）。</summary>
        /// <param name="kind">帧类型。</param>
        /// <param name="startKind">起点边界类型。</param>
        /// <param name="startOffset">起点偏移（仅 PRECEDING / FOLLOWING）。</param>
        internal SqlFrame(WindowFrameKind kind, WindowFrameBoundKind startKind, int? startOffset)
        {
            RequireNonNegativeOffset(startOffset);

            _kind = kind;
            _startKind = startKind;
            _startOffset = startOffset;
            _endKind = null;
            _endOffset = null;
            _exclude = WindowFrameExclusion.None;
        }

        /// <summary>
        /// 帧偏移量必须 <b>≥ 0</b>（D225）。<b>五引擎实测（2026-11-10）负值全部报错</b>：
        /// SQL Server <c>Incorrect syntax near '-'</c>、PostgreSQL <c>22013 框架的偏移量不能为负数</c>、
        /// MySQL 语法错、Oracle <c>ORA-01428 参数 '-1' 超出范围</c>、
        /// SQLite <c>frame starting offset must be a non-negative integer</c>。
        /// <para>
        /// 这不是「本框架还没实现」，而是 <b>SQL 语法本身不允许</b> —— 所以放在构建期，
        /// 而不是等数据库在运行期爆。⚠️ <b><c>0</c> 必须放行</b>：<c>0 PRECEDING</c> 五家都合法
        /// （等价 <c>CURRENT ROW</c>），拦掉它会误伤正当写法。
        /// </para>
        /// </summary>
        /// <param name="offset">帧边界偏移量，可为 null（UNBOUNDED / CURRENT ROW 没有偏移）。</param>
        private static void RequireNonNegativeOffset(int? offset)
        {
            if (!offset.HasValue || offset.Value >= 0)
            {
                return;
            }

            throw new ArgumentOutOfRangeException(
                "n",
                offset.Value,
                "窗口帧的偏移量不能为负数。"
                + "这不是「本框架还没实现」—— 五家数据库**全部**在运行期报错（实测 2026-11-10）："
                + "SQL Server `Incorrect syntax near '-'`、PostgreSQL `22013 框架的偏移量不能为负数`、"
                + "MySQL 语法错、Oracle `ORA-01428 参数超出范围`、SQLite `frame offset must be a non-negative integer`。"
                + "`0 PRECEDING` / `0 FOLLOWING` 是合法的（等价 CURRENT ROW），本库放行。"
                + "要「当前行」直接用 Sql.Frame.CurrentRow 更清楚。");
        }

        private SqlFrame(WindowFrameKind kind, WindowFrameBoundKind startKind, int? startOffset,
            WindowFrameBoundKind? endKind, int? endOffset, WindowFrameExclusion exclude)
        {
            RequireNonNegativeOffset(startOffset);
            RequireNonNegativeOffset(endOffset);

            _kind = kind;
            _startKind = startKind;
            _startOffset = startOffset;
            _endKind = endKind;
            _endOffset = endOffset;
            _exclude = exclude;
        }

        /// <summary>换成另一个排除子句（不改自身）。</summary>
        private SqlFrame WithExclusion(WindowFrameExclusion exclude)
        {
            return new SqlFrame(_kind, _startKind, _startOffset, _endKind, _endOffset, exclude);
        }

        /// <summary>
        /// <c>EXCLUDE CURRENT ROW</c>：把当前行从帧里挖掉（"不含自己"的移动聚合）。
        /// <para>支持：PostgreSQL ✅ / Oracle ✅ / SQLite ✅ / <b>SQL Server ❌ / MySQL ❌</b>（构建期抛）。</para>
        /// </summary>
        public SqlFrame ExcludeCurrentRow()
        {
            return WithExclusion(WindowFrameExclusion.CurrentRow);
        }

        /// <summary>
        /// <c>EXCLUDE GROUP</c>：把<b>当前行及其所有并列行</b>一起挖掉。
        /// <para>支持：PostgreSQL ✅ / Oracle ✅ / SQLite ✅ / <b>SQL Server ❌ / MySQL ❌</b>。</para>
        /// <para>与 TIES 的区别：GROUP 连当前行也不要，TIES 保留当前行 —— 在同值成组时结果不同。</para>
        /// </summary>
        public SqlFrame ExcludeGroup()
        {
            return WithExclusion(WindowFrameExclusion.Group);
        }

        /// <summary>
        /// <c>EXCLUDE TIES</c>：挖掉并列行但<b>保留当前行</b>。
        /// <para>支持：PostgreSQL ✅ / Oracle ✅ / SQLite ✅ / <b>SQL Server ❌ / MySQL ❌</b>。</para>
        /// </summary>
        public SqlFrame ExcludeTies()
        {
            return WithExclusion(WindowFrameExclusion.Ties);
        }

        /// <summary>
        /// <c>EXCLUDE NO OTHERS</c>：显式写明"不排除"，语义等价于不写。
        /// <para>
        /// 支持：PostgreSQL ✅ / Oracle ✅ / SQLite ✅ / <b>SQL Server ❌ / MySQL ❌</b> ——
        /// 注意它虽然<b>语义上是空操作</b>，但<b>语法仍是方言专有</b>，所以照样受能力位约束
        /// （想跨库就别写它）。
        /// </para>
        /// </summary>
        public SqlFrame ExcludeNoOthers()
        {
            return WithExclusion(WindowFrameExclusion.NoOthers);
        }

        /// <summary>
        /// 组合成完整 frame：<c>start.To(end)</c> → <c>{KIND} BETWEEN start AND end</c>。
        /// <para>
        /// <b>帧类型取起点那一侧</b>（<c>Sql.Frame.Range.Preceding(1).To(Sql.Frame.CurrentRow)</c>
        /// 得到 RANGE 帧）。终点只贡献"边界"，不带类型 —— 否则
        /// <c>.To(Sql.Frame.Range.CurrentRow)</c> 与 <c>.To(Sql.Frame.CurrentRow)</c> 会得到两种结果，
        /// 那才是真的容易写错。
        /// </para>
        /// <para>
        /// ⚠️ <b>这里只是"语义镜像"，不是权威</b>：<c>SqlFrame</c> 是表达式树标记，查询里的
        /// <c>.To(…)</c> 在翻译期<b>根本不会执行</b>（lambda 不会被调用）。真正决定帧类型的是
        /// <c>SqlExpressionTranslator.TryParseFrame</c> —— 它同样只看起点那一侧。
        /// 两处保持一致是为了避免"读代码的人和翻译器的理解不同"。
        /// </para>
        /// </summary>
        public SqlFrame To(SqlFrame end)
        {
            // ★ B11：exclude 是**整帧**的属性，两端都可能挂。
            //   起点没写就取终点的（单侧写法）；两侧都写且不同时由翻译器构建期报错 ——
            //   这里挑起点只是为了给「读代码的人」一个确定的镜像，不承担冲突裁决
            //   （本方法在查询里根本不会被执行，见上面的「语义镜像」说明）。
            WindowFrameExclusion exclusion =
                _exclude != WindowFrameExclusion.None ? _exclude : end._exclude;

            return new SqlFrame(_kind, _startKind, _startOffset, end._startKind, end._startOffset, exclusion);
        }
    }
}
