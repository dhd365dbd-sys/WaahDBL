using WaahDBL.Execution;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>「SQL 里是否以标识符形式出现某个名字」的判定</b>（P38）—— 路由靠它决定「这条语句碰没碰临时表」。
    /// <para>
    /// 方向性是不对称的：<b>误判为「有」只是多走一次主库；误判为「没有」是静默错</b>
    /// （临时表在副本上不存在；MySQL 撞名时会读到另一个会话的数据）。所以断言里
    /// 「偏宽的那一侧」也要钉住，避免有人为了"精确"把边界改窄而引入漏判。
    /// </para>
    /// </summary>
    public class SqlIdentifierMentionTests
    {
        /// <summary>最基本的一条：名字以完整标识符出现。</summary>
        [Fact]
        public void 完整标识符_命中()
        {
            Assert.True(SqlIdentifierMention.Appears("SELECT * FROM #hot WHERE id = @p0", "#hot"));
        }

        /// <summary>
        /// <b>更长标识符的一部分不算</b>：<c>t</c> 不能命中 <c>t_order</c> ——
        /// 否则任何短名的临时表都会把全库的读钉到主库。
        /// </summary>
        [Fact]
        public void 更长标识符的一部分_不命中()
        {
            Assert.False(SqlIdentifierMention.Appears("SELECT * FROM \"t_order\"", "t"));
            Assert.False(SqlIdentifierMention.Appears("SELECT * FROM t_order", "t_order_x"));
        }

        /// <summary>前缀相同的另一个名字（<c>tmp_1</c> vs <c>tmp_10</c>）不能互相命中。</summary>
        [Fact]
        public void 前缀相同的长名字_不互相命中()
        {
            Assert.False(SqlIdentifierMention.Appears("SELECT * FROM tmp_10", "tmp_1"));
            Assert.True(SqlIdentifierMention.Appears("SELECT * FROM tmp_1", "tmp_1"));
        }

        /// <summary>各种引号形式都要认（五家 provider 的标识符引用符不同）。</summary>
        [Theory]
        [InlineData("SELECT * FROM [tmp_1]")]          // SQL Server
        [InlineData("SELECT * FROM \"tmp_1\"")]        // PG / Oracle
        [InlineData("SELECT * FROM `tmp_1`")]          // MySQL
        [InlineData("SELECT * FROM \"s\".\"tmp_1\"")]  // schema 限定
        [InlineData("SELECT * FROM dbo.tmp_1")]        // 不引用
        public void 各种引用形态_都命中(string sql)
        {
            Assert.True(SqlIdentifierMention.Appears(sql, "tmp_1"));
        }

        /// <summary>
        /// <b>忽略大小写</b>：Oracle 会把标识符渲成大写、SQL Server 默认不区分大小写 ——
        /// 名字大小写不该让路由判断失效。
        /// </summary>
        [Fact]
        public void 大小写不同_也算命中()
        {
            Assert.True(SqlIdentifierMention.Appears("SELECT * FROM \"TMP_ABC\"", "tmp_abc"));
        }

        /// <summary>子查询 / CTE / JOIN 里出现同样算 —— 文本判定天然覆盖这些位置。</summary>
        [Fact]
        public void 子查询与CTE里出现_也算命中()
        {
            Assert.True(SqlIdentifierMention.Appears(
                "WITH \"c\" AS (SELECT 1 FROM \"#hot\") SELECT * FROM \"c\"", "#hot"));

            Assert.True(SqlIdentifierMention.Appears(
                "SELECT * FROM \"o\" LEFT JOIN (SELECT * FROM tmp_1) AS \"t\" ON 1 = 1", "tmp_1"));
        }

        /// <summary>空文本 / 空名字：直接 false，不该抛（调用方在每条语句上都调它）。</summary>
        [Fact]
        public void 空输入_返回false()
        {
            Assert.False(SqlIdentifierMention.Appears(null, "tmp_1"));
            Assert.False(SqlIdentifierMention.Appears("", "tmp_1"));
            Assert.False(SqlIdentifierMention.Appears("SELECT 1", null));
            Assert.False(SqlIdentifierMention.Appears("SELECT 1", ""));
        }

        /// <summary>
        /// 名字比 SQL 还长时不能越界（<c>IndexOf</c> 的 count 参数为负会抛）——
        /// 这是循环上界写错时最容易踩的一格。
        /// </summary>
        [Fact]
        public void 名字比SQL还长_不越界()
        {
            Assert.False(SqlIdentifierMention.Appears("a", "a_much_longer_name"));
        }
    }
}
