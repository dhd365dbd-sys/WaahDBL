using System;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.Formatting
{
    /// <summary>
    /// <b>压平（Flatten）不能改字符串字面量 / 注释里的换行</b>（P37）。
    /// <para>
    /// <b>缺陷形态</b>：<c>SqlPostProcessor.Flatten</c> 原本是逐字符扫描、没有任何状态机，
    /// 而注释写着"不动字符串/标识符/注释内部的换行"。于是 <c>'第一行\n 第二行'</c> 被压成
    /// <c>'第一行 第二行'</c> —— 美化输出的定位是"可直接执行的 SQL"，改字面量就是改数据。
    /// </para>
    /// <para>
    /// 更严重的是 <c>--</c> 行注释：换行是它的终止符，压平会把后面整条 SQL 变成注释内容。
    /// </para>
    /// </summary>
    public class FlattenLiteralTests
    {
        private static WaahDBLContext CreateContext(Indentation indentation)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.Format = new SqlFormatOptions { Enabled = true, Indentation = indentation };
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>字面量里的换行与缩进原样保留</b>（Tabular 排版会先压平再重排，正是它踩的路径）。
        /// </summary>
        [Fact]
        public void 字面量里的换行_不被压平()
        {
            using (WaahDBLContext db = CreateContext(Indentation.TabularLeft))
            {
                string sql = db.From<DmlOrderProbe>()
                    .Select(o => new { S = Sql.Raw<string>("'line1\n  line2'") })
                    .ToRenderedPretty().Sql;

                Assert.Contains("'line1\n  line2'", sql);
            }
        }

        /// <summary>
        /// <b>行注释的换行必须保留</b>：否则注释会把后面的 SQL 全部吃掉
        /// （<c>SELECT 1 -- 备注\n FROM t</c> 压平后 <c>FROM t</c> 就成了注释的一部分）。
        /// </summary>
        [Fact]
        public void 行注释后的换行_不被压平()
        {
            using (WaahDBLContext db = CreateContext(Indentation.TabularLeft))
            {
                // 片段自带换行（行注释必须自己带换行才是合法 SQL，否则后面的 ")" 会被注释掉）
                string sql = db.From<DmlOrderProbe>()
                    .Select(o => new { S = Sql.Raw<string>("1 -- 备注\n") })
                    .ToRenderedPretty().Sql;

                // ★ 关键是「注释后面还有换行」：没有它，后面整条 SQL 都会变成注释内容
                //   （非法的、且不报错的"半条 SQL"）。这里断言注释后的那个 \n 还在。
                Assert.Contains("-- 备注\n", sql);
                Assert.Contains("FROM", sql);
            }
        }
    }
}
