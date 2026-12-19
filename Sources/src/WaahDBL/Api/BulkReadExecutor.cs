using System;
using System.Collections.Generic;
using System.Data.Common;
using WaahDBL.Dialect;
using WaahDBL.Materialize;
using WaahDBL.Metadata;

namespace WaahDBL
{
    /// <summary>
    /// <b>按一批键批量读回实体</b>（D361，<c>db.BulkRead</c> 的执行体）。
    /// <para>
    /// 四步与 L3 批量 UPDATE/DELETE <b>完全同形</b>（<see cref="DmlBulkExecutor"/>）：
    /// 建窄临时表（只含键列）→ 灌键 → <c>SELECT … JOIN</c> → 删表。
    /// 复用同一套方言钩子（<see cref="IUpdateDeleteBulkDialect"/>），
    /// 所以五家的临时表形态、键匹配规则、Oracle 的 DDL 隐式提交判据<b>都只有一份实现</b>。
    /// </para>
    /// <para>
    /// ★ <b>为什么这里直接拿连接、不用 <c>context.CreateCommand</c></b>：
    /// 这四步必须落在<b>同一条连接</b>上（staging 的文本里只有临时表名，路由认不出来），
    /// 而 <c>CreateCommand</c> 会按语句类别重新选路 —— 实测里事务内的那条 SELECT 拿到的连接是
    /// <c>null</c>（NRE）。provider 层的批量通道本来也是「拿裸连接 + 显式事务」这一种形态
    /// （D37 的边界），这里与它们保持一致。
    /// </para>
    /// <para>
    /// <b>物化走 <see cref="EntityReader.ReadList{T}"/></b> —— 与 <c>From&lt;T&gt;().ToList()</c>
    /// 是同一条路：值转换器、可空类型、无符号整数读回校验全部一致。
    /// ★ 换成「裸 SQL + 自己映射」会让转换器列读到模型值（D289 的坑），
    /// 等于在 BulkRead 上重开一个洞。
    /// </para>
    /// </summary>
    internal static class BulkReadExecutor
    {
        /// <summary>按主键键值集合批量读回。</summary>
        internal static List<T> Read<T, TKey>(WaahDBLContext context, IList<TKey> keys)
            where T : class, new()
        {
            if (keys == null || keys.Count == 0)
            {
                // 空集合是合法输入（「先查一批 Id 再查详情」的第一段可能就是空的），返回空而不抛。
                return new List<T>();
            }

            TableInfo table = MetadataCache.Get<T>();

            if (table.PrimaryKeys == null || table.PrimaryKeys.Count != 1)
            {
                throw new NotSupportedException(
                    "BulkRead 只支持单列主键：" + table.TableName + " 的主键列有 "
                    + (table.PrimaryKeys == null ? 0 : table.PrimaryKeys.Count) + " 个。"
                    + "复合主键没有唯一的「键列」可供建临时表匹配；"
                    + "请改用 Where(x => …) 手写条件。");
            }

            ColumnInfo keyColumn = table.PrimaryKeys[0];

            IUpdateDeleteBulkDialect bulk = context.Dialect as IUpdateDeleteBulkDialect;
            if (bulk == null)
            {
                throw new NotSupportedException(
                    "方言 " + context.Dialect.Name + " 没有「临时表 + JOIN」通道，BulkRead 不可用。"
                    + "该方言请直接用 WHERE 过滤：db.From<T>().Where(x => ids.Contains(x."
                    + keyColumn.PropertyName + "))"
                    + "（本库会按方言的参数预算自动拆句，不需要自己分块）。");
            }

            DbTransaction callerTransaction = context.GetOpenTransaction();
            if (bulk.StagingDdlImplicitCommit && callerTransaction != null)
            {
                throw new NotSupportedException(
                    "方言 " + context.Dialect.Name + " 建临时表是 DDL（隐式提交），"
                    + "在事务内调用 BulkRead 会提交你的事务、破坏原子性。"
                    + "请在事务外调用，或改用 WHERE 过滤：db.From<T>().Where(x => ids.Contains(x."
                    + keyColumn.PropertyName + "))。");
            }

            Type keyType = Nullable.GetUnderlyingType(keyColumn.ClrType) ?? keyColumn.ClrType;
            List<object> rows = new List<object>(keys.Count);

            for (int i = 0; i < keys.Count; i++)
            {
                object value;
                try
                {
                    value = keyType.IsInstanceOfType(keys[i])
                        ? keys[i]
                        : Convert.ChangeType(keys[i], keyType, System.Globalization.CultureInfo.InvariantCulture);
                }
                catch (Exception ex)
                {
                    throw new ArgumentException(
                        "BulkRead 的第 " + i.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        + " 个键（" + keys[i] + "）无法转换成键列 " + keyColumn.ColumnName
                        + " 的类型 " + keyType.Name + "。", "keys", ex);
                }

                T row = new T();
                keyColumn.Property.SetValue(row, value, null);
                rows.Add(row);
            }

            IList<ColumnInfo> loadColumns = new List<ColumnInfo> { keyColumn };
            string tempTableName = bulk.NewStagingTableName(table.Schema);

            // 四步共用的那条连接：GetOpenConnection() 固定按 Write 取（主库）。
            DbConnection connection = context.GetOpenConnection();
            DbTransaction transaction = callerTransaction;
            bool ownTransaction = false;

            // ★ <b>PG 必须自开事务</b>：它的 staging DDL 是
            //   <c>CREATE TEMP TABLE … ON COMMIT DROP</c> —— 没有事务时那条语句一提交就把表删了，
            //   紧接着的 COPY 报 <c>42P01: relation "upd_staging_…" does not exist</c>。
            //   ★ <see cref="IUpdateDeleteBulkDialect.StagingDdlImplicitCommit"/> 为 true 的方言
            //   （Oracle 的 GTT）<b>不能</b>开事务：建表是 DDL，会把它隐式提交掉
            //   （DmlBulkExecutor 在 Oracle 上也是「干脆不开」，V75）。
            if (transaction == null && !bulk.StagingDdlImplicitCommit)
            {
                transaction = connection.BeginTransaction();
                ownTransaction = true;
            }

            bool failed = false;

            try
            {
                Execute(connection, transaction, bulk.RenderCreateStagingTable(tempTableName, loadColumns));

                bulk.BulkLoad(connection, transaction, tempTableName, loadColumns, rows);

                RenderedSql select = bulk.RenderSelectFromStaging(
                    table.Schema, table.TableName, tempTableName, loadColumns,
                    new List<ColumnInfo>(table.Columns));

                List<T> result;

                using (DbCommand read = connection.CreateCommand())
                {
                    read.Transaction = transaction;
                    read.CommandText = select.Sql;

                    using (DbDataReader reader = read.ExecuteReader())
                    {
                        result = EntityReader.ReadList<T>(reader, table);
                    }
                }

                // 先删表再提交：PG 的 ON COMMIT DROP 会兜底，但显式删更早释放。
                Execute(connection, transaction, bulk.RenderDropStagingTable(tempTableName));

                if (ownTransaction)
                {
                    transaction.Commit();
                }

                return result;
            }
            catch
            {
                failed = true;
                throw;
            }
            finally
            {
                if (failed)
                {
                    // 失败路径的清理：绝不让清理异常覆盖原始异常。
                    try
                    {
                        Execute(connection, transaction, bulk.RenderDropStagingTable(tempTableName));
                    }
                    catch
                    {
                        // 忽略
                    }
                }

                if (ownTransaction)
                {
                    // 未提交 ⇒ Dispose 回滚（读路径上是一条空事务，回滚无副作用）。
                    transaction.Dispose();
                }
            }
        }

        /// <summary>执行一条无参数的框架内部 SQL（DDL / 清理）。空串直接跳过。</summary>
        private static void Execute(DbConnection connection, DbTransaction transaction, string sql)
        {
            if (string.IsNullOrEmpty(sql))
            {
                return;
            }

            using (DbCommand command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = sql;
                command.ExecuteNonQuery();
            }
        }
    }
}
