using System;
using System.Collections.Generic;
using WaahDBL.Dialect;

namespace WaahDBL
{
    /// <summary>
    /// 多表查询链的标量终态（不投影也能用的终态）。投影后走 <see cref="IProjection{T}"/>。
    /// </summary>
    public interface IMultiTerminal
    {
        /// <summary>
        /// 渲染完整产物：单行 SQL 加参数清单（不执行）。
        /// <para>
        /// ★ <b>渲染的唯一出口</b>（P31）：曾经另有 <c>ToRendered()</c> / <c>ToRenderedPretty()</c>，
        /// 它们只交付文本、丢掉参数清单，已退役；只要文本请写 <c>query.ToRendered().Sql</c>。
        /// </para>
        /// <para>
        /// 本方法把 <c>Parameters</c> 一并交出（名称、值、<c>DbType</c>/<c>Size</c>/<c>Precision</c>/<c>Scale</c>）。
        /// </para>
        /// </summary>
        /// <returns>SQL 文本与参数清单的二元组。</returns>
        RenderedSql ToRendered();

        /// <summary>
        /// 渲染<b>美化后</b>的完整产物：多行 SQL 加参数清单（不执行）。
        /// <para>
        /// <b>默认就美化</b>：未配置 <c>WaahDBLOptions.Format</c>（或未开 <c>Format.Enabled</c>）时，
        /// 自动套一份默认美化配置，不会退化成单行。
        /// </para>
        /// </summary>
        /// <returns>美化后的 SQL 文本与参数清单的二元组。</returns>
        RenderedSql ToRenderedPretty();

        /// <summary>统计行数。</summary>
        long Count();

        /// <summary>是否存在至少一行。</summary>
        bool Any();
    }
}