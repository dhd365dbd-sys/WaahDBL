using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// <c>Sql.Func.Substring</c> 的<b>值语义</b>（D211）：起点 <b>1 起算</b>，与 C# <c>String.Substring</c>
    /// 的 0 起算<b>不同</b>。
    /// <para>
    /// 之前这个契约<b>只活在 SQL 文本里</b>：金样只断言渲染出 <c>SUBSTRING(x, 1, 3)</c>，
    /// 没有任何用例跑过值。所以「用户按 C# 习惯写 <c>Substring(s, 1, 3)</c> 想要 <c>"BCD"</c>、
    /// 实际拿到 <c>"ABC"</c>」这件事，测试完全兜不住 —— 五家一致地错，跨库对比也发现不了。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class SubstringValueTests
    {
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 起点1起算_五家取值一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    Insert(db, "ABCDEF");

                    // ① 1 起算：从第 1 个字符开始取 3 个 → "ABC"
                    //    （C# 的 "ABCDEF".Substring(1,3) 是 "BCD"，两者差一位 —— D211 把它写进参数名 startOneBased）
                    Assert.Equal("ABC", One(db, 1, 3));

                    // ② 从第 2 个字符开始 → "BCD"（C# 的 Substring(1,3) 对应的正是这一行）
                    Assert.Equal("BCD", One(db, 2, 3));

                    // ③ 取到末尾的最后一个字符
                    Assert.Equal("F", One(db, 6, 1));

                    // ④ 整串
                    Assert.Equal("ABCDEF", One(db, 1, 6));
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 下标来自列_运行期求值_同语义(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    // 起点由列算出来（`id - id + 2`）：构建期守卫无从得知（只拦能求出的值），
                    // 但语义必须与常量写法完全一致。
                    //
                    // ★ 用整数列而不是 `(int)decimal列`：后者在 PG 上渲染成 `TRUNC(qty,0)`（numeric），
                    //   而 PG 的 substring 第三个重载要求 int —— 会得到「函数不存在」而不是语义错误。
                    //   这也说明「起点表达式必须是整数类型」是使用者的责任，不是本库能替你猜的。
                    db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new Scratch { Name = "ABCDEF", Qty = 1m, Flag = true, Created = new DateTime(2026, 1, 1) })
                        .Execute();

                    string value = db.From<Scratch>()
                        .Select(x => new { V = Sql.Func.Substring(x.Name, x.Id - x.Id + 2, 3) })
                        .First().V;

                    Assert.Equal("BCD", value);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        private static void Insert(WaahDBLContext db, string name)
        {
            db.InsertInto<Scratch>()
                .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                .Values(new Scratch { Name = name, Qty = 1m, Flag = true, Created = new DateTime(2026, 1, 1) })
                .Execute();
        }

        private static string One(WaahDBLContext db, int startOneBased, int length)
        {
            return db.From<Scratch>()
                .Select(x => new { V = Sql.Func.Substring(x.Name, startOneBased, length) })
                .First().V;
        }
    }
}
