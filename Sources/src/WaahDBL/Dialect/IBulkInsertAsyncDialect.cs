using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using WaahDBL.Metadata;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// <b>原生批量通道的异步能力</b>（可选接口，G4）。
    /// <para>
    /// <see cref="IBulkInsertDialect"/> 只有同步的 <c>BulkInsert</c>，而 <c>ExecuteBulkAsync</c>
    /// 曾经是 <c>Task.FromResult(ExecuteBulk(...))</c> —— <b>名义异步、实为同步</b>，
    /// 调用方 <c>await</c> 时线程照旧被占满，误导了所有按异步 API 做并发设计的代码。
    /// </para>
    /// <para>
    /// <b>为什么不把异步塞进 <see cref="IBulkInsertDialect"/></b>：各驱动原生异步能力差别很大 ——
    /// SQL Server 的 <c>SqlBulkCopy.WriteToServerAsync</c> 是真异步；PostgreSQL 的 COPY 有异步导入；
    /// 而 MySQL 的 <c>MySqlBulkCopy</c> 与 Oracle 数组绑定<b>没有</b>异步 API。硬塞进主接口会
    /// 逼所有实现者写一个 <c>Task.FromResult</c> 假体，等于把问题换个地方藏。故拆成可选接口：
    /// </para>
    /// <list type="bullet">
    /// <item>实现本接口的 provider ⇒ 原生通道走<b>真异步</b>；</item>
    /// <item>不实现的（含第三方）⇒ 框架在执行层<b>如实回退同步</b>，并在 XML 文档里写明是驱动限制。</item>
    /// </list>
    /// <para>
    /// 另外，<b>多行 VALUES 降级路径</b>不依赖本接口 —— 核心层自己走
    /// <c>ExecuteNonQueryAsync</c>，任何方言都是真异步。
    /// </para>
    /// </summary>
    public interface IBulkInsertAsyncDialect
    {
        /// <summary>
        /// 把实体集合<b>异步</b>批量灌进目标表。语义、列清单约定、分阶段错误约定
        /// 全部与 <see cref="IBulkInsertDialect.BulkInsert"/> 一致，唯一差别是异步执行。
        /// </summary>
        /// <param name="connection">已打开的底层连接（复用 Context 的连接，不另开、不关闭）。</param>
        /// <param name="transaction">Context 当前的活动事务（可为 null）。有事务时必须挂到该事务上。</param>
        /// <param name="schema">目标表 schema（可为 null）。</param>
        /// <param name="tableName">目标表名（裸名，未加引用符）。</param>
        /// <param name="columns">要灌的列（列名 = 表列名）。</param>
        /// <param name="entities">实体集合（非空）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>灌入的行数。</returns>
        Task<int> BulkInsertAsync(
            DbConnection connection,
            DbTransaction transaction,
            string schema,
            string tableName,
            IList<ColumnInfo> columns,
            IList<object> entities,
            CancellationToken cancellationToken);
    }
}
