using System;
using System.Data.Common;
using System.Xml;
using Microsoft.Data.SqlClient;
using WaahDBL.Dialect;

namespace WaahDBL.Providers.SqlServer
{
    /// <summary>
    /// SQL Server 的<b>XML 读器</b>实现（<see cref="IXmlCommandDialect"/>）。
    /// <para>
    /// 全五方言里只有 SQL Server 有 <c>ExecuteXmlReader</c>：它是 <see cref="SqlCommand"/> 的
    /// 专有成员，配合 <c>FOR XML AUTO/PATH/RAW</c> 直接把结果生成 XML 流
    /// （不需要先取回字符串再解析，也不受 <c>nvarchar(max)</c> 长度限制）。
    /// 其余四家的命令类型上根本没有这个方法，因此它们<b>不实现本接口</b>。
    /// </para>
    /// <para>
    /// 分在本文件而不是塞进 <c>SqlServerDialect.cs</c>：那边是"标志表 + 模板"（D38 数据驱动），
    /// 这里是唯一一处真正调用驱动专有 API 的地方 —— 放一起会让人误以为渲染层也碰驱动。
    /// </para>
    /// </summary>
    public sealed partial class SqlServerDialect : IXmlCommandDialect
    {
        /// <summary>
        /// 执行命令并返回 XML 读器。
        /// </summary>
        /// <param name="command">命令（必须是 <see cref="SqlCommand"/>，即由本 provider 建出来的）。</param>
        /// <returns>XML 读器（调用方释放；释放前命令不能释放）。</returns>
        /// <exception cref="InvalidOperationException">命令不是 SqlCommand（连接与方言不匹配）。</exception>
        XmlReader IXmlCommandDialect.ExecuteXmlReader(DbCommand command)
        {
            SqlCommand sqlCommand = command as SqlCommand;
            if (sqlCommand == null)
            {
                // 走到这里说明「方言是 SqlServer，但连接不是 SqlConnection」——
                // 典型原因是 WaahDBLOptions 里方言设成了 SQL Server，连接工厂却返回了别的驱动。
                // 与其强转会抛一个看不懂的 InvalidCastException，不如把诊断讲清楚。
                throw new InvalidOperationException(
                    "ExecuteXmlReader 需要一个 SqlCommand，但当前命令是 "
                    + (command == null ? "null" : command.GetType().FullName) + "。"
                    + "这通常意味着 WaahDBLOptions 的方言（SqlServer）与 ConnectionFactory 返回的连接不匹配。",
                    null);
            }

            return sqlCommand.ExecuteXmlReader();
        }
    }
}
