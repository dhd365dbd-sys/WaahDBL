using System;
using WaahDBL.Dialect;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>保存点名白名单</b>（D304 的守卫，此前零测试 —— D335 补）。
    /// <para>
    /// <b>为什么这是安全守卫而不是校验</b>：保存点名是<b>唯一一处由调用方直接提供、
    /// 又被原样拼进 SQL 文本</b>的东西（<c>"SAVE TRAN " + name</c>）。
    /// 名字里塞 <c>x; DROP TABLE t; --</c> 就是两条语句，而这条命令跑在<b>事务内、通常是有写权限的账号</b>上。
    /// </para>
    /// <para>
    /// <b>为什么必须有用例</b>：这种守卫最容易「写对了但从没被调用过」——
    /// 它不抛的时候没有任何可观察行为，所以零测试的文件在覆盖率报告里和「功能缺失」长得一样。
    /// </para>
    /// </summary>
    public class SavepointNameTests
    {
        [Theory]
        [InlineData("sp1")]
        [InlineData("_x")]
        [InlineData("SAVEPOINT_01")]
        [InlineData("a$b#c")]
        [InlineData("a1")]
        public void 合法名_不抛(string name)
        {
            SavepointName.RequireValid(name, "创建保存点");
        }

        /// <summary>
        /// <b>注入形态必须抛</b> —— 这是这道守卫存在的全部理由。
        /// </summary>
        [Theory]
        [InlineData("x; DROP TABLE t; --")]
        [InlineData("sp1'--")]
        [InlineData("sp 1")]
        [InlineData("1sp")]
        [InlineData("sp-1")]
        [InlineData("sp\n1")]
        public void 非法名_抛(string name)
        {
            NotSupportedException ex = Assert.Throws<NotSupportedException>(
                delegate { SavepointName.RequireValid(name, "创建保存点"); });

            Assert.Equal(SavepointName.Feature, ex.Feature);
            // 报文必须说清「它会原样拼进 SQL」——否则用户不知道为什么被拒。
            Assert.Contains("拼进 SQL", ex.Message);
        }

        /// <summary><b>超长抛</b>：30 是五家的最小公共上限（Oracle 30 字节 / SS 32 字符）。</summary>
        [Fact]
        public void 超长_抛()
        {
            string tooLong = new string('a', SavepointName.MaxLength + 1);

            NotSupportedException ex = Assert.Throws<NotSupportedException>(
                delegate { SavepointName.RequireValid(tooLong, "创建保存点"); });

            Assert.Contains(SavepointName.MaxLength.ToString(), ex.Message);
        }

        /// <summary><b>恰好等于上限是合法的</b> —— 边界不能差一。</summary>
        [Fact]
        public void 恰好等于上限_合法()
        {
            string exact = new string('a', SavepointName.MaxLength);

            SavepointName.RequireValid(exact, "创建保存点");
        }

        /// <summary>
        /// <b>空值保持 <c>ArgumentNullException</c></b>（既有公开契约，D304 明确说不改）。
        /// </summary>
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void 空值_抛ArgumentNull(string name)
        {
            Assert.Throws<ArgumentNullException>(
                delegate { SavepointName.RequireValid(name, "创建保存点"); });
        }

        /// <summary>
        /// <b><c>$</c> 与 <c>#</c> 只允许出现在非首位</b> —— 它们是 Oracle / PG 的合法标识符字符，
        /// 但不能开头（那样在多数方言上不是合法标识符）。
        /// </summary>
        [Theory]
        [InlineData("$x")]
        [InlineData("#x")]
        public void 首字符为特殊符号_抛(string name)
        {
            Assert.Throws<NotSupportedException>(
                delegate { SavepointName.RequireValid(name, "创建保存点"); });
        }
    }
}
