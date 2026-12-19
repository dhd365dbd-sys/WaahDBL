using System;
using WaahDBL.Dialect;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>谓词节点落进「值位」（SELECT 投影）</b>的构建期否决（N2）。
    /// <para>
    /// <b>问题</b>：<c>Select(x =&gt; …Any())</c> 渲染成 <c>SELECT EXISTS (…) FROM …</c>，
    /// <c>Select(x =&gt; x.Qty &gt; 5)</c> 渲染成 <c>SELECT ([qty] &gt; @p0) FROM …</c>。
    /// PostgreSQL / MySQL 接受（有 boolean 值类型），但 <b>SQL Server / Oracle 没有布尔值类型</b> ——
    /// 这两家在<b>运行期</b>报语法错，而 SQL 文本看起来完全正常，排查成本极高。
    /// </para>
    /// <para>
    /// <b>处置</b>：本库按「同一份代码换库不该炸」在构建期统一否决，<b>不按方言放行</b>
    /// （放行只会把错误推到生产）。指路 <c>Sql.CaseWhen(条件, 1).Else(0).End&lt;int&gt;()</c>。
    /// </para>
    /// <para>
    /// <b>只查顶层、不递归</b>：<c>Sql.CaseWhen(x.Qty &gt; 5, 1)</c> 的谓词在 <c>CaseNode</c> 内部，
    /// 而它是合法且推荐的写法 —— 递归会把正路一起拦掉。本文件后半段专门钉这两条正例。
    /// </para>
    /// </summary>
    public class PredicateInProjectionTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>EXISTS 子查询落进单值投影位 ⇒ 构建期抛</b>。
        /// <para>
        /// 这是 N2 的原始形态：<c>Select(x =&gt; db.From&lt;U&gt;().Where(…).Any())</c>。
        /// </para>
        /// </summary>
        [Fact]
        public void 投影位出现Any子查询_构建期否决()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate
                    {
                        db.From<OrderProbe>()
                            .Select(x => db.From<OrderProbe>("u").Where(u => u.Id == x.Id).Any());
                    });

                Assert.Equal("谓词位置", error.Feature);
                Assert.Contains("EXISTS", error.Message);
                Assert.Contains("SQL Server / Oracle", error.Message);

                // 必须指路，否则用户只知道「不行」，不知道「怎么改」。
                Assert.Contains("Sql.CaseWhen", error.Message);
            }
        }

        /// <summary>比较运算落进单值投影位 ⇒ 抛（同一个病灶，只是没有子查询）。</summary>
        [Fact]
        public void 投影位出现比较运算_构建期否决()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.From<OrderProbe>().Select(x => x.Qty > 5m); });

                Assert.Equal("谓词位置", error.Feature);
            }
        }

        /// <summary>
        /// <b>匿名对象的成员值</b>是谓词 ⇒ 抛，且报文<b>点名是哪个成员</b>
        /// （<c>new { Flag = … }</c> 时只说「投影表达式」会让人找不到是哪一个）。
        /// </summary>
        [Fact]
        public void 匿名对象成员是谓词_点名该成员()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.From<OrderProbe>().Select(x => new { Flag = x.Qty > 5m }); });

                Assert.Equal("谓词位置", error.Feature);
                Assert.Contains("Flag", error.Message);
            }
        }

        /// <summary>嵌套对象的成员同样是值位（递归装配，但每个叶子成员都要过守卫）。</summary>
        [Fact]
        public void 嵌套对象成员是谓词_也否决()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate
                    {
                        db.From<OrderProbe>().Select(x => new { L = new { Flag = x.Qty > 5m } });
                    });

                Assert.Equal("谓词位置", error.Feature);
                Assert.Contains("Flag", error.Message);
            }
        }

        /// <summary>
        /// <b><c>IS NULL</c> / <c>IS NOT NULL</c> 也是谓词</b>：<c>Select(x =&gt; x.Status != null)</c>
        /// 在 SS / Oracle 上同样无值类型可返回。
        /// </summary>
        [Fact]
        public void 投影位出现ISNULL_构建期否决()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.From<OrderProbe>().Select(x => x.Status != null); });

                Assert.Equal("谓词位置", error.Feature);
            }
        }

        // ═══════════════ 正例：CASE / 三元 必须放行（守卫不递归的意义）═══════════════

        /// <summary>
        /// <b>推荐写法放行</b>：<c>Sql.CaseWhen(条件, 1).Else(0).End&lt;int&gt;()</c> ——
        /// 谓词在 <c>CaseNode</c> 内部，顶层是 CASE，跨库可移植。
        /// <para>
        /// 这条是守卫「只查顶层」的<b>存在理由</b>：递归实现会把它一起拦掉，
        /// 而这恰恰是报文里给用户的出路。
        /// </para>
        /// </summary>
        [Fact]
        public void CaseWhen包住谓词_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(x => Sql.CaseWhen(x.Qty > 5m, 1).Else(0).End())
                    .ToRendered().Sql;

                Assert.Contains("CASE", sql);
            }
        }

        /// <summary>C# 三元运算符翻成 CASE，同样放行（用户最自然的新写法）。</summary>
        [Fact]
        public void 三元运算符包住谓词_放行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(x => x.Qty > 5m ? 1 : 0)
                    .ToRendered().Sql;

                Assert.Contains("CASE", sql);
            }
        }

        /// <summary>普通列投影不受影响（值位的 <c>ColumnNode</c> 不是谓词）。</summary>
        [Fact]
        public void 普通列投影_不受影响()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>().Select(x => x.Status).ToRendered().Sql;
                Assert.Contains("status", sql);
            }
        }

        /// <summary>
        /// <b>谓词位不受影响</b>：<c>WHERE x.Qty &gt; 5</c> 本来就该是谓词 ——
        /// 守卫只挂在投影入口，不能把 WHERE / HAVING / JOIN ON 一起误伤。
        /// </summary>
        [Fact]
        public void WHERE里的谓词_不受影响()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Where(x => x.Qty > 5m)
                    .Select(x => x.Id)
                    .ToRendered().Sql;

                Assert.Contains("WHERE", sql);
            }
        }
    }
}
