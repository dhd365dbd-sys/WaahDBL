using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using WaahDBL;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 临时表<b>自动命名</b>的护栏（D245）。
    /// <para>
    /// <b>为什么放在 Core 而不是真库</b>：自动命名是<b>纯函数</b>（自增序号 + 36 进制编码），
    /// 不需要任何数据库。真库里那条「8 线程 × 3 张不重名」的用例（<c>TempTableNamingAndOrphanTests</c>）
    /// 只抽样 24 个名字，而且需要五引擎环境才跑得起来 —— 护栏应该比它<b>更容易被跑到</b>。
    /// </para>
    /// <para>
    /// <b>这两条锁的是什么</b>：命名唯一性依赖两个隐含前提 ——
    /// ① 字母表恰好有 36 个<b>互不相同</b>的字符；② 序号来自原子自增、且每次都推进。
    /// 任何一条被破坏，都会在<b>某个 36 的倍数附近</b>才开始撞名，抽样测试很可能恰好错过。
    /// </para>
    /// </summary>
    public class TempTableNamingTests
    {
        /// <summary>
        /// <b>字母表必须是 36 个互不相同的字符。</b>
        /// <para>
        /// 这是 36 进制编码正确性的<b>前置条件</b>：<c>Alphabet[value % 36]</c> 只有在
        /// 36 个字符两两不同时才是单射。若混入重复字符（例如把 <c>0123456789</c> 敲成
        /// <c>0123456789</c>），不同的序号会编码成同一个名字，而<b>抽样测试未必撞上</b>。
        /// </para>
        /// <para>
        /// 断言方式：反射读私有常量 —— 直接检查<b>字符集</b>，不必等某次运行恰好踩中重复。
        /// 字段改名会让 <c>Assert.NotNull(field)</c> 立刻红，不会静默失效。
        /// </para>
        /// </summary>
        [Fact]
        public void 命名字母表_必须是36个互不相同的字符()
        {
            FieldInfo field = typeof(TempTableTracker).GetField(
                "Alphabet",
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.NotNull(field);

            string alphabet = (string)field.GetRawConstantValue();

            Assert.NotNull(alphabet);
            Assert.Equal(36, alphabet.Length);
            Assert.Equal(36, alphabet.Distinct().Count());
        }

        /// <summary>
        /// <b>前 1000 个自动名互不相同</b>（远大于 36 的任何一个完整周期）。
        /// <para>
        /// 1000 个连续序号必然覆盖 36 进制的所有低位取值，所以只要字母表有重复或有任何
        /// 「不同序号 → 同名」的映射，这里一定撞上 —— 这正是真库那条 24 个样本做不到的。
        /// </para>
        /// </summary>
        [Fact]
        public void 自动命名_前1000个互不相同()
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);

            for (int i = 0; i < 1000; i++)
            {
                string name = TempTableTracker.NextAutoName();

                Assert.True(seen.Add(name), "第 " + i + " 个自动名与前面的重复：" + name);
            }
        }
    }
}
