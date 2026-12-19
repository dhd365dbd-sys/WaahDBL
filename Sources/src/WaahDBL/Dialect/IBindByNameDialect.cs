using System.Data.Common;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// <b>该方言在绑参时要求「按名字绑定」</b>（D189）。
    /// <para>
    /// <b>为什么需要这个钩子</b>：Oracle 的 <c>OracleCommand</c> 默认 <c>BindByName = false</c>，
    /// 即<b>按位置</b>绑定 —— 同一个占位符在 SQL 里出现几次，就要给几个参数。
    /// 而本库的渲染层有一类<b>故意复用同一占位符</b>的产物：
    /// </para>
    /// <list type="bullet">
    /// <item>取模 <c>a % b</c> → <c>a - b * TRUNC(a / b)</c>（D119）</item>
    /// <item>按位或 <c>a | b</c> → <c>a + b - BITAND(a, b)</c>（D189）</item>
    /// </list>
    /// <para>
    /// 这两类展开式里参数会出现两次。位置绑定下第二个位置没有值可给，驱动直接
    /// <c>ORA-01008: 并非所有变量都已绑定</c> —— 真库实测（2026-11-09，
    /// <c>Select(x =&gt; x.Flags | 3)</c>）就是这么炸的。
    /// </para>
    /// <para>
    /// 由方言自己把 <c>DbCommand</c> 转成它的强类型命令并打开按名绑定：
    /// 核心层不认识 <c>OracleCommand</c>（D37：核心包 0 驱动依赖），所以只能走这种「方言实现 + 核心调用」的形态。
    /// </para>
    /// </summary>
    public interface IBindByNameDialect
    {
        /// <summary>
        /// 按需把命令配置成「按参数名绑定」。
        /// </summary>
        /// <param name="command">刚创建、尚未执行命令。</param>
        void ConfigureParameterBinding(DbCommand command);
    }
}
