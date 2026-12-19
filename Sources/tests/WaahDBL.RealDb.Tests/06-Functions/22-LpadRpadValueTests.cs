using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// <b>左/右填充 <c>LPAD / RPAD</c>（D360）</b>—— 五家三种写法，两家靠展开。
    /// <para>
    /// <b>五家的实现</b>：PostgreSQL / MySQL / Oracle 有原生 <c>LPAD/RPAD</c>；
    /// <b>SQL Server 没有</b> ⇒ <c>RIGHT(REPLICATE(pad, n) + LEFT(s, n), n)</c>；
    /// <b>SQLite 没有</b> ⇒ <c>CASE … REPLACE(HEX(ZEROBLOB(n)), '00', pad) … END</c>。
    /// </para>
    /// <para>
    /// <b>为什么必须真库</b>：三处只有跑起来才知道对不对 ——
    /// ① 展开式的「超长」分支是<b>截断到前 N 个</b>（写成 <c>substr(x, -n)</c> 就变成保留尾部）；
    /// ② SQL Server 的 <c>LEN</c> 不计尾随空格，用 <c>CASE + LEN</c> 会把 <c>"ab  "</c> 判错；
    /// ③ SQLite 的 <c>ZEROBLOB</c> 生成的是<b>字节</b>，靠 <c>HEX</c> 转文本才能当填充串。
    /// </para>
    /// <para>
    /// ★ 种子复用 <see cref="StringLengthRealDbTests"/> 的 <c>smoke_len</c> 表
    /// （id=1 <c>"abcdef"</c>、id=2 <c>"ab  "</c> 带两个尾随空格）——
    /// <b>同一份 DDL 只写一处</b>，避免两个文件各建一张表后漂移。
    /// </para>
    /// </summary>
    [Collection(SmokeLenCollection.Name)]
    public class LpadRpadValueTests
    {
        /// <summary>补齐 + 截断（左侧）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Lpad_不足则补_超长则截断(DbEngine engine)
        {
            StringLengthRealDbTests.Run(engine, delegate(WaahDBLContext db)
            {
                var row = db.From<SmokeLenRow>("c")
                    .Where(x => x.Id == 1)
                    .Select(x => new
                    {
                        Padded = Sql.Func.Lpad(x.Txt, 8, "-"),      // "abcdef" → "--abcdef"
                        Cut = Sql.Func.Lpad(x.Txt, 4, "-")          // "abcdef" → "abcd"（截断取前 4）
                    })
                    .ToList()
                    .Single();

                Assert.Equal("--abcdef", row.Padded);
                Assert.Equal("abcd", row.Cut);
            });
        }

        /// <summary>补齐 + 截断（右侧，语义与左侧对称）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Rpad_不足则补_超长则截断(DbEngine engine)
        {
            StringLengthRealDbTests.Run(engine, delegate(WaahDBLContext db)
            {
                var row = db.From<SmokeLenRow>("c")
                    .Where(x => x.Id == 1)
                    .Select(x => new
                    {
                        Padded = Sql.Func.Rpad(x.Txt, 8, "-"),      // "abcdef" → "abcdef--"
                        Cut = Sql.Func.Rpad(x.Txt, 4, "-")          // "abcdef" → "abcd"
                    })
                    .ToList()
                    .Single();

                Assert.Equal("abcdef--", row.Padded);
                Assert.Equal("abcd", row.Cut);
            });
        }

        /// <summary>
        /// <b>多字符填充串按字符循环</b>：<c>Lpad("ab", 5, "xy")</c> = <c>"xyxab"</c>、
        /// <c>Rpad("ab", 5, "xy")</c> = <c>"abxyx"</c>。
        /// <para>
        /// ★ 这条专治「把填充串当成单个字符」的写法：补 3 个字符要用到 <c>"xy"</c> 的 1.5 轮，
        /// 正确答案是<b>截断填充串</b>而不是重复整串。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Lpad与Rpad_多字符填充串_按字符循环(DbEngine engine)
        {
            StringLengthRealDbTests.Run(engine, delegate(WaahDBLContext db)
            {
                var row = db.From<SmokeLenRow>("c")
                    .Where(x => x.Id == 2)
                    .Select(x => new
                    {
                        // 先 Trim 把 "ab  " 变成 "ab"，纯化「填充」这一件事。
                        Left = Sql.Func.Lpad(Sql.Func.Trim(x.Txt), 5, "xy"),
                        Right = Sql.Func.Rpad(Sql.Func.Trim(x.Txt), 5, "xy")
                    })
                    .ToList()
                    .Single();

                Assert.Equal("xyxab", row.Left);
                Assert.Equal("abxyx", row.Right);
            });
        }

        /// <summary>
        /// <b>尾随空格不被吃掉</b>：<c>Lpad("ab  ", 4, "-")</c> = <c>"ab  "</c>（正好 4 个字符，不补也不截）。
        /// <para>
        /// ★ 这条钉的是 SQL Server 的展开式<b>不能</b>写成 <c>CASE WHEN LEN(s) &gt;= n</c>：
        /// <c>LEN("ab  ")</c> 在 SQL Server 上是 <b>2</b>，会误判成「不足」而补出一个 <c>-</c>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Lpad_尾随空格不被吃掉(DbEngine engine)
        {
            StringLengthRealDbTests.Run(engine, delegate(WaahDBLContext db)
            {
                string value = db.From<SmokeLenRow>("c")
                    .Where(x => x.Id == 2)
                    .Select(x => new { V = Sql.Func.Lpad(x.Txt, 4, "-") })
                    .ToList()
                    .Single()
                    .V;

                Assert.Equal("ab  ", value);
            });
        }
    }
}
