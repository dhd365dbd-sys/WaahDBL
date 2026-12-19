using System.Collections.Generic;
using System.Data.Common;
using WaahDBL.Metadata;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// UPSERT 临时表批量路径的方言钩子（V70，与 <see cref="ITruncateDialect"/> 同构）。
    /// <para>
    /// 只有支持「临时表 + 批量灌入 + MERGE」四步的方言实现本接口（当前仅 SQL Server，
    /// 它用 SqlBulkCopy 灌临时表）。核心层只负责编排四步与渲染 MERGE SQL，把「灌数据」
    /// 这步外包给本接口 —— 因为 SqlBulkCopy 是驱动专有、核心层 0 驱动依赖（D37）碰不得。
    /// </para>
    /// </summary>
    public interface IUpsertBulkDialect
    {
        /// <summary>
        /// 把实体集合灌进一张<b>已存在</b>的临时表。
        /// <para>
        /// 临时表的建表 DDL 由调用方（核心层）负责生成并执行；本方法只负责「把实体数据
        /// 高效写进临时表」这一件驱动专有的事（SQL Server = SqlBulkCopy）。
        /// </para>
        /// </summary>
        /// <param name="connection">已打开的底层连接（复用 Context 的连接，不另开、不关闭）。</param>
        /// <param name="transaction">Context 当前的活动事务（可为 null，表示不在事务中）。
        /// 有事务时实现必须把驱动 API 显式挂到该事务上，保证灌数参与外层事务的原子性
        /// （否则 bulk 走自动提交，外层 Rollback 撤销不掉）。</param>
        /// <param name="tempTableName">临时表名（裸名，未加引用符，如 <c>#upsert_staging_a1b2c3</c>）。</param>
        /// <param name="columns">要灌的列（与实体属性对齐，列名 = 临时表列名）。</param>
        /// <param name="entities">实体集合（非空）。</param>
        void BulkLoad(
            DbConnection connection,
            DbTransaction transaction,
            string tempTableName,
            IList<ColumnInfo> columns,
            IList<object> entities);

        /// <summary>
        /// 渲染「建临时表」的 DDL。
        /// <para>
        /// SQL Server 用 <c>SELECT TOP 0 * INTO #tmp FROM target</c> 复制目标表结构，
        /// 保证临时表列与目标表逐列一致、类型一致，BulkCopy 灌入不会因类型失配失败。
        /// </para>
        /// </summary>
        /// <param name="target">目标表全限定名（方言引用格式，如 <c>[dbo].[t]</c>）。</param>
        /// <param name="tempTableName">临时表名（裸名，未加引用符）。</param>
        /// <param name="columns">
        /// 要灌的列（= 插入列，已排除自增列）。
        /// <para>
        /// <b>为什么必须传</b>：Oracle 不能用 <c>CREATE TABLE … AS SELECT * FROM target</c> ——
        /// 那样建出来的表<b>不会</b>带 identity 默认值，而自增列又不在灌数清单里，
        /// 插入时直接 <c>ORA-01400: 无法将 NULL 插入</c>。故 Oracle 必须按列定义建表。
        /// SS / MySQL / PG 可以忽略本参数（用 <c>SELECT INTO</c> / <c>LIKE</c> 复制结构），
        /// 但签名统一保留，避免「有的方言要、有的不要」的分裂。
        /// </para>
        /// </param>
        /// <returns>建临时表的 DDL（幂等：临时表名每次生成，无需 IF NOT EXISTS）。</returns>
        string RenderCreateStagingTable(string target, string tempTableName, IList<ColumnInfo> columns);

        /// <summary>
        /// 渲染「删临时表」的 DDL。
        /// </summary>
        /// <param name="tempTableName">临时表名（裸名，未加引用符）。</param>
        /// <returns>删临时表的 DDL。</returns>
        string RenderDropStagingTable(string tempTableName);

        /// <summary>
        /// 生成本次批量唯一的临时表名（裸名，未加引用符，如 <c>#upsert_staging_a1b2c3</c>）。
        /// </summary>
        /// <returns>临时表名。</returns>
        string NewStagingTableName();

        /// <summary>
        /// 本方言「建临时表 DDL」是否<b>隐式提交</b>（与 <c>IUpdateDeleteBulkDialect.StagingDdlImplicitCommit</c> 同义）。
        /// <para>
        /// <c>true</c> 只有 Oracle：它没有会话级临时表语法（<c>GLOBAL TEMPORARY TABLE</c> 必须预先建好），
        /// 只能用普通表 + <c>DROP</c>，而 <c>CREATE</c>/<c>DROP</c> 是 DDL ⇒ 会把连接上未完成的工作<b>隐式提交</b>。
        /// </para>
        /// <para>
        /// 核心层据此裁决事务：为 <c>true</c> 时<b>不能</b>把四步包进事务（包了也白包，DDL 一到就提交），
        /// 改为「无活动事务时直接执行、并如实告知该路径不具备整体原子性」。
        /// 其余三家为 <c>false</c>：SQL Server 的 <c>SELECT INTO #tmp</c> 不是 DDL、
        /// MySQL 的 <c>CREATE TEMPORARY TABLE</c> 与 PG 的 <c>CREATE TEMP TABLE</c> 在事务内均不隐式提交。
        /// </para>
        /// </summary>
        bool StagingDdlImplicitCommit { get; }
    }
}
