using System;
using System.Collections.Generic;
using System.Data.Common;
using WaahDBL.Dialect;

namespace WaahDBL.Execution
{
    /// <summary>
    /// <b>流式读取的执行核心</b>（D236）：把「渲染产物 + 逐行物化委托」变成一条逐行产出的枚举。
    /// <para>
    /// <b>它解决的问题</b>：<c>ToList()</c> 必须先把整个结果集读进 <c>List&lt;T&gt;</c> 才返回，
    /// 内存与行数成正比；导出 / ETL / 报表这类「只要逐行处理、不要留存」的场景会因此爆内存。
    /// 本方法把行「流」出去：任意时刻内存里只有当前一行。
    /// </para>
    /// <para>
    /// <b>与其它 ORM 的口径一致</b>：EF Core 的 <c>AsEnumerable()</c>、Dapper 的
    /// <c>Query(buffered: false)</c>、FreeSql 的 <c>ToEnumerable()</c> 都是这个语义 ——
    /// 枚举一次执行一次，<b>第二次枚举会再查一次库</b>。
    /// </para>
    /// <para>
    /// ★ <b>渲染不在这里做</b>：调用方（各 builder 的 <c>Stream()</c>）必须<b>先</b>把 SQL 渲染出来
    /// 再传进来。原因是构建期守卫（<c>StatementCompiler</c> 那一整套）挂在渲染上 ——
    /// 若渲染也推迟到枚举时，一条非法 SQL 会拖到 <c>foreach</c> 里才抛，
    /// 那就破坏了本库「构建期否决、绝不静默降级」的铁律。
    /// 所以：<c>Stream()</c> 调用点抛**构建期**错误，枚举点只负责**执行期**错误。
    /// </para>
    /// <para>
    /// ★ <b>读器生命周期由 <c>using</c> 兜住</b>：方法体是迭代器，<c>using</c> 被编译器展开成
    /// <c>try/finally</c>，所以 <c>foreach</c> 里 <c>break</c> / <c>return</c> / 抛异常都会走到
    /// <c>Dispose</c>（读器与命令一起释放，<see cref="WaahDBLContext"/> 的读器计数也随之归零）。
    /// 这条是「提前 break 之后还能继续用同一个 Context」的唯一保障。
    /// </para>
    /// </summary>
    internal static class QueryStream
    {
        /// <summary>
        /// 执行并<b>逐行</b>产出结果。
        /// </summary>
        /// <typeparam name="T">行类型。</typeparam>
        /// <param name="context">上下文（提供连接与守卫）。</param>
        /// <param name="rendered"><b>已渲染</b>的产物（渲染必须发生在进入本方法之前，见类型注释）。</param>
        /// <param name="kind">语句类别（AOP 事件用）。</param>
        /// <param name="readRow">把读器当前行物化成 <typeparamref name="T"/> 的委托。</param>
        /// <param name="routeOverride">
        /// 路由覆盖（<c>UseMaster()</c> / <c>UseSlaver(名)</c>）。
        /// <para>
        /// ★ <b>B32 / D315：这个形参是必填的</b>（没有默认值）—— 刻意的。
        /// 本方法此前没有它，于是 8 个流式出口全部走 <c>CreateCommand</c> 的默认 <c>null</c>，
        /// 路由落到「读语句 → 副本」：<c>db.UseMaster().From&lt;T&gt;().Stream()</c> 读到副本旧数据，
        /// 而同一个查询用 <c>ToList()</c> 是对的。**只在 1 主 N 从时才可见**，
        /// 单库回归全绿必然发现不了。
        /// </para>
        /// <para>
        /// 做成必填参数而不是可选参数：漏传时编译器直接报错，不靠人记。
        /// </para>
        /// </param>
        /// <returns>逐行产出的枚举；每次枚举都会重新执行一次查询。</returns>
        internal static IEnumerable<T> Read<T>(
            WaahDBLContext context,
            RenderedSql rendered,
            SqlStatementKind kind,
            Func<DbDataReader, T> readRow,
            RouteOverride routeOverride)
        {
            if (context == null)
            {
                throw new ArgumentNullException("context");
            }

            if (rendered == null)
            {
                throw new ArgumentNullException("rendered");
            }

            if (readRow == null)
            {
                throw new ArgumentNullException("readRow");
            }

            // ① 建命令（此时计数器必须为 0 —— 守卫就在 CreateCommand 里）
            // ★ 不传 requirePrimary（P38）：本方法只拿得到「已渲染产物」，拿不到表位；
            //   路由判定统一在 CreateCommand 里按「SQL 是否引用已登记临时表」做，
            //   否则每加一条渲染出口就得记得多传一个布尔 —— 已经漏过 4 次。
            //   ★ 但 routeOverride 必须显式传（B32）：它与 requirePrimary 不是一回事 ——
            //   那是"要不要强制主库"，这是"用户明确指定的路由"。
            using (DbCommand command = context.CreateCommand(rendered, kind, routeOverride))
            // ② 登记「有一个读器开着」：此后同一 Context 上再发查询会得到明确报错，
            //    而不是让驱动抛「已有打开的数据读取器」这类看不出所以然的错。
            using (IDisposable scope = context.BeginReaderScope())
            // ③ 打开读器，逐行 yield —— 三者都靠 using 兜底释放
            using (DbDataReader reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    yield return readRow(reader);
                }
            }
        }
    }
}
