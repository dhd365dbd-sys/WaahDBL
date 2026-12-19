using System;
using System.Reflection;
using WaahDBL.Dialect;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// CASE 结果类型进签名（D198）：<c>.End()</c> 不再是泛型方法，类型由首个 THEN/When 的结果推断。
    /// <para>
    /// 「编译期挡住类型说谎」没法用运行期断言直接证明（写错就编译不过），所以这里改用
    /// <b>反射钉住签名形态</b> + 一正一反两条可用性用例：
    /// 正例证明推断出来的就是 <c>int</c>（能直接与 <c>1</c> 比较）；反例证明没有泛型可写。
    /// </para>
    /// </summary>
    public class CaseResultTypeTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void 搜索式_End不再泛型_返回推断类型()
        {
            MethodInfo end = typeof(Sql.SearchedCaseBuilder<int>).GetMethod("End");

            Assert.NotNull(end);
            Assert.False(end.IsGenericMethod, "End 不应再有泛型参数 —— 结果类型已在 Builder 上定型。");
            Assert.Equal(typeof(int), end.ReturnType);
        }

        [Fact]
        public void 简单式_两阶段_End返回结果类型且操作数类型仍受约束()
        {
            // 第一阶段：只有操作数类型（string），结果类型由 When 推断。
            MethodInfo[] stageOne = typeof(Sql.SimpleCaseBuilder<string>).GetMethods(
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            Assert.True(stageOne.Length == 2, "阶段一应有 2 个 When 重载（值 / 标量子查询）。");
            Assert.All(stageOne, m => Assert.Equal("When", m.Name));
            Assert.All(stageOne, m => Assert.True(m.IsGenericMethod));

            // 第二阶段：结果类型已锁定为 int，End 直接返回 int。
            MethodInfo end = typeof(Sql.SimpleCaseBuilder<string, int>).GetMethod("End");
            Assert.NotNull(end);
            Assert.False(end.IsGenericMethod);
            Assert.Equal(typeof(int), end.ReturnType);

            // WHEN 的值仍必须是操作数类型（string）—— 混条件/混值的编译期防线没被削弱。
            MethodInfo when = typeof(Sql.SimpleCaseBuilder<string, int>).GetMethod(
                "When", new Type[] { typeof(string), typeof(int) });
            Assert.NotNull(when);
        }

        [Fact]
        public void 搜索式_End可用于值位比较()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Where(o => Sql.CaseWhen(o.Qty > 100m, 1).Else(0).End() == 1)
                    .ToRendered().Sql;

                Assert.Contains("CASE WHEN", sql);
                Assert.Contains("= @p", sql);
            }
        }

        [Fact]
        public void 搜索式_显式object仍可混类型_作为逃生舱()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Select(o => new { V = Sql.CaseWhen<object>(o.Qty > 100m, 1).Else("many").End() })
                    .ToRendered().Sql;

                Assert.Contains("ELSE @p2 END", sql);
            }
        }

        [Fact]
        public void 搜索式_非首支子查询_类型仍是投影类型()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .Select(x => new
                    {
                        V = Sql.CaseWhen(x.Qty > 100m, 0m)
                            .When(x.Qty > 50m,
                                db.From<RefundProbe>("r").Where(r => r.Amount > 5m)
                                    .Select(r => r.Amount).Take(1))
                            .Else(0m)
                            .End()
                    })
                    .ToRendered().Sql;

                Assert.Contains("CASE WHEN", sql);
                Assert.Contains("(SELECT", sql);
                Assert.Contains("ELSE @p", sql);
            }
        }

        [Fact]
        public void 简单式_首支子查询_由投影类型定型()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .Select(x => new
                    {
                        V = Sql.Case(x.Status)
                            .When("OK", db.From<RefundProbe>("r").Select(r => r.Amount).Take(1))
                            .Else(0m)
                            .End()
                    })
                    .ToRendered().Sql;

                Assert.Contains("CASE ", sql);
                Assert.Contains("(SELECT", sql);
                Assert.Contains("ELSE @p", sql);
            }
        }

        [Fact]
        public void 简单式_非首支与Else子查询()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>("o")
                    .Select(x => new
                    {
                        V = Sql.Case(x.Status)
                            .When("OK", 1m)
                            .When("NG", db.From<RefundProbe>("r").Select(r => r.Amount).Take(1))
                            .Else(db.From<RefundProbe>("r").Select(r => r.Amount).Take(1))
                            .End()
                    })
                    .ToRendered().Sql;

                Assert.Contains("WHEN @p", sql);
                Assert.Contains("(SELECT", sql);
            }
        }

        [Fact]
        public void 首值为null_用强转推断类型()
        {
            using (WaahDBLContext db = CreateContext())
            {
                RenderedSql rendered = db.From<OrderProbe>("o")
                    .Select(x => new
                    {
                        V = Sql.CaseWhen(x.Status == "OK", (string)null).Else("x").End()
                    })
                    .ToRendered();

                Assert.Contains("CASE WHEN", rendered.Sql);
                Assert.Contains("ELSE @p", rendered.Sql);
                // @p0 = 条件、@p1 = THEN 的 null、@p2 = ELSE。
                Assert.Null(rendered.Parameters[1].Value);
            }
        }

        [Fact]
        public void 简单式_End可用于值位比较()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe>()
                    .Where(o => Sql.Case(o.Status).When("OK", 3).When("NG", 2).Else(1).End() == 3)
                    .ToRendered().Sql;

                Assert.Contains("CASE ", sql);
                Assert.Contains("WHEN", sql);
            }
        }
    }
}
