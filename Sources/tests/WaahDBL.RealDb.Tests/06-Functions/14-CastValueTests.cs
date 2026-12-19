using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// <b>D232：<c>Sql.Func.Cast(x).As&lt;T&gt;()</c> 的值语义现状锁</b>。
    /// <para>
    /// 这组用例<b>不是</b>「跨库一致」的断言 —— 恰恰相反，它们钉住的是<b>已知的分叉</b>。
    /// 为什么还要写：这个 API 在此前<b>真库零覆盖</b>（Core 与方言层只断言过渲染文本），
    /// 而渲染文本五家都「看着对」；真正的差异只在值上。先把现状钉住，
    /// 将来谁想把语义统一，就会<b>先在这里红</b>，然后带着这份证据去改判（同
    /// <c>04-StringLengthTests</c> 的做法）。
    /// </para>
    /// <para>
    /// 实测四处分叉（五引擎，2026-11-10）：
    /// </para>
    /// <list type="number">
    /// <item><b>小数 → <c>As&lt;int&gt;()</c> 的取整</b>：SQL Server / SQLite <b>截断</b>；
    /// PostgreSQL / Oracle / MySQL <b>四舍五入</b>。而本库的 <c>(int)</c> 强制转换走
    /// <c>TruncateNode</c>、五家统一截断（D186）—— 两种写法静默给出不同结果。</item>
    /// <item><b>日期 → <c>As&lt;string&gt;()</c></b>：SS 带 7 位小数秒、MySQL 6 位、PG/SQLite 不带；
    /// <b>Oracle 直接抛 <c>ORA-01877</c></b>（长度 30 时），且长度够时输出的是
    /// <c>10-11月-26 01.45.07.000000000 下午</c> —— 受会话 NLS 设置支配。</item>
    /// <item><b><c>As&lt;string&gt;(n)</c> 超长</b>：四家截断到 n，<b>SQLite 不截断</b>
    /// （动态类型，没有定长语义 —— V30 提案已说明这不是静默降级）。</item>
    /// <item><b><c>As&lt;decimal&gt;(p,s)</c></b>：四家按 s 舍入，<b>SQLite 原样返回</b>（精度声明不生效）。</item>
    /// </list>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class CastValueTests
    {
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Cast小数转整数_两组分叉(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                var row = db.From<Person>("p").Select(p => new
                {
                    A = Sql.Func.Cast(15.7m).As<int>(),
                    B = Sql.Func.Cast(-15.7m).As<int>(),
                    C = Sql.Func.Cast(1.5m).As<int>(),
                    D = Sql.Func.Cast(2.5m).As<int>()
                }).First();

                bool truncates = engine == DbEngine.SqlServer || engine == DbEngine.Sqlite;

                if (truncates)
                {
                    // 截断组
                    Assert.Equal(15, row.A);
                    Assert.Equal(-15, row.B);
                    Assert.Equal(1, row.C);
                    Assert.Equal(2, row.D);
                }
                else
                {
                    // 四舍五入组（PG / Oracle / MySQL）
                    Assert.Equal(16, row.A);
                    Assert.Equal(-16, row.B);
                    Assert.Equal(2, row.C);
                    Assert.Equal(3, row.D);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Cast到定长字符串_超长时的截断现状(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                string value = db.From<Person>("p")
                    .Select(p => new { V = Sql.Func.Cast("abcdefghij").As<string>(5) })
                    .First().V;

                if (engine == DbEngine.Sqlite)
                {
                    // SQLite 动态类型：长度声明不生效，原样返回（V30 已说明不是「静默降级」）。
                    Assert.Equal("abcdefghij", value);
                }
                else
                {
                    Assert.Equal("abcde", value);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Cast到指定精度的decimal_SQLite不生效(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                decimal value = db.From<Person>("p")
                    .Select(p => new { V = Sql.Func.Cast(15.749m).As<decimal>(10, 2) })
                    .First().V;

                if (engine == DbEngine.Sqlite)
                {
                    Assert.Equal(15.749m, value);
                }
                else
                {
                    Assert.Equal(15.75m, value);
                }
            }
        }

        /// <summary>
        /// 日期 → 字符串，<b>不带长度</b>（另一条分支：Oracle 不套 SUBSTR，SS 走 <c>VARCHAR(MAX)</c>、
        /// PG/SQLite 走 <c>TEXT</c>、MySQL 走 <c>CHAR</c>）。五家都必须能跑完。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Cast日期转字符串_不带长度也能跑(DbEngine engine)
        {
            DateTime stamp = new DateTime(2026, 11, 10, 13, 45, 7);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                string value = db.From<Person>("p")
                    .Select(p => new { V = Sql.Func.Cast(stamp).As<string>() })
                    .First().V;

                // 格式口径与「带长度」那条完全一致（30 位足以容纳，不会被截断）。
                switch (engine)
                {
                    case DbEngine.SqlServer:
                        Assert.Equal("2026-11-10 13:45:07.0000000", value);
                        break;

                    case DbEngine.MySql:
                        Assert.Equal("2026-11-10 13:45:07.000000", value);
                        break;

                    default:
                        Assert.Equal("2026-11-10 13:45:07", value);
                        break;
                }
            }
        }

        /// <summary>
        /// 日期 → 字符串：<b>Oracle 已改写为 TO_CHAR（D232 修复）</b>，与多数派 PG / SQLite 对齐。
        /// <para>
        /// 修复前 Oracle 走 <c>CAST(x AS VARCHAR2(30))</c>：长度 30 直接抛
        /// <c>ORA-01877（内部缓冲区的字符串太长）</c>；给到 50 虽能跑，输出却是
        /// <c>10-11月-26 01.45.07.000000000 下午</c>（中文月份 + AM/PM + 9 位小数秒，
        /// 完全由会话 <c>NLS_DATE_FORMAT</c> 支配）。
        /// </para>
        /// <para>
        /// 现在 Oracle 渲染 <c>TO_CHAR(x, 'YYYY-MM-DD HH24:MI:SS')</c>（带长度时再套 <c>SUBSTR</c>），
        /// 与 PG / SQLite 一致；SS（7 位小数秒）与 MySQL（6 位）仍是各自的默认格式 ——
        /// 那是它们的原生行为，本库不去改别家。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Cast日期转字符串_Oracle已与多数派一致(DbEngine engine)
        {
            DateTime stamp = new DateTime(2026, 11, 10, 13, 45, 7);

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                string value = db.From<Person>("p")
                    .Select(p => new { V = Sql.Func.Cast(stamp).As<string>(30) })
                    .First().V;

                // ★ D232 修复后：Oracle 不再 CAST（那会抛 ORA-01877 或输出受 NLS 支配的
                //   「10-11月-26 … 下午」），而是 TO_CHAR(x, 'YYYY-MM-DD HH24:MI:SS') ——
                //   与多数派 PG / SQLite 完全一致。
                //
                //   仍未对齐的两家是它们自己的默认格式，本库不去改别家：
                //   SS 7 位小数秒、MySQL 6 位。
                switch (engine)
                {
                    case DbEngine.SqlServer:
                        Assert.Equal("2026-11-10 13:45:07.0000000", value);
                        break;

                    case DbEngine.MySql:
                        Assert.Equal("2026-11-10 13:45:07.000000", value);
                        break;

                    default:
                        // PostgreSQL / Oracle / SQLite
                        Assert.Equal("2026-11-10 13:45:07", value);
                        break;
                }
            }
        }
    }
}
