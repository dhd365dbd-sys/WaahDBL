using System;
using System.Collections.Generic;
using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// <b>集合运算的「参数名唯一」护栏</b>（V89 B0 审计项的回填）。
    /// <para>
    /// 审计时曾怀疑：compound 层的 <c>ORDER BY</c> 与成员 <c>SELECT</c> 各用一份
    /// <c>ParameterCollector</c>、都从 0 起编号 ⇒ 同一条 SQL 出现两个 <c>@p0</c>。
    /// <b>实测证明该怀疑不成立</b>：<c>ParamNode.Name</c> 只是<b>逻辑名</b>，
    /// 渲染器 <c>RenderParameter</c> 会按<b>出现顺序</b>统一重编号（跨成员、跨子片段连续递增），
    /// 所以最终 SQL 里不会重名 —— 相关设计写在 <c>SqlServerRenderer.RenderParameter</c> 的注释里。
    /// </para>
    /// <para>
    /// 本文件因此不是「修 bug」，而是<b>把这条隐式保证变成可断言的护栏</b>：
    /// 哪天有人把渲染期重编号去掉、改用 <c>ParamNode.Name</c> 直出，这里会立刻变红。
    /// </para>
    /// </summary>
    public class SetOperationParameterTests
    {
        private static WaahDBLContext CreateContext(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();

            switch (dialectName)
            {
                case "SqlServer": options.Dialect = new SqlServerDialect(); break;
                case "PostgreSql": options.Dialect = new PostgreSqlDialect(); break;
                case "MySql": options.Dialect = new MySqlDialect(); break;
                case "Oracle": options.Dialect = new OracleDialect(); break;
                case "Sqlite": options.Dialect = new SqliteDialect(); break;
                default:
                    throw new ArgumentException("未知方言：" + dialectName, "dialectName");
            }

            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>成员带参数 + 排序键 ⇒ 最终 SQL 里参数名全部唯一</b>（五方言）。
        /// <para>
        /// 三个参数跨「两个成员 → component → 投影表达式」生成，最终必须编号连续且不重复。
        /// </para>
        /// <para>
        /// ★ <b>D181 修正</b>：本用例原来把第三个参数放在 <c>ORDER BY COALESCE(…)</c> 里，
        /// 而那个形状<b>四家数据库都拒绝</b>（compound 的 ORDER BY 只能引用结果列本身：SS「ORDER BY items
        /// must appear in the select list」/ Oracle <c>ORA-01785</c> / PG <c>0A000</c> /
        /// SQLite「does not match any column」），只有 MySQL 放行 —— 即原来测的是一条跑不起来的 SQL。
        /// 现改为把参数放进<b>成员投影</b>（形态合法），排序键用裸结果列，护栏意图不变。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 成员与排序键的参数名不重复(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                RenderedSql rendered = db.From<TinyProbe>("t")
                    .Where(x => x.Id > 1)
                    .Select(x => new { x.Id, Tag = Sql.Func.Coalesce(x.LotNo, "z") })
                    .Union(db.From<TinyProbe>("t").Where(x => x.Id > 2)
                        .Select(x => new { x.Id, Tag = Sql.Func.Coalesce(x.LotNo, "y") }))
                    .OrderBy(r => new object[] { r.Tag, r.Id })
                    .ToRendered();

                AssertUniqueParameterNames(rendered);
            }
        }

        /// <summary>
        /// <b>排序键确实产生了参数</b>：否则上一条用例可能因为「压根没有第二个参数」而空转通过。
        /// <para>
        /// 这条是上一条的<b>前提校验</b> —— 两个断言必须成对存在，缺一个就会出现
        /// 「测试绿但根本没测到东西」的假绿。<c>COALESCE</c> 在<b>成员投影</b>里，
        /// 与排序键同处一条 SQL 但分属不同片段（成员 vs compound 层）。
        /// </para>
        /// </summary>
        [Fact]
        public void 排序键旁确实产生了参数()
        {
            using (WaahDBLContext db = CreateContext("PostgreSql"))
            {
                RenderedSql rendered = db.From<TinyProbe>("t")
                    .Select(x => new { x.Id, Tag = Sql.Func.Coalesce(x.LotNo, "z") })
                    .Union(db.From<TinyProbe>("t").Select(x => new { x.Id, Tag = Sql.Func.Coalesce(x.LotNo, "y") }))
                    .OrderBy(r => new object[] { r.Tag })
                    .ToRendered();

                Assert.Equal(2, rendered.Parameters.Count);
                Assert.Contains("COALESCE", rendered.Sql);
                for (int i = 0; i < rendered.Parameters.Count; i++)
                {
                    Assert.Contains(rendered.Parameters[i].Name, rendered.Sql);
                }
            }
        }

        /// <summary>
        /// <b>compound 的 ORDER BY 用表达式 ⇒ 构建期否决</b>（D181）。
        /// <para>
        /// 真库实测四家拒绝、只有 MySQL 放行 ⇒ 放行就是「MySQL 能跑、其余四家报错」的静默差异。
        /// 这条同时守住了否决<b>没有开太大</b>：上面两条裸列键必须照常能渲染。
        /// </para>
        /// </summary>
        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 复合查询_表达式排序键_构建期否决(string dialectName)
        {
            using (WaahDBLContext db = CreateContext(dialectName))
            {
                NotSupportedException ex = Assert.Throws<NotSupportedException>(delegate
                {
                    db.From<TinyProbe>("t")
                        .Select(x => x)
                        .Union(db.From<TinyProbe>("t").Select(x => x))
                        .OrderBy<TinyProbe>(x => new object[] { Sql.Func.Coalesce(x.LotNo, "z") })
                        .ToRendered();
                });

                Assert.Equal("集合运算排序", ex.Feature);
                Assert.Contains("ORDER BY 只能引用结果列本身", ex.Message);
            }
        }

        /// <summary>参数名唯一，且每个参数名在 SQL 里真的出现过。</summary>
        private static void AssertUniqueParameterNames(RenderedSql rendered)
        {
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < rendered.Parameters.Count; i++)
            {
                string name = rendered.Parameters[i].Name;
                Assert.True(names.Add(name), "参数名重复：" + name + "（同一语句里的两个同名参数会互相覆盖）");
                Assert.Contains(name, rendered.Sql);
            }
        }
    }
}
