using System;
using WaahDBL.Dialect;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 存储过程门禁读的是<b>能力位</b>，不是方言名字符串（D212）。
    /// <para>
    /// 这条用例的存在理由就是「名字不叫 Sqlite」：<see cref="TestDialect"/> 的 <c>Name</c> 是 <c>"Test"</c>，
    /// 旧实现 <c>if (Dialect.Name == "Sqlite")</c> 对它<b>完全不设防</b> —— 于是「没有存储过程的方言」
    /// 会一路走到驱动层，撞一句与「没有存储过程」毫无关系的错。
    /// 现在把能力位关掉，门禁必须立刻生效。
    /// </para>
    /// <para>
    /// 「五家各自取什么值」不在这里断言：Core 工程不引用 provider（0 依赖那条铁律的副作用），
    /// 那一层由 Dialect 侧的 <c>01-CapabilityMatrixTests</c> 逐格钉住。
    /// </para>
    /// </summary>
    public class ProcCapabilityTests
    {
        private static WaahDBLContext CreateContext(bool supportsStoredProcedure)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect(
                supportsMultiTableDml: true,
                supportsStoredProcedure: supportsStoredProcedure);
            return new WaahDBLContext(options);
        }

        [Fact]
        public void 方言没有存储过程_能力位为false即否决_与名字无关()
        {
            using (WaahDBLContext db = CreateContext(false))
            {
                // 门禁挂在「执行 / 查询」入口（Proc() 本身只构建链，不碰方言能力）。
                NotSupportedException error = Assert.Throws<NotSupportedException>(delegate
                {
                    db.Ado.Proc("usp_x").Execute();
                });

                Assert.Contains("没有存储过程", error.Message);

                // 报文里带的是真实方言名（"Test"）—— 说明判定走能力位，没有偷偷按名字特判。
                Assert.Contains("Test", error.Message);
            }
        }

        [Fact]
        public void 方言有存储过程_能力位为true即放行()
        {
            using (WaahDBLContext db = CreateContext(true))
            {
                // 只构建不执行：门禁放在执行入口，构建阶段本就不该拦（否则连名字都写不了）。
                Assert.NotNull(db.Ado.Proc("usp_x"));

                // 真到执行入口时，替身没有连接 —— 说明能力位这一关已经过了，
                // 拦住它的是「没配置连接」而不是「没有存储过程」。
                Exception error = Record.Exception(delegate { db.Ado.Proc("usp_x").Execute(); });
                Assert.NotNull(error);
                Assert.DoesNotContain("没有存储过程", error.Message);
            }
        }

    }
}
