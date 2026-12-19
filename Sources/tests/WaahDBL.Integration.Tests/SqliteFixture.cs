using System;
using Microsoft.Data.Sqlite;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Providers.Sqlite;

namespace WaahDBL.Integration.Tests
{
    /// <summary>
    /// SQLite 冒烟用的<b>共享缓存内存库</b>。
    /// <para>
    /// <b>为什么不用普通 <c>:memory:</c>：</b>本库的 <see cref="WaahDBLContext"/> 是通过
    /// <c>ConnectionFactory</c> <b>自建连接</b>的，而普通内存库是「每个连接各自一个空库」——
    /// 建表的连接与查询的连接看到的是两个不同的库，会得到「表不存在」的假象。
    /// 必须 <c>Mode=Memory;Cache=Shared</c> 再加一个<b>存活到 Dispose 的锚连接</b>，
    /// 所有连接才会共享同一个库。
    /// </para>
    /// <para>
    /// 这一坑 M1 Demo（<c>samples/WaahDBL.Demo.Console</c>）已经踩过，它当时的对策是
    /// 退回临时文件库；本 fixture 用共享缓存 + 锚连接绕开它，换来速度与隔离。
    /// </para>
    /// <para>
    /// 每个测试类持有自己的 fixture ⇒ 库名唯一 ⇒ 可与其他测试类并行而不互相污染。
    /// </para>
    /// </summary>
    public sealed class SqliteFixture : IDisposable
    {
        private readonly SqliteConnection _anchor;

        /// <summary>本次 fixture 独占的共享缓存内存库连接串。</summary>
        public string ConnectionString { get; private set; }

        public SqliteFixture()
        {
            ConnectionString = "Data Source=it_" + Guid.NewGuid().ToString("N")
                + ";Mode=Memory;Cache=Shared";

            _anchor = new SqliteConnection(ConnectionString);
            _anchor.Open();

            Seed(_anchor);
        }

        /// <summary>造一个接到同一内存库的上下文（方言 = SQLite）。</summary>
        public WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionString = ConnectionString;
            options.ConnectionFactory = delegate(string cs) { return new SqliteConnection(cs); };
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// 造一个<b>开启美化</b>的上下文（<c>Format.Enabled = true</c>，其余取默认）。
        /// <para>
        /// 用于 V45 的「单行出口 vs 美化出口」对照：两者渲染**同一个查询**，
        /// 只有这个上下文才走得到 <c>SqlFormatOptions</c>（单行出口恒传 <c>null</c>）。
        /// </para>
        /// </summary>
        public WaahDBLContext CreatePrettyContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionString = ConnectionString;
            options.ConnectionFactory = delegate(string cs) { return new SqliteConnection(cs); };
            options.Format = new SqlFormatOptions();
            options.Format.Enabled = true;
            return new WaahDBLContext(options);
        }

        public void Dispose()
        {
            // 锚连接一关，这个共享缓存内存库就随之销毁。
            _anchor.Dispose();
        }

        private static void Seed(SqliteConnection connection)
        {
            using (SqliteCommand command = connection.CreateCommand())
            {
                // 物料树：1 是根，2/3 是它的子，4 是 2 的子（递归展开到第 3 层）。
                command.CommandText =
                    "CREATE TABLE t_material ("
                    + "  Id INTEGER PRIMARY KEY AUTOINCREMENT,"
                    + "  name TEXT,"
                    + "  parent_id INTEGER);"
                    + "INSERT INTO t_material (name, parent_id) VALUES ('ROOT-A', NULL);"
                    + "INSERT INTO t_material (name, parent_id) VALUES ('CHILD-A1', 1);"
                    + "INSERT INTO t_material (name, parent_id) VALUES ('CHILD-A2', 1);"
                    + "INSERT INTO t_material (name, parent_id) VALUES ('LEAF-A11', 2);";

                command.ExecuteNonQuery();
            }
        }
    }
}
