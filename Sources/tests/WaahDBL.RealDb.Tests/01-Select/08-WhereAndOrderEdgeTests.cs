using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Select
{
    /// <summary>
    /// <b>§1.4 谓词与排序的边角</b> —— 三条<b>只在特定方言或特定调用顺序下才现形</b>的回归。
    /// <para>
    /// <b>这三个为什么单独留一篇</b>：它们既不属「基础等值筛选」，也不属「排序/分页」的正题 ——
    /// 单独写要挑数据（要同时有 <c>NULL</c>、空串、稳定 id），合在一起又能共用同一份 6 行种子。
    /// 数据来自 <see cref="RealDbStudentScratch"/>：1 Jack / 2 Jackie / 3 Tom /
    /// <b>4 空串</b> / <b>5 NULL</b> / 6 Alice —— 空串与 NULL 各有且只有一个，断言才分得清。
    /// </para>
    /// <para>
    /// ★ 这三条的共同点：<b>「另一种写法能过」并不代表当前写法对</b>。
    /// 空串比较是「同一句 C# 在一家静默给空集」，重复排序键是「同一句 C# 在一家直接报错」——
    /// 都是只看单一方言永远发现不了的类型。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class WhereAndOrderEdgeTests
    {
        /// <summary>每条用例统一的生命周期：重建表 → 执行 → 无论成败都删表。</summary>
        private static void WithTable(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbStudentScratch.Recreate(engine, db);
                try
                {
                    body(db);
                }
                finally
                {
                    RealDbStudentScratch.Drop(engine, db);
                }
            }
        }

        private static string IdList(IEnumerable<Student> rows)
        {
            return string.Join(",", rows.Select(s => s.Id));
        }

        /// <summary>
        /// <b><c>!= ""</c> 在 Oracle 上构建期否决</b>（D186）。
        /// <para>
        /// 这条用例原先在 Oracle 上断言「0 行」，并注释成「不是 ORM 缺陷，是 Oracle 的字符串语义」。
        /// 那个判断只对了一半 —— <c>''</c> 即 <c>NULL</c> 确实是 Oracle 的语义，
        /// 但「用户写 <c>!= ""</c> 却拿到空集」是本库<b>静默改结果</b>：同一句 C# 在另四家命中 4 行。
        /// 现在改为构建期否决，报文给出 <c>== null</c> / <c>!= null</c> 两种写法。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 空串比较_Oracle构建期否决_其余四家命中非空非NULL行(DbEngine engine)
        {
            WithTable(engine, db =>
            {
                if (engine == DbEngine.Oracle)
                {
                    // Oracle 没有空字符串：'' 就是 NULL ⇒ 比较恒 UNKNOWN（真库实测 0 行，另四家 4 行）。
                    Assert.Throws<WaahDBL.NotSupportedException>(delegate
                    {
                        db.From<Student>()
                            .Where(s => s.Name != "")
                            .Select(s => s)
                            .ToList();
                    });
                    return;
                }

                List<Student> rows = db.From<Student>()
                    .Where(s => s.Name != "")
                    .Select(s => s)
                    .OrderBy<Student>(s => new object[] { s.Id })
                    .ToList();

                // 4 是空串、5 是 NULL —— 两者都不该被命中。
                Assert.Equal("1,2,3,6", IdList(rows));
            });
        }

        /// <summary>
        /// <b>NOT IN</b>：<c>!Enumerable.Contains(ids, s.Id)</c> ⇒ <c>id NOT IN (…)</c>。
        /// <para>
        /// 与 <c>IN</c> 对称，但**不是**它的镜像：本库会把超限的 <c>IN</c> 拆成
        /// <c>IN (…) OR IN (…)</c>，而 <c>NOT IN</c> 拆完是 <c>NOT (… OR …)</c> ——
        /// 括号位置错了就会变成「命中项反而被保留」。这里先用小列表钉住基本语义，
        /// 拆段形态由 <see cref="WhereTests"/> 的集合成员用例覆盖。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void NotIn_排除命中项(DbEngine engine)
        {
            WithTable(engine, db =>
            {
                // 2、3 在表里；31 不存在 —— 顺带证明「不存在的值不影响结果」。
                int[] excluded = new int[] { 2, 3, 31 };

                List<Student> rows = db.From<Student>()
                    .Where(s => !Enumerable.Contains(excluded, s.Id))
                    .Select(s => s)
                    .OrderBy<Student>(s => new object[] { s.Id })
                    .ToList();

                Assert.Equal("1,4,5,6", IdList(rows));
            });
        }

        /// <summary>
        /// <b>重复排序同一列</b>：键级幂等去重后只留一个键。
        /// <para>
        /// 修前：追加语义拼成 <c>ORDER BY id, id</c>，SQL Server 直接报
        /// <c>A column has been specified more than once in the order by list</c>，
        /// 而 PG / MySQL / Oracle 容忍 —— 同一段代码换库才炸。修后五库都只按 id 排一次。
        /// </para>
        /// <para>
        /// ★ 这类「重复调用同一个链式方法」的形态在真实代码里很常见（条件分支里各加一次排序键），
        /// 所以它不是人造用例；断言除了行数还看<b>顺序未被破坏</b>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 重复OrderBy同一列_去重不报错(DbEngine engine)
        {
            WithTable(engine, db =>
            {
                List<Student> rows = db.From<Student>()
                    .Select(s => s)
                    .OrderBy<Student>(s => new object[] { s.Id })
                    .OrderBy<Student>(s => new object[] { s.Id })
                    .ToList();

                Assert.Equal(6, rows.Count);
                Assert.Equal("1,2,3,4,5,6", IdList(rows));   // 仍按 id 升序，未被重复键破坏
            });
        }
    }
}
