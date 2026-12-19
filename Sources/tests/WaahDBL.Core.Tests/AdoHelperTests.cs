using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using WaahDBL.Dialect;
using WaahDBL.Execution;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <c>db.Ado</c> 的 Microsoft SqlHelper 风格方法族（主计划 §5.6）—— <b>Core 层</b>验证。
    /// <para>
    /// 这一层能验的东西：命令怎么建（类型 / 参数名 / 超时 / 事务）、结果怎么物化（表名 / 列 / 行状态）、
    /// 参数怎么从 <see cref="DataRow"/> 取值、异常怎么抛。验不了的（多结果集、真实类型转换、
    /// XML 流）交给 <c>WaahDBL.RealDb.Tests/26-Ado</c>。
    /// </para>
    /// </summary>
    public class AdoHelperTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        private static DataTable BuildTable(params string[] columns)
        {
            DataTable table = new DataTable();
            for (int i = 0; i < columns.Length; i++)
            {
                table.Columns.Add(columns[i], typeof(string));
            }

            return table;
        }

        // ───────────────────────────── 执行 ─────────────────────────────

        [Fact]
        public void ExecuteNonQuery_返回影响行数并发出SQL()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 7;

            using (WaahDBLContext db = CreateContext(connection))
            {
                int affected = db.Ado.ExecuteNonQuery(
                    "UPDATE t SET a = @a WHERE id = @id",
                    new ParameterSpec("@a", 1, DbType.Int32, null, null, null),
                    new ParameterSpec("@id", 2, DbType.Int32, null, null, null));

                Assert.Equal(7, affected);
                Assert.Equal("UPDATE t SET a = @a WHERE id = @id", connection.LastSql);
            }
        }

        [Fact]
        public void ExecuteNonQuery_存储过程_命令类型为StoredProcedure()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                db.Ado.ExecuteNonQuery(CommandType.StoredProcedure, "usp_x",
                    new ParameterSpec("@sn", "s1", DbType.String, 20, null, null));

                Assert.Equal(CommandType.StoredProcedure, connection.LastCommandType);
                Assert.Equal("usp_x", connection.LastSql);
            }
        }

        [Fact]
        public void ExecuteScalar_DBNull归一为null()
        {
            FakeConnection connection = new FakeConnection();
            connection.ScalarResult = DBNull.Value;

            using (WaahDBLContext db = CreateContext(connection))
            {
                // 与 SqlScalar<T> 的区别就在这里：那边是强类型 + NULL 守卫，
                // 这边不转换、不守卫，NULL 归一成 null 而不是 DBNull。
                Assert.Null(db.Ado.ExecuteScalar("SELECT qty FROM t WHERE id = 9"));
            }
        }

        /// <summary>
        /// <b><c>ExecuteScalarRaw</c> 不做归一</b>：驱动给 <see cref="DBNull"/> 就还 <see cref="DBNull"/>（P37）。
        /// <para>
        /// 这是它与 <see cref="WaahDBL.Ado.ExecuteScalar(System.Data.CommandType, string, WaahDBL.ParameterSpec[])"/>
        /// 的唯一差别 —— 归一之后「没有行」和「首列是 NULL」就分不开了。
        /// </para>
        /// </summary>
        [Fact]
        public void ExecuteScalarRaw_DBNull原样返回()
        {
            FakeConnection connection = new FakeConnection();
            connection.ScalarResult = DBNull.Value;

            using (WaahDBLContext db = CreateContext(connection))
            {
                Assert.Same(DBNull.Value,
                    db.Ado.ExecuteScalarRaw("SELECT qty FROM t WHERE id = 9"));
            }
        }

        /// <summary><c>ExecuteScalarRaw</c>：「没有行」时驱动给 <c>null</c>，原样透出（P37）。</summary>
        [Fact]
        public void ExecuteScalarRaw_无行返回null()
        {
            // ScalarResult 默认就是 null —— 模拟驱动「结果集为空」
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                Assert.Null(db.Ado.ExecuteScalarRaw("SELECT qty FROM t WHERE id = 9"));
            }
        }

        /// <summary>
        /// 两个标量方法<b>共用同一条执行路径</b>（P37）：各发一次命令，SqlLog 里就是两条同名 SQL。
        /// <para>
        /// 盯的是「归一只有一处」—— 若将来有人给 Raw 另写一份执行体，这里会变成三条日志或漏发 OUT 回写。
        /// </para>
        /// </summary>
        [Fact]
        public void ExecuteScalar与Raw_共用执行路径()
        {
            FakeConnection connection = new FakeConnection();
            connection.ScalarResult = DBNull.Value;

            using (WaahDBLContext db = CreateContext(connection))
            {
                db.Ado.ExecuteScalar("SELECT qty FROM t");
                db.Ado.ExecuteScalarRaw("SELECT qty FROM t");

                Assert.Equal(2, connection.SqlLog.Count);
                Assert.Equal("SELECT qty FROM t", connection.SqlLog[0]);
                Assert.Equal("SELECT qty FROM t", connection.SqlLog[1]);
            }
        }

        [Fact]
        public void ExecuteScalar_有值原样返回()
        {
            FakeConnection connection = new FakeConnection();
            connection.ScalarResult = 42;

            using (WaahDBLContext db = CreateContext(connection))
            {
                object value = db.Ado.ExecuteScalar("SELECT COUNT(*) FROM t");
                Assert.Equal(42, Convert.ToInt32(value));
            }
        }

        [Fact]
        public void ExecuteDataTable_列与行值()
        {
            FakeConnection connection = new FakeConnection();
            DataTable source = BuildTable("id", "name");
            source.Rows.Add("1", "one");
            source.Rows.Add("2", "two");
            connection.ReaderResult = source;

            using (WaahDBLContext db = CreateContext(connection))
            {
                DataTable table = db.Ado.ExecuteDataTable("SELECT id, name FROM t");

                Assert.Equal("Table", table.TableName);
                Assert.Equal(2, table.Columns.Count);
                Assert.Equal(2, table.Rows.Count);
                Assert.Equal("1", table.Rows[0]["id"]);
                Assert.Equal("two", table.Rows[1]["name"]);
            }
        }

        /// <summary>
        /// <b>物化出来的行必须是 <c>Unchanged</c></b>（数据来自库，不是"待插入的新行"）。
        /// <para>
        /// 这条盯的是一个真实踩过的坑：手工 <c>Rows.Add</c> 建出来的行状态是 <c>Added</c>，
        /// 于是 <c>FillDataset</c> 读完直接 <c>UpdateDataset</c> 会把整表当新行 INSERT（五库全撞主键）。
        /// </para>
        /// </summary>
        [Fact]
        public void ExecuteDataTable_行状态是Unchanged而不是Added()
        {
            FakeConnection connection = new FakeConnection();
            DataTable source = BuildTable("id");
            source.Rows.Add("1");
            connection.ReaderResult = source;

            using (WaahDBLContext db = CreateContext(connection))
            {
                DataTable table = db.Ado.ExecuteDataTable("SELECT id FROM t");

                Assert.Equal(DataRowState.Unchanged, table.Rows[0].RowState);

                // 原值也可读（UpdateDataset 的 WHERE 就靠它）
                Assert.Equal("1", table.Rows[0]["id", DataRowVersion.Original]);
            }
        }

        [Fact]
        public void ExecuteReader_读完后可继续用同一上下文()
        {
            FakeConnection connection = new FakeConnection();
            DataTable source = BuildTable("id");
            source.Rows.Add("1");
            connection.ReaderResult = source;

            using (WaahDBLContext db = CreateContext(connection))
            {
                using (DbDataReader reader = db.Ado.ExecuteReader("SELECT id FROM t"))
                {
                    Assert.True(reader.Read());
                    Assert.Equal("1", reader.GetValue(0));
                }

                // 读器已释放 ⇒ 下一条命令照常执行（单连接下若读器没关，真驱动会直接拒绝）。
                Assert.Equal(0, db.Ado.ExecuteNonQuery("DELETE FROM t"));
            }
        }

        /// <summary>
        /// <b>异步取读器失败时，命令也要走 <c>DisposeAsync()</c></b>（P37）。
        /// <para>
        /// <c>ExecuteReaderCoreAsync</c> 的 catch 分支原先调同步 <c>Dispose()</c> ——
        /// 在一个异步方法里混入可能阻塞的同步释放，与该方法其余部分（<c>reader.DisposeAsync</c>）不一致。
        /// </para>
        /// </summary>
        [Fact]
        public async System.Threading.Tasks.Task 异步取读器失败_命令走异步释放()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderThrows = new InvalidOperationException("模拟连接断开");

            using (WaahDBLContext db = CreateContext(connection))
            {
                await Assert.ThrowsAsync<InvalidOperationException>(
                    async delegate { await db.Ado.ExecuteReaderAsync(CommandType.Text, "SELECT id FROM t"); });

                // 只有真走了 DisposeAsync 才会加这个计数（同步 Dispose 只加 CommandDisposeCount）。
                Assert.Equal(1, connection.CommandAsyncDisposeCount);
            }
        }

        // ───────────────────────────── CreateCommand ─────────────────────────────

        [Fact]
        public void CreateCommand_参数名归一为方言前缀()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                using (DbCommand command = db.Ado.CreateCommand(
                    "SELECT * FROM t WHERE a = @a",
                    new ParameterSpec(":a", 1, DbType.Int32, null, null, null)))
                {
                    // 调用方写 :a 或 @a 都行 —— 统一成方言前缀（TestDialect 是 @）。
                    // 不归一的话 Oracle 上会「文本翻成 :a、参数名还是 @a」⇒ 参数未绑定。
                    Assert.Equal("@a", command.Parameters[0].ParameterName);
                    Assert.Equal(1, command.Parameters[0].Value);
                }
            }
        }

        [Fact]
        public void CreateCommand_自动挂当前事务()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            using (WaahDBLTransaction transaction = db.BeginTransaction())
            {
                using (DbCommand command = db.Ado.CreateCommand("DELETE FROM t"))
                {
                    // 命令必须在**创建时**就挂上事务（而不是执行时才挂）：
                    // 否则一旦这条命令被交给别的执行路径（如 UpdateDataset），就跑到事务外了。
                    Assert.NotNull(command.Transaction);
                    Assert.Same(connection.ActiveTransaction, command.Transaction);

                    command.ExecuteNonQuery();
                    Assert.Same(command.Transaction, connection.LastCommandTransaction);
                }

                transaction.Rollback();
            }
        }

        [Fact]
        public void CreateCommand_文本为null_抛()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                Assert.Throws<ArgumentNullException>(delegate { db.Ado.CreateCommand((string)null); });
            }
        }

        [Fact]
        public void CreateCommand_参数规格里出现null项_抛并指出序号()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                ArgumentException error = Assert.Throws<ArgumentException>(delegate
                {
                    db.Ado.CreateCommand("SELECT 1", new ParameterSpec("@a", 1, DbType.Int32, null, null, null), null);
                });

                Assert.Contains("第 1 项", error.Message);
            }
        }

        // ───────────────────────────── FillDataset ─────────────────────────────

        [Fact]
        public void FillDataset_未给表名_抛而不是默默用默认名()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                ArgumentException error = Assert.Throws<ArgumentException>(delegate
                {
                    db.Ado.FillDataset(new DataSet(), new string[0], CommandType.Text, "SELECT 1");
                });

                Assert.Contains("表名", error.Message);
            }
        }

        [Fact]
        public void FillDataset_按表名填充()
        {
            FakeConnection connection = new FakeConnection();
            DataTable source = BuildTable("id");
            source.Rows.Add("1");
            connection.ReaderResult = source;

            using (WaahDBLContext db = CreateContext(connection))
            {
                DataSet dataSet = new DataSet();
                db.Ado.FillDataset(dataSet, new string[] { "orders" }, CommandType.Text, "SELECT id FROM t");

                Assert.Single(dataSet.Tables);
                Assert.Equal("orders", dataSet.Tables[0].TableName);
                Assert.Equal("1", dataSet.Tables[0].Rows[0]["id"]);
            }
        }

        // ───────────────────────────── UpdateDataset ─────────────────────────────

        private static DataTable BuildChangeSet()
        {
            DataTable table = new DataTable("t");
            table.Columns.Add("id", typeof(int));
            table.Columns.Add("name", typeof(string));

            table.Rows.Add(1, "one");
            table.Rows.Add(2, "two");
            table.AcceptChanges();              // 从"库里读回来"的状态

            table.Rows[0]["name"] = "changed";  // Modified
            table.Rows[1].Delete();             // Deleted
            table.Rows.Add(3, "three");         // Added
            return table;
        }

        [Fact]
        public void UpdateDataset_三种行状态各走一条命令_且取对了值()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            DataSet dataSet = new DataSet();
            dataSet.Tables.Add(BuildChangeSet());

            using (WaahDBLContext db = CreateContext(connection))
            using (DbCommand insert = db.Ado.CreateCommand("INSERT INTO t (id, name) VALUES (@id, @name)",
                       new ParameterSpec("@id", null, DbType.Int32, null, null, null),
                       new ParameterSpec("@name", null, DbType.String, 10, null, null)))
            using (DbCommand delete = db.Ado.CreateCommand("DELETE FROM t WHERE id = @id",
                       new ParameterSpec("@id", null, DbType.Int32, null, null, null)))
            using (DbCommand update = db.Ado.CreateCommand("UPDATE t SET name = @name WHERE id = @id",
                       new ParameterSpec("@name", null, DbType.String, 10, null, null),
                       new ParameterSpec("@id", null, DbType.Int32, null, null, null)))
            {
                update.Parameters[1].SourceVersion = DataRowVersion.Original;

                int affected = db.Ado.UpdateDataset(insert, delete, update, dataSet, "t");

                Assert.Equal(3, affected);

                // ① 顺序 = 行在表里的顺序（Modified → Deleted → Added）
                Assert.Equal(3, connection.SqlLog.Count);
                Assert.StartsWith("UPDATE", connection.SqlLog[0]);
                Assert.StartsWith("DELETE", connection.SqlLog[1]);
                Assert.StartsWith("INSERT", connection.SqlLog[2]);

                // ② 取值的版本：Modified 的 WHERE 用原值、SET 用当前值
                Assert.Equal(1, update.Parameters[1].Value);      // @id ← Original
                Assert.Equal("changed", update.Parameters[0].Value); // @name ← Current

                // ③ ★ Deleted 行：Current 版本读不到，必须自动退回 Original。
                //    不退回就是抛 DeletedRowInaccessibleException（SQLite 上实测踩到）。
                Assert.Equal(2, delete.Parameters[0].Value);

                // ④ Added 行
                Assert.Equal(3, insert.Parameters[0].Value);
                Assert.Equal("three", insert.Parameters[1].Value);

                // ⑤ 全部行已被接受 ⇒ 再跑一遍不会再写任何东西
                Assert.Equal(0, db.Ado.UpdateDataset(insert, delete, update, dataSet, "t"));
                Assert.Equal(DataRowState.Unchanged, dataSet.Tables["t"].Rows[0].RowState);
            }
        }

        [Fact]
        public void UpdateDataset_没有改动时不发命令()
        {
            FakeConnection connection = new FakeConnection();

            DataTable table = new DataTable("t");
            table.Columns.Add("id", typeof(int));
            table.Rows.Add(1);
            table.AcceptChanges();

            DataSet dataSet = new DataSet();
            dataSet.Tables.Add(table);

            using (WaahDBLContext db = CreateContext(connection))
            {
                Assert.Equal(0, db.Ado.UpdateDataset(null, null, null, dataSet, "t"));
                Assert.Empty(connection.SqlLog);
            }
        }

        [Fact]
        public void UpdateDataset_缺对应命令_抛并指出行号()
        {
            FakeConnection connection = new FakeConnection();

            DataTable table = new DataTable("t");
            table.Columns.Add("id", typeof(int));
            table.Rows.Add(1);
            table.AcceptChanges();
            table.Rows.Add(2);      // Added，但没有 insert 命令

            DataSet dataSet = new DataSet();
            dataSet.Tables.Add(table);

            using (WaahDBLContext db = CreateContext(connection))
            {
                InvalidOperationException error = Assert.Throws<InvalidOperationException>(delegate
                {
                    db.Ado.UpdateDataset(null, null, null, dataSet, "t");
                });

                Assert.Contains("Added", error.Message);
                Assert.Contains("null", error.Message);
            }
        }

        [Fact]
        public void UpdateDataset_表名不存在_抛并列出已有表()
        {
            FakeConnection connection = new FakeConnection();

            DataSet dataSet = new DataSet();
            dataSet.Tables.Add(new DataTable("actual"));

            using (WaahDBLContext db = CreateContext(connection))
            {
                ArgumentException error = Assert.Throws<ArgumentException>(delegate
                {
                    db.Ado.UpdateDataset(null, null, null, dataSet, "missing");
                });

                Assert.Contains("missing", error.Message);
                Assert.Contains("actual", error.Message);
            }
        }

        // ───────────────────────────── 其他 ─────────────────────────────

        [Fact]
        public void ExecuteXmlReader_方言不支持_抛并点明是SQLServer专有()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                NotSupportedException error = Assert.Throws<NotSupportedException>(delegate
                {
                    db.Ado.ExecuteXmlReader("SELECT 1 FOR XML AUTO");
                });

                Assert.Contains("SQL Server", error.Message);

                // 关键：拒绝发生在**发出 SQL 之前**（不是跑完才报）。
                Assert.Empty(connection.SqlLog);
            }
        }

        [Fact]
        public void Ado_上下文释放后调用_抛()
        {
            FakeConnection connection = new FakeConnection();

            WaahDBLContext db = CreateContext(connection);
            Ado ado = db.Ado;
            db.Dispose();

            Assert.Throws<ObjectDisposedException>(delegate { ado.SqlScalar<int>("SELECT 1"); });
            Assert.Throws<ObjectDisposedException>(delegate { ado.ExecuteNonQuery("DELETE FROM t"); });
            Assert.Throws<ObjectDisposedException>(delegate { ado.Proc("usp_x"); });
        }

        [Fact]
        public void Proc_空名_抛()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                Assert.Throws<ArgumentNullException>(delegate { db.Ado.Proc(string.Empty); });
            }
        }
    }
}
