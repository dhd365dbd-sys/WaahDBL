using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// <b><c>Sql.Func.NullIf</c> 公开门面的真库用例</b>（D333）—— 补「入口级部分覆盖」。
    /// <para>
    /// <b>缺口</b>：枚举渲染 <c>F(SqlFunction.NullIf, …)</c> 在五个 <c>*FunctionTests</c> 里都有测，
    /// 但<b>用户实际写的那一行</b> <c>Sql.Func.NullIf(a, b)</c> 全库<b>零调用</b> ——
    /// 表达式树翻译路径（静态 MethodInfo 匹配）没有任何用例钉住。
    /// 对比：<c>Sql.Func.Coalesce</c> 在 <c>CrossDialect/03-CrossDialectFunctionTests</c> 有门面调用。
    /// </para>
    /// <para>
    /// <b>为什么门面要单独测</b>：渲染层测的是「给定 <c>SqlFunction.NullIf</c> 节点能渲染出什么」；
    /// 门面测的是「<c>Sql.Func.NullIf(o.Col, x)</c> 这棵表达式树<b>能不能被翻译成那个节点</b>」。
    /// 后者断了，用户写的代码直接抛「不支持的方法调用」——而渲染测试永远是绿的。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class FuncFacadeNullIfTests
    {
        /// <summary>
        /// <b><c>NULLIF(lastname, 'Adams')</c> 的值语义</b>：相等时为 NULL，否则原值。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void NullIf门面_相等时为NULL(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                var rows = db.From<Person>()
                    .Select(p => new
                    {
                        p.BusinessEntityId,
                        Original = p.LastName,
                        Masked = Sql.Func.NullIf(p.LastName, "Adams")
                    })
                    .OrderBy(p => new object[] { p.BusinessEntityId })
                    .ToList();

                Assert.NotEmpty(rows);

                // 种子里的 Adams 行：masked 必须是 NULL；其余行必须原样返回。
                var adams = rows.Where(r => r.Original == "Adams").ToList();
                Assert.NotEmpty(adams);
                Assert.All(adams, r => Assert.Null(r.Masked));

                var others = rows.Where(r => r.Original != "Adams").ToList();
                Assert.NotEmpty(others);
                Assert.All(others, r => Assert.Equal(r.Original, r.Masked));
            }
        }

        /// <summary>
        /// <b>谓词里的 <c>NULLIF</c></b>：<c>WHERE NULLIF(lastname,'Adams') IS NULL</c>
        /// 应等价于 <c>WHERE lastname = 'Adams'</c>。
        /// <para>证明它不只在投影里能翻译，在 <c>WHERE</c> 里也能。</para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void NullIf门面_谓词里可用(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                long byNullIf = db.From<Person>()
                    .Where(p => Sql.Func.NullIf(p.LastName, "Adams") == null)
                    .Count();

                long byEquals = db.From<Person>()
                    .Where(p => p.LastName == "Adams")
                    .Count();

                Assert.True(byEquals > 0, "种子里应有 Adams 行 —— 否则本用例没测到东西。");
                Assert.Equal(byEquals, byNullIf);
            }
        }
    }
}
