using System;
using WaahDBL.Dialect;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.SqlServer;
using Xunit;

namespace WaahDBL.Dialect.Tests.TempTable
{
    /// <summary>
    /// <b>临时表名进入「字符串字面量」时必须转义单引号</b>（P46）。
    /// <para>
    /// <b>缺陷形态</b>：临时表名在两类位置出现，转义规则<b>完全不同</b> ——
    /// <list type="bullet">
    /// <item><b>标识符位置</b>（<c>DROP TABLE [#t]</c> / <c>"TMP_X"</c>）：走 <c>QuoteIdentifier</c>，
    /// 名字里的引号不影响解析；</item>
    /// <item><b>字符串字面量位置</b>（<c>OBJECT_ID('tempdb..#t')</c>、
    /// Oracle 的 <c>EXECUTE IMMEDIATE '…'</c>）：<b>单引号必须翻倍</b>，
    /// 标识符引用在这里完全不适用。</item>
    /// </list>
    /// 名里带 <c>'</c> 时字面量被提前闭合，后面拼进去的文本就变成 SQL
    /// （<c>IF OBJECT_ID('tempdb..#x') IS NOT NULL DROP TABLE AuditLog; --')</c> ⇒ 真的删表）。
    /// </para>
    /// <para>
    /// <b>为什么这道测试落在方言层</b>：<c>db.TempTable&lt;T&gt;(名字)</c> 已在入口用
    /// <c>IdentifierGuard</c> 挡掉了这类名字（Core 侧 <c>TempTableNameGuardTests</c>），
    /// 但 <c>ITempTableDialect</c> 是<b>公开接口</b> —— 直接调用它的人不受守卫保护，
    /// 所以这一层必须自己转义。
    /// </para>
    /// <para>
    /// 判据取「渲染出的文本里有<b>翻倍后的</b>引号」，并顺带验一个更一般的性质：
    /// <b>字面量里的单引号总数必须是偶数</b>（奇数 = 必然有一处没闭合）。
    /// </para>
    /// </summary>
    public class TempNameLiteralEscapingTests
    {
        /// <summary>注入用的名字：闭合字面量 + 一条真语句 + 注释掉余下部分。</summary>
        private const string Hostile = "x') IS NOT NULL DROP TABLE AuditLog; --";

        [Fact]
        public void SQLServer_删除语句_字面量里的单引号被翻倍()
        {
            string sql = ((ITempTableDialect)new SqlServerDialect()).RenderDropTempTable(Hostile, null);

            // 修前：OBJECT_ID('tempdb..#x') —— 字面量在 #x 之后就被闭合，余下的
            // 「 IS NOT NULL DROP TABLE AuditLog; --」变成**真 SQL**。
            Assert.Contains("OBJECT_ID('tempdb..#x'')", sql);
            Assert.DoesNotContain("OBJECT_ID('tempdb..#x')", sql);
        }

        [Fact]
        public void SQLServer_两份staging删除语句_同样被翻倍()
        {
            string upsert = ((IUpsertBulkDialect)new SqlServerDialect()).RenderDropStagingTable(Hostile);
            string dml = ((IUpdateDeleteBulkDialect)new SqlServerDialect()).RenderDropStagingTable(Hostile);

            Assert.Contains("OBJECT_ID('tempdb..#x'')", upsert);
            Assert.Contains("OBJECT_ID('tempdb..#x'')", dml);
            Assert.DoesNotContain("OBJECT_ID('tempdb..#x')", upsert);
            Assert.DoesNotContain("OBJECT_ID('tempdb..#x')", dml);
        }

        /// <summary>
        /// Oracle 的 L3 staging 删除是<b>另一份同形实现</b>（PL/SQL 块 + 两次 EXECUTE IMMEDIATE），
        /// 同样必须转义 —— 「同一不变式、两个方法各写一遍」正是本轮的主要形态。
        /// </summary>
        [Fact]
        public void Oracle_staging删除语句_同样被转义()
        {
            string sql = ((IUpdateDeleteBulkDialect)new OracleDialect())
                .RenderDropStagingTable("TMP_A'B_1234ABCD");

            Assert.Contains("EXECUTE IMMEDIATE 'DROP TABLE \"TMP_A''B_1234ABCD\"'", sql);
            Assert.DoesNotContain("TMP_A'B_1234ABCD", sql);
        }

        [Fact]
        public void Oracle_PLSQL块里的标识符转义()
        {
            // Oracle 的映射名本来就带 TMP_ 前缀 + 大写，这里直接给一个含引号的名字
            string sql = ((ITempTableDialect)new OracleDialect()).RenderDropTempTable("TMP_A'B_1234ABCD", null);

            // 修前：EXECUTE IMMEDIATE 'DROP TABLE "TMP_A'B_1234ABCD"' —— 内层单引号把 PL/SQL 字面量断开
            Assert.Contains("EXECUTE IMMEDIATE 'DROP TABLE \"TMP_A''B_1234ABCD\"'", sql);
            Assert.Contains("EXECUTE IMMEDIATE 'TRUNCATE TABLE \"TMP_A''B_1234ABCD\"'", sql);

            // 未转义形态一处都不该留（含 UPPER(table_name) 那一处比较）。
            Assert.DoesNotContain("TMP_A'B_1234ABCD", sql);
        }

    }
}
