using System.Collections.Generic;
using System.Data.Common;
using WaahDBL.Metadata;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// <b>staging 表可用驱动级批量通道灌数</b>的方言钩子（可选接口）。
    /// <para>
    /// 背景：L3 临时表路径的灌数原本一律走 <see cref="IUpdateDeleteBulkDialect.BulkLoad"/> ——
    /// 它由 provider 自己选通道。SQL Server / PostgreSQL / Oracle 在里面用的<b>本来就是</b>
    /// 驱动级 API（SqlBulkCopy / COPY / 数组绑定），所以没有额外可优化的空间。
    /// </para>
    /// <para>
    /// <b>只有 MySQL 例外</b>：它的 <c>BulkLoad</c> 用的是「参数化多行 INSERT」——
    /// 这是<b>主动取舍</b>，因为 LOAD DATA 会隐式提交、会破坏 L3 的事务原子性。
    /// 但有人愿意用原子性换吞吐，于是提供本接口：实现它的方言在
    /// <c>DmlBulkStrategy.ForceTempTableLoadData</c> 下改走驱动通道。
    /// </para>
    /// <para>
    /// <b>为什么不把参数塞进 <see cref="IUpdateDeleteBulkDialect.BulkLoad"/></b>：
    /// 那会逼四家都改签名，而其中三家根本用不上（它们本来就是驱动通道），
    /// 等于把「一家的事」摊给所有实现者。可选接口让扩展点只对需要的方言可见。
    /// </para>
    /// </summary>
    public interface IStagingBulkLoadDialect
    {
        /// <summary>
        /// 用<b>驱动级批量通道</b>把实体灌进一张已存在的 staging 表。
        /// <para>
        /// 语义、列约定、事务要求与 <see cref="IUpdateDeleteBulkDialect.BulkLoad"/> 完全一致，
        /// 唯一差别是<b>必须</b>用驱动专有的批量 API（不被允许退化成参数化 INSERT ——
        /// 调用方选这个策略就是为了那条快通道）。
        /// </para>
        /// <para>
        /// <b>事务警告</b>：驱动通道可能隐式提交（MySQL 的 LOAD DATA 必然如此），
        /// 调用方（<c>UpdateBuilder</c>/<c>DeleteBuilder</c>）已把
        /// <c>ForceTempTableLoadData</c> 视同「隐式提交」并据此裁决事务，此处不必重复判断。
        /// </para>
        /// </summary>
        /// <param name="connection">已打开的底层连接（复用 Context 的连接）。</param>
        /// <param name="transaction">当前活动事务（可为 null）。有事务时实现必须把驱动 API 挂上去。</param>
        /// <param name="tempTableName">staging 表名（可能带 schema，如 MySQL 的 <c>"dbo.upd_staging_xxx"</c>）。</param>
        /// <param name="columns">要灌的列。</param>
        /// <param name="entities">实体集合（非空）。</param>
        void BulkLoadViaDriver(
            DbConnection connection,
            DbTransaction transaction,
            string tempTableName,
            IList<ColumnInfo> columns,
            IList<object> entities);
    }
}
