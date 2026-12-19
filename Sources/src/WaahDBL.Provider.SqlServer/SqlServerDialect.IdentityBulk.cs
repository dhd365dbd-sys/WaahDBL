using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using Microsoft.Data.SqlClient;
using WaahDBL.Dialect;
using WaahDBL.Metadata;

namespace WaahDBL.Providers.SqlServer
{
    /// <summary>
    /// <b>SQL Server 的「批量插入并原子返回自增 Id」</b>（<see cref="IBulkInsertIdentityDialect"/>，D354）。
    /// <para>
    /// ★ <b>为什么必须多一层 staging</b>：<c>OUTPUT</c> 的行顺序<b>文档明确不保证</b>与
    /// <c>SELECT</c> 一致（并行计划、触发器、约束检查都可能打乱）。所以要从源表带一列
    /// <c>row_no</c> 出来，回填时按它排序 —— 而不是赌返回顺序。
    /// </para>
    /// <list type="number">
    /// <item>建 <c>#stg</c>（<c>SELECT TOP 0</c> 复制目标列 + 一列<b>辅助序号列</b>，名字动态取，见 D359）；</item>
    /// <item><b><c>SqlBulkCopy</c> 灌 <c>#stg</c></b> —— 吞吐保住了（不用放弃它）；</item>
    /// <item>
    /// <c>MERGE INTO target USING (SELECT … FROM #stg) ON 1 = 0</c>
    /// + <c>WHEN NOT MATCHED THEN INSERT …</c>
    /// + <c>OUTPUT INSERTED.id, src.&lt;辅助列&gt; INTO #output</c>；
    /// <para>
    /// ★ <b>为什么是 <c>MERGE</c> 而不是 <c>INSERT … OUTPUT</c></b>（这条是<b>跑出来</b>的）：
    /// <c>INSERT</c> 的 OUTPUT 子句<b>只能引用 <c>INSERTED</c> / <c>DELETED</c></b>，
    /// <b>不能引用 <c>FROM</c> 的别名</b> —— 实测报
    /// <c>The multi-part identifier "src.row_no" could not be bound</c>。
    /// 而 <c>row_no</c> 必须从源表带出来，所以只能借 <c>MERGE</c>（它的 OUTPUT 可引用 <c>USING</c> 源）。
    /// <c>ON 1 = 0</c> 保证全部走插入分支，语义仍是「纯插入」。
    /// </para>
    /// </item>
    /// <item>读 <c>#output</c>，按 <c>row_no</c> 回填（<c>IdentityMatcher.ApplyByRowIndex</c>）。</item>
    /// </list>
    /// <para>
    /// <b>为什么这比「放弃 <c>SqlBulkCopy</c> 直接 <c>INSERT … VALUES</c>」好</b>：
    /// 数据仍然走 <c>SqlBulkCopy</c> 的批量通道（一次网络往返灌完），只有最后一步是
    /// <c>MERGE … SELECT</c>（同库内复制，很快）。大表时差距明显。
    /// 因此 <see cref="BulkPath"/> 报的是 <see cref="BulkPath.StagingMerge"/>，
    /// <b>既不是</b> <see cref="BulkPath.NativeBulk"/> <b>也不是</b> <see cref="BulkPath.MultiRowValues"/>。
    /// </para>
    /// </summary>
    public sealed partial class SqlServerDialect : IBulkInsertIdentityDialect
    {
        /// <inheritdoc />
        public IdentitySource IdentitySource
        {
            get { return IdentitySource.Native; }
        }

        /// <inheritdoc />
        /// <remarks>
        /// ★ 报 <see cref="BulkPath.StagingMerge"/> 而不是 <see cref="BulkPath.MultiRowValues"/>：
        /// 数据是 <c>SqlBulkCopy</c> 灌进 staging 的（<b>不是</b>参数化多行 INSERT），
        /// 只有落目标表那一步是 <c>MERGE … OUTPUT</c>。调用方据此判断吞吐才不会误判。
        /// </remarks>
        public BulkPath PathUsed
        {
            get { return BulkPath.StagingMerge; }
        }

