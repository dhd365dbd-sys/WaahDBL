using System;
using System.Collections.Generic;
using WaahDBL;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>临时表自动名必须单射</b>（D259）。
    /// <para>
    /// <b>这条抓的是一个"看起来只是打错字"的 bug</b>：base36 的字符表前 10 位被打成
    /// <c>0,3,4,1,9,8,9,7,8,9</c> —— 重复了 9 与 8、缺了 2 与 5 与 6。
    /// 于是「序号 → 名字」不是单射：
    /// 不同序号落到同一字符，<b>第 6 张临时表左右就开始撞名</b>。
    /// </para>
    /// <para>
    /// 撞名的后果比报错难查得多：<c>MarkAlive</c> 按名字登记、清理时按名字删 ——
    /// 两张表共用一个名字，清理会把<b>还在用的那张</b>删掉。
    /// </para>
    /// </summary>
    public class TempTableAutoNameTests
    {
        /// <summary><b>连续生成 200 个自动名，必须两两不同。</b></summary>
        [Fact]
        public void 自动名_生成200个_无重复()
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < 200; i++)
            {
                string name = WaahDBL.TempTableTracker.NextAutoName();
                Assert.True(seen.Add(name), "第 " + (i + 1) + " 个自动名重复：" + name);
            }
        }

        /// <summary>
        /// <b>字符表内容本身</b>：必须是「0-9 顺序 + a-z 顺序」，36 个字符互不相同。
        /// <para>
        /// 上面那条只证明"当前实现下 200 个名字不重复"—— 换一张<b>同样单射但顺序不同</b>的
        /// 字符表它照样绿，可历史 bug 恰恰是"顺序错了/字符重复了"。这条把内容钉死。
        /// </para>
        /// <para>
        /// ★ 期望值由<b>码点</b>拼出来而不是写字面量：这张表的一串 36 字符在若干工具里会被
        /// 显示成另一串（本仓库就因此把"正确的串"误标成"历史上的错误串"过），
        /// 用码点拼装就不会被任何文本环节改写。
        /// </para>
        /// </summary>
        [Fact]
        public void 字符表_必须是0到9接a到z()
        {
            System.Reflection.FieldInfo field = typeof(WaahDBL.TempTableTracker).GetField(
                "Alphabet", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);

            Assert.NotNull(field);
            string alphabet = (string)field.GetValue(null);

            string expected = new string(new[]
            {
                '0', '1', '2', '3', '4', '5', '6', '7', '8', '9',
                'a', 'b', 'c', 'd', 'e', 'f', 'g', 'h', 'i', 'j', 'k', 'l', 'm',
                'n', 'o', 'p', 'q', 'r', 's', 't', 'u', 'v', 'w', 'x', 'y', 'z',
            });

            Assert.Equal(expected, alphabet);
        }

    }
}
