using System.Collections.Generic;
using System.Data.Common;
using WaahDBL.Metadata;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// <b>能在批量插入时原子返回自增 Id 的方言</b>（<see cref="BulkConfig.ReturnIdentity"/>）。
    /// <para>
    /// ★ <b>为什么单开一个接口而不是往 <see cref="IBulkInsertDialect"/> 里加方法</b>：
    /// 后者有 5 家实现（含不支持返回值的），加一个方法就等于逼 5 家各写一份"抛 NotImplemented"
    /// —— 那是把"不支持"从能力层泄漏到实现层。单开接口让「支持」成为<b>运行期可探测的声明</b>
    /// （<c>dialect is IBulkInsertIdentityDialect</c>）。
    /// </para>
    /// <para>
    /// <b>实现方必须满足</b>：
    /// </para>
    /// <list type="number">
    /// <item>插入与取 Id 是<b>同一条语句</b>（<c>RETURNING</c> / <c>OUTPUT</c>），不存在事后查询。</item>
    /// <item>返回的 Id 个数<b>等于</b>实体个数；不等时抛，绝不返回短列表。</item>
    /// <item>
    /// 返回顺序<b>必须</b>与输入对齐（第 i 个 Id 属于第 i 个实体）。
    /// <para>
    /// ★ 这条从「不要求对齐」改成了「必须对齐」（D356）：曾考虑用「排除自增列后的业务列分组」
    /// 反推对齐，但库端会改写列值（<c>decimal(18,2)</c> 截断、<c>DEFAULT</c> 填充、
    /// <c>datetime2(3)</c> 丢精度），一旦两行被截断成同一个值就会被当成同一组、
    /// <b>Id 互换</b> —— 数据看起来都对，Id 却错位。**这种静默错值不可接受**，
    /// 所以对齐责任放回方言：谁产生的 Id，谁负责按插入顺序给出来。
    /// </para>
    /// </item>
    /// </list>
    /// </summary>
    public interface IBulkInsertIdentityDialect
    {
        /// <summary>
        /// 本方言的 Id 来源（<see cref="IdentitySource.Native"/> 或 <see cref="IdentitySource.AfterQuery"/>）。
        /// <para>
        /// ★ 由<b>方言自己声明</b>而不是由调用方猜：<see cref="IdentitySource.AfterQuery"/> 意味着
        /// 「Id 是事后推算的」，调用方据此判断能否接受这种语义（见 <see cref="BulkConfig.ReturnIdentity"/>）。
        /// </para>
        /// </summary>
        IdentitySource IdentitySource { get; }

        /// <summary>
        /// 本方言在 <see cref="BulkConfig.ReturnIdentity"/> 下实际走的通道，写进 <see cref="BulkResult.PathUsed"/>。
        /// <para>
        /// ★ 由方言声明而不是上层统一填 <see cref="BulkPath.MultiRowValues"/>：
        /// SQL Server 走的是「<c>SqlBulkCopy</c> 灌 staging + <c>MERGE … OUTPUT</c>」，
        /// 既不是纯原生通道也不是纯多行 VALUES（见 <see cref="BulkPath.StagingMerge"/>）。
        /// 上层若写死一个值，调用方据此判断性能就会<b>误判</b>。
        /// </para>
        /// </summary>
        BulkPath PathUsed { get; }

        /// <summary>
        /// 批量插入并返回生成的自增 Id（<b>不保证顺序与输入对齐</b>）。
        /// <para>
        /// ★ 只回写「主键是整型自增」的场景；实体主键非整型时调用方应在构建期就拒绝。
        /// </para>
        /// </summary>
        /// <param name="connection">已打开的连接。</param>
        /// <param name="transaction">外层事务（可能为 null）。</param>
        /// <param name="schema">目标 schema（可能为 null）。</param>
        /// <param name="tableName">目标表名。</param>
        /// <param name="columns">要插入的列（<b>不含自增主键</b>）。</param>
        /// <param name="entities">实体列表。</param>
        /// <param name="identityColumn">自增主键列（回写的目标）。</param>
        /// <returns>库生成的 Id 列表（个数 == <paramref name="entities"/> 的个数）。</returns>
        IReadOnlyList<long> BulkInsertReturningIdentity(
            DbConnection connection,
            DbTransaction transaction,
            string schema,
            string tableName,
            IList<ColumnInfo> columns,
            IList<object> entities,
            ColumnInfo identityColumn);
    }
}
