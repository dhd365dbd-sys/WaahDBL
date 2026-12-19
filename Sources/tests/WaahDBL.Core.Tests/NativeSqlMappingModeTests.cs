using System;
using System.Collections.Generic;
using System.Data;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 手写 SQL 的覆盖策略（D199）：<see cref="SqlMappingMode.Strict"/>（默认）与
    /// <see cref="SqlMappingMode.Partial"/>（显式部分映射）。
    /// <para>
    /// 严格模式的两条守卫在 D196 已钉住（多列 / 少列都抛）；这里只证明：
    /// ① 部分映射是<b>显式选择</b>的结果，不是默认行为；
    /// ② 选了它也<b>不会</b>绕过数据级守卫（NULL 写进非空值类型仍然抛）。
    /// </para>
    /// </summary>
    public class NativeSqlMappingModeTests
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

        [Fact]
        public void Partial_少列不抛_缺列保持default()
        {
            FakeConnection connection = new FakeConnection();
            DataTable table = BuildTable("Id");
            table.Rows.Add("1");
            connection.ReaderResult = table;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<NativeSqlQtyRow> rows = db.Ado.SqlQuery<NativeSqlQtyRow>(
                    "SELECT Id FROM t", null, SqlMappingMode.Partial);

                Assert.Single(rows);
                Assert.Equal(1, rows[0].Id);
                Assert.Equal(0m, rows[0].Qty);   // 显式选择：缺列留 default
            }
        }

        [Fact]
        public void Partial_多列忽略_不抛()
        {
            FakeConnection connection = new FakeConnection();
            DataTable table = BuildTable("Id", "unknown_col");
            table.Rows.Add("1", "x");
            connection.ReaderResult = table;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<NativeSqlQtyRow> rows = db.Ado.SqlQuery<NativeSqlQtyRow>(
                    "SELECT Id, unknown_col FROM t", null, SqlMappingMode.Partial);

                Assert.Single(rows);
                Assert.Equal(1, rows[0].Id);
            }
        }

        [Fact]
        public void 默认仍是严格_少列抛且报文指向Partial()
        {
            FakeConnection connection = new FakeConnection();
            DataTable table = BuildTable("Id");
            table.Rows.Add("1");
            connection.ReaderResult = table;

            using (WaahDBLContext db = CreateContext(connection))
            {
                TypeMappingException ex = Assert.Throws<TypeMappingException>(delegate
                {
                    db.Ado.SqlQuery<NativeSqlQtyRow>("SELECT Id FROM t");
                });

                Assert.Contains("Qty", ex.Message);
                Assert.Contains("SqlMappingMode.Partial", ex.Message);
            }
        }

        [Fact]
        public void Partial_不绕过NULL守卫()
        {
            FakeConnection connection = new FakeConnection();
            DataTable table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Rows.Add(DBNull.Value);
            connection.ReaderResult = table;

            using (WaahDBLContext db = CreateContext(connection))
            {
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.Ado.SqlQuery<NativeSqlQtyRow>("SELECT Id FROM t", null, SqlMappingMode.Partial);
                });
            }
        }

        [Fact]
        public async System.Threading.Tasks.Task Partial_异步重载同语义()
        {
            FakeConnection connection = new FakeConnection();
            DataTable table = BuildTable("Id");
            table.Rows.Add("9");
            connection.ReaderResult = table;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<NativeSqlQtyRow> rows = await db.Ado.SqlQueryAsync<NativeSqlQtyRow>(
                    "SELECT Id FROM t", null, SqlMappingMode.Partial);

                Assert.Single(rows);
                Assert.Equal(9, rows[0].Id);
                Assert.Equal(0m, rows[0].Qty);
            }
        }

        // ───────────────── Proc.Query<T>(mode)：D199 的存储过程入口 ─────────────────

        [Fact]
        public void Proc_Query_Partial_少列不抛()
        {
            FakeConnection connection = new FakeConnection();
            DataTable table = BuildTable("Id");
            table.Rows.Add("3");
            connection.ReaderResult = table;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<NativeSqlQtyRow> rows = db.Ado.Proc("usp_x").Query<NativeSqlQtyRow>(SqlMappingMode.Partial);

                Assert.Single(rows);
                Assert.Equal(3, rows[0].Id);
                Assert.Equal(0m, rows[0].Qty);   // 显式选择：缺列留 default
                Assert.Equal(CommandType.StoredProcedure, connection.LastCommandType);
            }
        }

        [Fact]
        public void Proc_Query_不传mode_仍是严格_少列抛()
        {
            FakeConnection connection = new FakeConnection();
            DataTable table = BuildTable("Id");
            table.Rows.Add("3");
            connection.ReaderResult = table;

            using (WaahDBLContext db = CreateContext(connection))
            {
                WaahDBL.TypeMappingException ex = Assert.Throws<WaahDBL.TypeMappingException>(delegate
                {
                    db.Ado.Proc("usp_x").Query<NativeSqlQtyRow>();
                });

                Assert.Contains("Qty", ex.Message);
                Assert.Contains("SqlMappingMode.Partial", ex.Message);
            }
        }

        [Fact]
        public void Proc_Query_Partial_不绕过NULL守卫()
        {
            FakeConnection connection = new FakeConnection();
            DataTable table = BuildTable("Id");
            table.Rows.Add(DBNull.Value);
            connection.ReaderResult = table;

            using (WaahDBLContext db = CreateContext(connection))
            {
                // Partial 放宽的是「覆盖」，不是「数据能不能装进这个 CLR 类型」。
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.Ado.Proc("usp_x").Query<NativeSqlQtyRow>(SqlMappingMode.Partial);
                });
            }
        }

        [Fact]
        public async System.Threading.Tasks.Task Proc_QueryAsync_Partial_同语义()
        {
            FakeConnection connection = new FakeConnection();
            DataTable table = BuildTable("Id");
            table.Rows.Add("5");
            connection.ReaderResult = table;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<NativeSqlQtyRow> rows = await db.Ado.Proc("usp_x")
                    .QueryAsync<NativeSqlQtyRow>(SqlMappingMode.Partial);

                Assert.Single(rows);
                Assert.Equal(5, rows[0].Id);
                Assert.Equal(0m, rows[0].Qty);
                Assert.True(connection.AsyncReaderCalls > 0, "应走异步读器，而不是同步包一层 Task。");
            }
        }

        [Fact]
        public async System.Threading.Tasks.Task Proc_QueryAsync_不传mode_仍是严格()
        {
            FakeConnection connection = new FakeConnection();
            DataTable table = BuildTable("Id");
            table.Rows.Add("5");
            connection.ReaderResult = table;

            using (WaahDBLContext db = CreateContext(connection))
            {
                await Assert.ThrowsAsync<WaahDBL.TypeMappingException>(async delegate
                {
                    await db.Ado.Proc("usp_x").QueryAsync<NativeSqlQtyRow>();
                });
            }
        }

        [Fact]
        public void Partial_仍按列名映射_大小写不敏感()
        {
            FakeConnection connection = new FakeConnection();
            DataTable table = BuildTable("id", "qty");
            table.Rows.Add("7", "12.5");
            connection.ReaderResult = table;

            using (WaahDBLContext db = CreateContext(connection))
            {
                List<NativeSqlQtyRow> rows = db.Ado.SqlQuery<NativeSqlQtyRow>(
                    "SELECT id, qty FROM t", null, SqlMappingMode.Partial);

                Assert.Single(rows);
                Assert.Equal(7, rows[0].Id);
                Assert.Equal(12.5m, rows[0].Qty);
            }
        }
    }
}
