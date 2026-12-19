using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// <b>D229：<c>CharIndex</c> 在 Oracle 上参数被绑反了</b> —— 渲染文本对、绑定错、值静默错。
    /// <para>
    /// <b>足迹</b>：<c>Sql.Func.CharIndex(needle, value)</c> 的签名是「子串在前、被搜串在后」
    /// （与 SQL Server 的 <c>CHARINDEX</c> 一致）。各方言渲染成：
    /// </para>
    /// <list type="bullet">
    /// <item>SS <c>CHARINDEX(@p0, @p1)</c>、PG <c>POSITION(@p0 IN @p1)</c>、
    /// MySQL <c>LOCATE(@p0, @p1)</c> —— 实参顺序与声明一致；</item>
    /// <item>Oracle <c>INSTR(:p1, :p0)</c>、SQLite <c>INSTR(@p1, @p0)</c> —— <b>交换了实参位置</b>
    /// （因为 <c>INSTR</c> 的参数序是「被搜串在前」）。</item>
    /// </list>
    /// <para>
    /// 交换本身没错，错在<b>绑定方式</b>：Oracle 的 <c>OracleCommand</c> 默认<b>按位置</b>绑定，
    /// 于是文本里第一个槽拿到 <c>p0</c> 的值、第二个槽拿到 <c>p1</c> —— 正好反了。
    /// SQLite 没事，因为它按<b>名字</b>绑定。真库实测修复前：
    /// <c>CharIndex("b", "abc")</c> 在 SS/PG/MySQL/SQLite 都是 <b>2</b>、在 <b>Oracle 是 0</b>
    /// （0 = 找不到），而同一库上原生 <c>INSTR('abc','b')</c> 返回 2 —— 说明 SQL 本身没错。
    /// </para>
    /// <para>
    /// <b>修法不在函数渲染上</b>：<c>OracleDialect.ConfigureParameterBinding</c> 增加一条判据 ——
    /// 占位符在文本里的<b>首次出现顺序</b>若不随参数集合顺序单调递增，就开 <c>BindByName</c>。
    /// 这比「逐个函数修正渲染」稳，因为将来任何「渲染顺序 ≠ 声明顺序」的改写都会被自动兜住。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class CharIndexValueTests
    {
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void CharIndex_五引擎值一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                var row = db.From<Person>("p").Select(p => new
                {
                    // 命中：'b' 在 "abc" 的第 2 位（1 起算）
                    Hit = Sql.Func.CharIndex("b", "abc"),

                    // 未命中：统一返回 0
                    Miss = Sql.Func.CharIndex("z", "abc"),

                    // 首字符：1
                    First = Sql.Func.CharIndex("a", "abc")
                }).First();

                Assert.Equal(2, row.Hit);
                Assert.Equal(0, row.Miss);
                Assert.Equal(1, row.First);
            }
        }

        /// <summary>
        /// 同一根因的第二个入口：Oracle 的 <c>DateDiff</c> 也把实参<b>倒过来</b>渲染
        /// （<c>CAST(later) - CAST(earlier)</c>），只是日常写法里两侧通常是列、不产生参数错位。
        /// 这里刻意让<b>两侧都是参数</b>，把「按名绑定」这条判据钉住。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void DateDiff_两侧都是参数时_值仍正确(DbEngine engine)
        {
            DateTime later = new DateTime(2026, 11, 10, 12, 0, 0);
            DateTime earlier = new DateTime(2026, 11, 10, 10, 30, 0);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                var row = db.From<Person>("p").Select(p => new
                {
                    Minutes = Sql.Func.DateDiff(ElapsedUnit.Minute, earlier, later)
                }).First();

                // DateDiff(unit, start, end) = end - start = 12:00 - 10:30 = 90 分钟
                Assert.Equal(90, row.Minutes);
            }
        }
    }
}
