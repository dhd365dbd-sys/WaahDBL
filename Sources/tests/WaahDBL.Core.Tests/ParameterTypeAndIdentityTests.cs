using System;
using System.Data;
using WaahDBL.Dialect;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>方言专有类型</b>（<c>ParameterSpec.ProviderType</c> / 游标）与 <b>自增回读</b>
    /// （<c>Ado.LastInsertId</c>）—— Core 层验证。
    /// <para>
    /// 这里只验「不支持时怎么拒绝」与「规格形状」：<b>支持时的真行为</b>必须由真库证明
    /// （Oracle 的 SYS_REFCURSOR、PG 的 refcursor 各自语义不同，替身模拟不了），
    /// 见 <c>WaahDBL.RealDb.Tests/29-OutputParameter</c>。
    /// </para>
    /// </summary>
    public class ParameterTypeAndIdentityTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();      // 替身：既没有参数类型钩子，也没有自增回读钩子
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        // ─────────────────────────── 规格形状 ───────────────────────────

        [Fact]
        public void 游标规格_方向与专有类型都带上()
        {
            ParameterSpec cursor = ParameterSpec.Cursor("@cur");
            Assert.Equal(ParameterDirection.Output, cursor.Direction);
            Assert.Equal("RefCursor", cursor.ProviderType);
            Assert.Null(cursor.DbType);          // 游标没有系统 DbType
            Assert.Null(cursor.Value);

            // PG 形态：INOUT + 游标名作入值
            ParameterSpec pgCursor = ParameterSpec.Cursor("@cur", "cur");
            Assert.Equal(ParameterDirection.InputOutput, pgCursor.Direction);
            Assert.Equal("RefCursor", pgCursor.ProviderType);
            Assert.Equal("cur", pgCursor.Value);
        }

        [Fact]
        public void 普通规格没有专有类型()
        {
            ParameterSpec input = ParameterSpec.Input("@a", 1, DbType.Int32);
            Assert.Null(input.ProviderType);

            ParameterSpec output = ParameterSpec.Output("@b", DbType.Int64);
            Assert.Null(output.ProviderType);
        }

        [Fact]
        public void 诊断文本带上专有类型()
        {
            Assert.Contains("RefCursor", ParameterSpec.Cursor("@cur").ToString());
            Assert.Contains("Output", ParameterSpec.Cursor("@cur").ToString());
        }

        // ─────────────────────────── 不支持时必须拒绝 ───────────────────────────

        /// <summary>
        /// <b>方言不认识专有类型 ⇒ 绑参时当场抛</b>，绝不能当普通输出参数悄悄绑下去
        /// （那样调用方拿到的是空结果集，而不是错误）。
        /// </summary>
        [Fact]
        public void 方言不支持专有类型_绑参时抛()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                NotSupportedException error = Assert.Throws<NotSupportedException>(delegate
                {
                    db.Ado.ExecuteNonQuery("SELECT 1", ParameterSpec.Cursor("@cur"));
                });

                Assert.Equal("参数类型", error.Feature);
                Assert.Equal("Test", error.DialectName);
                Assert.Contains("RefCursor", error.Message);
                Assert.Contains("没有实现参数类型映射", error.Message);
            }
        }

        /// <summary>
        /// <b>方言没有自增回读 ⇒ 明确抛并给替代</b>（不是返回 0、也不是抛含糊的 SQL 错误）。
        /// </summary>
        [Fact]
        public void 方言不支持自增回读_明确抛并给替代()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                NotSupportedException error = Assert.Throws<NotSupportedException>(
                    delegate { db.Ado.LastInsertId(); });

                Assert.Equal("自增回读", error.Feature);
                Assert.Equal("Test", error.DialectName);
                Assert.Contains("RETURNING", error.Message);
            }
        }

        /// <summary>
        /// <b><c>ReturnValue</c> 方向：能力位没开就绑参即否决</b>（不是执行后拿到 null）。
        /// <para>
        /// 替身方言的 <c>SupportsReturnValueParameter</c> 是默认值 false —— 五种真实方言里
        /// 只有 SQL Server 为 true，所以这条代表"其余四家"的行为。
        /// </para>
        /// </summary>
        [Fact]
        public void 方向ReturnValue_能力位未开时绑参即否决()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateContext(connection))
            {
                NotSupportedException error = Assert.Throws<NotSupportedException>(delegate
                {
                    db.Ado.ExecuteNonQuery("SELECT 1", ParameterSpec.ReturnValue());
                });

                Assert.Equal("参数方向", error.Feature);
                Assert.Contains("ReturnValue", error.Message);
                Assert.Contains("Output", error.Message);      // 给出替代路径
            }
        }

        /// <summary>
        /// <b><c>Output</c> / <c>InputOutput</c> 不被方向门禁误拦</b>。
        /// <para>
        /// 这条防"过度否决"：MySQL 的 <c>SupportsProcOutParameter = false</c> 说的是
        /// <b>ProcBuilder 的单命令形态</b>装不下它，而驱动本身支持 OUT —— 若拿那个能力位来拦
        /// <c>ParameterSpec.Output</c>，就会砍掉一条真实可用的能力（真库用例已证明能取到值）。
        /// </para>
        /// </summary>
        [Fact]
        public void 方向Output与InputOutput_不被门禁误拦()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;
            connection.OutputParameterValue = 5;

            using (WaahDBLContext db = CreateContext(connection))
            {
                ParameterSpec output = ParameterSpec.Output("@o", DbType.Int32);
                ParameterSpec inout = ParameterSpec.InputOutput("@i", 1, DbType.Int32);

                Assert.Equal(1, db.Ado.ExecuteNonQuery("UPDATE t SET a = @i", inout, output));

                // 两个方向都真的被驱动"回填"了（替身模拟）
                Assert.Equal(5, Convert.ToInt32(output.Value));
                Assert.Equal(5, Convert.ToInt32(inout.Value));
            }
        }

        /// <summary>
        /// 普通参数不受影响：没设 <c>ProviderType</c> 时不该去问方言要类型映射
        /// （否则所有既有调用都会因为「方言没实现这个可选接口」而炸）。
        /// </summary>
        [Fact]
        public void 普通参数不触发专有类型映射()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            using (WaahDBLContext db = CreateContext(connection))
            {
                int affected = db.Ado.ExecuteNonQuery("UPDATE t SET a = @a",
                    ParameterSpec.Input("@a", 1, DbType.Int32));

                Assert.Equal(1, affected);
            }
        }
    }
}
