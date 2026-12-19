using WaahDBL;
using WaahDBL.Dialect;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// <b>方括号标识符里的 <c>]]</c> 转义</b>（D330）。
    /// <para>
    /// <b>缺陷</b>：<c>SqlServerDialect.QuoteIdentifier</c> 把 <c>]</c> 转义成 <c>]]</c>
    /// （与 T-SQL 的 <c>QUOTENAME</c> 一致），而美化器的 <c>SkipBracket</c> <b>不认双写</b> ——
    /// 它在第一个 <c>]</c> 处收尾，把标识符剩下的部分当裸文本处理。
    /// </para>
    /// <para>
    /// <b>后果</b>：表名 <c>odd]SELECT]t</c> 渲染成 <c>[odd]]SELECT]t</c>，美化后变成
    /// <c>[odd]]select]t</c> —— 输出畸形。执行不受影响（SQL Server 标识符默认大小写不敏感），
    /// 所以这是「美化出口不干净」，不是「数据错值」。
    /// </para>
    /// <para>
    /// <b>形状是 P-01 + P-09</b>：同目录的 <c>SkipQuoted</c> 早就认双写（<c>i += 2</c>），
    /// 而 <c>SkipBracket</c> 的注释还写着「无转义支持，SQL Server 不转义 ]」—— 与事实相反。
    /// 两个文件里各有一份 <c>SkipBracket</c>（<c>KeywordCaseApplier</c> / <c>SqlReformatter</c>），都要改。
    /// </para>
    /// </summary>
    public class BracketIdentifierFormattingTests
    {
        /// <summary>含 <c>]</c> 的表名，渲染后是 <c>[odd]]SELECT]t]</c>。</summary>
        private const string BracketSql = "SELECT [odd]]SELECT]t].[Id] FROM [odd]]SELECT]t]";

        /// <summary>
        /// <b>关键字小写改写不得侵入标识符内部</b>。
        /// <para>修前：<c>[odd]]SELECT]t]</c> 被拆成 <c>[odd]</c> + <c>]SELECT]t]</c>，
        /// 后者里的 <c>SELECT</c> 被改成 <c>select</c>。</para>
        /// </summary>
        [Fact]
        public void 含右括号的标识符_内部关键字不被改写()
        {
            SqlFormatOptions options = new SqlFormatOptions();
            options.KeywordCase = KeywordCase.Lower;

            string result = KeywordCaseApplier.Apply(BracketSql, options);

            // 标识符整体保持原样（含内部的 SELECT）。
            Assert.Contains("[odd]]SELECT]t]", result);

            // 反向断言：修前形态不得出现。
            Assert.DoesNotContain("]]select]", result);
        }

        /// <summary>
        /// <b>对照：真正的关键字照常被改写</b> —— 防「为了不误伤而整段跳过」。
        /// </summary>
        [Fact]
        public void 真关键字仍被改写_对照()
        {
            SqlFormatOptions options = new SqlFormatOptions();
            options.KeywordCase = KeywordCase.Lower;

            string result = KeywordCaseApplier.Apply(BracketSql, options);

            Assert.Contains("select ", result);
            Assert.DoesNotContain("SELECT [odd]", result);
        }

        /// <summary>
        /// <b>不加转义的双写不会被误当转义</b>：<c>[a]]b]</c> 是「标识符 a]b」的合法写法，
        /// 但 <c>[a]</c> 后跟裸 <c>b]</c> 也是合法文本 —— 本用例只锁「以双写结尾时能正确收尾」。
        /// </summary>
        [Fact]
        public void 标识符以转义右括号结尾_能正确收尾()
        {
            SqlFormatOptions options = new SqlFormatOptions();
            options.KeywordCase = KeywordCase.Upper;

            // [a]]] = 标识符 "a]"（]] 是转义，最后一个 ] 是收尾）。
            string result = KeywordCaseApplier.Apply("select [a]]] from t", options);

            Assert.Contains("[a]]]", result);
        }
    }
}
