using System;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>窗口帧的偏移量必须 ≥ 0</b>（D225）。
    /// <para>
    /// <b>修前的事实</b>（五引擎实测 2026-11-10）：<c>ROWS BETWEEN -1 PRECEDING AND CURRENT ROW</c>
    /// 在<b>五家全部报错</b> —— SQL Server <c>Incorrect syntax near '-'</c>、
    /// PostgreSQL <c>22013 框架的偏移量不能为负数</c>、MySQL 语法错、
    /// Oracle <c>ORA-01428 参数 '-1' 超出范围</c>、
    /// SQLite <c>frame starting offset must be a non-negative integer</c>。
    /// 而 <c>Sql.Frame.Preceding(-1)</c> 当时<b>不做任何校验</b>，会一路渲染成 <c>-1 PRECEDING</c>
    /// 发到数据库 —— 典型的「构建期不拦、运行期才炸」。
    /// </para>
    /// <para>
    /// <b>为什么 <c>0</c> 必须放行</b>：<c>0 PRECEDING</c> 是合法 SQL（等价 <c>CURRENT ROW</c>），
    /// 五家实测都能执行。若守卫写成 <c>n &lt;= 0</c>，会误伤这条正当写法 ——
    /// 所以判据是严格的 <c>&lt; 0</c>。
    /// </para>
    /// <para>
    /// <b>校验点在构造函数而非 8 个工厂方法</b>：<c>Preceding</c>/<c>Following</c> 在
    /// ROWS / RANGE / GROUPS 三组里各有一对（共 6 处），加上 <c>Sql.Preceding</c> 两个快捷入口
    /// 转发到 <c>Sql.Frame</c>。把校验放进 <see cref="SqlFrame"/> 的两个构造函数（单边界 + <c>.To()</c> 双边），
    /// <b>一处改动覆盖全部 8 个入口</b>，也覆盖将来新增的帧类型 —— 与 D150「编译唯一出口」同款思路。
    /// </para>
    /// </summary>
    public class WindowFrameOffsetTests
    {
        /// <summary>
        /// 起点偏移为负 ⇒ 三个帧类型（ROWS / RANGE / GROUPS）与两个快捷入口一律否决。
        /// <para>
        /// 全部覆盖是因为它们都落到同一个构造函数 —— 这条用例实际上是「构造函数守卫生效」的证明。
        /// </para>
        /// </summary>
        [Fact]
        public void 帧起点偏移为负_全部否决()
        {
            Assert.Throws<ArgumentOutOfRangeException>(delegate { Sql.Frame.Preceding(-1); });
            Assert.Throws<ArgumentOutOfRangeException>(delegate { Sql.Frame.Rows.Preceding(-1); });
            Assert.Throws<ArgumentOutOfRangeException>(delegate { Sql.Frame.Range.Preceding(-1); });
            Assert.Throws<ArgumentOutOfRangeException>(delegate { Sql.Frame.Groups.Preceding(-1); });
            Assert.Throws<ArgumentOutOfRangeException>(delegate { Sql.Preceding(-1); });
        }

        /// <summary>终点偏移为负 ⇒ 同样否决（走 <c>.To()</c> 的双边界构造函数）。</summary>
        [Fact]
        public void 帧终点偏移为负_否决()
        {
            Assert.Throws<ArgumentOutOfRangeException>(
                delegate { Sql.Frame.Preceding(1).To(Sql.Frame.Following(-3)); });

            Assert.Throws<ArgumentOutOfRangeException>(
                delegate { Sql.Frame.CurrentRow.To(Sql.Frame.Following(-1)); });

            // 快捷入口的 Following 也一样。
            Assert.Throws<ArgumentOutOfRangeException>(delegate { Sql.Following(-1); });
        }

        /// <summary>
        /// <c>0 PRECEDING</c> / <c>0 FOLLOWING</c> <b>必须放行</b> —— 它们是合法 SQL（等价 CURRENT ROW）。
        /// <para>
        /// 这条是「不误伤」的守门用例：若把判据写成 <c>&lt;= 0</c>，它立刻变红。
        /// </para>
        /// </summary>
        [Fact]
        public void 偏移为零_放行()
        {
            Assert.NotNull(Sql.Frame.Preceding(0));
            Assert.NotNull(Sql.Frame.Following(0));
            Assert.NotNull(Sql.Frame.Rows.Preceding(0));
            Assert.NotNull(Sql.Frame.Range.Following(0));
            Assert.NotNull(Sql.Frame.Groups.Preceding(0));

            // 0 也能作为 .To() 的终点（等价 CURRENT ROW 的另一种写法）。
            Assert.NotNull(Sql.Frame.Preceding(1).To(Sql.Frame.Following(0)));
        }

        /// <summary>正偏移照常可用（基本回归，防「加了守卫把正常路径也拦了」）。</summary>
        [Fact]
        public void 正偏移_照常可用()
        {
            Assert.NotNull(Sql.Frame.Preceding(1));
            Assert.NotNull(Sql.Frame.Following(2));
            Assert.NotNull(Sql.Frame.Range.Preceding(3));
            Assert.NotNull(Sql.Frame.Groups.Following(4));
            Assert.NotNull(Sql.Frame.Preceding(2).To(Sql.Frame.Following(1)));
        }

        /// <summary>
        /// 报文要能让人直接看懂「为什么」：点名这是五家数据库的行为、不是本库的缺失，
        /// 并说明 <c>0</c> 为什么例外。
        /// </summary>
        [Fact]
        public void 报文说明五家实测与零的例外()
        {
            ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(
                delegate { Sql.Frame.Preceding(-1); });

            Assert.Contains("不能为负数", ex.Message);
            Assert.Contains("不是", ex.Message);
            Assert.Contains("0 PRECEDING", ex.Message);
        }
    }
}
