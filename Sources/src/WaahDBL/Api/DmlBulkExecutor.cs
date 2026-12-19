using System;
using System.Collections.Generic;
using System.Data.Common;
using WaahDBL.Dialect;
using WaahDBL.Metadata;

using System.Threading;
using System.Threading.Tasks;
namespace WaahDBL
{
    /// <summary>
    /// 批量 Update / Delete 的 L3（临时表 + 单次 JOIN/MERGE）编排器（V75）。
    /// <para>
    /// 把「建临时表 → 灌数 → 渲染落目标 SQL → 删临时表」四步收拢成一个原子单元，
    /// 供 <see cref="UpdateBuilder{T}"/> / <see cref="DeleteBuilder{T}"/> 的海量路径调用。
    /// 本类<b>只做编排</b>，不碰任何 SQL 形态细节 —— 建表/删表/落目标 SQL 全部由
    /// <see cref="IUpdateDeleteBulkDialect"/> 提供，灌数走驱动专有通道（核心层 0 驱动依赖 D37）。
    /// </para>
    /// <para>
    /// 事务语义与 L2 一致：已有活动事务则复用（调用方控制提交/回滚），否则自开自提交、
    /// 失败回滚。四步（建表/灌数/更新或删除/删表）要么全成、要么全滚。
    /// </para>
    /// </summary>
    internal static class DmlBulkExecutor
    {
        /// <summary>
        /// 用临时表批量更新目标表，返回受影响行数。
        /// </summary>
        /// <param name="context">上下文（连接 + 事务 + 方言）。</param>
        /// <param name="table">目标表元数据。</param>
        /// <param name="slot">
        /// 目标表位；<c>null</c> = 实体表。临时表<b>必须</b>传 —— 表位里带着临时表的真实名字与 schema 覆盖，
        /// 丢了它，staging 路径会按实体元数据拼出实体表名，于是「改临时表」变成「改业务表」。
        /// </param>
        /// <param name="keys">匹配键列（主键列，非空）。</param>
        /// <param name="setColumns">要更新的列（值从临时表对应列取）。</param>
        /// <param name="entities">实体集合（非空）。</param>
        /// <param name="preferDriverBulk">
        /// 是否优先用<b>驱动级批量通道</b>灌临时表（<c>DmlBulkStrategy.ForceTempTableLoadData</c>）。
        /// 只有实现了 <see cref="IStagingBulkLoadDialect"/> 的方言（当前仅 MySQL）会真正改变通道，
        /// 其余方言继续走 <c>BulkLoad</c>（它们本来就是驱动通道）。
        /// </param>
        /// <returns>受影响行数。</returns>
        public static int UpdateViaStaging(
            WaahDBLContext context,
            TableInfo table,
            TableSlot slot,
            IList<ColumnInfo> keys,
            IList<ColumnInfo> setColumns,
            IList<object> entities,
            bool preferDriverBulk = false)
        {
            IUpdateDeleteBulkDialect bulkDialect = RequireDialect(context);

            // ★ 目标表必须走表位解析，不能拿实体的 schema/表名 ——
            //   临时表目标的 schema 与实体相反（SQL Server 的 #t 不能带 schema、MySQL 必须带库名），
            //   表名也被方言映射过（#hot / TMP_XXX）。漏了这一步会把「改临时表」变成「改实体表」。
            string targetSchema = slot != null ? slot.ResolveSchema(table) : table.Schema;
            string targetTableName = slot != null ? slot.ResolvePhysicalName(table) : table.TableName;

            // ★ <b>四步必须落在同一条连接上</b>（P42）：目标是临时表时，最终那条 UPDATE/DELETE
            //   文本里带临时表名，必被路由到「持有临时表的那条会话」；而 staging 表建表/灌数/删表
            //   的文本里只有 staging 名，按当前 route 走。Oracle 的 L3 不自开事务（DDL 会隐式提交，
            //   所以就干脆不开），于是「staging 建在 B 的连接、目标表在 A」⇒ ORA-00942。
            //   非 Oracle 只是**侥幸**正确：它们自开事务，事务连接被钉在临时表会话上。
            bool onTempSession = slot != null && slot.IsTemp;

            DbTransaction transaction = context.GetOpenTransaction();
            DbConnection connection = context.GetOpenConnection(onTempSession);
            string tempTableName = bulkDialect.NewStagingTableName(targetSchema);

            // 灌数列 = 主键列 ∪ Set 列（去重）：窄临时表只建这些列，JOIN/MERGE 靠主键列匹配、
            // Set 列供取值 —— 两者都必须灌进去。
            IList<ColumnInfo> loadColumns = UnionColumns(keys, setColumns);

            // #140：主路径是否已失败 —— 决定 finally 里清理异常的处理方式。
            bool failed = false;

            try
            {
                // ① 建窄临时表（显式列定义，provider 从 ColumnInfo 推导类型，不复制 IDENTITY/约束/索引）。
                using (DbCommand create = context.CreateCommand(
                    bulkDialect.RenderCreateStagingTable(tempTableName, loadColumns), null,
                    System.Data.CommandType.Text, SqlStatementKind.Ddl,
                    false, null, onTempSession))
                {
                    create.ExecuteNonQuery();
                }

                // ② 灌数（驱动专有，挂外层事务）。
                LoadStaging(context, bulkDialect, connection, transaction, tempTableName,
                    loadColumns, entities, preferDriverBulk, "批量 UPDATE");

                // ③ 单次落目标 SQL（键/值都来自临时表列，通常无参数）。
                RenderedSql rendered = bulkDialect.RenderUpdateFromStaging(
                    targetSchema, targetTableName, tempTableName, keys, setColumns);

                int affected;
                using (DbCommand update = context.CreateCommand(rendered, SqlStatementKind.Update, null, onTempSession))
                {
                    affected = update.ExecuteNonQuery();
                }

                return affected;
            }
            catch
            {
                // 只做标记、异常原样上抛（不包装、不改类型，行为等价于没有 catch）。
                failed = true;
                throw;
            }
            finally
            {
                // ④ 删临时表（无论成败都尝试清理；清理失败绝不覆盖原始异常 —— #140）。
                DropStagingTable(context, bulkDialect, tempTableName, failed, onTempSession);
            }
        }


