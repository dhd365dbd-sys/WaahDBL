using System.Collections.Generic;
using System.Data.Common;
using WaahDBL.Metadata;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 批量 INSERT 的「驱动专有通道」方言钩子（V71）。
    /// <para>
    /// <c>InsertBuilder.ExecuteBulk()</c> 走方言专属的批量灌入 API —— SQL Server 的
    /// SqlBulkCopy、PostgreSQL 的 COPY（NpgsqlBinaryImporter）、MySQL 的 MySqlBulkCopy、
    /// Oracle 的数组绑定（ArrayBindCount）。这些 API 都是<b>驱动专有</b>、核心层 0 驱动依赖
    /// （D37）碰不得，故把「灌数据」这步外包给本接口，由各 provider 用自己引的驱动实现。
    /// </para>
    /// <para>
    /// 核心层只负责：校验（列已声明、不含自增列）、拿已解析的列与实体集合、交给本接口执行。
    /// 与 <see cref="IUpsertBulkDialect"/> 不同：那是「灌临时表再 MERGE」，本接口是
    /// 「直接灌目标表」，不需要建/删临时表那两步。
    /// </para>
    /// </summary>
    public interface IBulkInsertDialect
    {
        /// <summary>
        /// 把实体集合批量灌进目标表。
        /// <para>
        /// 目标表必须<b>已存在</b>且结构与列清单一致（列名 = 数据库列名）。
        /// 列已由调用方（核心层）解析并剔除自增列，本方法只负责「把实体数据高效写进表」。
        /// </para>
        /// <para>
        /// <b>分阶段错误约定（V72）</b>：实现方必须区分两类失败 ——
        /// ① 启动期失败（握手 / 权限检查，<b>零数据写入前</b>）→ 抛 <see cref="BulkHandshakeException"/>
        /// 包装底层异常；② 执行期失败（已开始写入）→ 直接抛底层异常，<b>不得</b>包装成
        /// <see cref="BulkHandshakeException"/>。核心层据此裁决「能否安全降级」。
        /// </para>
        /// </summary>
        /// <param name="connection">已打开的底层连接（复用 Context 的连接，不另开、不关闭）。</param>
        /// <param name="transaction">Context 当前的活动事务（可为 null，表示不在事务中）。
        /// 有事务时实现必须把驱动 API 显式挂到该事务上，保证 bulk 写入参与外层事务的原子性
        /// （否则 bulk 走自动提交，外层 Rollback 撤销不掉，破坏原子性）。</param>
        /// <param name="schema">目标表 schema（可为 null）。</param>
        /// <param name="tableName">目标表名（裸名，未加引用符）。</param>
        /// <param name="columns">要灌的列（与实体属性对齐，列名 = 表列名）。</param>
        /// <param name="entities">实体集合（非空）。</param>
        /// <returns>灌入的行数（驱动 API 不承诺统一语义时可返回受影响行数或实体数）。</returns>
        int BulkInsert(
            DbConnection connection,
            DbTransaction transaction,
            string schema,
            string tableName,
            IList<ColumnInfo> columns,
            IList<object> entities);
    }
}
