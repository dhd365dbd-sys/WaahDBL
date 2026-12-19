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
    /// <b>参数方向与输出参数回写</b>（<c>ParameterSpec.Direction</c>）—— Core 层验证。
    /// <para>
    /// 这一层验的是「规格 ↔ 驱动参数 ↔ 回写」这条链：方向有没有真的落到 <c>DbParameter</c>、
    /// 执行后有没有把值拷回规格、查询类是不是<b>等读器关闭</b>才拷、重复释放会不会覆盖。
    /// 真实存储过程由 <c>WaahDBL.RealDb.Tests/29-OutputParameter</c> 覆盖。
    /// </para>
    /// </summary>
    public class OutputParameterTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        /// <summary>造一条带一个 OUT 参数的命令（读器装饰器的直接验收用）。</summary>
        private static DbCommand CreateProbeCommand(FakeConnection connection, out DbParameter parameter)
        {
            DbCommand command = connection.CreateCommand();
            parameter = command.CreateParameter();
            parameter.ParameterName = "@total";
            parameter.Direction = ParameterDirection.Output;
            parameter.Value = DBNull.Value;
            command.Parameters.Add(parameter);
            return command;
        }

        private static DataTable OneRowTable()
        {
            DataTable table = new DataTable();
            table.Columns.Add("Id", typeof(int));
            table.Rows.Add(1);
            return table;
        }

        // ─────────────────────────── 方向真的落到驱动参数上 ───────────────────────────

        [Fact]
        public void 方向_输出参数落到DbParameter上()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            using (DbCommand command = db.Ado.CreateCommand(
                CommandType.StoredProcedure, "usp_x",
                ParameterSpec.Input("@a", 1, DbType.Int32),
                ParameterSpec.Output("@total", DbType.Int64)))
            {
                Assert.Equal(ParameterDirection.Input, command.Parameters[0].Direction);
                Assert.Equal(ParameterDirection.Output, command.Parameters[1].Direction);

                // 输出参数「没有值」也要绑成 DBNull（裸 null 会被驱动拒绝）
                Assert.Equal(DBNull.Value, command.Parameters[1].Value);
            }
        }

        /// <summary>
        /// <b>开着语句级 AOP 时照样回写</b>：命令被 <c>AopDbCommand</c> 包了一层，
        /// 回写读的是包装对象的 <c>Parameters</c> —— 它必须真转发到内层集合，
        /// 否则「挂了 AOP 就再也拿不到 OUT 参数」，而且不会有任何报错。
        /// </summary>
        [Fact]
        public void 开着AOP时_输出参数照样回写()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;
            connection.OutputParameterValue = 42L;

            using (WaahDBLContext db = CreateContext(connection))
            {
                int executed = 0;
                db.Aop.Executed += delegate(object s, AopExecutedEventArgs e) { executed++; };

                ParameterSpec total = ParameterSpec.Output("@total", DbType.Int64);
                db.Ado.ExecuteNonQuery(CommandType.StoredProcedure, "usp_x", total);

                Assert.Equal(1, executed);       // 确认命令真的被包装了
                Assert.Equal(42L, total.Value);
            }
        }

        [Fact]
        public void 方向_默认仍是输入_老代码不受影响()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            using (DbCommand command = db.Ado.CreateCommand(
                "SELECT 1", new ParameterSpec("@p", 1, DbType.Int32, null, null, null)))
            {
                Assert.Equal(ParameterDirection.Input, command.Parameters[0].Direction);
            }
        }

        // ─────────────────────────── 非查询：执行后立即回写 ───────────────────────────

        [Fact]
        public void ExecuteNonQuery_输出参数执行后回写到规格()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;
            connection.OutputParameterValue = 42L;   // 驱动回填的值

            using (WaahDBLContext db = CreateContext(connection))
            {
                ParameterSpec total = ParameterSpec.Output("@total", DbType.Int64);

                db.Ado.ExecuteNonQuery(CommandType.StoredProcedure, "usp_x",
                    ParameterSpec.Input("@a", 1, DbType.Int32), total);

                Assert.Equal(42L, total.Value);
            }
        }

        /// <summary>驱动回填 <c>DBNull</c> 时，规格里归一成 <c>null</c>（与 AOP 参数快照同口径）。</summary>
        [Fact]
        public void 输出参数_NULL回写成null而不是DBNull()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;
            connection.OutputParameterValue = DBNull.Value;

            using (WaahDBLContext db = CreateContext(connection))
            {
                ParameterSpec total = ParameterSpec.Output("@total", DbType.Int64);

                db.Ado.ExecuteNonQuery(CommandType.StoredProcedure, "usp_x", total);

                Assert.Null(total.Value);
            }
        }

        [Fact]
        public void 输入参数不被回写()
        {
            FakeConnection connection = new FakeConnection();

            DbParameter parameter;
            using (DbCommand command = CreateProbeCommand(connection, out parameter))
            {
                // 这条规格是「输入」——驱动不该、也不会为它算输出，但**命令里的值可能被驱动改写**
                // （类型归一、精度调整等）。框架只按方向决定拷不拷，不能一律覆盖。
                ParameterSpec input = ParameterSpec.Input("@total", 1, DbType.Int64);

                using (DbDataReader inner = new DataTableReader(OneRowTable()))
                using (DbDataReader reader = new OutputParameterReader(inner, command, new[] { input }, null))
                {
                    parameter.Value = 999L;   // 模拟驱动改写了命令参数的值

                    Assert.True(reader.Read());
                }

                Assert.Equal(1, input.Value);
            }
        }

        [Fact]
        public void ExecuteScalar_也回写输出参数()
        {
            FakeConnection connection = new FakeConnection();
            connection.ScalarResult = 7;
            connection.OutputParameterValue = "out-value";

            using (WaahDBLContext db = CreateContext(connection))
            {
                ParameterSpec outText = ParameterSpec.Output("@name", DbType.String, 50);

                object scalar = db.Ado.ExecuteScalar(CommandType.StoredProcedure, "usp_x", outText);

                Assert.Equal(7, scalar);
                Assert.Equal("out-value", outText.Value);
            }
        }

        [Fact]
        public void ExecuteDataTable_也回写输出参数()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = OneRowTable();
            connection.OutputParameterValue = 3L;

            using (WaahDBLContext db = CreateContext(connection))
            {
                ParameterSpec total = ParameterSpec.Output("@total", DbType.Int64);

                DataTable table = db.Ado.ExecuteDataTable(CommandType.StoredProcedure, "usp_x", total);

                Assert.Equal(1, table.Rows.Count);
                Assert.Equal(3L, total.Value);
            }
        }

        // ─────────────────────────── 查询：等读器关闭 ───────────────────────────

        /// <summary>
        /// <b>读器关闭前不许回写</b>：那时服务端还没算完，驱动给的是初值 ——
        /// 提前拷会造出「看起来回写成功、值其实是错的」，这是最难查的一类错。
        /// <para>
        /// 这里直接构造装饰器（而不是经 <c>db.Ado.ExecuteReader</c>），因为要**同时**
        /// 断言「驱动参数已有值」与「规格还没被写」—— 这两件事分别属于驱动和框架，
        /// 只有把参数对象握在手里才能分辨。
        /// </para>
        /// </summary>
        [Fact]
        public void 读器_关闭前不回写_关闭后才回写()
        {
            FakeConnection connection = new FakeConnection();

            DbParameter parameter;
            using (DbCommand command = CreateProbeCommand(connection, out parameter))
            {
                ParameterSpec spec = ParameterSpec.Output("@total", DbType.Int64);

                using (DbDataReader inner = new DataTableReader(OneRowTable()))
                using (DbDataReader reader = new OutputParameterReader(inner, command, new[] { spec }, null))
                {
                    parameter.Value = 42L;   // 模拟驱动「读器关闭时回填」

                    Assert.True(reader.Read());
                    Assert.Null(spec.Value);              // ★ 关闭前规格仍是空的
                }

                Assert.Equal(42L, spec.Value);            // ★ 关闭后拷回来了
            }
        }

        /// <summary>
        /// <b>INOUT 的入值在读器关闭前不能被清掉</b>。
        /// <para>
        /// 这条专抓「提前回写」：关闭前驱动给的仍是 <c>DBNull</c>，若此刻拷回规格，
        /// 就会把调用方传进去的值抹成 <c>null</c> —— 单单看「OUT 参数关闭前是 null」是发现不了的
        /// （那本来就该是 null），必须用 INOUT 才看得见。
        /// </para>
        /// </summary>
        [Fact]
        public void 读器_关闭前不覆盖输入输出参数的入值()
        {
            FakeConnection connection = new FakeConnection();

            DbParameter parameter;
            using (DbCommand command = CreateProbeCommand(connection, out parameter))
            {
                ParameterSpec spec = ParameterSpec.InputOutput("@total", 1, DbType.Int64);

                using (DbDataReader inner = new DataTableReader(OneRowTable()))
                using (DbDataReader reader = new OutputParameterReader(inner, command, new[] { spec }, null))
                {
                    parameter.Value = 42L;   // 模拟驱动「读器关闭时回填」

                    Assert.True(reader.Read());
                    Assert.Equal(1, Convert.ToInt32(spec.Value));     // ★ 入值还在，没被 DBNull 抹掉
                }

                Assert.Equal(42L, spec.Value);        // 关闭后才换成出值
            }
        }

        [Fact]
        public void Ado的ExecuteReader_有输出参数时挂装饰器()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = OneRowTable();

            using (WaahDBLContext db = CreateContext(connection))
            using (DbDataReader reader = db.Ado.ExecuteReader(
                CommandType.StoredProcedure, "usp_x", ParameterSpec.Output("@total", DbType.Int64)))
            {
                Assert.IsType<OutputParameterReader>(reader);
            }
        }

        [Fact]
        public void Ado的ExecuteReader_没有输出参数时也挂装饰器_承载读器作用域()
        {
            FakeConnection connection = new FakeConnection();
            connection.ReaderResult = OneRowTable();

            using (WaahDBLContext db = CreateContext(connection))
            {
                using (DbDataReader reader = db.Ado.ExecuteReader(
                    CommandType.Text, "SELECT 1", ParameterSpec.Input("@a", 1, DbType.Int32)))
                {
                    // ★ 契约变了（D258）：以前无输出参数时直接返回裸 reader（少一层转发），
                    //   代价是 `EnsureNoOpenReader` 看不见这个读器 —— `using (reader) { BeginTransaction(); }`
                    //   不会被拦。现在装饰器同时承载「读器作用域」与「输出参数回写」，
                    //   所以**无条件**包一层。断言从 IsNotType 改成 IsType。
                    Assert.IsType<OutputParameterReader>(reader);

                    // 关键性质：读器活着期间，开事务必须被守卫拒绝。
                    Assert.Throws<InvalidOperationException>(delegate { db.BeginTransaction(); });
                }

                // 释放之后恢复可用（作用域在收尾点归零）。
                using (WaahDBLTransaction transaction = db.BeginTransaction())
                {
                    transaction.Rollback();
                }
            }
        }

        /// <summary>
        /// <b>Close 与 Dispose 双调用只回写一次</b>：第二次回写会拿「读完之后被驱动改过的值」
        /// 覆盖第一次的结果 —— 静默错数据。
        /// </summary>
        [Fact]
        public void 读器_重复释放只回写一次()
        {
            FakeConnection connection = new FakeConnection();

            DbParameter parameter;
            using (DbCommand command = CreateProbeCommand(connection, out parameter))
            {
                ParameterSpec spec = ParameterSpec.Output("@total", DbType.Int64);
                DbDataReader reader = new OutputParameterReader(new DataTableReader(OneRowTable()), command, new[] { spec }, null);

                parameter.Value = 42L;
                reader.Close();                       // 第一次：回写 42
                Assert.Equal(42L, spec.Value);

                parameter.Value = 99L;
                reader.Dispose();                     // 第二次：不该覆盖
                Assert.Equal(42L, spec.Value);
            }
        }

        /// <summary>
        /// <b>参数个数与规格对不上时不回写</b>：按位置硬拷会把「参数 A 的输出」写进「规格 B」，
        /// 这是彻底的静默错数据 —— 宁可不写。
        /// </summary>
        [Fact]
        public void 参数个数对不上时宁可不回写()
        {
            FakeConnection connection = new FakeConnection();

            DbParameter parameter;
            using (DbCommand command = CreateProbeCommand(connection, out parameter))
            {
                ParameterSpec spec = ParameterSpec.Output("@other", DbType.Int64);

                using (DbDataReader inner = new DataTableReader(OneRowTable()))
                using (DbDataReader reader = new OutputParameterReader(inner, command, new[] { spec, spec }, null))
                {
                    parameter.Value = 42L;
                    Assert.True(reader.Read());
                }

                Assert.Null(spec.Value);
            }
        }

        // ─────────────────────────── 规格本身的形状 ───────────────────────────

        [Fact]
        public void 工厂方法给出正确的方向与默认值()
        {
            ParameterSpec input = ParameterSpec.Input("@a", 1);
            Assert.Equal(ParameterDirection.Input, input.Direction);
            Assert.Equal(1, input.Value);

            ParameterSpec output = ParameterSpec.Output("@b", DbType.String, 50);
            Assert.Equal(ParameterDirection.Output, output.Direction);
            Assert.Equal(50, output.Size);      // 变长类型必须给 Size，否则回写成空
            Assert.Null(output.Value);

            ParameterSpec inout = ParameterSpec.InputOutput("@c", "x", DbType.String, 20);
            Assert.Equal(ParameterDirection.InputOutput, inout.Direction);
            Assert.Equal("x", inout.Value);

            ParameterSpec ret = ParameterSpec.ReturnValue();
            Assert.Equal(ParameterDirection.ReturnValue, ret.Direction);
            Assert.Equal(DbType.Int32, ret.DbType);
        }

        /// <summary>
        /// <b>手工执行命令的场景</b>（<c>CreateCommand</c> + 自己 Execute）：
        /// 框架管不到，得自己调 <c>Ado.ReadOutputParameters</c>。
        /// </summary>
        [Fact]
        public void 手工执行命令后用ReadOutputParameters回写()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;
            connection.OutputParameterValue = 77L;

            using (WaahDBLContext db = CreateContext(connection))
            {
                ParameterSpec total = ParameterSpec.Output("@total", DbType.Int64);

                using (DbCommand command = db.Ado.CreateCommand(
                    CommandType.StoredProcedure, "usp_x", total))
                {
                    command.ExecuteNonQuery();

                    // 框架不替你回写（命令是调用方执行的）⇒ 显式拷一次
                    Ado.ReadOutputParameters(command, total);
                }

                Assert.Equal(77L, total.Value);
            }
        }
    }
}
