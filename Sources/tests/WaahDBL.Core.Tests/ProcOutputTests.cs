using System;
using System.Collections.Generic;
using System.Data;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Execution;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>存储过程 OUT 参数：没有 OUT 时不许静默返回 default</b>（P37）；
    /// 另提供按名取值，多 OUT 参数时不必只取第一个。
    /// </summary>
    public class ProcOutputTests
    {
        /// <summary>
        /// 开了 <c>SupportsProcOutParameter</c> 的替身（<see cref="TestDialect"/> 那位默认是 false）。
        /// </summary>
        private static WaahDBLContext CreateProcContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect(true, 30, true);
            options.ConnectionString = "fake";
            options.ConnectionFactory = delegate(string cs) { return connection; };

            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>忘了 <c>.Out&lt;T&gt;</c> 必须报错</b>：此前 <c>return default(T)</c>，
        /// 调用方拿回 0 却以为过程真的返回了 0 —— 与本库「禁止静默降级」相反。
        /// </summary>
        [Fact]
        public void Proc_没有OUT参数_抛而不是返回default()
        {
            FakeConnection connection = new FakeConnection();

            using (WaahDBLContext db = CreateProcContext(connection))
            {
                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                    delegate { db.Ado.Proc("usp_x").In("@SN", "sn").ExecuteWithOutput<int>(); });

                Assert.Contains("OUT", ex.Message);
                Assert.Contains(".Out", ex.Message);
            }
        }

        /// <summary>
        /// <b>按名取 OUT 值</b>：多 OUT 参数时不再只能取第一个；名字忽略方言前缀与大小写。
        /// </summary>
        [Fact]
        public void Proc_按名取OUT值_忽略前缀与大小写()
        {
            FakeConnection connection = new FakeConnection();
            connection.OutputParameterValue = 42;

            using (WaahDBLContext db = CreateProcContext(connection))
            {
                int value = db.Ado.Proc("usp_x")
                    .In("@SN", "sn")
                    .Out<int>("@Ret")
                    .ExecuteWithOutput<int>("ret");

                Assert.Equal(42, value);
            }
        }

        /// <summary>名字写错 ⇒ 抛，并把已声明的参数列出来（省去一轮猜）。</summary>
        [Fact]
        public void Proc_按名取OUT值_名字不存在_抛并列出已声明参数()
        {
            FakeConnection connection = new FakeConnection();
            connection.OutputParameterValue = 42;

            using (WaahDBLContext db = CreateProcContext(connection))
            {
                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                    delegate
                    {
                        db.Ado.Proc("usp_x").In("@SN", "sn").Out<int>("@Ret").ExecuteWithOutput<int>("nope");
                    });

                Assert.Contains("nope", ex.Message);
                Assert.Contains("Ret", ex.Message);
            }
        }
    }
}