        /// <inheritdoc />
        public IReadOnlyList<long> BulkInsertReturningIdentity(
            DbConnection connection,
            DbTransaction transaction,
            string schema,
            string tableName,
            IList<ColumnInfo> columns,
            IList<object> entities,
            ColumnInfo identityColumn)
        {
            SqlConnection sqlConnection = connection as SqlConnection;
            if (sqlConnection == null)
            {
                throw new NotSupportedException(
                    "SqlServer 方言的批量插入通道要求底层连接是 Microsoft.Data.SqlClient.SqlConnection，"
                    + "实际是 " + connection.GetType().FullName + "。请用 SqlConnection 作为连接工厂。",
                    "批量插入",
                    DialectName,
                    null);
            }

            if (columns == null || columns.Count == 0)
            {
                throw new ArgumentException("columns 不能为空。", "columns");
            }

            if (entities == null || entities.Count == 0)
            {
                throw new ArgumentException("entities 不能为空。", "entities");
            }

            if (identityColumn == null)
            {
                throw new ArgumentNullException("identityColumn");
            }

            string destination = QualifiedTableName.Render(this, schema, tableName);
            string stagingTable = "#stg_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string outputTable = "#out_" + Guid.NewGuid().ToString("N").Substring(0, 8);

            // ★ D359：<b>辅助列名不能写死 <c>row_no</c></b>。用户表里真有一列叫 <c>row_no</c> 时，
            //   <c>SELECT TOP 0 …</c> 已经把同名列复制进 staging，再 <c>ALTER TABLE ADD row_no</c>
            //   会报「列名在表中必须唯一」—— 失败虽响，但这个能力本可以正常提供。
            //   与用户列求差（忽略大小写：SQL Server 默认排序规则下 `ROW_NO` 与 `row_no` 同列）。
            string rowNoColumn = ResolveHelperColumnName(columns, "__waahdbl_row_no");

            SqlTransaction sqlTransaction = transaction as SqlTransaction;

            try
            {
                // 1. 建 staging：复制目标列的结构（TOP 0 不复制数据），再加 row_no。
                System.Text.StringBuilder columnList = new System.Text.StringBuilder();
                for (int i = 0; i < columns.Count; i++)
                {
                    if (i > 0)
                    {
                        columnList.Append(", ");
                    }

                    columnList.Append(QuoteIdentifier(columns[i].ColumnName));
                }

                Execute(sqlConnection, sqlTransaction, "SELECT TOP 0 " + columnList + " INTO " + stagingTable + " FROM " + destination);
                Execute(sqlConnection, sqlTransaction,
                    "ALTER TABLE " + stagingTable + " ADD " + QuoteIdentifier(rowNoColumn) + " int NOT NULL");

                // 2. SqlBulkCopy 灌 staging（含 row_no）。
                using (SqlBulkCopy bulk = new SqlBulkCopy(
                    sqlConnection,
                    SqlBulkCopyOptions.Default,
                    sqlTransaction))
                {
                    bulk.DestinationTableName = stagingTable;

                    for (int i = 0; i < columns.Count; i++)
                    {
                        bulk.ColumnMappings.Add(columns[i].ColumnName, columns[i].ColumnName);
                    }

                    bulk.ColumnMappings.Add(rowNoColumn, rowNoColumn);

                    bulk.WriteToServer(BuildDataTableWithRowNo(columns, entities, rowNoColumn));
                }

                // 3. 输出表 + INSERT … OUTPUT … SELECT。
                Execute(sqlConnection, sqlTransaction,
                    "CREATE TABLE " + outputTable + " (" + QuoteIdentifier("id") + " bigint NOT NULL, "
                    + QuoteIdentifier(rowNoColumn) + " int NOT NULL)");

                // ★ <b>必须用 MERGE，不能用 INSERT … OUTPUT</b>（这一条是实跑才发现）：
                //   `OUTPUT` 子句只能引用 `INSERTED` / `DELETED`，<b>不能引用 FROM 的别名</b>
                //   （实测报「The multi-part identifier "src.row_no" could not be bound」）。
                //   而 `MERGE` 的 `OUTPUT` <b>可以</b>引用 `USING` 的源表 —— 这是它相对
                //   `INSERT … OUTPUT` 的唯一优势，也正是必须用它的理由。
                //   `ON 1 = 0` 保证全走 INSERT 分支（不做任何匹配/更新）。
                System.Text.StringBuilder selectColumns = new System.Text.StringBuilder();
                for (int i = 0; i < columns.Count; i++)
                {
                    if (i > 0)
                    {
                        selectColumns.Append(", ");
                    }

                    selectColumns.Append("s.").Append(QuoteIdentifier(columns[i].ColumnName));
                }

                System.Text.StringBuilder insert = new System.Text.StringBuilder();
                insert.Append("MERGE INTO ").Append(destination).Append(" AS t ");
                insert.Append("USING ").Append(stagingTable).Append(" AS s ");
                insert.Append("ON 1 = 0 ");
                insert.Append("WHEN NOT MATCHED BY TARGET THEN INSERT (").Append(columnList).Append(") ");
                insert.Append("VALUES (").Append(selectColumns).Append(") ");
                insert.Append("OUTPUT INSERTED.").Append(QuoteIdentifier(identityColumn.ColumnName))
                    .Append(", s.").Append(QuoteIdentifier(rowNoColumn))
                    .Append(" INTO ").Append(outputTable)
                    .Append(" (").Append(QuoteIdentifier("id")).Append(", ").Append(QuoteIdentifier(rowNoColumn)).Append(");");

                Execute(sqlConnection, sqlTransaction, insert.ToString());

                // 4. 读回 (id, row_no)。
                List<long> ids = new List<long>(entities.Count);
                List<int> rowIndexes = new List<int>(entities.Count);

                using (SqlCommand read = sqlConnection.CreateCommand())
                {
                    read.Transaction = sqlTransaction;
                    read.CommandText = "SELECT " + QuoteIdentifier("id") + ", " + QuoteIdentifier(rowNoColumn)
                        + " FROM " + outputTable;

                    using (DbDataReader reader = read.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            ids.Add(Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture));
                            rowIndexes.Add(Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture));
                        }
                    }
                }

