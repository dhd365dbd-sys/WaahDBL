using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace WaahDBL.RealDb.Tests.Infrastructure
{
    /// <summary>
    /// <b>测试基础设施的契约</b>：凡是动共享脚手架（<c>waahdbltest.smoke_*</c>）的测试类，
    /// 必须挂 <see cref="ScratchCollection"/>。
    /// <para>
    /// <b>为什么需要这条守卫</b>：<c>RealDbBusinessScratch.Seed</c> 会
    /// <c>DELETE</c> 四张共享表再灌固定行，而 <c>ScratchCollection</c> 的唯一作用就是
    /// 让这些类<b>串行</b>。漏挂一个 ⇒ 它跑到 xunit 的隐式独立 Collection 里，与其余 19 个类并行，
    /// 一边 <c>DELETE FROM Person</c>、另一边正断言 <c>Count() == 12</c> ——
    /// <b>偶发假红，且失败点指向与实现无关的地方</b>。
    /// </para>
    /// <para>
    /// <b>为什么用源码扫描而不是反射</b>：xunit 的 <c>[Collection]</c> 是编译期特性，
    /// 反射能读出「有没有挂」，但读不出「该不该挂」—— 那个信息在方法体里
    /// （调没调 <c>Seed</c>），反射拿不到。源码扫描是唯一能把两边对上的办法。
    /// </para>
    /// <para>
    /// ★ 与 <c>SqlNodeChildrenContractTests</c> 同一思路：把「记得挂 Collection」
    /// 从注释铁律变成一条会红的用例。
    /// </para>
    /// </summary>
    public class TestInfrastructureContractTests
    {
        private const string CollectionAttribute = "[Collection(ScratchCollection.Name)]";

        private const string SelfFileName = "TestInfrastructureContractTests.cs";

        /// <summary>
        /// <b>调用共享脚手架 <c>Seed</c> / <c>Recreate</c> 的测试类必须挂 <c>ScratchCollection</c></b>。
        /// <para>
        /// 这条守卫抓到过的真实案例：<c>06-Functions/14-CastValueTests.cs</c>
        /// 在 5 个用例里 <c>RealDbBusinessScratch.Seed(...)</c>，却没挂 Collection。
        /// </para>
        /// </summary>
        [Fact]
        public void 使用共享脚手架的测试类必须挂ScratchCollection()
        {
            string root = FindRepoRoot();
            if (root == null)
            {
                // 找不到仓库根（打包发布 / 非常规工作目录）⇒ 守卫不生效，但**不判红**：
                // 这是基础设施检查，不该因为运行位置不同就把构建弄挂。
                return;
            }

            string testsDir = Path.Combine(root, "Sources", "WaahDBL", "tests", "WaahDBL.RealDb.Tests");
            if (!Directory.Exists(testsDir))
            {
                return;
            }

            List<string> offenders = new List<string>();

            foreach (string file in Directory.GetFiles(testsDir, "*.cs", SearchOption.AllDirectories))
            {
                string fileName = Path.GetFileName(file);

                // 自身跳过：本文件必然含有那些方法名的字符串。
                if (fileName == SelfFileName)
                {
                    continue;
                }

                // Infrastructure 目录放的是**实体定义与脚手架本身**（它们当然会引用自己），
                // 不是测试类，不需要挂 Collection。
                if (file.IndexOf(Path.DirectorySeparatorChar + "Infrastructure" + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    continue;
                }

                string text = File.ReadAllText(file);

                if (!UsesSharedScratch(text))
                {
                    continue;
                }

                if (text.IndexOf(CollectionAttribute, StringComparison.Ordinal) >= 0)
                {
                    continue;
                }

                offenders.Add(Relative(root, file));
            }

            Assert.True(
                offenders.Count == 0,
                "以下测试类动共享脚手架（Seed / Recreate），却没有挂 " + CollectionAttribute + "：\n  "
                + string.Join("\n  ", offenders.ToArray())
                + "\n\n后果：它们会与 ScratchCollection 里的类**并行**，一边 DELETE 共享表、"
                + "另一边断言行数 ⇒ 偶发假红，且失败点与真正成因无关。");
        }

        /// <summary>
        /// 是否**调用**了共享脚手架（按「点 + 方法名 + 左括号」判，避开注释里的纯文字提及）。
        /// </summary>
        private static bool UsesSharedScratch(string text)
        {
            return text.IndexOf("RealDbBusinessScratch.Seed(", StringComparison.Ordinal) >= 0
                || text.IndexOf("RealDbBusinessScratch.Clear(", StringComparison.Ordinal) >= 0
                || text.IndexOf("RealDbJoinScratch.Recreate(", StringComparison.Ordinal) >= 0
                || text.IndexOf("RealDbJoinScratch.Drop(", StringComparison.Ordinal) >= 0
                || text.IndexOf("RealDbUpsertScratch.EnsureExists(", StringComparison.Ordinal) >= 0
                || text.IndexOf("RealDbScratch.Recreate(", StringComparison.Ordinal) >= 0;
        }

        /// <summary>从测试程序集目录向上找仓库根（含 <c>.git</c> 的那一级）。</summary>
        private static string FindRepoRoot()
        {
            DirectoryInfo dir = new DirectoryInfo(AppContext.BaseDirectory);

            while (dir != null)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, ".git")))
                {
                    return dir.FullName;
                }

                dir = dir.Parent;
            }

            return null;
        }

        private static string Relative(string root, string file)
        {
            return file.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                ? file.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, '/')
                : file;
        }
    }
}
