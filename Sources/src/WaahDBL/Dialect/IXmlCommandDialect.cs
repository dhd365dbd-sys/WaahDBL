using System.Data.Common;
using System.Xml;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// <b>把命令结果读成 XML 流</b>（可选接口）：目前只有 SQL Server 能做到。
    /// <para>
    /// <c>ExecuteXmlReader</c> 是 <c>SqlCommand</c> 的<b>专有成员</b>（配合 <c>FOR XML</c> 子句），
    /// 其它四家的命令类型上根本没有这个方法 —— 这不是"本框架还没实现"，
    /// 而是"没有等价物"。因此本能力做成<b>可选接口</b>：只有
    /// <c>SqlServerDialect</c> 实现它，其余方言不实现，核心层的
    /// <c>Ado.ExecuteXmlReader</c> 靠接口存在与否判定支持情况。
    /// </para>
    /// <para>
    /// <b>为什么不再往 <c>DialectCapabilities</c> 里加一个能力位</b>：
    /// 一个"只有能做的方言才实现"的接口，本身就是最精确的能力声明；
    /// 再加位会出现两个真相源（位为 true 但接口没实现 / 反之），
    /// 而真正需要的那个<b>方法</b>只能在接口上。这与
    /// <see cref="ITempTableOrphanCleanupDialect"/>、<c>IUpdateDeleteBulkDialect</c> 的口径一致。
    /// </para>
    /// <para>
    /// <b>实现约束</b>：返回的 <see cref="XmlReader"/> 与传进来的命令<b>同生命周期</b> ——
    /// 读器关闭前命令不能被释放，否则驱动会抛「reader 已关闭」之类的错。
    /// 调用方（<c>Ado</c>）负责不释放命令。
    /// </para>
    /// </summary>
    public interface IXmlCommandDialect
    {
        /// <summary>
        /// 执行命令并以 XML 流的形式读取结果。
        /// </summary>
        /// <param name="command">已构建好的命令（已挂事务、已绑参数）；<b>不要</b>在本方法内释放它。</param>
        /// <returns>XML 读器（调用方释放）。</returns>
        XmlReader ExecuteXmlReader(DbCommand command);
    }
}