                // 5. 按 row_no 还原顺序（★ 不依赖 OUTPUT 的返回顺序，那是文档明确不保证的）。
                //   ★ 这里不调 `IdentityMatcher`（它在 WaahDBL 程序集里是 internal）——
                //     方言只负责「按 row_no 排好序返回」，位置回填由上层的 ApplyByIndex 做。
                //     两份判据（重复 / 缺失）必须在这里保留，否则「OUTPUT 漏了一行」会被静默吞掉。
                long[] ordered = new long[entities.Count];
                bool[] seen = new bool[entities.Count];

                for (int i = 0; i < rowIndexes.Count; i++)
                {
                    int index = rowIndexes[i];
                    if (index < 0 || index >= entities.Count)
                    {
                        throw new InvalidOperationException(
                            "OUTPUT 返回的 " + rowNoColumn + "（" + index.ToString(CultureInfo.InvariantCulture)
                            + "）越界 [0, " + entities.Count.ToString(CultureInfo.InvariantCulture) + ")。");
                    }

                    if (seen[index])
                    {
                        throw new InvalidOperationException(
                            "OUTPUT 返回的 " + rowNoColumn + "=" + index.ToString(CultureInfo.InvariantCulture)
                            + " 出现了两次 —— 无法按位置回填。");
                    }

                    seen[index] = true;
                    ordered[index] = ids[i];
                }

                for (int i = 0; i < seen.Length; i++)
                {
                    if (!seen[i])
                    {
                        throw new InvalidOperationException(
                            "第 " + i.ToString(CultureInfo.InvariantCulture)
                            + " 行没有出现在 OUTPUT 结果里 —— 无法回填。");
                    }
                }

                return ordered;
            }
            finally
            {
                // 清理：失败也要删（临时表随连接消失，但显式删更干净）。
                try
                {
                    Execute(sqlConnection, sqlTransaction, "DROP TABLE IF EXISTS " + outputTable);
                    Execute(sqlConnection, sqlTransaction, "DROP TABLE IF EXISTS " + stagingTable);
                }
                catch
                {
                    // 清理失败不覆盖原始异常。
                }
            }
        }

        private static void Execute(SqlConnection connection, SqlTransaction transaction, string sql)
        {
            using (SqlCommand command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = sql;
                command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// 挑一个<b>不与业务列冲突</b>的辅助列名（D359）：从 <paramref name="preferred"/> 起，
        /// 撞了就加下划线。忽略大小写 —— SQL Server 默认排序规则下 <c>ROW_NO</c> 与 <c>row_no</c> 是同一列。
        /// </summary>
        private static string ResolveHelperColumnName(IList<ColumnInfo> columns, string preferred)
        {
            string candidate = preferred;

            while (true)
            {
                bool taken = false;
                for (int i = 0; i < columns.Count; i++)
                {
                    if (string.Equals(columns[i].ColumnName, candidate, StringComparison.OrdinalIgnoreCase))
                    {
                        taken = true;
                        break;
                    }
                }

                if (!taken)
                {
                    return candidate;
                }

                candidate = candidate + "_";
            }
        }

        /// <summary>业务列 + 辅助序号列（<paramref name="rowNoColumn"/>）的 <c>DataTable</c>（灌 staging 用）。</summary>
        private static DataTable BuildDataTableWithRowNo(
            IList<ColumnInfo> columns, IList<object> entities, string rowNoColumn)
        {
            DataTable table = new DataTable();

            for (int i = 0; i < columns.Count; i++)
            {
                // ★ D358：列类型必须取 ProviderType（转换后的类型），不能取 Property.PropertyType（模型类型）。
                //   取值那行走 Normalize(column, value) —— 它已经调过 Converter.ToProvider。
                //   两处各取一边就是「列是 string、值是 byte[]」⇒ Rows.Add 抛 InvalidCastException。
                Type propertyType = columns[i].ProviderType;
                Type dataType = Nullable.GetUnderlyingType(propertyType) ?? propertyType;

                // ★ 与 D341 的 NormalizeType 同口径（uint → long / 窄整数 → int / ulong → decimal）。
                dataType = BulkValueNormalizer.NormalizeType(dataType);

                table.Columns.Add(columns[i].ColumnName, dataType);
            }

            table.Columns.Add(rowNoColumn, typeof(int));

            for (int e = 0; e < entities.Count; e++)
            {
                DataRow row = table.NewRow();
                for (int c = 0; c < columns.Count; c++)
                {
                    object value = columns[c].Property.GetValue(entities[e], null);

                    // ★ D341/D342：与 PG / Oracle / MySQL 走同一个归一入口。
                    value = BulkValueNormalizer.Normalize(columns[c], value);

                    row[c] = value ?? DBNull.Value;
                }

                row[columns.Count] = e;
                table.Rows.Add(row);
            }

            return table;
        }
    }
}
