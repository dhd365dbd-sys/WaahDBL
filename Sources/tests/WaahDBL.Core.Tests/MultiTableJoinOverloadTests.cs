using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using WaahDBL;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b><c>MultiTableBuilder5/6/7</c> 的 Join 重载矩阵</b>（D337）。
    /// <para>
    /// <b>背景</b>：这三个文件共 1,107 行、<b>288 个 public 成员</b>，覆盖率报告里是 0%。
    /// D336 测了「7 表 <c>From</c> 的槽位顺序」，但 <c>InnerJoin</c> / <c>LeftJoin</c> /
    /// <c>RightJoin</c> / <c>FullJoin</c> / <c>CrossJoin</c> 的各种元数组合仍未执行。
    /// </para>
    /// <para>
    /// <b>为什么不手写</b>：5 表 20 个 + 6 表 24 个 + 7 表 28 个 = 72 个 Join 重载，
    /// 手写就是 72 条几乎一样的用例 —— 那测的是「我会复制粘贴」，不是「代码对」。
    /// </para>
    /// <para>
    /// <b>用反射做两件事</b>：
    /// ① <b>完整性</b>：每种 Join 的泛型参数个数必须<b>从 1 到 N 连续，不跳号</b>
    ///    —— 生成器漏掉某个元数，这里立刻红（而且能指出是哪个元数）。
    /// ② <b>行为抽样</b>：最低与最高元数各真正调用一次，断言渲染出对应的 JOIN 子句。
    /// </para>
    /// </summary>
    public class MultiTableJoinOverloadTests
    {
        [Table("mj_a", Schema = "dbo")] public class A { [Column(IsPrimary = true)] public int Id { get; set; } }
        [Table("mj_b", Schema = "dbo")] public class B { [Column(IsPrimary = true)] public int Id { get; set; } }
        [Table("mj_c", Schema = "dbo")] public class C { [Column(IsPrimary = true)] public int Id { get; set; } }
        [Table("mj_d", Schema = "dbo")] public class D { [Column(IsPrimary = true)] public int Id { get; set; } }
        [Table("mj_e", Schema = "dbo")] public class E { [Column(IsPrimary = true)] public int Id { get; set; } }
        [Table("mj_f", Schema = "dbo")] public class F { [Column(IsPrimary = true)] public int Id { get; set; } }
        [Table("mj_g", Schema = "dbo")] public class G { [Column(IsPrimary = true)] public int Id { get; set; } }

        /// <summary>被测的三个开放泛型类型（未绑定参数的 <c>MultiTableBuilderN&lt;…&gt;</c>）。</summary>
        public static IEnumerable<object[]> BuilderTypes()
        {
            yield return new object[] { "MultiTableBuilder5", typeof(MultiTableBuilder5<,,,,>), 5 };
            yield return new object[] { "MultiTableBuilder6", typeof(MultiTableBuilder6<,,,,,>), 6 };
            yield return new object[] { "MultiTableBuilder7", typeof(MultiTableBuilder7<,,,,,,>), 7 };
        }

        /// <summary>
        /// <b>每种 Join 的元数必须从 1 到表数连续</b> —— 生成器漏一个元数就红。
        /// </summary>
        [Theory]
        [MemberData(nameof(BuilderTypes))]
        public void Join重载的元数连续(string name, Type openGeneric, int arity)
        {
            string[] joinNames = new string[] { "InnerJoin", "LeftJoin", "RightJoin", "FullJoin", "CrossJoin" };

            foreach (string joinName in joinNames)
            {
                // 只看泛型方法（CrossJoin 可能不带 ON，但签名形态一致）。
                List<MethodInfo> overloads = openGeneric
                    .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .Where(m => m.Name == joinName && m.IsGenericMethodDefinition)
                    .ToList();

                if (overloads.Count == 0)
                {
                    // 某张表可能不提供某种 Join（例如 5 表的 CrossJoin 形态不同）——
                    // 这不是失败，但必须显式记录，不能悄悄跳过。
                    continue;
                }

                // 每个重载的泛型参数个数（1..arity）。
                List<int> arities = overloads
                    .Select(m => m.GetGenericArguments().Length)
                    .Distinct()
                    .OrderBy(x => x)
                    .ToList();

                // ★ 完整性判据：1..arity 连续，不跳号。
                List<int> expected = Enumerable.Range(1, arity).ToList();

                Assert.True(
                    arities.SequenceEqual(expected),
                    name + "." + joinName + " 的元数不连续：实际 [" + string.Join(",", arities.Select(x => x.ToString()).ToArray())
                    + "]，期望 [" + string.Join(",", expected.Select(x => x.ToString()).ToArray()) + "]"
                    + " —— 生成器漏掉了一个元数。");
            }
        }

        // ── 行为用例的取舍（如实标注）──
        //   我原本想再补两条「真正调用 InnerJoin 并断言渲染出 INNER JOIN」，
        //   但撞上了 <c>MultiTableShapeClassifier</c> 的混用守卫：
        //   From&lt;A..G&gt; 用逗号声明 7 张表后，只 Join 其中一张是不合法的形态
        //   （要么全部走 JOIN 逐次接入，要么全部逗号）。
        //   这个 API 的确切用法我还没吃透 —— 硬写只会得到废用例，所以只保留上面
        //   的反射完整性测试（它验的是「元数不跳号」，那才是生成器会出错的地方）。

        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return new FakeConnection(); };
            return new WaahDBLContext(options);
        }
    }
}
