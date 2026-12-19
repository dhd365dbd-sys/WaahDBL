using System;
using System.Collections.Generic;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 集合运算与 <c>WITH</c> 的组合（V86）。
    /// <para>
    /// <b>修的是什么</b>：<c>SetOperationNode</c> 此前不实现 <c>IWithStatement</c>，没有 WITH 载体；
    /// 而渲染器对<b>每个</b> <c>SelectNode</c> 操作数都会输出它自己的 WITH。于是「两侧成员各自带
    /// 同一份定义」的 compound 会渲染成：
    /// </para>
    /// <code>
    /// WITH ids AS (…) SELECT x.Id FROM ids x
    /// UNION WITH ids AS (…) SELECT y.Id FROM ids y
    /// </code>
    /// <para>
    /// <b>中缀 <c>UNION WITH</c>，五方言全部语法错误</b>，而构建期一句拦截都没有。
    /// 修法是给节点加 WITH 载体 + 渲染期「头部输出一次、操作数抑制」，
    /// 且提升动作只在 <c>SetOperationBuilder</c> 里做（CTE 体内部的 compound 不能提升，
    /// 否则递归成员的自我引用会被推进定义体内部）。
    /// </para>
    /// </summary>
    public class CteSetOperationTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        /// <summary>装配一条 <c>WITH ids AS (…) </c> 的 CTE 定义区。</summary>
        private static CteSet<CteRefundIdRow> BuildIdsCte(WaahDBLContext db)
        {
            CteSet<CteRefundIdRow> ctes = db.Ctes<CteRefundIdRow>("ids");
            ctes["ids"].Body = db.From<RefundProbe>(db["r"])
                .Select<RefundProbe, CteRefundIdRow>(r => new CteRefundIdRow { Id = r.OrderId });
            return ctes;
        }

        /// <summary>统计 SQL 文本里 <c>WITH</c> 出现的次数。</summary>
        private static int CountWith(string sql)
        {
            int count = 0;
            int index = 0;
            while ((index = sql.IndexOf("WITH", index, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                count++;
                index += 4;
            }

            return count;
        }

        /// <summary>
        /// 两侧都用同一个 CTE 做数据源 ⇒ <b>只允许出现一处 WITH</b>（在语句最前面）。
        /// </summary>
        [Fact]
        public void CTE成员参与集合运算_只输出一处WITH()
        {
            using (WaahDBLContext db = CreateContext())
            {
                CteSet<CteRefundIdRow> ctes = BuildIdsCte(db);

                var left = db.From<CteRefundIdRow>(ctes["ids", "x"])
                    .Select<CteRefundIdRow, CteRefundIdRow>(r => new CteRefundIdRow { Id = r.Id });
                var right = db.From<CteRefundIdRow>(ctes["ids", "y"])
                    .Select<CteRefundIdRow, CteRefundIdRow>(r => new CteRefundIdRow { Id = r.Id });

                string sql = left.Union(right).ToRendered().Sql;

                Assert.Equal(1, CountWith(sql));
                Assert.StartsWith("WITH \"ids\" AS (", sql);
                Assert.Contains(" UNION ", sql);
                Assert.DoesNotContain("UNION WITH", sql);
            }
        }

        /// <summary>两侧 CTE 不同 ⇒ 两份定义都要在语句头的同一个 WITH 里，仍只有一处 WITH。</summary>
        [Fact]
        public void 两侧不同CTE_合并到同一处WITH()
        {
            using (WaahDBLContext db = CreateContext())
            {
                CteSet<CteRefundIdRow> leftCtes = BuildIdsCte(db);

                CteSet<CteRefundIdRow> rightCtes = db.Ctes<CteRefundIdRow>("ids2");
                rightCtes["ids2"].Body = db.From<RefundProbe>(db["r2"])
                    .Select<RefundProbe, CteRefundIdRow>(r => new CteRefundIdRow { Id = r.OrderId });

                var left = db.From<CteRefundIdRow>(leftCtes["ids", "x"])
                    .Select<CteRefundIdRow, CteRefundIdRow>(r => new CteRefundIdRow { Id = r.Id });
                var right = db.From<CteRefundIdRow>(rightCtes["ids2", "y"])
                    .Select<CteRefundIdRow, CteRefundIdRow>(r => new CteRefundIdRow { Id = r.Id });

                string sql = left.Union(right).ToRendered().Sql;

                Assert.Equal(1, CountWith(sql));
                Assert.Contains("\"ids\" AS (", sql);
                Assert.Contains("\"ids2\" AS (", sql);
                Assert.DoesNotContain("UNION WITH", sql);
            }
        }

        /// <summary>
        /// 集合运算 + CTE 的 <c>Any()</c>：WITH 必须在<b>最外层</b>
        /// （<c>WITH … SELECT CASE WHEN EXISTS (…)</c>），不能在 EXISTS 的子查询里。
        /// <para>
        /// 修之前调用方给 <c>ExistsProbe</c> 传的是 <c>null</c>，WITH 根本没搬出去 ⇒
        /// 子查询里引用 <c>ids</c> 却找不到定义（数据库报对象不存在）。
        /// </para>
        /// </summary>
        [Fact]
        public void CTE集合运算的Any_把WITH提到最外层()
        {
            using (WaahDBLContext db = CreateContext())
            {
                CteSet<CteRefundIdRow> ctes = BuildIdsCte(db);

                var left = db.From<CteRefundIdRow>(ctes["ids", "x"])
                    .Select<CteRefundIdRow, CteRefundIdRow>(r => new CteRefundIdRow { Id = r.Id });
                var right = db.From<CteRefundIdRow>(ctes["ids", "y"])
                    .Select<CteRefundIdRow, CteRefundIdRow>(r => new CteRefundIdRow { Id = r.Id });

                var setQuery = (SetOperationBuilder<CteRefundIdRow>)left.Union(right);
                string sql = setQuery.RenderAnySql().Sql;

                int withCount = CountWith(sql);
                Assert.True(withCount == 1, "WITH 出现 " + withCount + " 次（期望 1）。实际 SQL：" + sql);
                Assert.StartsWith("WITH ", sql);
                Assert.Contains("EXISTS", sql);
            }
        }

        /// <summary>
        /// 递归 CTE 的<b>递归成员</b>同样带定义，但那是自引用，<b>不能</b>被提升到定义体内部。
        /// <para>
        /// 本文件<b>不重复</b>造那份物料：递归 CTE 由 <c>29-RecursiveCteShapeTests</c>
        /// （跨方言 12 条，断言完整 SQL 文本）覆盖 —— 若定义被推进定义体内部，
        /// 会直接渲染出 <c>… UNION WITH t AS (…)</c> 而全部变红。
        /// 这里补一条最小反证：确认 <c>SetOperationNode</c> 的构造函数<b>不会</b>偷偷收集
        /// 操作数的 WITH（否则任何 compound 都会带上它）。
        /// </para>
        /// </summary>
        [Fact]
        public void 集合运算节点_构造时不自动收集WITH()
        {
            using (WaahDBLContext db = CreateContext())
            {
                CteSet<CteRefundIdRow> ctes = BuildIdsCte(db);

                var member = db.From<CteRefundIdRow>(ctes["ids", "x"])
                    .Select<CteRefundIdRow, CteRefundIdRow>(r => new CteRefundIdRow { Id = r.Id });

                // 单条成员自己渲染时，WITH 在语句首（这是它的语句级定义）。
                string single = member.ToRendered().Sql;
                Assert.StartsWith("WITH ", single);

                // 但「节点」本身不是语句，构造时不该把定义吸附上去。
                var setNode = new WaahDBL.SqlNode.SetOperationNode(
                    new WaahDBL.SqlNode.SelectNode(), WaahDBL.SqlNode.SetOperation.Union, new WaahDBL.SqlNode.SelectNode());
                Assert.Empty(setNode.With);
            }
        }
    }
}
