using WaahDBL.SqlNode;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 语句渲染器：吃一棵 <see cref="SqlNodeBase"/> 树，吐 SQL 文本 + 参数清单。
    /// <para>
    /// <b>这是「SQL 生成归 provider」的接线口。</b>
    /// Core 只负责在需要时调用它，不关心里面怎么拼、按什么词序拼；
    /// 各 provider 可以给出自己的实现，挂在自己的方言类型上（实现本接口即可），
    /// 由 <see cref="WaahDBL.WaahDBLContext"/> 在构造时取用。
    /// </para>
    /// <para>
    /// <b>未提供渲染器的方言</b>会在 <see cref="WaahDBL.WaahDBLContext"/> 构造时直接抛错 ——
    /// Core 里没有、也不会有"通用渲染器"可以兜底。
    /// </para>
    /// <para>
    /// 实现<b>不要求线程安全</b>：一次渲染对应一个实例（或实例内自管状态重置），
    /// 与 builder「per-call 可变」的纪律一致。
    /// </para>
    /// </summary>
    public interface IQueryRenderer
    {
        /// <summary>
        /// 渲染一棵 SqlNode 树。可重复调用，实现须自行重置内部状态。
        /// </summary>
        /// <param name="node">语句节点。</param>
        /// <param name="format">美化配置，可为 <c>null</c>（= 单行输出）。</param>
        /// <returns>SQL 文本 + 参数清单。</returns>
        RenderedSql Render(SqlNodeBase node, SqlFormatOptions format);

        /// <summary>
        /// 渲染期选项（<b>由 Core 在建好渲染器后注入</b>；实现须容忍 <c>null</c> = 全默认、一律从严）。
        /// <para>
        /// <b>为什么放在渲染器上</b>：有些能力位为假时要不要「抛」取决于用户开关 —— 例如
        /// <see cref="WaahDBL.WaahDBLOptions.AllowStringAggOrderByDowngrade"/>（SQLite 上
        /// <c>Sql.StringAgg</c> 的排序段是丢弃还是否决）。这类判定发生在<b>渲染期</b>
        /// （ORDER BY 段本来就是渲染时拼的，能力位也是渲染期概念），而此时只有渲染器同时握着
        /// 方言与节点，故选项由 Core 直接注入渲染器，不绕道 builder / 翻译器。
        /// </para>
        /// <para>
        /// ⚠️ 只承载「<b>影响 SQL 生成形态</b>」的开关；连接串、超时等<b>执行期</b>配置与渲染器无关。
        /// </para>
        /// <para>
        /// 渲染器实例由 <see cref="IQueryRendererProvider.CreateRenderer"/> 产出时不带选项，
        /// 由 <see cref="WaahDBL.WaahDBLContext"/> 负责赋值。
        /// </para>
        /// </summary>
        WaahDBLOptions Options { get; set; }
    }
}