        /// <summary>
        /// <see cref="UpdateViaStaging"/> 的<b>异步版</b>（V89）：建表 / 落目标 / 删表三步真异步，
        /// <b>灌数一步如实同步</b>。
        /// <para>
        /// <b>为什么灌数不能异步</b>：它是方言钩子 <see cref="IUpdateDeleteBulkDialect.BulkLoad"/>，
        /// 底下是驱动专有 API（<c>SqlBulkCopy</c> / <c>COPY</c> / 数组绑定 / LOAD DATA）——
        /// 这一层没有统一的异步约定。给 5 家各加一个异步钩子（<c>IBulkInsertAsyncDialect</c> 那种）
        /// 才能彻底异步，属独立改造。在此之前<b>如实同步 + 明确标注</b>，
        /// 不做「<c>Task.FromResult</c> 假装异步」那种事。
        /// </para>
        /// <para>
        /// ★ <c>finally</c> 里的 DROP 用 <see cref="CancellationToken.None"/>：调用方已取消时
        /// 若跳过清理，临时表会留在会话里（SQL Server 的 <c>#t</c> 随会话消失，但 PG / Oracle /
        /// MySQL 的 staging 表不会）。清理永远要跑。
        /// </para>
        /// </summary>
        public static async Task<int> UpdateViaStagingAsync(
            WaahDBLContext context,
            TableInfo table,
            TableSlot slot,
            IList<ColumnInfo> keys,
            IList<ColumnInfo> setColumns,
            IList<object> entities,
            bool preferDriverBulk,
            CancellationToken cancellationToken)
        {
            IUpdateDeleteBulkDialect bulkDialect = RequireDialect(context);

            string targetSchema = slot != null ? slot.ResolveSchema(table) : table.Schema;
            string targetTableName = slot != null ? slot.ResolvePhysicalName(table) : table.TableName;

            // ★ <b>四步必须落在同一条连接上</b>（P42）：目标是临时表时，最终那条 UPDATE/DELETE
            //   文本里带临时表名，必被路由到「持有临时表的那条会话」；而 staging 表建表/灌数/删表
            //   的文本里只有 staging 名，按当前 route 走。Oracle 的 L3 不自开事务（DDL 会隐式提交，
            //   所以就干脆不开），于是「staging 建在 B 的连接、目标表在 A」⇒ ORA-00942。
            //   非 Oracle 只是**侥幸**正确：它们自开事务，事务连接被钉在临时表会话上。
            bool onTempSession = slot != null && slot.IsTemp;

            DbTransaction transaction = context.GetOpenTransaction();
            DbConnection connection = context.GetOpenConnection(onTempSession);
            string tempTableName = bulkDialect.NewStagingTableName(targetSchema);
            IList<ColumnInfo> loadColumns = UnionColumns(keys, setColumns);

            // #140：主路径是否已失败 —— 决定 finally 里清理异常的处理方式。
            bool failed = false;

            try
            {
                // ① 建窄临时表。
                using (DbCommand create = context.CreateCommand(
                    bulkDialect.RenderCreateStagingTable(tempTableName, loadColumns), null,
                    System.Data.CommandType.Text, SqlStatementKind.Ddl,
                    false, null, onTempSession))
                {
                    await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();

                // ② 灌数（唯一同步的一步，原因见方法注释）。
                LoadStaging(context, bulkDialect, connection, transaction, tempTableName,
                    loadColumns, entities, preferDriverBulk, "批量 UPDATE");

                cancellationToken.ThrowIfCancellationRequested();

                // ③ 单次落目标 SQL。
                RenderedSql rendered = bulkDialect.RenderUpdateFromStaging(
                    targetSchema, targetTableName, tempTableName, keys, setColumns);

                using (DbCommand update = context.CreateCommand(rendered, SqlStatementKind.Update, null, onTempSession))
                {
                    return await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch
            {
                // 只做标记、异常原样上抛（不包装、不改类型，行为等价于没有 catch）。
                failed = true;
                throw;
            }
            finally
            {
                // ④ 删临时表（不受 ct 影响，见方法注释；清理失败不覆盖原始异常 —— #140）。
                await DropStagingTableAsync(context, bulkDialect, tempTableName, failed, onTempSession).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// 用临时表批量删除目标表，返回受影响行数。
        /// </summary>
        /// <param name="context">上下文。</param>
        /// <param name="table">目标表元数据。</param>
        /// <param name="slot">
        /// 目标表位；<c>null</c> = 实体表。临时表<b>必须</b>传 —— 丢了表位，staging 路径会按实体元数据
        /// 拼出实体表名，于是「删临时表」变成「删业务表」。
        /// </param>
        /// <param name="keys">匹配键列（主键列，非空）。</param>
        /// <param name="entities">实体集合（非空）。</param>
        /// <param name="preferDriverBulk">
        /// 是否优先用<b>驱动级批量通道</b>灌临时表（<c>DmlBulkStrategy.ForceTempTableLoadData</c>）。
        /// 只有实现了 <see cref="IStagingBulkLoadDialect"/> 的方言（当前仅 MySQL）会真正改变通道，
        /// 其余方言继续走 <c>BulkLoad</c>（它们本来就是驱动通道）。
        /// </param>
        /// <returns>受影响行数。</returns>
        public static int DeleteViaStaging(
            WaahDBLContext context,
            TableInfo table,
            TableSlot slot,
            IList<ColumnInfo> keys,
            IList<object> entities,
            bool preferDriverBulk = false)
        {
            IUpdateDeleteBulkDialect bulkDialect = RequireDialect(context);

            // ★ 同 UpdateViaStaging：目标名必须走表位解析（临时表的 schema/表名都与实体不同）。
            string targetSchema = slot != null ? slot.ResolveSchema(table) : table.Schema;
            string targetTableName = slot != null ? slot.ResolvePhysicalName(table) : table.TableName;

            // ★ <b>四步必须落在同一条连接上</b>（P42）：目标是临时表时，最终那条 UPDATE/DELETE
            //   文本里带临时表名，必被路由到「持有临时表的那条会话」；而 staging 表建表/灌数/删表
            //   的文本里只有 staging 名，按当前 route 走。Oracle 的 L3 不自开事务（DDL 会隐式提交，
            //   所以就干脆不开），于是「staging 建在 B 的连接、目标表在 A」⇒ ORA-00942。
            //   非 Oracle 只是**侥幸**正确：它们自开事务，事务连接被钉在临时表会话上。
            bool onTempSession = slot != null && slot.IsTemp;

            DbTransaction transaction = context.GetOpenTransaction();
            DbConnection connection = context.GetOpenConnection(onTempSession);
            string tempTableName = bulkDialect.NewStagingTableName(targetSchema);

            // #140：主路径是否已失败 —— 决定 finally 里清理异常的处理方式。
            bool failed = false;

            try
            {
                // ① 建窄临时表（删除只需键列）。
                using (DbCommand create = context.CreateCommand(
                    bulkDialect.RenderCreateStagingTable(tempTableName, keys), null,
                    System.Data.CommandType.Text, SqlStatementKind.Ddl,
                    false, null, onTempSession))
                {
                    create.ExecuteNonQuery();
                }

                // ② 灌数（删除只需键列）。
                LoadStaging(context, bulkDialect, connection, transaction, tempTableName,
                    keys, entities, preferDriverBulk, "批量 DELETE");

                // ③ 单次落目标 SQL。
                RenderedSql rendered = bulkDialect.RenderDeleteFromStaging(
                    targetSchema, targetTableName, tempTableName, keys);

                int affected;
                using (DbCommand delete = context.CreateCommand(rendered, SqlStatementKind.Delete, null, onTempSession))
                {
                    affected = delete.ExecuteNonQuery();
                }

                return affected;
            }
            catch
            {
                // 只做标记、异常原样上抛（不包装、不改类型，行为等价于没有 catch）。
                failed = true;
                throw;
            }
            finally
            {
                // ④ 删临时表（无论成败都尝试清理；清理失败绝不覆盖原始异常 —— #140）。
                DropStagingTable(context, bulkDialect, tempTableName, failed, onTempSession);
            }
        }


        /// <summary>
        /// <see cref="DeleteViaStaging"/> 的<b>异步版</b>（V89）。语义与同步版逐条一致，
        /// 只有「哪些步骤真异步」不同：建表 / 落目标 / 删表异步，灌数同步（驱动钩子无异步 API）。
        /// </summary>
        public static async Task<int> DeleteViaStagingAsync(
            WaahDBLContext context,
            TableInfo table,
            TableSlot slot,
            IList<ColumnInfo> keys,
            IList<object> entities,
            bool preferDriverBulk,
            CancellationToken cancellationToken)
        {
            IUpdateDeleteBulkDialect bulkDialect = RequireDialect(context);

            string targetSchema = slot != null ? slot.ResolveSchema(table) : table.Schema;
            string targetTableName = slot != null ? slot.ResolvePhysicalName(table) : table.TableName;

            // ★ <b>四步必须落在同一条连接上</b>（P42）：目标是临时表时，最终那条 UPDATE/DELETE
            //   文本里带临时表名，必被路由到「持有临时表的那条会话」；而 staging 表建表/灌数/删表
            //   的文本里只有 staging 名，按当前 route 走。Oracle 的 L3 不自开事务（DDL 会隐式提交，
            //   所以就干脆不开），于是「staging 建在 B 的连接、目标表在 A」⇒ ORA-00942。
            //   非 Oracle 只是**侥幸**正确：它们自开事务，事务连接被钉在临时表会话上。
            bool onTempSession = slot != null && slot.IsTemp;

            DbTransaction transaction = context.GetOpenTransaction();
            DbConnection connection = context.GetOpenConnection(onTempSession);
            string tempTableName = bulkDialect.NewStagingTableName(targetSchema);

            // #140：主路径是否已失败 —— 决定 finally 里清理异常的处理方式。
            bool failed = false;

            try
            {
                // ① 建窄临时表（删除只需键列）。
                using (DbCommand create = context.CreateCommand(
                    bulkDialect.RenderCreateStagingTable(tempTableName, keys), null,
                    System.Data.CommandType.Text, SqlStatementKind.Ddl,
                    false, null, onTempSession))
                {
                    await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();

                // ② 灌数（同步，同 UpdateViaStagingAsync 的说明）。
                LoadStaging(context, bulkDialect, connection, transaction, tempTableName,
                    keys, entities, preferDriverBulk, "批量 DELETE");

                cancellationToken.ThrowIfCancellationRequested();

                // ③ 单次落目标 SQL。
                RenderedSql rendered = bulkDialect.RenderDeleteFromStaging(
                    targetSchema, targetTableName, tempTableName, keys);

                using (DbCommand delete = context.CreateCommand(rendered, SqlStatementKind.Delete, null, onTempSession))
                {
                    return await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch
            {
                // 只做标记、异常原样上抛（不包装、不改类型，行为等价于没有 catch）。
                failed = true;
                throw;
            }
            finally
            {
                // ④ 删临时表（不受 ct 影响；清理失败不覆盖原始异常 —— #140）。
                await DropStagingTableAsync(context, bulkDialect, tempTableName, failed, onTempSession).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// 删 staging 表，并<b>永不覆盖原始异常</b>（#140）。
        /// <para>
        /// <b>为什么需要它</b>：删除在 <c>finally</c> 里执行。主路径失败后，清理这一步也可能失败
        /// （建表那步就挂了、事务已中止、连接已断……），而 <c>finally</c> 里抛出的异常会
        /// <b>覆盖正在传播的那个</b> —— 用户看到的就成了「删临时表失败」，真正根因完全丢失。
        /// </para>
        /// <para>
        /// 处置分两种，靠 <paramref name="failed"/> 区分：
        /// <list type="bullet">
        /// <item><b>主路径正常</b> ⇒ 清理失败<b>照抛</b>（临时表残留是事实，不能静默藏起来）；</item>
        /// <item><b>主路径已抛</b> ⇒ 清理失败<b>只吞掉</b>，让原始异常继续传播。</item>
        /// </list>
        /// </para>
        /// <para>
        /// ★ 方言层的删除语句本身也做了幂等（SQL Server 的 <c>IF OBJECT_ID</c> / PG·MySQL 的
        /// <c>IF EXISTS</c> / Oracle 先查 <c>user_tables</c>），这里兜的是「连接/事务级故障」
        /// 这种幂等也救不了的情况。
        /// </para>
        /// </summary>
        private static void DropStagingTable(
            WaahDBLContext context,
            IUpdateDeleteBulkDialect bulkDialect,
            string tempTableName,
            bool failed,
            bool onTempSession)
        {
            string dropSql = bulkDialect.RenderDropStagingTable(tempTableName);
            if (string.IsNullOrEmpty(dropSql))
            {
                return;
            }

            try
            {
                using (DbCommand drop = context.CreateCommand(
                    dropSql, null, System.Data.CommandType.Text, SqlStatementKind.Ddl,
                    false, null, onTempSession))
                {
                    drop.ExecuteNonQuery();
                }
            }
            catch when (failed)
            {
                // 原始异常优先：清理失败不覆盖根因（残留的是一次性 staging 表，下次调用换新名字）。
            }
        }

        /// <summary>
        /// 异步版 <see cref="DropStagingTable"/>。
        /// <para>
        /// ★ 用 <see cref="CancellationToken.None"/>：调用方已取消时若跳过清理，staging 表会留在会话里
        /// （SQL Server 的 <c>#t</c> 随会话消失，但 PG / Oracle / MySQL 的不会）。清理永远要跑。
        /// </para>
        /// </summary>
        private static async Task DropStagingTableAsync(
            WaahDBLContext context,
            IUpdateDeleteBulkDialect bulkDialect,
            string tempTableName,
            bool failed,
            bool onTempSession)
        {
            string dropSql = bulkDialect.RenderDropStagingTable(tempTableName);
            if (string.IsNullOrEmpty(dropSql))
            {
                return;
            }

            try
            {
                using (DbCommand drop = context.CreateCommand(
                    dropSql, null, System.Data.CommandType.Text, SqlStatementKind.Ddl,
                    false, null, onTempSession))
                {
                    await drop.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch when (failed)
            {
                // 同上：原始异常优先。
            }
        }

        /// <summary>取方言钩子；未实现（SQLite）则抛 —— 调用方须先在构建期裁决，这里兜底。</summary>
        private static IUpdateDeleteBulkDialect RequireDialect(WaahDBLContext context)        {
            IUpdateDeleteBulkDialect bulkDialect = context.Dialect as IUpdateDeleteBulkDialect;
            if (bulkDialect == null)
            {
                throw new NotSupportedException(
                    "方言 " + context.Dialect.Name + " 未实现临时表批量路径（IUpdateDeleteBulkDialect），"
                    + "无法走 L3 海量批量。请改用 DmlBulkStrategy.ForceChunked 回退 L2 分块。",
                    "UPDATE/DELETE 批量",
                    context.Dialect.Name,
                    null);
            }

            return bulkDialect;
        }

        /// <summary>两列集合的并集（按列名去重，保持先 keys 后 setColumns 的顺序）。</summary>
        /// <summary>
        /// 把实体灌进 staging 表。
        /// <para>
        /// <paramref name="preferDriverBulk"/> = true 时走 <see cref="IBulkInsertDialect"/>
        ///（申请驱动级批量通道：MySQL 的 LOAD DATA / PG 的 COPY / Oracle 数组绑定 / SS 的 SqlBulkCopy），
        /// 否则走 <see cref="IUpdateDeleteBulkDialect.BulkLoad"/>（由 provider 自选，MySQL 上是参数化多行 INSERT）。
        /// </para>
        /// <para>
        /// ⚠️ 驱动通道（尤其 MySQL 的 LOAD DATA）会<b>隐式提交</b>当前事务 —— 事务裁决由调用方
        ///（<c>UpdateBuilder</c>/<c>DeleteBuilder</c> 的 <c>StagingImplicitCommit</c>）负责，此处不重复判断。
        /// </para>
        /// </summary>
        private static void LoadStaging(
            WaahDBLContext context,
            IUpdateDeleteBulkDialect bulkDialect,
            DbConnection connection,
            DbTransaction transaction,
            string tempTableName,
            IList<ColumnInfo> loadColumns,
            IList<object> entities,
            bool preferDriverBulk,
            string operation)
        {
            // ★ D187：staging 灌数同样不经过 ParameterBinder —— 空串要在这里挡。
            // ★ D358：值转换器不在这里否决 —— 各 provider 的 <c>BulkLoad</c> 取值都走
            //   <c>BulkValueNormalizer.Normalize(column, value)</c>（MySQL 曾漏，已补）。

            EmptyStringWriteGuard.RequireRows(context.Dialect, operation, loadColumns, entities);

            // ★ <b>Length 守卫同样要在这里</b>（P43）：staging 灌数走的是驱动通道
            //   （SqlBulkCopy / COPY / 数组绑定 / 多行 INSERT），全都不经过 ParameterCollector。
            //   窄 staging 列 = 目标列的真实宽度 ⇒ 超长值会被<b>静默截断</b>后写进目标表，
            //   而同一个实体走单行 <c>Execute()</c> 是构建期否决 —— 又是一处「两个出口只修一个」。
            ColumnLengthGuard.RequireRows(loadColumns, entities, operation);

            if (!preferDriverBulk)
            {
                bulkDialect.BulkLoad(connection, transaction, tempTableName, loadColumns, entities);
                return;
            }

            // 只有「BulkLoad 内部不是驱动通道」的方言（当前仅 MySQL）才实现本接口。
            // SS / PG / Oracle 不实现 ⇒ 它们的 BulkLoad 本来就是 SqlBulkCopy / COPY / 数组绑定，
            // 继续走 BulkLoad 即可，语义与 ForceTempTable 完全等价。
            IStagingBulkLoadDialect driverBulk = context.Dialect as IStagingBulkLoadDialect;
            if (driverBulk == null)
            {
                bulkDialect.BulkLoad(connection, transaction, tempTableName, loadColumns, entities);
                return;
            }

            driverBulk.BulkLoadViaDriver(connection, transaction, tempTableName, loadColumns, entities);
        }

        /// <summary>
        /// 把 staging 表名拆成 schema + table（方言生成的名字可能带 schema：
        /// MySQL 是 <c>"dbo.upd_staging_xxx"</c>，其余是裸名）。
        /// </summary>
        private static void SplitStagingName(string name, out string schema, out string table)
        {
            int dot = name == null ? -1 : name.LastIndexOf('.');
            if (dot > 0)
            {
                schema = name.Substring(0, dot);
                table = name.Substring(dot + 1);
            }
            else
            {
                schema = null;
                table = name;
            }
        }

        private static IList<ColumnInfo> UnionColumns(IList<ColumnInfo> keys, IList<ColumnInfo> setColumns)
        {
            List<ColumnInfo> union = new List<ColumnInfo>(keys.Count + setColumns.Count);
            for (int i = 0; i < keys.Count; i++)
            {
                union.Add(keys[i]);
            }

            for (int i = 0; i < setColumns.Count; i++)
            {
                ColumnInfo column = setColumns[i];
                if (!ContainsColumn(union, column.ColumnName))
                {
                    union.Add(column);
                }
            }

            return union;
        }

        private static bool ContainsColumn(IList<ColumnInfo> columns, string columnName)
        {
            for (int i = 0; i < columns.Count; i++)
            {
                if (columns[i].ColumnName == columnName)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
