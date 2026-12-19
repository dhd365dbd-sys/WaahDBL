using System;
using System.Collections.Generic;
using WaahDBL.Dialect;
using WaahDBL.SqlNode;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>多表「逗号形态」的关联谓词识别</b>（V89 B2）：
    /// 函数包裹的列比较（<c>LOWER(a.LotNo) = LOWER(b.LotNo)</c>）必须被认成跨表谓词。
    /// <para>
    /// <b>修的是什么</b>：<c>SqlNodeInspector.CollectSingleAlias</c> 原本只认
    /// Column / Binary / Unary / BooleanValue 四类容器，函数包裹的列折叠不出别名 ⇒
    /// 两侧都是 null ⇒ 判成「没有跨表关联谓词」⇒ 多表逗号形态被
    /// <c>MultiTableShapeClassifier</c> 当成笛卡尔积<b>构建期误杀</b>。
    /// </para>
    /// <para>
    /// 判据收紧的方向没有变：子树里出现两个不同别名时仍返回 null（那是「已经跨表的子表达式」，
    /// 不是一条关联谓词）。
    /// </para>
    /// </summary>
    public class MultiTableShapeAliasTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return new FakeConnection(); };
            return new WaahDBLContext(options);
        }

        /// <summary>
        /// <b>函数包裹的关联谓词：不抛、且渲染出逗号形态</b>。
        /// </summary>
        [Fact]
        public void 函数包裹的关联谓词_不再被误判为笛卡尔积()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.From<OrderProbe, OrderProbe>("a", "b")
                    .Where((a, b) => Sql.Func.Lower(a.LotNo) == Sql.Func.Lower(b.LotNo))
                    .ToRendered().Sql;

                Assert.Contains("WHERE", sql);
                Assert.Contains("FROM", sql);
            }
        }

        /// <summary>
        /// <b>纯单表条件的逗号形态仍要否决</b>：<c>WHERE a.Id &gt; 1</c> 不构成关联谓词，
        /// 多表时那就是笛卡尔积。
        /// <para>
        /// 反向断言是必须的 —— 只测「函数写法能过」时，把判据改成「永远返回 true」也能骗过，
        /// 而那会让真正的笛卡尔积静默放行。
        /// </para>
        /// </summary>
        [Fact]
        public void 单表条件的多表逗号形态_仍然否决()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<OrderProbe, OrderProbe>("a", "b")
                        .Where((a, b) => a.Id > 1)
                        .ToRendered();
                });
            }
        }

        /// <summary>
        /// <b>两侧别名不同才叫关联</b>：<c>a.X = a.Y</c> 是同一张表的自比较，不算跨表。
        /// </summary>
        [Fact]
        public void 同一别名的自比较_不算关联谓词()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<OrderProbe, OrderProbe>("a", "b")
                        .Where((a, b) => Sql.Func.Lower(a.LotNo) == Sql.Func.Lower(a.Status))
                        .ToRendered();
                });
            }
        }
    }
}
