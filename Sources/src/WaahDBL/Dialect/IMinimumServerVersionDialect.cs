using System;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 标记接口：该方言声明<b>服务端最低版本</b>，连接打开后由核心层校验一次。
    /// <para>
    /// <b>为什么需要它（D164）</b>：SQL Server 的分页统一渲染成 <c>OFFSET … FETCH</c>，
    /// 那是 <b>2012（主版本 11）</b>才有的语法。本库刻意<b>不生成</b> <c>ROW_NUMBER()</c> 回退 ——
    /// 那个写法要把整条查询再包一层派生表、并伪造一个排序列：
    /// </para>
    /// <code>
    /// SELECT * FROM (
    ///     SELECT ROW_NUMBER() OVER (ORDER BY [Id]) AS [__rownum], * FROM [t]
    /// ) AS [t] WHERE [__rownum] BETWEEN 4 AND 6
    /// </code>
    /// <para>
    /// 与「尽量不产生非人类直觉的 SQL」直接冲突。所以宁可<b>把版本要求显式化</b>：
    /// 连到过低的实例时立刻给出说人话的异常，而不是让用户拿到一条语法错的 SQL 去数据库端猜。
    /// </para>
    /// <para>
    /// <b>为什么是「连接期」而不是「渲染期」</b>：<see cref="WaahDBL.ISetQuery{T}.ToRendered"/>
    /// 不需要连接、拿不到版本。若按实际版本决定 SQL 形态，同一段代码在不同实例上会渲染出不同 SQL，
    /// 文本断言、缓存、AOP 日志全会漂 —— 那属于静默降级。
    /// </para>
    /// </summary>
    public interface IMinimumServerVersionDialect
    {
        /// <summary>
        /// 最低支持的服务端版本（含）。<c>null</c> = 本方言不限制。
        /// </summary>
        Version MinimumServerVersion { get; }

        /// <summary>
        /// 一句话说明「为什么需要这个版本」，用于拼接报错文案（如「分页需要 OFFSET … FETCH」）。
        /// </summary>
        string ServerVersionRequirement { get; }
    }
}
